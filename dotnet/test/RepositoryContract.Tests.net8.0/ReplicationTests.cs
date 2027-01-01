#nullable disable
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Data.Fuse;
using System.Data.Fuse.Convenience;
using System.Reflection;
using System.Threading.Tasks;

namespace RepositoryContract.Tests {
  [TestClass]
  public class ReplicationTests {
    public class Row {
      public int Id { get; set; }
      public string Name { get; set; }
    }

    public class Spy : DispatchProxy {
      public Func<string, object[], object> Handler { get; set; }
      protected override object Invoke(MethodInfo method, object[] args) {
        return this.Handler(method.Name, args);
      }
    }

    /// <summary>Creates a contract-native spy with external key support.</summary>
    private static T Create<T>(string origin, Func<string, object[], object> handler) where T : class {
      T proxy = DispatchProxy.Create<T, Spy>();
      ((Spy)(object)proxy).Handler = (method, args) => {
        if (method == "GetOriginIdentity") { return origin; }
        if (method == "GetCapabilities") {
          RepositoryCapabilities capabilities = RepositoryCapabilities.All;
          capabilities.RequiresExternalKeys = true;
          return capabilities;
        }
        return handler(method, args);
      };
      return proxy;
    }

    /// <summary>Tests generated keys, authoritative state and primary-only reads.</summary>
    [TestMethod]
    public void TypedGeneratedKeyAndReadRouting() {
      Row stored = new Row { Id = 42, Name = "normalized" };
      List<string> calls = new List<string>();
      IRepository<Row, int> primary = Create<IRepository<Row, int>>("primary", (method, args) => {
        calls.Add("P:" + method);
        if (method == "TryAddEntity") { return 42; }
        if (method == "GetEntitiesByKey") {
          CollectionAssert.AreEqual(new int[] { 42 }, (int[])args[0]);
          return new Row[] { stored };
        }
        if (method == "CountAll") { return 1; }
        throw new AssertFailedException(method);
      });
      IRepository<Row, int> secondary = Create<IRepository<Row, int>>("secondary", (method, args) => {
        calls.Add("S:" + method);
        if (method == "AddOrUpdateEntity") {
          Row copy = (Row)args[0];
          Assert.AreNotSame(stored, copy);
          Assert.AreEqual(stored.Id, copy.Id);
          Assert.AreEqual(stored.Name, copy.Name);
          return copy;
        }
        if (method == "ContainsKey") { return true; }
        throw new AssertFailedException(method);
      });
      ReplicatingRepository<Row, int> repo = new ReplicatingRepository<Row, int>(primary, secondary, new string[] { "Id" });
      Assert.AreEqual(42, repo.TryAddEntity(new Row()));
      Assert.AreEqual(1, repo.CountAll());
      CollectionAssert.AreEqual(new string[] { "P:TryAddEntity", "P:GetEntitiesByKey", "S:AddOrUpdateEntity", "S:ContainsKey", "P:CountAll" }, calls.ToArray());
    }

    /// <summary>Tests native universal dictionary replication without a typed adapter.</summary>
    [TestMethod]
    public void UniversalFieldDifferencesAndNativeDictionary() {
      Dictionary<string, object> differences = new Dictionary<string, object> { { "Id", 42 } };
      Dictionary<string, object> stored = new Dictionary<string, object> { { "Id", 42 }, { "Name", "normalized" } };
      IUniversalRepository primary = Create<IUniversalRepository>("primary", (method, args) => {
        Assert.AreEqual("Rows", args[0]);
        if (method == "AddOrUpdateEntityFields") { return differences; }
        if (method == "GetEntityRefs") { return new EntityRef[] { new EntityRef(42, "") }; }
        if (method == "GetEntitiesByKey") { return new object[] { stored }; }
        throw new AssertFailedException(method);
      });
      IUniversalRepository secondary = Create<IUniversalRepository>("secondary", (method, args) => {
        Assert.AreEqual("Rows", args[0]);
        if (method == "AddOrUpdateEntity") {
          Dictionary<string, object> copy = (Dictionary<string, object>)args[1];
          Assert.AreNotSame(stored, copy);
          Assert.AreEqual(42, copy["Id"]);
          Assert.AreEqual("normalized", copy["Name"]);
          return copy;
        }
        if (method == "ContainsKey") { return true; }
        throw new AssertFailedException(method);
      });
      ReplicatingUniversalRepository repo = new ReplicatingUniversalRepository(primary, secondary, (name) => new string[] { "Id" });
      Assert.AreSame(differences, repo.AddOrUpdateEntityFields("Rows", new Dictionary<string, object> { { "Name", "raw" } }));
    }

    /// <summary>Distinguishes a primary failure from a partial success.</summary>
    [TestMethod]
    public void FailureBoundary() {
      Row row = new Row { Id = 1 };
      bool primaryFails = true;
      int secondaryCalls = 0;
      IRepository<Row, int> primary = Create<IRepository<Row, int>>("primary", (method, args) => {
        if (primaryFails) { throw new InvalidOperationException("primary"); }
        return row;
      });
      IRepository<Row, int> secondary = Create<IRepository<Row, int>>("secondary", (method, args) => {
        secondaryCalls++;
        throw new InvalidOperationException("secondary");
      });
      ReplicatingRepository<Row, int> repo = new ReplicatingRepository<Row, int>(primary, secondary, new string[] { "Id" });
      Assert.ThrowsException<InvalidOperationException>(() => repo.TryUpdateEntity(row));
      Assert.AreEqual(0, secondaryCalls);
      primaryFails = false;
      RepositoryReplicationException failure = Assert.ThrowsException<RepositoryReplicationException>(() => repo.TryUpdateEntity(row));
      Assert.AreSame(row, failure.PrimaryResult);
      Assert.AreEqual("TryUpdateEntity", failure.Operation);
      Assert.AreEqual(1, secondaryCalls);
    }

    /// <summary>Tests returned affected keys rather than repeating a filter on the mirror.</summary>
    [TestMethod]
    public void MassUpdateAndDeleteUseOnlyAcknowledgedKeys() {
      Row row = new Row { Id = 7 };
      int[] affected = new int[] { 7 };
      IRepository<Row, int> primary = Create<IRepository<Row, int>>("primary", (method, args) => {
        if (method == "Massupdate" || method == "TryDeleteEntities") { return affected; }
        if (method == "GetEntitiesByKey") { CollectionAssert.AreEqual(affected, (int[])args[0]); return new Row[] { row }; }
        throw new AssertFailedException(method);
      });
      bool deleted = false;
      IRepository<Row, int> secondary = Create<IRepository<Row, int>>("secondary", (method, args) => {
        if (method == "AddOrUpdateEntity") { return row; }
        if (method == "TryDeleteEntities") { CollectionAssert.AreEqual(affected, (int[])args[0]); deleted = true; return new int[0]; }
        if (method == "ContainsKey") { return !deleted; }
        throw new AssertFailedException(method);
      });
      ReplicatingRepository<Row, int> repo = new ReplicatingRepository<Row, int>(primary, secondary, new string[] { "Id" });
      Assert.AreSame(affected, repo.Massupdate(ExpressionTree.Empty(), new Dictionary<string, object>()));
      Assert.AreSame(affected, repo.TryDeleteEntities(new int[] { 7, 8 }));
      Assert.IsTrue(deleted);
    }

    /// <summary>Tests process-wide write ordering across separate wrapper instances.</summary>
    [TestMethod]
    public void SeparateWrappersSerializeWrites() {
      List<int> primaryOrder = new List<int>();
      List<int> secondaryOrder = new List<int>();
      IRepository<Row, int> primary = Create<IRepository<Row, int>>("primary", (method, args) => {
        Row row = (Row)args[0];
        primaryOrder.Add(row.Id);
        return row;
      });
      IRepository<Row, int> secondary = Create<IRepository<Row, int>>("secondary", (method, args) => {
        Row row = (Row)args[0];
        secondaryOrder.Add(row.Id);
        return row;
      });
      ReplicatingRepository<Row, int> first = new ReplicatingRepository<Row, int>(primary, secondary, new string[] { "Id" });
      ReplicatingRepository<Row, int> second = new ReplicatingRepository<Row, int>(primary, secondary, new string[] { "Id" });
      Parallel.For(1, 100, (id) => {
        if (id % 2 == 0) { first.AddOrUpdateEntity(new Row { Id = id }); }
        else { second.AddOrUpdateEntity(new Row { Id = id }); }
      });
      CollectionAssert.AreEqual(primaryOrder.ToArray(), secondaryOrder.ToArray());
      Assert.AreEqual(99, secondaryOrder.Count);
    }
  }
}
