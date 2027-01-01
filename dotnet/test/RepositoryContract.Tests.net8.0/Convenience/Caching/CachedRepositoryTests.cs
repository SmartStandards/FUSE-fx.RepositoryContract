using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data.Fuse;
using System.Data.Fuse.Convenience;
using System.Data.ModelDescription;
using System.Data.ModelDescription.Convenience;

namespace System.Data.Fuse.Convenience.Caching {

  [TestClass]
  public class CachedRepositoryTests {

    private SchemaRoot CreateSchema() {
      SchemaRoot schemaRoot = ModelReader.GetSchema(
        new[] { typeof(TestEntity) }, true
      );

      return schemaRoot;
    }

    private CachedRepository<TestEntity, int> CreateRepository(
      out InMemoryRepository<TestEntity, int> innerRepo
    ) {
      SchemaRoot schema = this.CreateSchema();

      innerRepo = new InMemoryRepository<TestEntity, int>(schema);

      CachedRepositoryOptions<TestEntity, int> options =
        new CachedRepositoryOptions<TestEntity, int>();

      options.KeySelector = (e) => e.Id;
      options.KeyFieldNames = new[] { "Id" };
      options.EnableQueryCacheOptIn = true;
      options.ChangeProcessing = ChangeProcessing.Patch;
      options.ReadMode = CacheReadMode.AllowStaleWhileRefresh;
      options.AccessExtensionSeconds = new[] { 60 };

      return new CachedRepository<TestEntity, int>(innerRepo, options);
    }

    [TestMethod]
    public void QueryCache_Should_Return_Same_Instance_On_Repeated_Call() {
      CachedRepository<TestEntity, int> repo =
        this.CreateRepository(out InMemoryRepository<TestEntity, int> inner);

      inner.TryAddEntity(new TestEntity { Id = 1, Name = "A" });

      TestEntity[] first = repo.GetEntities(null, null);
      TestEntity[] second = repo.GetEntities(null, null);

      Assert.AreSame(first, second, "Query cache did not reuse cached array instance.");
    }

    [TestMethod]
    public void Cache_Should_Reflect_Entity_Update() {
      CachedRepository<TestEntity, int> repo =
        this.CreateRepository(out InMemoryRepository<TestEntity, int> inner);

      inner.TryAddEntity(new TestEntity { Id = 1, Name = "Old" });

      TestEntity[] before = repo.GetEntities(null, null);
      Assert.AreEqual("Old", before[0].Name);

      repo.AddOrUpdateEntity(new TestEntity { Id = 1, Name = "New" });

      TestEntity[] after = repo.GetEntities(null, null);

      Assert.AreEqual("New", after[0].Name, "Cached entity was not patched.");
    }

    [TestMethod]
    public void Cache_Should_Reflect_Entity_Delete() {
      CachedRepository<TestEntity, int> repo =
        this.CreateRepository(out InMemoryRepository<TestEntity, int> inner);

      inner.TryAddEntity(new TestEntity { Id = 1, Name = "X" });
      inner.TryAddEntity(new TestEntity { Id = 2, Name = "Y" });

      TestEntity[] before = repo.GetEntities(null, null);
      Assert.AreEqual(2, before.Length);

      repo.TryDeleteEntities(new[] { 1 });

      TestEntity[] after = repo.GetEntities(null, null);
      Assert.AreEqual(1, after.Length);
      Assert.AreEqual(2, after[0].Id);
    }

    /// <summary>Missing records must retain their positions, including repeated keys.</summary>
    [TestMethod]
    public void KeyRead_PreservesMissingSlotsAndOrder() {
      CachedRepository<TestEntity, int> repo = this.CreateRepository(out InMemoryRepository<TestEntity, int> inner);
      inner.TryAddEntity(new TestEntity { Id = 1, Name = "A" });
      TestEntity[] result = repo.GetEntitiesByKey(new int[] { 99, 1, 99, 1 });
      Assert.AreEqual(4, result.Length);
      Assert.IsNull(result[0]);
      Assert.AreEqual(1, result[1].Id);
      Assert.IsNull(result[2]);
      Assert.AreEqual(1, result[3].Id);
    }

    /// <summary>Writes must invalidate previously cached counts and queries.</summary>
    [TestMethod]
    public void Add_InvalidatesCachedCountAndQuery() {
      CachedRepository<TestEntity, int> repo = this.CreateRepository(out InMemoryRepository<TestEntity, int> inner);
      inner.TryAddEntity(new TestEntity { Id = 1, Name = "A" });
      Assert.AreEqual(1, repo.Count(null));
      Assert.AreEqual(1, repo.GetEntities(null, null).Length);
      repo.TryAddEntity(new TestEntity { Id = 2, Name = "B" });
      Assert.AreEqual(2, repo.Count(null));
      Assert.AreEqual(2, repo.GetEntities(null, null).Length);
    }

    /// <summary>Strict expiration refreshes synchronously without waiting on a worker.</summary>
    [TestMethod]
    public void StrictExpiry_RefreshesWithDeterministicClock() {
      DateTime now = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
      InMemoryRepository<TestEntity, int> inner = new InMemoryRepository<TestEntity, int>(this.CreateSchema());
      CachedRepositoryOptions<TestEntity, int> options = new CachedRepositoryOptions<TestEntity, int>();
      options.EnableQueryCacheOptIn = true;
      options.ReadMode = CacheReadMode.Strict;
      options.UtcClock = () => now;
      options.AccessExtensionSeconds = new int[] { 5 };
      CachedRepository<TestEntity, int> repo = new CachedRepository<TestEntity, int>(inner, options);
      Assert.AreEqual(0, repo.Count(null));
      inner.TryAddEntity(new TestEntity { Id = 1, Name = "A" });
      Assert.AreEqual(0, repo.Count(null));
      now = now.AddSeconds(6);
      Assert.AreEqual(1, repo.Count(null));
      Assert.AreEqual(2L, repo.CacheState.RefreshCount);
    }

    /// <summary>Resident cache entries must never exceed the configured capacity.</summary>
    [TestMethod]
    public void QueryCapacity_IsBounded() {
      InMemoryRepository<TestEntity, int> inner = new InMemoryRepository<TestEntity, int>(this.CreateSchema());
      CachedRepositoryOptions<TestEntity, int> options = new CachedRepositoryOptions<TestEntity, int>();
      options.EnableQueryCacheOptIn = true;
      options.MaxQueryCacheEntries = 2;
      CachedRepository<TestEntity, int> repo = new CachedRepository<TestEntity, int>(inner, options);
      for (int index = 0; index < 10; index++) {
        repo.GetEntities(null, null, 1, index);
        Assert.IsTrue(repo.CacheState.CachedQueryCount <= 2);
      }
    }

    private sealed class TestEntity {
      public int Id { get; set; }
      public string Name { get; set; }

      public override string ToString() {
        return this.Id + ":" + this.Name;
      }
    }

  }

}
