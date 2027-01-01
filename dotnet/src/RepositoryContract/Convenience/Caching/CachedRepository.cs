using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace System.Data.Fuse.Convenience.Caching {

  /// <summary>
  /// Generic IRepository wrapper providing key-cache + optional query-scoped result caching.
  /// </summary>
  public sealed partial class CachedRepository<TEntity, TKey> : IRepository<TEntity, TKey> where TEntity : class {

    private readonly IRepository<TEntity, TKey> _InnerRepository;
    private readonly CachedRepositoryOptions<TEntity, TKey> _Options;


    private readonly RepositoryCacheCore<string> _Cache;
    private readonly object _EnablementSync = new object();
    private int _QueryCacheEnabledMode;
    private DateTime _QueryCacheEnabledModeCheckedUtc;

    /// <summary>Returns an immutable cache diagnostic snapshot.</summary>
    public RepositoryCacheState CacheState {
      get { return _Cache.GetState(); }
    }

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


      _Cache = new RepositoryCacheCore<string>(options.MaxQueryCacheEntries,
        options.AccessExtensionSeconds, options.UseAbsoluteMaxLifetime,
        options.AbsoluteMaxLifetime, options.MaxBackgroundRefreshes,
        options.UtcClock, StringComparer.Ordinal);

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
      string cacheKey = this.BuildQueryKey("GetEntityRefs", filter, null, null, sortedBy, limit, skip);

      EntityRef<TKey>[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        EntityRef<TKey>[] loaded = _InnerRepository.GetEntityRefs(filter, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    public EntityRef<TKey>[] GetEntityRefsBySearchExpression(string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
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
      string cacheKey = this.BuildQueryKey("GetEntities", filter, null, null, sortedBy, limit, skip);

      TEntity[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        TEntity[] loaded = _InnerRepository.GetEntities(filter, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    public TEntity[] GetEntitiesBySearchExpression(string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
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
      string cacheKey = this.BuildQueryKey("GetEntityFields", filter, null, includedFieldNames, sortedBy, limit, skip);

      Dictionary<string, object>[] result = this.TryGetOrLoadQuery(cacheKey, () => {
        Dictionary<string, object>[] loaded = _InnerRepository.GetEntityFields(filter, includedFieldNames, sortedBy, limit, skip);

        return loaded;
      });

      return result;
    }

    public Dictionary<string, object>[] GetEntityFieldsBySearchExpression(string searchExpression, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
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
      return _InnerRepository.CountAll();
    }

    public int Count(ExpressionTree filter) {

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

    /// <summary>Evaluates automatic cache enablement at most once per 30 seconds.</summary>
    private bool IsQueryCacheEnabled() {
      if (_Options.EnableQueryCacheOptIn) {
        return true;
      }
      lock (_EnablementSync) {
        DateTime now = _Options.UtcClock();
        if (_QueryCacheEnabledMode != 0 &&
          (now - _QueryCacheEnabledModeCheckedUtc).TotalSeconds < 30) {
          return _QueryCacheEnabledMode == 2;
        }
        int count = _InnerRepository.CountAll();
        _QueryCacheEnabledMode = 1;
        if (count > _Options.AutoEnableQueryCacheAboveEntityCount) {
          _QueryCacheEnabledMode = 2;
        }
        _QueryCacheEnabledModeCheckedUtc = now;
        return _QueryCacheEnabledMode == 2;
      }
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

    /// <summary>Routes enabled queries through the shared bounded cache core.</summary>
    private T TryGetOrLoadQuery<T>(string cacheKey, Func<T> loader) {
      if (!this.IsQueryCacheEnabled()) {
        return loader();
      }
      return _Cache.Get(cacheKey, loader, _Options.ReadMode);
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

    /// <summary>Detaches all previously cached query results.</summary>
    private void InvalidateAll(string reason) {
      _Cache.Clear();
    }

  }

}
