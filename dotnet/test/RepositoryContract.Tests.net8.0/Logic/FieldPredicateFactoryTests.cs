using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Data.Fuse.LinqSupport;
using System.Linq;

namespace System.Data.Fuse.Logic {

  [TestClass]
  public class FieldPredicateFactoryTests {

    private class Person {
      public int Id { get; set; }
      public string Country { get; set; }
    }

    [TestMethod]
    public void In_WithParams_SerializesArray() {
      FieldPredicate p = FieldPredicate.In("Country", "DE", "AT");
      Assert.AreEqual("Country", p.FieldName);
      Assert.AreEqual(FieldOperators.In, p.Operator);
      CollectionAssert.AreEqual(new[] { "DE", "AT" }, p.TryGetValue<string[]>());
    }

    [TestMethod]
    public void In_WithList_SerializesArray() {
      FieldPredicate p = FieldPredicate.In("Id", new List<long>() { 1, 2 });
      Assert.AreEqual("[1,2]", p.ValueSerialized);
    }

    [TestMethod]
    public void In_WithTypedArray_SerializesArray() {
      FieldPredicate p = FieldPredicate.In("Id", new int[] { 3, 4 });
      Assert.AreEqual("[3,4]", p.ValueSerialized);
    }

    [TestMethod]
    public void In_WithSingleString_IsTreatedAsOneValue() {
      FieldPredicate p = FieldPredicate.In("Country", (System.Collections.IEnumerable)"DE");
      CollectionAssert.AreEqual(new[] { "DE" }, p.TryGetValue<string[]>());
    }

    [TestMethod]
    public void In_WithNull_Throws() {
      Assert.ThrowsException<ArgumentNullException>(
        () => FieldPredicate.In("Id", (System.Collections.IEnumerable)null)
      );
    }

    [TestMethod]
    public void In_IsEvaluatedCorrectlyViaLinq() {
      List<Person> persons = new List<Person> {
        new Person { Id = 1, Country = "DE" },
        new Person { Id = 2, Country = "FR" },
        new Person { Id = 3, Country = "AT" },
      };

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.In("Country", "DE", "AT"));
      var filter = ExpressionTreeMapper.BuildLinqExpressionFromTree<Person>(tree, false).Compile();
      CollectionAssert.AreEqual(new[] { 1, 3 }, persons.Where(filter).Select(p => p.Id).ToArray());

      tree = ExpressionTree.And(FieldPredicate.In("Id", new List<int> { 2, 3 }));
      filter = ExpressionTreeMapper.BuildLinqExpressionFromTree<Person>(tree, false).Compile();
      CollectionAssert.AreEqual(new[] { 2, 3 }, persons.Where(filter).Select(p => p.Id).ToArray());
    }

  }

}
