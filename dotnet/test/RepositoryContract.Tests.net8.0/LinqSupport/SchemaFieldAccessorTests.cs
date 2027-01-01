using System;
using System.Collections.Generic;
using System.Data.Fuse.LinqSupport;
using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace System.Data.Fuse.Tests {
  [TestClass]
  public class SchemaFieldAccessorTests {
    public class Sample {
      public int Id { get; set; }
      public string Name { get; set; }
    }

    /// <summary>Verifies that dictionary access and CLR access share canonical nested predicate evaluation.</summary>
    [TestMethod]
    public void TypedAndDictionaryPredicatesAgree() {
      Expression<Func<Sample, bool>> source = (item) => item.Id > 2 && (item.Name == "ALPHA" || item.Id == 9);
      ExpressionTree tree = ExpressionTreeMapper.BuildTreeFromLinqExpression(source);
      Func<Sample, bool> typed = ExpressionTreeMapper.BuildLinqExpressionFromTree<Sample>(tree, true).Compile();
      Func<Dictionary<string, object>, bool> native =
        ExpressionTreeMapper.BuildLinqExpressionFromTree<Dictionary<string, object>>(tree, true, (parameter, name) => {
          Type fieldType = typeof(Sample).GetProperty(name).PropertyType;
          return Expression.Convert(Expression.Property(parameter, "Item", Expression.Constant(name)), fieldType);
        }).Compile();
      foreach (Sample item in new Sample[] {
        new Sample { Id = 1, Name = "alpha" },
        new Sample { Id = 3, Name = "alpha" },
        new Sample { Id = 9, Name = "beta" },
        new Sample { Id = 4, Name = "beta" }
      }) {
        Assert.AreEqual(typed(item), native(new Dictionary<string, object> { { "Id", item.Id }, { "Name", item.Name } }));
      }
    }
  }
}
