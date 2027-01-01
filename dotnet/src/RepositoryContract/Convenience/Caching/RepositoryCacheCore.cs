using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace System.Data.Fuse.Convenience.Caching {

  /// <summary>
  /// Bounded synchronous cache shared by repository adapters. A detached entry can never
  /// publish into a replacement entry after invalidation or eviction.
  /// </summary>
  internal sealed class RepositoryCacheCore<TKey> {

    private sealed class Entry {
      internal readonly object _Sync = new object();
      internal object _Value;
      internal bool _HasValue;
      internal bool _Loading;
      internal DateTime _Created;
      internal DateTime _Expires;
      internal int _Stage;
      internal long _Access;
      internal long _Epoch;
    }

    private readonly object _Sync = new object();
    private readonly Dictionary<TKey, Entry> _Entries;
    private readonly Func<DateTime> _Clock;
    private readonly int[] _Steps;
    private readonly TimeSpan _AbsoluteLifetime;
    private readonly bool _UseAbsoluteLifetime;
    private readonly int _Capacity;
    private readonly int _MaxBackgroundRefreshes;
    private long _Sequence;
    private long _Epoch;
    private long _Hits;
    private long _Misses;
    private long _Refreshes;
    private long _Failures;
    private long _LastAttempt;
    private long _LastSuccess;
    private int _Active;
    private int _Background;

    /// <summary>Creates a cache with immutable lifetime and capacity settings.</summary>
    internal RepositoryCacheCore(int capacity, int[] steps, bool useAbsoluteLifetime,
      TimeSpan absoluteLifetime, int maxBackgroundRefreshes, Func<DateTime> clock,
      IEqualityComparer<TKey> comparer) {
      if (capacity <= 0) {
        throw new ArgumentOutOfRangeException(nameof(capacity));
      }
      if (steps == null || steps.Length == 0 || Array.Exists(steps, (step) => step < 0)) {
        throw new ArgumentException("At least one non-negative lifetime step is required.", nameof(steps));
      }
      if (useAbsoluteLifetime && absoluteLifetime <= TimeSpan.Zero) {
        throw new ArgumentOutOfRangeException(nameof(absoluteLifetime));
      }
      if (maxBackgroundRefreshes <= 0) {
        throw new ArgumentOutOfRangeException(nameof(maxBackgroundRefreshes));
      }
      _Entries = new Dictionary<TKey, Entry>(comparer);
      _Clock = clock;
      _Steps = (int[])steps.Clone();
      _UseAbsoluteLifetime = useAbsoluteLifetime;
      _AbsoluteLifetime = absoluteLifetime;
      _Capacity = capacity;
      _MaxBackgroundRefreshes = maxBackgroundRefreshes;
    }

    /// <summary>Returns an entry and enforces a strict resident-entry capacity.</summary>
    private Entry GetEntry(TKey key) {
      lock (_Sync) {
        Entry entry;
        if (!_Entries.TryGetValue(key, out entry)) {
          if (_Entries.Count >= _Capacity) {
            long oldest = long.MaxValue;
            TKey victim = default(TKey);
            foreach (KeyValuePair<TKey, Entry> pair in _Entries) {
              if (pair.Value._Access < oldest) {
                oldest = pair.Value._Access;
                victim = pair.Key;
              }
            }
            _Entries.Remove(victim);
          }
          entry = new Entry();
          entry._Epoch = _Epoch;
          _Entries.Add(key, entry);
        }
        entry._Access = ++_Sequence;
        return entry;
      }
    }

    /// <summary>Checks that an entry still belongs to the current cache generation.</summary>
    private bool IsCurrent(TKey key, Entry entry) {
      lock (_Sync) {
        Entry current;
        return _Entries.TryGetValue(key, out current) && ReferenceEquals(current, entry);
      }
    }

    /// <summary>Detaches all entries without waiting for in-flight backend operations.</summary>
    internal void Clear() {
      lock (_Sync) {
        _Epoch++;
        _Entries.Clear();
      }
    }

    /// <summary>Computes a sliding deadline constrained by the original load time.</summary>
    private DateTime Deadline(Entry entry, DateTime now) {
      DateTime expires = now.AddSeconds(_Steps[entry._Stage]);
      if (_UseAbsoluteLifetime) {
        DateTime maximum = entry._Created.Add(_AbsoluteLifetime);
        if (maximum < expires) {
          expires = maximum;
        }
      }
      return expires;
    }

    /// <summary>Returns a fresh result, or a stale result while one bounded refresh runs.</summary>
    internal T Get<T>(TKey key, Func<T> loader, CacheReadMode mode) {
      while (true) {
        Entry entry = this.GetEntry(key);
        lock (entry._Sync) {
          if (!this.IsCurrent(key, entry)) {
            continue;
          }
          DateTime now = _Clock();
          if (entry._HasValue && now < entry._Expires) {
            if (entry._Stage < _Steps.Length - 1) {
              entry._Stage++;
            }
            entry._Expires = this.Deadline(entry, now);
            Interlocked.Increment(ref _Hits);
            return (T)entry._Value;
          }
          bool absoluteExpired = _UseAbsoluteLifetime && entry._HasValue &&
            now >= entry._Created.Add(_AbsoluteLifetime);
          if (entry._HasValue && !absoluteExpired && mode == CacheReadMode.AllowStaleWhileRefresh) {
            if (!entry._Loading && Interlocked.Increment(ref _Background) <= _MaxBackgroundRefreshes) {
              entry._Loading = true;
              try {
                Task.Factory.StartNew(() => {
                  try {
                    this.Load(key, entry, loader);
                  } catch (Exception) {
                    // The worker has no synchronous caller; Load records the failure.
                  } finally {
                    Interlocked.Decrement(ref _Background);
                  }
                }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
              } catch {
                entry._Loading = false;
                Interlocked.Decrement(ref _Background);
                Monitor.PulseAll(entry._Sync);
                throw;
              }
            } else if (!entry._Loading) {
              Interlocked.Decrement(ref _Background);
            }
            Interlocked.Increment(ref _Hits);
            return (T)entry._Value;
          }
          if (entry._Loading) {
            Monitor.Wait(entry._Sync);
            continue;
          }
          entry._Loading = true;
          Interlocked.Increment(ref _Misses);
        }
        // Never hold the entry lock while executing the backend.
        T result = this.Load(key, entry, loader);
        lock (_Sync) {
          if (entry._Epoch == _Epoch) {
            // Eviction alone does not invalidate the authoritative result.
            return result;
          }
        }
        // A write invalidated the generation. Retry against the current entry.
      }
    }

    /// <summary>Publishes only into the still-current entry and always wakes waiters.</summary>
    private T Load<T>(TKey key, Entry entry, Func<T> loader) {
      Interlocked.Increment(ref _Active);
      Interlocked.Increment(ref _Refreshes);
      Interlocked.Exchange(ref _LastAttempt, _Clock().Ticks);
      try {
        T result = loader();
        lock (entry._Sync) {
          if (this.IsCurrent(key, entry)) {
            DateTime now = _Clock();
            entry._Value = result;
            entry._HasValue = true;
            entry._Created = now;
            entry._Stage = 0;
            entry._Expires = this.Deadline(entry, now);
            Interlocked.Exchange(ref _LastSuccess, now.Ticks);
          }
        }
        return result;
      } catch {
        Interlocked.Increment(ref _Failures);
        throw;
      } finally {
        lock (entry._Sync) {
          entry._Loading = false;
          Monitor.PulseAll(entry._Sync);
        }
        Interlocked.Decrement(ref _Active);
      }
    }

    /// <summary>Captures diagnostic counters without exposing mutable cache entries.</summary>
    internal RepositoryCacheState GetState() {
      lock (_Sync) {
        return new RepositoryCacheState(_Entries.Count, Interlocked.Read(ref _Hits),
          Interlocked.Read(ref _Misses), Interlocked.Read(ref _Refreshes),
          Interlocked.Read(ref _Failures), Volatile.Read(ref _Active),
          Interlocked.Read(ref _LastAttempt), Interlocked.Read(ref _LastSuccess));
      }
    }
  }

  /// <summary>Immutable point-in-time diagnostics for a repository cache.</summary>
  public sealed class RepositoryCacheState {
    private readonly int _CachedQueryCount;
    private readonly long _HitCount;
    private readonly long _MissCount;
    private readonly long _RefreshCount;
    private readonly long _FailureCount;
    private readonly int _ActiveRefreshCount;
    private readonly long _LastAttempt;
    private readonly long _LastSuccess;

    /// <summary>Creates a diagnostic snapshot.</summary>
    internal RepositoryCacheState(int count, long hits, long misses, long refreshes,
      long failures, int active, long lastAttempt, long lastSuccess) {
      _CachedQueryCount = count;
      _HitCount = hits;
      _MissCount = misses;
      _RefreshCount = refreshes;
      _FailureCount = failures;
      _ActiveRefreshCount = active;
      _LastAttempt = lastAttempt;
      _LastSuccess = lastSuccess;
    }

    public int CachedQueryCount { get { return _CachedQueryCount; } }
    public long HitCount { get { return _HitCount; } }
    public long MissCount { get { return _MissCount; } }
    public long RefreshCount { get { return _RefreshCount; } }
    public long FailureCount { get { return _FailureCount; } }
    public int ActiveRefreshCount { get { return _ActiveRefreshCount; } }
    public DateTime LastRefreshAttemptUtc { get { return new DateTime(_LastAttempt, DateTimeKind.Utc); } }
    public DateTime LastSuccessfulRefreshUtc { get { return new DateTime(_LastSuccess, DateTimeKind.Utc); } }
  }
}
