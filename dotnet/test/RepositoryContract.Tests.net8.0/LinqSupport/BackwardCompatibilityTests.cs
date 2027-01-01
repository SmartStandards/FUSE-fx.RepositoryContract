using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace System.Data.Fuse.LinqSupport {

  /// <summary>
  /// Pins the behavior of the ExpressionTree translation which existed BEFORE extension field support was introduced.
  /// Every test here describes a legacy behavior (incl. legacy failure behavior) which must stay unchanged,
  /// so that the extension field support is guaranteed to be purely additive.
  /// </summary>
  [TestClass]
  public class BackwardCompatibilityTests {

    /// <summary>
    /// Plain entity (no extension field accessor) with legacy-relevant member types.
    /// </summary>
    public class LegacyEntity {

      private string _Name;
      private int _Number;
      private LegacyEntity _Parent;

      public string Name {
        get {
          return _Name;
        }
        set {
          _Name = value;
        }
      }

      public int Number {
        get {
          return _Number;
        }
        set {
          _Number = value;
        }
      }

      public LegacyEntity Parent {
        get {
          return _Parent;
        }
        set {
          _Parent = value;
        }
      }

    }

    /// <summary>
    /// Creates the legacy test data.
    /// </summary>
    private static LegacyEntity[] CreateTestData() {

      LegacyEntity a = new LegacyEntity();
      a.Name = "Alpha";
      a.Number = 1;

      LegacyEntity b = new LegacyEntity();
      b.Name = "Beta";
      b.Number = 5;
      b.Parent = a;

      return new LegacyEntity[] { a, b };
    }

    /// <summary>
    /// Evaluates the tree in-memory and returns the names of the matching entities.
    /// </summary>
    private static string[] Evaluate(ExpressionTree tree) {

      Func<LegacyEntity, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<LegacyEntity>(tree, false).Compile();

      return CreateTestData().Where(compiled).Select((x) => x.Name).ToArray();
    }

    /// <summary>
    /// Builds a tree from the LINQ predicate.
    /// </summary>
    private static ExpressionTree ToTree(Expression<Func<LegacyEntity, bool>> predicate) {
      return ExpressionTreeMapper.BuildTreeFromLinqExpression(predicate);
    }

    // --------------------------------------------------------------------
    // ExpressionTree.ToString() - legacy output format
    // --------------------------------------------------------------------

    [TestMethod]
    public void Compat_ToString_SameFieldPredicates_KeepLegacyGroupedFormat() {

      FieldPredicate first = FieldPredicate.Equal("Name", "A");
      FieldPredicate second = FieldPredicate.Equal("Name", "B");

      ExpressionTree tree = ExpressionTree.And(first, second);
      tree.SubTree = new List<ExpressionTree>();

      Assert.AreEqual("( " + first.ToString() + " || " + second.ToString() + " )", tree.ToString());
    }

    [TestMethod]
    public void Compat_ToString_Negate_IsNotRendered() {

      FieldPredicate predicate = FieldPredicate.Equal("Name", "A");

      ExpressionTree tree = ExpressionTree.And(predicate);
      tree.SubTree = new List<ExpressionTree>();
      tree.Negate = true;

      Assert.AreEqual("( " + predicate.ToString() + " )", tree.ToString());
    }

    [TestMethod]
    public void Compat_ToString_NullSubTree_DoesNotThrowAnymore() {

      // the only intended deviation: earlier versions threw a NullReferenceException here (bugfix)
      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("Name", "A"));
      tree.SubTree = null;

      Assert.IsNotNull(tree.ToString());
    }

    // --------------------------------------------------------------------
    // Evaluation semantics (tree -> LINQ)
    // --------------------------------------------------------------------

    [TestMethod]
    public void Compat_SameFieldPredicates_AreEvaluatedByMatchAll() {

      ExpressionTree andTree = ExpressionTree.And(FieldPredicate.Equal("Name", "Alpha"), FieldPredicate.Equal("Name", "Beta"));
      ExpressionTree orTree = ExpressionTree.Or(FieldPredicate.Equal("Name", "Alpha"), FieldPredicate.Equal("Name", "Beta"));

      CollectionAssert.AreEqual(new string[0], Evaluate(andTree));
      CollectionAssert.AreEqual(new string[] { "Alpha", "Beta" }, Evaluate(orTree));
    }

    [TestMethod]
    public void Compat_ContainsOperatorOnNumber_IsStillGreaterOrEqual() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Contains("Number", 3));

      CollectionAssert.AreEqual(new string[] { "Beta" }, Evaluate(tree));
    }

    [TestMethod]
    public void Compat_ContainsOperatorOnString_IsStillSubstring() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Contains("Name", "lph"));

      CollectionAssert.AreEqual(new string[] { "Alpha" }, Evaluate(tree));
    }

    [TestMethod]
    public void Compat_NavigationPath_IsStillResolved() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("Parent.Name", "Alpha"));

      Func<LegacyEntity, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<LegacyEntity>(tree, false).Compile();

      Assert.IsTrue(compiled(CreateTestData()[1]));
    }

    [TestMethod]
    public void Compat_UnknownProperty_StillThrowsInvalidOperation() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("Unknown", "a"));

      Assert.ThrowsException<InvalidOperationException>(() => ExpressionTreeMapper.BuildLinqExpressionFromTree<LegacyEntity>(tree, false));
    }

    [TestMethod]
    public void Compat_UnknownNavigationPath_StillThrowsInvalidOperation() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("Parent.Unknown", "a"));

      Assert.ThrowsException<InvalidOperationException>(() => ExpressionTreeMapper.BuildLinqExpressionFromTree<LegacyEntity>(tree, false));
    }

    [TestMethod]
    public void Compat_BracketPathOnPlainEntity_ThrowsInvalidOperationLikeBefore() {

      Assert.ThrowsException<InvalidOperationException>(
        () => ExpressionTreeMapper.BuildLinqExpressionFromTree<LegacyEntity>(ExpressionTree.And(FieldPredicate.Equal("[Custom.Foo]", "a")), false)
      );

      Assert.ThrowsException<InvalidOperationException>(
        () => ExpressionTreeMapper.BuildLinqExpressionFromTree<LegacyEntity>(ExpressionTree.And(FieldPredicate.Equal("[Unclosed", "a")), false)
      );
    }

    // --------------------------------------------------------------------
    // Translation (LINQ -> tree), incl. legacy failure behavior
    // --------------------------------------------------------------------

    [TestMethod]
    public void Compat_PlainComparisons_ProduceUnchangedPredicates() {

      int threshold = 3;

      FieldPredicate equal = ToTree((x) => x.Name == "Alpha").Predicates[0];
      FieldPredicate reversed = ToTree((x) => threshold < x.Number).Predicates[0];
      FieldPredicate navigated = ToTree((x) => x.Parent.Name != null).Predicates[0];

      Assert.AreEqual("Name", equal.FieldName);
      Assert.AreEqual(FieldOperators.Equal, equal.Operator);
      Assert.AreEqual("Number", reversed.FieldName);
      Assert.AreEqual(FieldOperators.Greater, reversed.Operator);
      Assert.AreEqual("3", reversed.ValueSerialized);
      Assert.AreEqual("Parent.Name", navigated.FieldName);
      Assert.AreEqual(FieldOperators.NotEqual, navigated.Operator);
    }

    [TestMethod]
    public void Compat_NestedAndAlso_KeepsLegacyTreeShape() {

      // '(a && b) && c' is built as one predicate plus one subtree (legacy shape)
      ExpressionTree tree = ToTree((x) => x.Name == "Alpha" && x.Number > 0 && x.Parent.Name != null);

      Assert.IsTrue(tree.MatchAll);
      Assert.AreEqual(1, tree.Predicates.Count);
      Assert.AreEqual("Parent.Name", tree.Predicates[0].FieldName);
      Assert.AreEqual(1, tree.SubTree.Count);
      Assert.AreEqual(2, tree.SubTree[0].Predicates.Count);
    }

    [TestMethod]
    public void Compat_StringMethods_ProduceUnchangedPredicates() {

      Assert.AreEqual(FieldOperators.Contains, ToTree((x) => x.Name.Contains("lp")).Predicates[0].Operator);
      Assert.AreEqual(FieldOperators.StartsWith, ToTree((x) => x.Name.StartsWith("Al")).Predicates[0].Operator);
      Assert.AreEqual(FieldOperators.EndsWith, ToTree((x) => x.Name.EndsWith("ha")).Predicates[0].Operator);
    }

    [TestMethod]
    public void Compat_EnumerableContainsOnConstantList_IsStillIn() {

      List<string> names = new List<string>();
      names.Add("Alpha");
      names.Add("Gamma");

      FieldPredicate predicate = ToTree((x) => Enumerable.Contains(names, x.Name)).Predicates[0];

      Assert.AreEqual("Name", predicate.FieldName);
      Assert.AreEqual(FieldOperators.In, predicate.Operator);
    }

    [TestMethod]
    public void Compat_ValueDependingOnParameter_StillFailsWithInvalidOperation() {

      // earlier versions failed while evaluating the value side - this exact failure is kept
      Assert.ThrowsException<InvalidOperationException>(() => ToTree((x) => x.Name == x.Name.ToUpper()));
    }

    [TestMethod]
    public void Compat_FieldComparedWithField_StillThrowsNotSupported() {

      Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => x.Name == x.Parent.Name));
    }

    [TestMethod]
    public void Compat_UnsupportedMethodCall_StillThrowsNotSupported() {

      Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => string.IsNullOrEmpty(x.Name)));
      Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => x.Name.ToUpper() == "A"));
    }

  }

}
