using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace System.Data.Fuse.LinqSupport {

  [TestClass]
  public class ByteArrayFilterTests {

    public class VersionedEntity {
      public int Id { get; set; }
      public byte[] RowVersion { get; set; }
    }

    private class VersionedDbContext : DbContext {
      public VersionedDbContext(DbContextOptions<VersionedDbContext> options) : base(options) { }
      public DbSet<VersionedEntity> Entities { get; set; }
    }

    private static byte[] Rv(ulong value) => ByteArrayComparison.FromUInt64(value);

    private static List<VersionedEntity> CreateEntities() {
      List<VersionedEntity> result = new List<VersionedEntity>();
      // includes values > 255, so that multi-byte ordering is relevant
      ulong[] versions = new ulong[] { 1, 5, 200, 256, 1000, 70000 };
      for (int i = 0; i < versions.Length; i++) {
        result.Add(new VersionedEntity { Id = i + 1, RowVersion = Rv(versions[i]) });
      }
      result.Add(new VersionedEntity { Id = 99, RowVersion = null });
      return result;
    }

    private static int[] FilterInMemory(FieldPredicate predicate) {
      Expression<Func<VersionedEntity, bool>> expr = ExpressionTreeMapper.BuildLinqExpressionFromTree<VersionedEntity>(
        ExpressionTree.And(predicate), false
      );
      return CreateEntities().Where(expr.Compile()).Select(e => e.Id).OrderBy(id => id).ToArray();
    }

    // --------------------------------------------------------------------
    // LINQ-to-Objects (e.g. InMemoryRepository)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ByteArray_Greater_InMemory_Works() {
      CollectionAssert.AreEqual(new[] { 4, 5, 6 }, FilterInMemory(FieldPredicate.Greater("RowVersion", Rv(200))));
    }

    [TestMethod]
    public void ByteArray_GreaterOrEqual_InMemory_Works() {
      CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, FilterInMemory(FieldPredicate.GreaterOrEqual("RowVersion", Rv(200))));
    }

    [TestMethod]
    public void ByteArray_Less_And_LessOrEqual_InMemory_Works() {
      CollectionAssert.AreEqual(new[] { 1, 2 }, FilterInMemory(FieldPredicate.Less("RowVersion", Rv(200))));
      CollectionAssert.AreEqual(new[] { 1, 2, 3 }, FilterInMemory(FieldPredicate.LessOrEqual("RowVersion", Rv(200))));
    }

    [TestMethod]
    public void ByteArray_Equal_InMemory_ComparesByValue() {
      // a new array instance with the same content must match (no reference equality)
      CollectionAssert.AreEqual(new[] { 4 }, FilterInMemory(FieldPredicate.Equal("RowVersion", Rv(256))));
      CollectionAssert.AreEqual(new[] { 1, 2, 3, 5, 6, 99 }, FilterInMemory(FieldPredicate.NotEqual("RowVersion", Rv(256))));
    }

    [TestMethod]
    public void ByteArray_NumericValue_IsInterpretedAsRowVersion() {
      CollectionAssert.AreEqual(new[] { 5, 6 }, FilterInMemory(FieldPredicate.Greater("RowVersion", 256UL)));
    }

    [TestMethod]
    public void ByteArray_EqualNull_InMemory_Works() {
      CollectionAssert.AreEqual(new[] { 99 }, FilterInMemory(FieldPredicate.Equal("RowVersion", null)));
    }

    [TestMethod]
    public void ByteArray_StringOperator_Throws() {
      Assert.ThrowsException<NotSupportedException>(
        () => FilterInMemory(FieldPredicate.StartsWith("RowVersion", Rv(1)))
      );
    }

    // --------------------------------------------------------------------
    // Interaction with the element membership for collection-typed fields
    // ('FieldOperators.Contains' has the same value as 'GreaterOrEqual')
    // --------------------------------------------------------------------

    public class EntityWithIntArray {
      public int Id { get; set; }
      public int[] Numbers { get; set; }
    }

    [TestMethod]
    public void ByteArray_ContainsOperator_IsValueBasedGreaterOrEqual_NotElementMembership() {
      CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, FilterInMemory(FieldPredicate.Contains("RowVersion", Rv(200))));
      CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, FilterInMemory(FieldPredicate.GreaterOrEqual("RowVersion", 200UL)));
    }

    [TestMethod]
    public void ByteArray_ElementMembershipInLambda_IsNotSupported() {
      // would otherwise be translated into the value-based comparison 'RowVersion >= 1'
      Assert.ThrowsException<NotSupportedException>(
        () => ExpressionTreeMapper.BuildTreeFromLinqExpression<VersionedEntity>((x) => x.RowVersion.Contains((byte)1))
      );
      Assert.ThrowsException<NotSupportedException>(
        () => ExpressionTreeMapper.BuildTreeFromLinqExpression<VersionedEntity>((x) => Enumerable.Contains(x.RowVersion, (byte)1))
      );
    }

    [TestMethod]
    public void OtherArrays_ContainsOperator_StillUsesElementMembership() {
      List<EntityWithIntArray> entities = new List<EntityWithIntArray> {
        new EntityWithIntArray { Id = 1, Numbers = new[] { 1, 200 } },
        new EntityWithIntArray { Id = 2, Numbers = new[] { 300 } },
        new EntityWithIntArray { Id = 3, Numbers = null }
      };

      Expression<Func<EntityWithIntArray, bool>> expr = ExpressionTreeMapper.BuildLinqExpressionFromTree<EntityWithIntArray>(
        ExpressionTree.And(FieldPredicate.Contains("Numbers", 200)), false
      );

      CollectionAssert.AreEqual(new[] { 1 }, entities.Where(expr.Compile()).Select(e => e.Id).ToArray());
    }

    // --------------------------------------------------------------------
    // EF Core (translated to SQL, executed on SQLite)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ByteArray_Comparisons_EfCore_AreTranslatedToSql() {
      using (var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:")) {
        connection.Open();
        DbContextOptions<VersionedDbContext> options = new DbContextOptionsBuilder<VersionedDbContext>()
          .UseSqlite(connection).Options;

        using (VersionedDbContext context = new VersionedDbContext(options)) {
          context.Database.EnsureCreated();
          // (column is NOT NULL here, because of nullable reference types in this project)
          context.Entities.AddRange(CreateEntities().Where(e => e.RowVersion != null));
          context.SaveChanges();
        }

        using (VersionedDbContext context = new VersionedDbContext(options)) {
          int[] Query(FieldPredicate predicate) {
            Expression<Func<VersionedEntity, bool>> expr = ExpressionTreeMapper.BuildLinqExpressionFromTree<VersionedEntity>(
              ExpressionTree.And(predicate), false
            );
            IQueryable<VersionedEntity> query = context.Entities.Where(expr);
            StringAssert.Contains(query.ToQueryString(), "\"RowVersion\"");
            return query.Select(e => e.Id).OrderBy(id => id).ToArray();
          }

          CollectionAssert.AreEqual(new[] { 4, 5, 6 }, Query(FieldPredicate.Greater("RowVersion", Rv(200))));
          CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, Query(FieldPredicate.GreaterOrEqual("RowVersion", Rv(200))));
          CollectionAssert.AreEqual(new[] { 1, 2 }, Query(FieldPredicate.Less("RowVersion", Rv(200))));
          CollectionAssert.AreEqual(new[] { 4 }, Query(FieldPredicate.Equal("RowVersion", Rv(256))));
          CollectionAssert.AreEqual(new[] { 5, 6 }, Query(FieldPredicate.Greater("RowVersion", 256UL)));
        }
      }
    }

  }

}
