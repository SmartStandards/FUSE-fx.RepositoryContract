using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Data.Fuse;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RepositoryContract.Tests.Logic {
  [TestClass]
  public class FieldPredicateTests {

    [TestMethod]
    public void SerializeValueForNetFramework_Array_Works() {
      IList<long> list = new List<long>() { 1, 2 };
      Assert.AreEqual("[1,2]", FieldPredicate.SerializeValueForNetFramework(list));
    }

    [TestMethod]
    public void In_WithParams_SerializesArray() {
      FieldPredicate p = FieldPredicate.In("Country", "DE", "AT");
      Assert.AreEqual("Country", p.FieldName);
      Assert.AreEqual(FieldOperators.In, p.Operator);
      Assert.AreEqual("[\"DE\",\"AT\"]", p.ValueSerialized);
    }

    [TestMethod]
    public void In_WithList_SerializesArray() {
      FieldPredicate p = FieldPredicate.In("Id", new List<long>() { 1, 2 });
      Assert.AreEqual(FieldOperators.In, p.Operator);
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
      Assert.AreEqual("[\"DE\"]", p.ValueSerialized);
    }

    [TestMethod]
    public void In_WithEmptyList_SerializesEmptyArray() {
      FieldPredicate p = FieldPredicate.In("Id", new List<int>());
      Assert.AreEqual("[]", p.ValueSerialized);
    }

  }
}
