using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace System.Data.Fuse.Convenience.Caching {

  /// <summary>
  /// Generic IRepository wrapper providing key-cache + optional query-scoped result caching.
  /// </summary>
  public sealed partial class CachedRepository<TEntity, TKey> : IRepository<TEntity, TKey> where TEntity : class {

    private readonly IRepository<TEntity, TKey> _InnerRepository;
    private readonly CachedRepositoryOptions<TEntity, TKey> _Options;


    private readonly ConcurrentDictionary<string, CacheEntry> _QueryCache;
    private readonly ConcurrentQueue<string> _QueryCacheFifoKeys;

    private readonly object _QueryCacheEvictionSync = new object();

    private int _QueryCacheEnabledMode; // 0 unknown, 1 disabled, 2 enabled
    private DateTime _QueryCacheEnabledModeCheckedUtc;

    private int _PrefetchStarted; // 0 = false, 1 = true (bool not supported by Interlocked-Class!)

    private long _HitCount;
    private long _MissCount;
    private long _RefreshCount;
    private int _ActiveRefreshCount;

    // DateTime atomar über Ticks speichern (UTC)
    private long _LastRefreshAttemptUtcTicks;
    private long _LastSuccessfulRefreshUtcTicks;

    /// <summary>
    /// Creates a caching wrapper.
    /// </summary>
    public CachedRepository(IRepository<TEntity, TKey> innerRepository, CachedRepositoryOptions<TEntity, TKey> options) {

      if (innerRepository == null) {
        throw new ArgumentNullException("innerRepository");
      }
      if (options == null) {
        throw new ArgumentNullException("options");
      }

      _InnerRepository = innerRepository;
      _Options = options;


      _QueryCache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);
      _QueryCacheFifoKeys = new ConcurrentQueue<string>();

      _QueryCacheEnabledMode = 0;
      _QueryCacheEnabledModeCheckedUtc = DateTime.MinValue;

      this.TryStartPrefetchIfRequested();
    }

    /// <summary>
    /// Returns identity of the wrapped origin (not the cache).
    /// </summary>
    public string GetOriginIdentity() {
      return _InnerRepository.GetOriginIdentity();
    }

    /// <summary>
    /// Returns capabilities of the wrapped repository.
    /// </summary>
    public RepositoryCapabilities GetCapabilities() {
      return _InnerRepository.GetCapabilities();
    }

    public EntityRef<TKey>[] GetEntityRefs(ExpressionTree filter, string[] sortedBy, int limit = 500, int skip = 0) {
      this.TryStartPrefetchIfRequested();
      string cacheKey = this.BuildQueryKey("GetEntityRefs", filter, null, null, sortedBy, limit, skip);

      EntityRef<TKey>[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        EntityRef<TKey>[] loaded = _InnerRepository.GetEntityRefs(filter, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    public EntityRef<TKey>[] GetEntityRefsBySearchExpression(string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
      this.TryStartPrefetchIfRequested();
      string cacheKey = this.BuildQueryKey("GetEntityRefsBySearchExpression", null, searchExpression, null, sortedBy, limit, skip);

      EntityRef<TKey>[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        EntityRef<TKey>[] loaded = _InnerRepository.GetEntityRefsBySearchExpression(searchExpression, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    /// <summary>Loads values in the exact requested key order, preserving missing slots.</summary>
    public EntityRef<TKey>[] GetEntityRefsByKey(TKey[] keysToLoad) {
      // Key entries currently have no lifetime policy. Bypass them rather than serve indefinitely stale data.
      return _InnerRepository.GetEntityRefsByKey(keysToLoad);
    }

    public TEntity[] GetEntities(ExpressionTree filter, string[] sortedBy, int limit = 500, int skip = 0) {
      this.TryStartPrefetchIfRequested();
      string cacheKey = this.BuildQueryKey("GetEntities", filter, null, null, sortedBy, limit, skip);

      TEntity[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        TEntity[] loaded = _InnerRepository.GetEntities(filter, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    public TEntity[] GetEntitiesBySearchExpression(string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
      this.TryStartPrefetchIfRequested();
      string cacheKey = this.BuildQueryKey("GetEntitiesBySearchExpression", null, searchExpression, null, sortedBy, limit, skip);

      TEntity[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        TEntity[] loaded = _InnerRepository.GetEntitiesBySearchExpression(searchExpression, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    /// <summary>Loads values in the exact requested key order, preserving missing slots.</summary>
    public TEntity[] GetEntitiesByKey(TKey[] keysToLoad) {
      // Key entries currently have no lifetime policy. Bypass them rather than serve indefinitely stale data.
      return _InnerRepository.GetEntitiesByKey(keysToLoad);
    }

    public Dictionary<string, object>[] GetEntityFields(ExpressionTree filter, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
      this.TryStartPrefetchIfRequested();
      string cacheKey = this.BuildQueryKey("GetEntityFields", filter, null, includedFieldNames, sortedBy, limit, skip);

      Dictionary<string, object>[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        Dictionary<string, object>[] loaded = _InnerRepository.GetEntityFields(filter, includedFieldNames, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    public Dictionary<string, object>[] GetEntityFieldsBySearchExpression(string searchExpression, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
      this.TryStartPrefetchIfRequested();
      string cacheKey = this.BuildQueryKey("GetEntityFieldsBySearchExpression", null, searchExpression, includedFieldNames, sortedBy, limit, skip);

      Dictionary<string, object>[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        Dictionary<string, object>[] loaded = _InnerRepository.GetEntityFieldsBySearchExpression(searchExpression, includedFieldNames, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    /// <summary>Loads projected fields in the exact requested key order.</summary>
    public Dictionary<string, object>[] GetEntityFieldsByKey(TKey[] keysToLoad, string[] includedFieldNames) {
      // A projection may omit the key or contain only a subset of cached fields.
      // Delegate until projection-aware cache entries are implemented.
      return _InnerRepository.GetEntityFieldsByKey(keysToLoad, includedFieldNames);
    }

    public int CountAll() {
      this.TryStartPrefetchIfRequested();
      return _InnerRepository.CountAll();
    }

    public int Count(ExpressionTree filter) {
      this.TryStartPrefetchIfRequested();

      if (this.IsQueryCacheEnabled()) {
        string cacheKey = this.BuildQueryKey("Count", filter, null, null, null, 0, 0);
        int result = this.TryGetOrLoadQuery(cacheKey, () => {
          int loaded = _InnerRepository.Count(filter);
          return loaded;
        });
        return result;
      }

      return _InnerRepository.Count(filter);
    }

    public int CountBySearchExpression(string searchExpression) {
      this.TryStartPrefetchIfRequested();

      if (this.IsQueryCacheEnabled()) {
        string cacheKey = this.BuildQueryKey("CountBySearchExpression", null, searchExpression, null, null, 0, 0);
        int result = this.TryGetOrLoadQuery(cacheKey, () => {
          int loaded = _InnerRepository.CountBySearchExpression(searchExpression);
          return loaded;
        });
        return result;
      }

      return _InnerRepository.CountBySearchExpression(searchExpression);
    }

    /// <summary>Checks existence against the authoritative repository.</summary>
    public bool ContainsKey(TKey key) {
      return _InnerRepository.ContainsKey(key);
    }

    public Dictionary<string, object> AddOrUpdateEntityFields(Dictionary<string, object> fields) {
      Dictionary<string, object> result = _InnerRepository.AddOrUpdateEntityFields(fields);
      this.ProcessChangeFromFields(result, ChangeKind.UpsertFields);
      return result;
    }

    public TEntity AddOrUpdateEntity(TEntity entity) {
      TEntity result = _InnerRepository.AddOrUpdateEntity(entity);
      this.ProcessChangeFromEntity(result, ChangeKind.UpsertEntity);
      return result;
    }

    public Dictionary<string, object> TryUpdateEntityFields(Dictionary<string, object> fields) {
      Dictionary<string, object> result = _InnerRepository.TryUpdateEntityFields(fields);
      this.ProcessChangeFromFields(result, ChangeKind.UpdateFields);
      return result;
    }

    public TEntity TryUpdateEntity(TEntity entity) {
      TEntity result = _InnerRepository.TryUpdateEntity(entity);
      this.ProcessChangeFromEntity(result, ChangeKind.UpdateEntity);
      return result;
    }

    public TKey TryAddEntity(TEntity entity) {
      TKey key = _InnerRepository.TryAddEntity(entity);
      this.ProcessChangeFromEntity(entity, ChangeKind.AddEntity);
      return key;
    }

    public TKey[] MassupdateByKeys(TKey[] keysToUpdate, Dictionary<string, object> fields) {
      TKey[] updatedKeys = _InnerRepository.MassupdateByKeys(keysToUpdate, fields);
      this.ProcessMassChange(updatedKeys);
      return updatedKeys;
    }

    public TKey[] Massupdate(ExpressionTree filter, Dictionary<string, object> fields) {
      TKey[] updatedKeys = _InnerRepository.Massupdate(filter, fields);
      this.ProcessMassChange(updatedKeys);
      return updatedKeys;
    }

    public TKey[] MassupdateBySearchExpression(string searchExpression, Dictionary<string, object> fields) {
      TKey[] updatedKeys = _InnerRepository.MassupdateBySearchExpression(searchExpression, fields);
      this.ProcessMassChange(updatedKeys);
      return updatedKeys;
    }

    public TKey[] TryDeleteEntities(TKey[] keysToDelete) {
      TKey[] deletedKeys = _InnerRepository.TryDeleteEntities(keysToDelete);
      this.ProcessDelete(deletedKeys);
      return deletedKeys;
    }

    public bool TryUpdateKey(TKey currentKey, TKey newKey) {
      bool ok = _InnerRepository.TryUpdateKey(currentKey, newKey);
      if (ok) {
        this.ProcessKeyChange(currentKey, newKey);
      }
      return ok;
    }

    // -----------------------------
    // Internals
    // -----------------------------

    private enum ChangeKind {
      UpsertFields = 0,
      UpdateFields = 1,
      UpsertEntity = 2,
      UpdateEntity = 3,
      AddEntity = 4
    }

    private void TryStartPrefetchIfRequested() {
      if (_PrefetchStarted == 1) {
        return;
      }

      if ((_Options.PrefetchTrigger & PrefetchTrigger.OnStart) == PrefetchTrigger.OnStart) {

        if (Interlocked.Exchange(ref _PrefetchStarted, 1) == 1) {
          return;
        }

        // Prefetch starten
        this.QueueBackgroundRefreshAllQueriesBestEffort("Prefetch.OnStart");
      }
    }

    private bool IsQueryCacheEnabled() {
      if (_Options.EnableQueryCacheOptIn) {
        return true;
      }

      DateTime nowUtc = DateTime.UtcNow;
      if (_QueryCacheEnabledMode != 0) {
        if ((nowUtc - _QueryCacheEnabledModeCheckedUtc).TotalSeconds < 30) {
          return _QueryCacheEnabledMode == 2;
        }
      }

      int countAll;
      try {
        countAll = _InnerRepository.CountAll();
      }
      catch (Exception ex) {
        //DevLogger.LogError(ex);
        _QueryCacheEnabledMode = 1;
        _QueryCacheEnabledModeCheckedUtc = nowUtc;
        return false;
      }

      _QueryCacheEnabledModeCheckedUtc = nowUtc;
      if (countAll > _Options.AutoEnableQueryCacheAboveEntityCount) {
        _QueryCacheEnabledMode = 2;
        return true;
      }

      _QueryCacheEnabledMode = 1;
      return false;
    }

    private void IncrementHit() {
      Interlocked.Increment(ref _HitCount);
    }

    private void IncrementMiss() {
      Interlocked.Increment(ref _MissCount);
    }

    private void IncrementRefresh() {
      Interlocked.Increment(ref _RefreshCount);
    }

    private void IncrementActiveRefresh() {
      Interlocked.Increment(ref _ActiveRefreshCount);
    }

    private void DecrementActiveRefresh() {
      Interlocked.Decrement(ref _ActiveRefreshCount);
    }

    /// <summary>Builds an unambiguous cache key without relying on debug formatting.</summary>
    private string BuildQueryKey(string methodName, ExpressionTree filter, string searchExpression, string[] includedFieldNames, string[] sortedBy, int limit, int skip) {
      StringBuilder builder = new StringBuilder(512);
      this.AppendKeyPart(builder, methodName);
      this.AppendKeyPart(builder, this.GetOriginIdentity());
      this.AppendExpressionTree(builder, filter);
      this.AppendKeyPart(builder, searchExpression);
      this.AppendKeyArray(builder, includedFieldNames);
      this.AppendKeyArray(builder, sortedBy);
      this.AppendKeyPart(builder, limit.ToString(CultureInfo.InvariantCulture));
      this.AppendKeyPart(builder, skip.ToString(CultureInfo.InvariantCulture));
      return builder.ToString();
    }

    /// <summary>Encodes null separately from every possible string.</summary>
    private void AppendKeyPart(StringBuilder builder, string value) {
      if (value == null) {
        builder.Append("-1:");
        return;
      }
      builder.Append(value.Length.ToString(CultureInfo.InvariantCulture));
      builder.Append(':');
      builder.Append(value);
    }

    /// <summary>Preserves the order and boundaries of query arguments.</summary>
    private void AppendKeyArray(StringBuilder builder, string[] values) {
      if (values == null) {
        this.AppendKeyPart(builder, null);
        return;
      }
      this.AppendKeyPart(builder, values.Length.ToString(CultureInfo.InvariantCulture));
      foreach (string value in values) {
        this.AppendKeyPart(builder, value);
      }
    }

    /// <summary>Encodes the structured filter using its actual contract fields.</summary>
    private void AppendExpressionTree(StringBuilder builder, ExpressionTree tree) {
      if (tree == null) {
        this.AppendKeyPart(builder, null);
        return;
      }
      this.AppendKeyPart(builder, "tree");
      this.AppendKeyPart(builder, tree.MatchAll.ToString());
      this.AppendKeyPart(builder, tree.Negate.ToString());
      if (tree.Predicates == null) {
        this.AppendKeyPart(builder, null);
      } else {
        this.AppendKeyPart(builder, tree.Predicates.Count.ToString(CultureInfo.InvariantCulture));
        foreach (FieldPredicate predicate in tree.Predicates) {
          if (predicate == null) {
            this.AppendKeyPart(builder, null);
          } else {
            this.AppendKeyPart(builder, "predicate");
            this.AppendKeyPart(builder, predicate.FieldName);
            this.AppendKeyPart(builder, predicate.Operator);
            this.AppendKeyPart(builder, predicate.ValueSerialized);
          }
        }
      }
      if (tree.SubTree == null) {
        this.AppendKeyPart(builder, null);
      } else {
        this.AppendKeyPart(builder, tree.SubTree.Count.ToString(CultureInfo.InvariantCulture));
        foreach (ExpressionTree subtree in tree.SubTree) {
          this.AppendExpressionTree(builder, subtree);
        }
      }
    }

    private T TryGetOrLoadQuery<T>(string cacheKey, Func<T> loader) {
      bool queryCacheEnabled = this.IsQueryCacheEnabled();
      if (!queryCacheEnabled) {
        this.IncrementMiss();
        return loader();
      }

      CacheEntry entry = _QueryCache.GetOrAdd(cacheKey, (k) => {
        CacheEntry created = new CacheEntry();
        created.Value = null;
        created.CreatedUtc = DateTime.UtcNow;
        created.LastAccessUtc = DateTime.UtcNow;
        created.Stage = 0;
        created.Generation = 0;
        created.IsRefreshing = false;
        created.RefreshTask = null;
        created.ExpiresUtc = this.ComputeNextExpiryUtc(created.CreatedUtc, created.Stage, created.CreatedUtc);
        _QueryCacheFifoKeys.Enqueue(k);
        this.EnforceQueryCacheLimit();
        return created;
      });

      DateTime nowUtc = DateTime.UtcNow;

      lock (entry.SyncRoot) {

        entry.LastAccessUtc = nowUtc;

        if (entry.Value != null) {
          if (nowUtc <= entry.ExpiresUtc) {
            entry.Stage = this.ComputeNextStage(entry.Stage);
            entry.ExpiresUtc = this.ComputeNextExpiryUtc(entry.CreatedUtc, entry.Stage, nowUtc);
            this.IncrementHit();
            return (T)entry.Value;
          }

          // expired but has stale value
          if (_Options.ReadMode == CacheReadMode.AllowStaleWhileRefresh) {
            this.IncrementHit();
            this.TryStartRefreshSingleFlight(entry, cacheKey, loader, nowUtc, "StaleWhileRefresh");
            return (T)entry.Value;
          }

          // Strict reads must never wait for a worker that needs this lock.
          // Refresh synchronously and invalidate any older background publication.
          entry.Generation = entry.Generation + 1;
        }

        // Cold miss or strict refresh. Exceptions propagate to the caller.
        this.IncrementMiss();

        entry.IsRefreshing = true;
        entry.Generation = entry.Generation + 1;

        Interlocked.Exchange(ref _LastRefreshAttemptUtcTicks , nowUtc.Ticks);

        this.IncrementRefresh();
        this.IncrementActiveRefresh();

        try {
          T loaded = loader();
          entry.Value = loaded;
          entry.CreatedUtc = nowUtc;
          entry.Stage = 0;
          entry.ExpiresUtc = this.ComputeNextExpiryUtc(entry.CreatedUtc, entry.Stage, nowUtc);
          entry.IsRefreshing = false;
          entry.RefreshTask = null;

          Interlocked.Exchange(ref _LastSuccessfulRefreshUtcTicks , DateTime.UtcNow.Ticks);
          return loaded;
        }
        finally {
          entry.IsRefreshing = false;
          this.DecrementActiveRefresh();
        }

      }
    }

    private void TryStartRefreshSingleFlight<T>(CacheEntry entry, string cacheKey, Func<T> loader, DateTime nowUtc, string reason) {
      if (entry.IsRefreshing) {
        return;
      }

      entry.IsRefreshing = true;
      entry.Generation = entry.Generation + 1;
      int generation = entry.Generation;

      Interlocked.Exchange(ref _LastRefreshAttemptUtcTicks, nowUtc.Ticks);

      this.IncrementRefresh();
      this.IncrementActiveRefresh();

      Task refreshTask = Task.Factory.StartNew(() => {
        try {
          T loaded = loader();

          lock (entry.SyncRoot) {
            if (entry.Generation != generation) {
              return;
            }

            entry.Value = loaded;
            entry.CreatedUtc = DateTime.UtcNow;
            entry.Stage = 0;
            entry.ExpiresUtc = this.ComputeNextExpiryUtc(entry.CreatedUtc, entry.Stage, DateTime.UtcNow);
            entry.IsRefreshing = false;
            entry.RefreshTask = null;

            Interlocked.Exchange(ref _LastSuccessfulRefreshUtcTicks, DateTime.UtcNow.Ticks);
          }
        }
        catch (Exception ex) {

          //DevLogger.LogError(ex);

          lock (entry.SyncRoot) {
            if (entry.Generation == generation) {
              entry.IsRefreshing = false;
              entry.RefreshTask = null;
            }
          }

        }
        finally {
          this.DecrementActiveRefresh();
        }
      }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

      entry.RefreshTask = refreshTask;

      //DevLogger.LogTrace(0, 99999, "Cache refresh started: " + reason + " key=" + cacheKey);
    }

    private DateTime ComputeNextExpiryUtc(DateTime createdUtc, int stage, DateTime nowUtc) {
      int[] steps = _Options.AccessExtensionSeconds;
      if (steps == null || steps.Length == 0) {
        return nowUtc.AddSeconds(10);
      }

      int idx = stage;
      if (idx < 0) {
        idx = 0;
      }
      if (idx >= steps.Length) {
        idx = steps.Length - 1;
      }

      DateTime next = nowUtc.AddSeconds(steps[idx]);

      if (_Options.UseAbsoluteMaxLifetime) {
        DateTime absoluteMax = createdUtc.Add(_Options.AbsoluteMaxLifetime);
        if (next > absoluteMax) {
          next = absoluteMax;
        }
      }

      return next;
    }

    private int ComputeNextStage(int stage) {
      int[] steps = _Options.AccessExtensionSeconds;
      if (steps == null) {
        return 0;
      }
      if (steps.Length <= 1) {
        return 0;
      }
      if (stage < steps.Length - 1) {
        return stage + 1;
      }
      return stage;
    }

    private void EnforceQueryCacheLimit() {
      int max = _Options.MaxQueryCacheEntries;
      if (max <= 0) {
        return;
      }

      lock (_QueryCacheEvictionSync) {
        while (_QueryCache.Count > max) {
          string key;
          if (!_QueryCacheFifoKeys.TryDequeue(out key)) {
            break;
          }
          CacheEntry removed;
          _QueryCache.TryRemove(key, out removed);
        }
      }
    }

    private void QueueBackgroundRefreshAllQueriesBestEffort(string reason) {
      Task.Factory.StartNew(() => {
        try {
          string[] keys = _QueryCache.Keys.ToArray();
          int i;
          for (i = 0; i < keys.Length; i++) {
            string key = keys[i];
            CacheEntry entry;
            if (!_QueryCache.TryGetValue(key, out entry)) {
              continue;
            }

            lock (entry.SyncRoot) {
              if (entry.Value != null) {
                entry.ExpiresUtc = DateTime.UtcNow.AddSeconds(0);
              }
            }
          }
        }
        catch (Exception ex) {
          //DevLogger.LogError(ex);
        }
      }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

      //DevLogger.LogTrace(0, 99999, "Prefetch scheduled: " + reason);
    }

    /// <summary>Invalidates cached results after an authoritative write.</summary>
    private void ProcessChangeFromEntity(TEntity entity, ChangeKind kind) {
      if (_Options.ChangeProcessing != ChangeProcessing.Decoupled) {
        this.InvalidateAll("ProcessChangeFromEntity");
      }
    }

    /// <summary>Invalidates cached results after an authoritative write.</summary>
    private void ProcessChangeFromFields(Dictionary<string, object> fields, ChangeKind kind) {
      if (_Options.ChangeProcessing != ChangeProcessing.Decoupled) {
        this.InvalidateAll("ProcessChangeFromFields");
      }
    }

    /// <summary>Invalidates cached results after an authoritative write.</summary>
    private void ProcessDelete(TKey[] deletedKeys) {
      if (_Options.ChangeProcessing != ChangeProcessing.Decoupled) {
        this.InvalidateAll("ProcessDelete");
      }
    }

    /// <summary>Invalidates cached results after an authoritative write.</summary>
    private void ProcessMassChange(TKey[] updatedKeys) {
      if (_Options.ChangeProcessing != ChangeProcessing.Decoupled) {
        this.InvalidateAll("ProcessMassChange");
      }
    }

    /// <summary>Invalidates cached results after an authoritative write.</summary>
    private void ProcessKeyChange(TKey currentKey, TKey newKey) {
      if (_Options.ChangeProcessing != ChangeProcessing.Decoupled) {
        this.InvalidateAll("ProcessKeyChange");
      }
    }

    private void InvalidateAll(string reason) {

      _QueryCache.Clear();

      if ((_Options.PrefetchTrigger & PrefetchTrigger.OnInvalidate) == PrefetchTrigger.OnInvalidate) {
        this.QueueBackgroundRefreshAllQueriesBestEffort("InvalidateAll." + reason);
      }
    }

    private void InvalidateQueryCacheOnly(string reason) {
      _QueryCache.Clear();

      if ((_Options.PrefetchTrigger & PrefetchTrigger.OnInvalidate) == PrefetchTrigger.OnInvalidate) {
        this.QueueBackgroundRefreshAllQueriesBestEffort("InvalidateQueries." + reason);
      }
    }

  }

}
