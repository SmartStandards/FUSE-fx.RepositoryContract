using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace System.Data.Fuse.Convenience.Caching {

  /// <summary>
  /// Adversarial concurrency tests: controlled interleavings and seeded contention.
  /// All blocking operations have watchdogs; no sleep-based synchronization.
  /// </summary>
  [TestClass]
  public class RepositoryCacheConcurrencyTests {
    private const int _WatchdogMs = 10000;
    private const int _Workers = 32;

    /// <summary>Thread-safe logical clock independent of wall-clock scheduling.</summary>
    private sealed class TestClock {
      private long _Ticks = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

      /// <summary>Returns the current logical UTC time.</summary>
      public DateTime Read() {
        return new DateTime(Interlocked.Read(ref _Ticks), DateTimeKind.Utc);
      }

      /// <summary>Advances the logical time atomically.</summary>
      public void Advance() {
        Interlocked.Add(ref _Ticks, TimeSpan.TicksPerSecond * 2);
      }
    }

    /// <summary>Creates a cache with controllable expiry and background concurrency.</summary>
    private RepositoryCacheCore<int> Create(TestClock clock, int capacity = 64, int background = 4, bool absolute = false) {
      return new RepositoryCacheCore<int>(capacity, new int[] { 1 }, absolute,
        TimeSpan.FromSeconds(2), background, clock.Read, EqualityComparer<int>.Default);
    }

    /// <summary>Runs a dedicated worker to avoid thread-pool starvation hiding races.</summary>
    private Task<T> Start<T>(Func<T> action) {
      return Task.Factory.StartNew(action, CancellationToken.None,
        TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Fails promptly if the expected synchronization point is not reached.</summary>
    private void Wait(ManualResetEventSlim gate) {
      Assert.IsTrue(gate.Wait(_WatchdogMs), "Synchronization watchdog expired.");
    }

    /// <summary>Waits for a group of workers and propagates worker assertion failures.</summary>
    private void Join(Task[] tasks) {
      Assert.IsTrue(Task.WaitAll(tasks, _WatchdogMs), "Worker watchdog expired; possible deadlock.");
    }

    /// <summary>Waits until all started refreshes have returned.</summary>
    private void Drain(RepositoryCacheCore<int> cache) {
      Assert.IsTrue(SpinWait.SpinUntil(() => cache.GetState().ActiveRefreshCount == 0,
        _WatchdogMs), "Refresh workers did not drain.");
    }

    /// <summary>A cold-key stampede may invoke the authoritative loader only once.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void ColdMiss_32ConcurrentReaders_ExactlyOneLoad() {
      TestClock clock = new TestClock();
      RepositoryCacheCore<int> cache = this.Create(clock);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      using ManualResetEventSlim entered = new ManualResetEventSlim(false);
      using CountdownEvent ready = new CountdownEvent(_Workers);
      int loads = 0;
      Task<int>[] workers = new Task<int>[_Workers];
      try {
        for (int index = 0; index < workers.Length; index++) {
          workers[index] = this.Start(() => {
            ready.Signal();
            return cache.Get(1, () => {
              Interlocked.Increment(ref loads);
              entered.Set();
              this.Wait(release);
              return 42;
            }, CacheReadMode.Strict);
          });
        }
        Assert.IsTrue(ready.Wait(_WatchdogMs));
        this.Wait(entered);
      } finally {
        release.Set();
        this.Join(workers);
      }
      foreach (Task<int> worker in workers) {
        Assert.AreEqual(42, worker.Result);
      }
      Assert.AreEqual(1, loads);
    }

    /// <summary>A blocked loader must not serialize reads of unrelated keys.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void BlockedKey_DoesNotBlockIndependentKey() {
      RepositoryCacheCore<int> cache = this.Create(new TestClock());
      using ManualResetEventSlim entered = new ManualResetEventSlim(false);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      Task<int> first = this.Start(() => cache.Get(1, () => {
        entered.Set();
        this.Wait(release);
        return 1;
      }, CacheReadMode.Strict));
      try {
        this.Wait(entered);
        Task<int> second = this.Start(() => cache.Get(2, () => 2, CacheReadMode.Strict));
        this.Join(new Task[] { second });
        Assert.AreEqual(2, second.Result);
      } finally {
        release.Set();
        this.Join(new Task[] { first });
      }
    }

    /// <summary>Invalidation must fence a cold load that captured an obsolete value.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void Clear_DuringColdLoad_ReaderRetriesCurrentGeneration() {
      RepositoryCacheCore<int> cache = this.Create(new TestClock());
      using ManualResetEventSlim captured = new ManualResetEventSlim(false);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      int version = 1;
      int calls = 0;
      Task<int> reader = this.Start(() => cache.Get(1, () => {
        int value = Volatile.Read(ref version);
        if (Interlocked.Increment(ref calls) == 1) {
          captured.Set();
          this.Wait(release);
        }
        return value;
      }, CacheReadMode.Strict));
      try {
        this.Wait(captured);
        Volatile.Write(ref version, 2);
        cache.Clear();
        Assert.AreEqual(2, cache.Get(1, () => Volatile.Read(ref version), CacheReadMode.Strict));
      } finally {
        release.Set();
        this.Join(new Task[] { reader });
      }
      Assert.AreEqual(2, reader.Result);
      Assert.AreEqual(2, cache.Get(1, () => -1, CacheReadMode.Strict));
    }

    /// <summary>Eviction alone must not force a completed authoritative read to retry.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void Eviction_DuringLoad_DoesNotCauseRetryLivelock() {
      RepositoryCacheCore<int> cache = this.Create(new TestClock(), 1);
      using ManualResetEventSlim entered = new ManualResetEventSlim(false);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      int calls = 0;
      Task<int> first = this.Start(() => cache.Get(1, () => {
        Interlocked.Increment(ref calls);
        entered.Set();
        this.Wait(release);
        return 1;
      }, CacheReadMode.Strict));
      try {
        this.Wait(entered);
        Assert.AreEqual(2, cache.Get(2, () => 2, CacheReadMode.Strict));
      } finally {
        release.Set();
        this.Join(new Task[] { first });
      }
      Assert.AreEqual(1, first.Result);
      Assert.AreEqual(1, calls);
      Assert.AreEqual(1, cache.GetState().CachedQueryCount);
    }

    /// <summary>Stale readers do not wait and strict readers join an existing refresh.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void StaleStampede_StrictReaderJoinsSingleRefresh() {
      TestClock clock = new TestClock();
      RepositoryCacheCore<int> cache = this.Create(clock);
      Assert.AreEqual(1, cache.Get(1, () => 1, CacheReadMode.Strict));
      clock.Advance();
      using ManualResetEventSlim entered = new ManualResetEventSlim(false);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      int calls = 0;
      Func<int> loader = () => {
        Interlocked.Increment(ref calls);
        entered.Set();
        this.Wait(release);
        return 2;
      };
      Task<int>[] workers = new Task<int>[_Workers];
      Task<int> strict = this.Start(() => {
        this.Wait(entered);
        return cache.Get(1, loader, CacheReadMode.Strict);
      });
      try {
        for (int index = 0; index < workers.Length; index++) {
          workers[index] = this.Start(() => cache.Get(1, loader, CacheReadMode.AllowStaleWhileRefresh));
        }
        this.Join(workers);
        this.Wait(entered);
        foreach (Task<int> worker in workers) {
          Assert.AreEqual(1, worker.Result);
        }
        Assert.AreEqual(1, Volatile.Read(ref calls));
      } finally {
        release.Set();
        this.Join(new Task[] { strict });
        this.Drain(cache);
      }
      Assert.AreEqual(2, strict.Result);
      Assert.AreEqual(1, calls);
    }

    /// <summary>An obsolete background result must not overwrite a newer generation.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void Clear_DuringBackgroundRefresh_RejectsLatePublication() {
      TestClock clock = new TestClock();
      RepositoryCacheCore<int> cache = this.Create(clock);
      cache.Get(1, () => 1, CacheReadMode.Strict);
      clock.Advance();
      using ManualResetEventSlim entered = new ManualResetEventSlim(false);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      try {
        Assert.AreEqual(1, cache.Get(1, () => {
          entered.Set();
          this.Wait(release);
          return 2;
        }, CacheReadMode.AllowStaleWhileRefresh));
        this.Wait(entered);
        cache.Clear();
        Assert.AreEqual(3, cache.Get(1, () => 3, CacheReadMode.Strict));
      } finally {
        release.Set();
        this.Drain(cache);
      }
      Assert.AreEqual(3, cache.Get(1, () => -1, CacheReadMode.Strict));
    }

    /// <summary>Strict waiters must recover after a loader throws.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void FailedLoad_ReleasesWaitersAndAllowsRetry() {
      RepositoryCacheCore<int> cache = this.Create(new TestClock());
      using ManualResetEventSlim entered = new ManualResetEventSlim(false);
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      Task<bool> first = this.Start(() => {
        try {
          cache.Get<int>(1, () => {
            entered.Set();
            this.Wait(release);
            throw new InvalidOperationException("Injected failure.");
          }, CacheReadMode.Strict);
          return false;
        } catch (InvalidOperationException) {
          return true;
        }
      });
      Task<int> second = this.Start(() => {
        this.Wait(entered);
        return cache.Get(1, () => 7, CacheReadMode.Strict);
      });
      try {
        this.Wait(entered);
      } finally {
        release.Set();
        this.Join(new Task[] { first, second });
      }
      Assert.IsTrue(first.Result);
      Assert.AreEqual(7, second.Result);
      Assert.AreEqual(1L, cache.GetState().FailureCount);
      Assert.AreEqual(0, cache.GetState().ActiveRefreshCount);
    }

    /// <summary>Expired absolute lifetime must prohibit stale responses.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void AbsoluteExpiry_ConcurrentReadersNeverReceiveStaleValue() {
      TestClock clock = new TestClock();
      RepositoryCacheCore<int> cache = this.Create(clock, absolute: true);
      cache.Get(1, () => 1, CacheReadMode.Strict);
      clock.Advance();
      int calls = 0;
      Task<int>[] workers = new Task<int>[_Workers];
      for (int index = 0; index < workers.Length; index++) {
        workers[index] = this.Start(() => cache.Get(1, () => {
          Interlocked.Increment(ref calls);
          return 2;
        }, CacheReadMode.AllowStaleWhileRefresh));
      }
      this.Join(workers);
      foreach (Task<int> worker in workers) {
        Assert.AreEqual(2, worker.Result);
      }
      Assert.AreEqual(1, calls);
    }

    /// <summary>Background refresh admission is bounded even across many expired keys.</summary>
    [TestMethod]
    [Timeout(30000)]
    public void BackgroundRefresh_AdmissionLimitUnderContention() {
      TestClock clock = new TestClock();
      RepositoryCacheCore<int> cache = this.Create(clock, 64, 3);
      for (int key = 0; key < _Workers; key++) {
        cache.Get(key, () => 1, CacheReadMode.Strict);
      }
      clock.Advance();
      using ManualResetEventSlim release = new ManualResetEventSlim(false);
      using CountdownEvent admitted = new CountdownEvent(3);
      int calls = 0;
      Task<int>[] workers = new Task<int>[_Workers];
      try {
        for (int index = 0; index < workers.Length; index++) {
          int key = index;
          workers[index] = this.Start(() => cache.Get(key, () => {
            int call = Interlocked.Increment(ref calls);
            if (call <= 3) {
              admitted.Signal();
            }
            this.Wait(release);
            return 2;
          }, CacheReadMode.AllowStaleWhileRefresh));
        }
        this.Join(workers);
        Assert.IsTrue(admitted.Wait(_WatchdogMs));
        Assert.AreEqual(3, Volatile.Read(ref calls));
        Assert.AreEqual(3, cache.GetState().ActiveRefreshCount);
        foreach (Task<int> worker in workers) {
          Assert.AreEqual(1, worker.Result);
        }
      } finally {
        release.Set();
        this.Drain(cache);
      }
    }

    /// <summary>Seeded mixed pressure: hot keys, eviction, invalidation, expiry and both read modes.</summary>
    [DataTestMethod]
    [DataRow(17)]
    [DataRow(101)]
    [DataRow(7919)]
    [Timeout(60000)]
    [TestCategory("ConcurrencyStress")]
    public void MixedPressure_32000Operations_PerSeed(int seed) {
      TestClock clock = new TestClock();
      RepositoryCacheCore<int> cache = this.Create(clock, 8, 3);
      using Barrier start = new Barrier(_Workers);
      Task<bool>[] workers = new Task<bool>[_Workers];
      for (int index = 0; index < workers.Length; index++) {
        int worker = index;
        workers[index] = this.Start(() => {
          Random random = new Random(seed + worker * 997);
          Assert.IsTrue(start.SignalAndWait(_WatchdogMs));
          for (int iteration = 0; iteration < 1000; iteration++) {
            int operation = random.Next(100);
            int key = random.Next(32);
            if (operation < 3) {
              cache.Clear();
            } else if (operation < 6) {
              clock.Advance();
            } else {
              CacheReadMode mode = CacheReadMode.Strict;
              if (operation % 2 == 0) {
                mode = CacheReadMode.AllowStaleWhileRefresh;
              }
              int value = cache.Get(key, () => {
                Thread.Yield();
                return key * 31 + 7;
              }, mode);
              Assert.AreEqual(key * 31 + 7, value, "Cross-key contamination.");
            }
            Assert.IsTrue(cache.GetState().CachedQueryCount <= 8);
          }
          return true;
        });
      }
      Assert.IsTrue(Task.WaitAll(workers, 45000), "Stress watchdog expired. Seed: " + seed);
      this.Drain(cache);
      cache.Clear();
      Assert.AreEqual(0, cache.GetState().CachedQueryCount);
      Assert.AreEqual(0L, cache.GetState().FailureCount);
    }
  }
}
