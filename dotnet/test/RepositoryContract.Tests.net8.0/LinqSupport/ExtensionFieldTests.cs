using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Data.Fuse.LinqSupport.ExtensionFieldTesting;
using System.Linq;
using System.Linq.Expressions;

namespace System.Data.Fuse.LinqSupport.ExtensionFieldTesting {

  /// <summary>
  /// Test entity with an open extension field bag and the standard accessor pattern.
  /// </summary>
  public class TestWorkItem {

    private Dictionary<string, object> _AdditionalFields = new Dictionary<string, object>();
    private string _Title;
    private string[] _Tags;
    private TestWorkItem _Parent;

    public string Title {
      get {
        return _Title;
      }
      set {
        _Title = value;
      }
    }

    public string[] Tags {
      get {
        return _Tags;
      }
      set {
        _Tags = value;
      }
    }

    public TestWorkItem Parent {
      get {
        return _Parent;
      }
      set {
        _Parent = value;
      }
    }

    public Dictionary<string, object> AdditionalFields {
      get {
        return _AdditionalFields;
      }
    }

    /// <summary>
    /// Returns the value of an extension field (or default(TValue) if missing).
    /// NOTE: overloads instead of an optional parameter, because C# expression trees
    /// do not allow calls which use optional arguments (CS0854).
    /// </summary>
    public TValue GetField<TValue>(string fieldName) {
      return this.GetField<TValue>(fieldName, default(TValue));
    }

    /// <summary>
    /// Returns the value of an extension field (or the default value if missing).
    /// </summary>
    public TValue GetField<TValue>(string fieldName, TValue defaultValue) {

      object value;
      if (!_AdditionalFields.TryGetValue(fieldName, out value) || value == null) {
        return defaultValue;
      }

      return (TValue)value;
    }

    /// <summary>
    /// Sets the value of an extension field.
    /// </summary>
    public void SetField<TValue>(string fieldName, TValue value) {
      _AdditionalFields[fieldName] = value;
    }

    public object this[string fieldName] {
      get {
        return this.GetField<object>(fieldName);
      }
      set {
        this.SetField<object>(fieldName, value);
      }
    }

  }

  /// <summary>
  /// Test entity providing extension fields ONLY via a string indexer.
  /// </summary>
  public class TestIndexerOnlyEntity {

    private Dictionary<string, object> _Values = new Dictionary<string, object>();

    public object this[string fieldName] {
      get {
        object value;
        if (_Values.TryGetValue(fieldName, out value)) {
          return value;
        }
        return null;
      }
      set {
        _Values[fieldName] = value;
      }
    }

  }

  /// <summary>
  /// Test entity WITHOUT any extension field accessor.
  /// </summary>
  public class TestPlainEntity {

    private string _Name;

    public string Name {
      get {
        return _Name;
      }
      set {
        _Name = value;
      }
    }

  }

  /// <summary>
  /// Convenience extension methods - the field name is read from their IL body by the ExpressionTree builder.
  /// </summary>
  public static class TestWorkItemExtensions {

    public const string CustomerFieldName = "Custom.Customer";

    private static readonly string _RuntimeFieldName = "Foo";

    public static string GetFoo(this TestWorkItem extendee) {
      return extendee.GetField<string>("Foo");
    }

    public static void SetFoo(this TestWorkItem extendee, string value) {
      extendee.SetField<string>("Foo", value);
    }

    /// <summary>
    /// Field name taken from a 'const string' (inlined as literal by the compiler).
    /// </summary>
    public static string GetCustomer(this TestWorkItem extendee) {
      return extendee.GetField<string>(CustomerFieldName);
    }

    /// <summary>
    /// Value type accessor.
    /// </summary>
    public static int GetPriority(this TestWorkItem extendee) {
      return extendee.GetField<int>("Priority");
    }

    /// <summary>
    /// Accessor via string indexer with reference type cast ('castclass').
    /// </summary>
    public static string GetFooViaIndexer(this TestWorkItem extendee) {
      return (string)extendee["Foo"];
    }

    /// <summary>
    /// Accessor via string indexer with value type cast ('unbox.any').
    /// </summary>
    public static bool GetIsBlockedViaIndexer(this TestWorkItem extendee) {
      return (bool)extendee["IsBlocked"];
    }

    // --- NOT recognized (must be rejected with NotSupportedException) ---

    public static string GetFooUpperCase(this TestWorkItem extendee) {
      return extendee.GetField<string>("Foo").ToUpper();
    }

    public static string GetFooFromStaticReadonly(this TestWorkItem extendee) {
      return extendee.GetField<string>(_RuntimeFieldName);
    }

    public static int GetPriorityWithDefault(this TestWorkItem extendee) {
      return extendee.GetField<int>("Priority", 5);
    }

    public static string GetFooOrBar(this TestWorkItem extendee) {
      if (extendee.Title == "A") {
        return extendee.GetField<string>("Foo");
      }
      return extendee.GetField<string>("Bar");
    }

    public static string GetTitleUpperCase(this TestWorkItem extendee) {
      return extendee.Title.ToUpper();
    }

  }

}

namespace System.Data.Fuse.LinqSupport {

  [TestClass]
  public class ExtensionFieldTests {

    // --------------------------------------------------------------------
    // Helpers
    // --------------------------------------------------------------------

    /// <summary>
    /// Asserts that the tree contains exactly one predicate and returns it.
    /// </summary>
    private static FieldPredicate SinglePredicate(ExpressionTree tree) {

      Assert.IsNotNull(tree);
      Assert.IsNotNull(tree.Predicates);
      Assert.AreEqual(1, tree.Predicates.Count);

      return tree.Predicates[0];
    }

    /// <summary>
    /// Builds a tree from the LINQ predicate.
    /// </summary>
    private static ExpressionTree ToTree(Expression<Func<TestWorkItem, bool>> predicate) {
      return ExpressionTreeMapper.BuildTreeFromLinqExpression(predicate);
    }

    /// <summary>
    /// Evaluates the tree in-memory (tree -> LINQ) and returns the titles of the matching items.
    /// </summary>
    private static string[] Evaluate(ExpressionTree tree, bool caseInsensitive = false) {

      Func<TestWorkItem, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<TestWorkItem>(tree, caseInsensitive).Compile();

      return CreateTestData().Where(compiled).Select((x) => x.Title).ToArray();
    }

    /// <summary>
    /// Creates test data with various extension field values.
    /// </summary>
    private static TestWorkItem[] CreateTestData() {

      TestWorkItem a = new TestWorkItem();
      a.Title = "A";
      a.Tags = new string[] { "urgent", "backend" };
      a.SetField<string>("Foo", "bar baz");
      a.SetField<string>("Custom.Customer", "ACME");
      a.SetField<long>("Priority", 1L);
      a.SetField<bool>("IsBlocked", false);
      a.SetField<string[]>("Labels", new string[] { "x", "y" });
      a.SetField<DateTime>("DueDate", new DateTime(2025, 1, 10));

      TestWorkItem b = new TestWorkItem();
      b.Title = "B";
      b.Tags = new string[] { "blocked" };
      b.SetField<string>("Foo", "Other");
      b.SetField<string>("Custom.Customer", "Contoso");
      b.SetField<int>("Priority", 3);
      b.SetField<bool>("IsBlocked", true);
      b.SetField<string[]>("Labels", new string[] { "y" });
      b.SetField<DateTime>("DueDate", new DateTime(2025, 3, 1));

      TestWorkItem c = new TestWorkItem();
      c.Title = "C";
      c.Tags = null;
      c.Parent = a;

      return new TestWorkItem[] { a, b, c };
    }

    // --------------------------------------------------------------------
    // R1: GetField / indexer (LINQ -> tree)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_GetField_Equal_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetField<string>("Foo") == "bar"));

      Assert.AreEqual("Foo", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Equal, predicate.Operator);
      Assert.AreEqual("\"bar\"", predicate.ValueSerialized);
    }

    [TestMethod]
    public void ExtField_GetFieldWithDefault_DefaultIsIgnored() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetField<int>("Priority", 99) > 2));

      Assert.AreEqual("Priority", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Greater, predicate.Operator);
      Assert.AreEqual("2", predicate.ValueSerialized);
    }

    [TestMethod]
    public void ExtField_GetField_ReversedComparison_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => 2 < x.GetField<int>("Priority")));

      Assert.AreEqual("Priority", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Greater, predicate.Operator);
    }

    [TestMethod]
    public void ExtField_GetField_FieldNameFromClosure_IsTranslated() {

      string fieldName = "Foo";

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetField<string>(fieldName) == "bar"));

      Assert.AreEqual("Foo", predicate.FieldName);
    }

    [TestMethod]
    public void ExtField_GetField_DottedName_IsEscaped() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetField<string>("Custom.Customer") == "ACME"));

      Assert.AreEqual("[Custom.Customer]", predicate.FieldName);
    }

    [TestMethod]
    public void ExtField_Indexer_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => (string)x["Foo"] == "bar"));

      Assert.AreEqual("Foo", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Equal, predicate.Operator);
    }

    [TestMethod]
    public void ExtField_OnNavigationPath_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.Parent.GetField<string>("Custom.Customer") == "ACME"));

      Assert.AreEqual("Parent.[Custom.Customer]", predicate.FieldName);
    }

    [TestMethod]
    public void ExtField_BooleanAccessor_IsTranslatedToEqualTrue() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetField<bool>("IsBlocked")));

      Assert.AreEqual("IsBlocked", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Equal, predicate.Operator);
      Assert.AreEqual("true", predicate.ValueSerialized);
    }

    [TestMethod]
    public void ExtField_NegatedBooleanAccessor_IsTranslated() {

      ExpressionTree tree = ToTree((x) => !x.GetField<bool>("IsBlocked"));

      Assert.IsTrue(tree.Negate);
      Assert.AreEqual("IsBlocked", SinglePredicate(tree).FieldName);
    }

    [TestMethod]
    public void ExtField_StringMethods_AreTranslated() {

      Assert.AreEqual(FieldOperators.StartsWith, SinglePredicate(ToTree((x) => x.GetField<string>("Foo").StartsWith("b"))).Operator);
      Assert.AreEqual(FieldOperators.EndsWith, SinglePredicate(ToTree((x) => x.GetField<string>("Foo").EndsWith("z"))).Operator);
      Assert.AreEqual(FieldOperators.Contains, SinglePredicate(ToTree((x) => x.GetField<string>("Foo").Contains("a"))).Operator);
    }

    [TestMethod]
    public void ExtField_InOperator_IsTranslated() {

      string[] customers = new string[] { "ACME", "Contoso" };

      FieldPredicate predicate = SinglePredicate(ToTree((x) => customers.Contains(x.GetField<string>("Customer"))));

      Assert.AreEqual("Customer", predicate.FieldName);
      Assert.AreEqual(FieldOperators.In, predicate.Operator);
    }

    [TestMethod]
    public void ExtField_AcceptanceExampleG1_IsTranslated() {

      ExpressionTree tree = ToTree((x) => x.GetField<string>("Custom.Customer") == "ACME" && !(x.Title == "Done"));

      Assert.IsTrue(tree.MatchAll);
      Assert.AreEqual(1, tree.Predicates.Count);
      Assert.AreEqual("[Custom.Customer]", tree.Predicates[0].FieldName);
      Assert.AreEqual(1, tree.SubTree.Count);
      Assert.IsTrue(tree.SubTree[0].Negate);
      Assert.AreEqual("Title", tree.SubTree[0].Predicates[0].FieldName);
    }

    // --------------------------------------------------------------------
    // R2: convenience extension methods (field name read from the IL body)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_ConvenienceAccessor_AcceptanceExampleG2_IsTranslated() {

      ExpressionTree tree = ToTree((x) => x.GetFoo().Contains("bar") || x.GetFoo() == null);

      Assert.IsFalse(tree.MatchAll);
      Assert.AreEqual(2, tree.Predicates.Count);
      Assert.AreEqual("Foo", tree.Predicates[0].FieldName);
      Assert.AreEqual(FieldOperators.Contains, tree.Predicates[0].Operator);
      Assert.AreEqual("Foo", tree.Predicates[1].FieldName);
      Assert.AreEqual(FieldOperators.Equal, tree.Predicates[1].Operator);
      Assert.AreEqual("null", tree.Predicates[1].ValueSerialized);
    }

    [TestMethod]
    public void ExtField_ConvenienceAccessorWithConstDottedName_IsEscaped() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetCustomer() == "ACME"));

      Assert.AreEqual("[Custom.Customer]", predicate.FieldName);
    }

    [TestMethod]
    public void ExtField_ConvenienceAccessorValueType_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetPriority() > 2));

      Assert.AreEqual("Priority", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Greater, predicate.Operator);
    }

    [TestMethod]
    public void ExtField_ConvenienceAccessorViaIndexer_IsTranslated() {

      Assert.AreEqual("Foo", SinglePredicate(ToTree((x) => x.GetFooViaIndexer() == "a")).FieldName);
      Assert.AreEqual("IsBlocked", SinglePredicate(ToTree((x) => x.GetIsBlockedViaIndexer())).FieldName);
    }

    [TestMethod]
    public void ExtField_ConvenienceAccessorOnNavigationPath_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.Parent.GetCustomer() == "ACME"));

      Assert.AreEqual("Parent.[Custom.Customer]", predicate.FieldName);
    }

    [TestMethod]
    public void ExtField_NonTrivialConvenienceMethods_ThrowNotSupported() {

      AssertNotSupported((x) => x.GetFooUpperCase() == "A");
      AssertNotSupported((x) => x.GetFooFromStaticReadonly() == "A");
      AssertNotSupported((x) => x.GetPriorityWithDefault() == 1);
      AssertNotSupported((x) => x.GetFooOrBar() == "A");
      AssertNotSupported((x) => x.GetTitleUpperCase() == "A");
    }

    [TestMethod]
    public void ExtField_RejectedConvenienceMethod_ExceptionNamesMethodAndReason() {

      NotSupportedException exception = Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => x.GetFooUpperCase() == "A"));

      StringAssert.Contains(exception.Message, "GetFooUpperCase");
      StringAssert.Contains(exception.Message, "not a recognized extension field accessor");
    }

    /// <summary>
    /// Asserts that the given predicate cannot be translated (hard error, never dropped silently).
    /// </summary>
    private static void AssertNotSupported(Expression<Func<TestWorkItem, bool>> predicate) {
      Assert.ThrowsException<NotSupportedException>(() => ToTree(predicate), predicate.ToString());
    }

    // --------------------------------------------------------------------
    // R3: collection membership
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_CollectionContains_AcceptanceExampleG3_IsTranslated() {

      ExpressionTree tree = ToTree((x) => x.Tags.Contains("urgent") && !x.Tags.Contains("blocked"));

      Assert.IsTrue(tree.MatchAll);
      Assert.AreEqual("Tags", tree.Predicates[0].FieldName);
      Assert.AreEqual(FieldOperators.Contains, tree.Predicates[0].Operator);
      Assert.AreEqual("\"urgent\"", tree.Predicates[0].ValueSerialized);
      Assert.IsTrue(tree.SubTree[0].Negate);
      Assert.AreEqual("\"blocked\"", tree.SubTree[0].Predicates[0].ValueSerialized);
    }

    [TestMethod]
    public void ExtField_CollectionContainsViaEnumerable_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => Enumerable.Contains(x.Tags, "urgent")));

      Assert.AreEqual("Tags", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Contains, predicate.Operator);
    }

    [TestMethod]
    public void ExtField_ExtensionCollectionContains_IsTranslated() {

      FieldPredicate predicate = SinglePredicate(ToTree((x) => x.GetField<string[]>("Labels").Contains("x")));

      Assert.AreEqual("Labels", predicate.FieldName);
      Assert.AreEqual(FieldOperators.Contains, predicate.Operator);
    }

    // --------------------------------------------------------------------
    // R7: hard error semantics (LINQ -> tree)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_FieldNameDependingOnParameter_ThrowsNotSupported() {

      Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => x.GetField<string>(x.Title) == "a"));
    }

    [TestMethod]
    public void ExtField_ValueDependingOnParameter_ThrowsNotSupported() {

      Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => x.GetField<string>("Foo") == x.GetField<string>("Bar").ToUpper()));
    }

    [TestMethod]
    public void ExtField_PlainFieldComparedWithExtensionField_KeepsLegacyFailure() {

      // a plain member field on one side has precedence (legacy rule) - the other side is evaluated as value
      // and fails exactly like in earlier versions
      Assert.ThrowsException<InvalidOperationException>(() => ToTree((x) => x.GetField<string>("Foo") == x.Title));
    }

    [TestMethod]
    public void ExtField_UnknownMethod_ThrowsNotSupported() {

      Assert.ThrowsException<NotSupportedException>(() => ToTree((x) => x.Title.ToUpper() == "A"));
    }

    // --------------------------------------------------------------------
    // R4/R5: tree -> LINQ (in-memory evaluation)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_TreeToLinq_StringEqual_Matches() {

      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetField<string>("Foo") == "bar baz")));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_EscapedDottedName_Matches() {

      CollectionAssert.AreEqual(new string[] { "B" }, Evaluate(ToTree((x) => x.GetCustomer() == "Contoso")));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_UnescapedDottedNameFallback_Matches() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("Custom.Customer", "ACME"));

      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(tree));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_NumericComparison_IgnoresStorageType() {

      CollectionAssert.AreEqual(new string[] { "B" }, Evaluate(ToTree((x) => x.GetField<int>("Priority") > 2)));
      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetField<int>("Priority") <= 1)));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_MissingFieldIsNull() {

      CollectionAssert.AreEqual(new string[] { "C" }, Evaluate(ToTree((x) => x.GetFoo() == null)));
      CollectionAssert.AreEqual(new string[] { "A", "B" }, Evaluate(ToTree((x) => x.GetFoo() != null)));
      CollectionAssert.AreEqual(new string[] { "B" }, Evaluate(ToTree((x) => x.GetField<int>("Priority") >= 2)));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_Boolean_Matches() {

      CollectionAssert.AreEqual(new string[] { "B" }, Evaluate(ToTree((x) => x.GetField<bool>("IsBlocked"))));
      CollectionAssert.AreEqual(new string[] { "A", "C" }, Evaluate(ToTree((x) => !x.GetField<bool>("IsBlocked"))));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_DateComparison_Matches() {

      DateTime limit = new DateTime(2025, 2, 1);

      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetField<DateTime>("DueDate") < limit)));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_StringOperators_Match() {

      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetFoo().Contains("baz"))));
      CollectionAssert.AreEqual(new string[] { "B" }, Evaluate(ToTree((x) => x.GetFoo().StartsWith("Oth"))));
      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetFoo().EndsWith("baz"))));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_CaseInsensitive_Matches() {

      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetCustomer() == "acme"), true));
      CollectionAssert.AreEqual(new string[0], Evaluate(ToTree((x) => x.GetCustomer() == "acme"), false));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_In_Matches() {

      string[] customers = new string[] { "ACME", "Other" };

      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => customers.Contains(x.GetCustomer()))));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_ExtensionCollectionContains_Matches() {

      CollectionAssert.AreEqual(new string[] { "A", "B" }, Evaluate(ToTree((x) => x.GetField<string[]>("Labels").Contains("y"))));
      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.GetField<string[]>("Labels").Contains("x"))));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_PropertyCollectionContains_Matches() {

      CollectionAssert.AreEqual(
        new string[] { "A" },
        Evaluate(ToTree((x) => x.Tags.Contains("urgent") && !x.Tags.Contains("blocked")))
      );
      CollectionAssert.AreEqual(new string[] { "A" }, Evaluate(ToTree((x) => x.Tags.Contains("URGENT")), true));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_NavigationPath_Matches() {

      CollectionAssert.AreEqual(
        new string[] { "C" },
        Evaluate(ToTree((x) => x.Parent.GetField<string>("Custom.Customer") == "ACME"))
      );
    }

    [TestMethod]
    public void ExtField_TreeToLinq_IndexerOnlyEntity_Matches() {

      TestIndexerOnlyEntity first = new TestIndexerOnlyEntity();
      first["Custom.Foo"] = "a";

      TestIndexerOnlyEntity second = new TestIndexerOnlyEntity();
      second["Custom.Foo"] = "b";

      ExpressionTree tree = ExpressionTreeMapper.BuildTreeFromLinqExpression<TestIndexerOnlyEntity>((x) => (string)x["Custom.Foo"] == "b");

      Assert.AreEqual("[Custom.Foo]", SinglePredicate(tree).FieldName);

      Func<TestIndexerOnlyEntity, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<TestIndexerOnlyEntity>(tree, false).Compile();

      Assert.IsFalse(compiled(first));
      Assert.IsTrue(compiled(second));
    }

    // --------------------------------------------------------------------
    // R7: hard error semantics (tree -> LINQ)
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_TreeToLinq_EscapedFieldWithoutAccessor_ThrowsInvalidOperation() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("[Custom.Foo]", "a"));

      Assert.ThrowsException<InvalidOperationException>(() => ExpressionTreeMapper.BuildLinqExpressionFromTree<TestPlainEntity>(tree, false));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_UnknownPropertyWithoutAccessor_ThrowsInvalidOperation() {

      ExpressionTree tree = ExpressionTree.And(FieldPredicate.Equal("Unknown", "a"));

      Assert.ThrowsException<InvalidOperationException>(() => ExpressionTreeMapper.BuildLinqExpressionFromTree<TestPlainEntity>(tree, false));
    }

    [TestMethod]
    public void ExtField_TreeToLinq_UnsupportedOperator_ThrowsNotSupported() {

      FieldPredicate predicate = new FieldPredicate();
      predicate.FieldName = "Foo";
      predicate.Operator = "~~";
      predicate.ValueSerialized = "\"a\"";

      Func<TestWorkItem, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<TestWorkItem>(ExpressionTree.And(predicate), false).Compile();

      Assert.ThrowsException<NotSupportedException>(() => CreateTestData().Where(compiled).ToArray());
    }

    // --------------------------------------------------------------------
    // R8: same-field predicates are combined strictly by MatchAll
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_SameFieldPredicates_AreCombinedByMatchAll() {

      ExpressionTree andTree = ExpressionTree.And(FieldPredicate.Equal("Title", "A"), FieldPredicate.Equal("Title", "B"));
      ExpressionTree orTree = ExpressionTree.Or(FieldPredicate.Equal("Title", "A"), FieldPredicate.Equal("Title", "B"));

      CollectionAssert.AreEqual(new string[0], Evaluate(andTree));
      CollectionAssert.AreEqual(new string[] { "A", "B" }, Evaluate(orTree));
    }

    [TestMethod]
    public void ExtField_ExpressionTreeToString_DoesNotThrow() {

      ExpressionTree tree = ToTree((x) => x.GetCustomer() == "ACME" && !(x.Title == "Done"));

      string text = tree.ToString();

      StringAssert.Contains(text, "[Custom.Customer]");
      StringAssert.Contains(text, "Title");
    }

    // --------------------------------------------------------------------
    // Helpers: ExtensionFieldName / ExtensionFieldEvaluator
    // --------------------------------------------------------------------

    [TestMethod]
    public void ExtField_ExtensionFieldName_EscapeAndSplit() {

      Assert.AreEqual("Foo", ExtensionFieldName.Escape("Foo"));
      Assert.AreEqual("[Custom.Foo]", ExtensionFieldName.Escape("Custom.Foo"));
      Assert.AreEqual("[Custom.Foo]", ExtensionFieldName.Escape("[Custom.Foo]"));
      Assert.AreEqual("Custom.Foo", ExtensionFieldName.Unescape("[Custom.Foo]"));

      CollectionAssert.AreEqual(new string[] { "Sub", "[Custom.Foo]" }, ExtensionFieldName.SplitPath("Sub.[Custom.Foo]"));
      CollectionAssert.AreEqual(new string[] { "Address", "City" }, ExtensionFieldName.SplitPath("Address.City"));

      Assert.ThrowsException<ArgumentException>(() => ExtensionFieldName.SplitPath("[Custom.Foo"));
    }

    [TestMethod]
    public void ExtField_Evaluator_HandlesCollectionsAndNulls() {

      Assert.IsTrue(ExtensionFieldEvaluator.Evaluate(new List<int> { 1, 2 }, FieldOperators.Contains, "2", false));
      Assert.IsFalse(ExtensionFieldEvaluator.Evaluate(new List<int> { 1, 2 }, FieldOperators.Contains, "3", false));
      Assert.IsFalse(ExtensionFieldEvaluator.Evaluate(null, FieldOperators.Contains, "\"a\"", false));
      Assert.IsTrue(ExtensionFieldEvaluator.Evaluate(null, FieldOperators.Equal, "null", false));
      Assert.IsTrue(ExtensionFieldEvaluator.Evaluate(1.5m, FieldOperators.Greater, "1", false));
      Assert.IsTrue(ExtensionFieldEvaluator.Evaluate(3, FieldOperators.In, "[1,3]", false));
      Assert.IsTrue(ExtensionFieldEvaluator.Evaluate("b,c", FieldOperators.In, "[\"a\",\"b,c\"]", false));
      Assert.IsFalse(ExtensionFieldEvaluator.Evaluate("x", FieldOperators.In, "[]", false));

      Assert.ThrowsException<NotSupportedException>(() => ExtensionFieldEvaluator.Evaluate(new int[] { 1 }, FieldOperators.Greater, "1", false));
      Assert.ThrowsException<NotSupportedException>(() => ExtensionFieldEvaluator.Evaluate(5, FieldOperators.StartsWith, "\"5\"", false));
    }

  }

}
