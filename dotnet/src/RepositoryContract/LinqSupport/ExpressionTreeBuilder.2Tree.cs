using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace System.Data.Fuse.LinqSupport {

  internal static partial class ExpressionTreeMapper {

    /// <summary>
    /// Builds a FUSE ExpressionTree from a given lambda predicate.
    /// </summary>
    /// <typeparam name="TEntity">The entity type of the predicate.</typeparam>
    /// <param name="predicate">The LINQ expression to translate.</param>
    /// <returns>A corresponding ExpressionTree instance.</returns>
    public static ExpressionTree BuildTreeFromLinqExpression<TEntity>(Expression<Func<TEntity, bool>> predicate) {
      if (predicate == null) {
        throw new ArgumentNullException("predicate");
      }

      Expression body = predicate.Body;
      Expression normalized = RemoveConvert(body);

      ExpressionTree tree = BuildExpressionTree(normalized);

      return tree;
    }

    /// <summary>
    /// Recursively builds an ExpressionTree from a boolean expression.
    /// </summary>
    /// <param name="expression">The expression to translate.</param>
    /// <returns>The resulting ExpressionTree.</returns>
    private static ExpressionTree BuildExpressionTree(Expression expression) {
      Expression cleaned = RemoveConvert(expression);

      BinaryExpression binaryExpression = cleaned as BinaryExpression;
      if (binaryExpression != null) {
        if (binaryExpression.NodeType == ExpressionType.AndAlso ||
            binaryExpression.NodeType == ExpressionType.OrElse) {
          return BuildLogicalGroup(binaryExpression);
        }

        FieldPredicate atomicPredicate;
        if (TryBuildFieldPredicateFromBinary(binaryExpression, out atomicPredicate)) {
          ExpressionTree atomicTree = new ExpressionTree();
          atomicTree.MatchAll = true;
          atomicTree.Negate = false;
          atomicTree.Predicates = new List<FieldPredicate>();
          atomicTree.Predicates.Add(atomicPredicate);
          atomicTree.SubTree = null;
          return atomicTree;
        }

        throw new NotSupportedException("Unsupported binary expression in predicate: " + binaryExpression.NodeType.ToString());
      }

      UnaryExpression unaryExpression = cleaned as UnaryExpression;
      if (unaryExpression != null) {
        if (unaryExpression.NodeType == ExpressionType.Not) {
          ExpressionTree innerTree = BuildExpressionTree(unaryExpression.Operand);
          innerTree.Negate = !innerTree.Negate;
          return innerTree;
        }

        throw new NotSupportedException("Unsupported unary expression in predicate: " + unaryExpression.NodeType.ToString());
      }

      MethodCallExpression methodCallExpression = cleaned as MethodCallExpression;
      if (methodCallExpression != null) {
        FieldPredicate methodPredicate;
        if (TryBuildFieldPredicateFromMethodCall(methodCallExpression, out methodPredicate)) {
          ExpressionTree methodTree = new ExpressionTree();
          methodTree.MatchAll = true;
          methodTree.Negate = false;
          methodTree.Predicates = new List<FieldPredicate>();
          methodTree.Predicates.Add(methodPredicate);
          methodTree.SubTree = null;
          return methodTree;
        }

        throw new NotSupportedException("Unsupported method call in predicate: " + methodCallExpression.Method.Name);
      }

      MemberExpression memberExpression = cleaned as MemberExpression;
      if (memberExpression != null && cleaned.Type == typeof(bool)) {
        FieldPredicate predicate = BuildFieldPredicateFromBooleanMember(memberExpression, true);

        ExpressionTree memberTree = new ExpressionTree();
        memberTree.MatchAll = true;
        memberTree.Negate = false;
        memberTree.Predicates = new List<FieldPredicate>();
        memberTree.Predicates.Add(predicate);
        memberTree.SubTree = null;

        return memberTree;
      }

      ConstantExpression constantExpression = cleaned as ConstantExpression;
      if (constantExpression != null && constantExpression.Type == typeof(bool)) {
        bool value = (bool)constantExpression.Value;

        if (value) {
          ExpressionTree trueTree = ExpressionTree.Empty();
          return trueTree;
        }
        else {
          ExpressionTree falseTree = ExpressionTree.Empty();
          falseTree.Negate = true;
          return falseTree;
        }
      }

      throw new NotSupportedException("Unsupported expression type in predicate: " + cleaned.NodeType.ToString());
    }

    /// <summary>
    /// Builds a logical AND/OR group ExpressionTree for a BinaryExpression with AndAlso/OrElse.
    /// </summary>
    /// <param name="binaryExpression">The logical binary expression.</param>
    /// <returns>The resulting ExpressionTree.</returns>
    private static ExpressionTree BuildLogicalGroup(BinaryExpression binaryExpression) {
      bool matchAll = binaryExpression.NodeType == ExpressionType.AndAlso;

      ExpressionTree groupTree = new ExpressionTree();
      groupTree.MatchAll = matchAll;
      groupTree.Negate = false;
      groupTree.Predicates = new List<FieldPredicate>();
      groupTree.SubTree = new List<ExpressionTree>();

      AddOperandToGroup(groupTree, binaryExpression.Left);
      AddOperandToGroup(groupTree, binaryExpression.Right);

      if (groupTree.SubTree != null && groupTree.SubTree.Count == 0) {
        groupTree.SubTree = null;
      }

      return groupTree;
    }

    /// <summary>
    /// Adds an operand expression to a logical group, either as atomic predicate or as nested subtree.
    /// </summary>
    /// <param name="groupTree">The parent logical group.</param>
    /// <param name="operand">The operand expression.</param>
    private static void AddOperandToGroup(ExpressionTree groupTree, Expression operand) {
      Expression cleaned = RemoveConvert(operand);

      FieldPredicate atomicPredicate;
      if (TryBuildFieldPredicate(cleaned, out atomicPredicate)) {
        groupTree.Predicates.Add(atomicPredicate);
        return;
      }

      ExpressionTree subTree = BuildExpressionTree(cleaned);
      groupTree.SubTree.Add(subTree);
    }

    /// <summary>
    /// Tries to build a FieldPredicate directly from a given expression.
    /// Supported are binary comparisons, string methods and boolean member access.
    /// </summary>
    /// <param name="expression">Expression to inspect.</param>
    /// <param name="predicate">Resulting predicate if successful.</param>
    /// <returns>True if a predicate could be created, otherwise false.</returns>
    private static bool TryBuildFieldPredicate(Expression expression, out FieldPredicate predicate) {
      predicate = null;

      Expression cleaned = RemoveConvert(expression);

      BinaryExpression binaryExpression = cleaned as BinaryExpression;
      if (binaryExpression != null) {

        if (
          binaryExpression.NodeType != ExpressionType.AndAlso &&
          binaryExpression.NodeType != ExpressionType.OrElse &&
          TryBuildFieldPredicateFromBinary(binaryExpression, out predicate)
        ) {

          return true;
        }

        return false;
      }

      MethodCallExpression methodCallExpression = cleaned as MethodCallExpression;
      if (methodCallExpression != null) {
        if (TryBuildFieldPredicateFromMethodCall(methodCallExpression, out predicate)) {
          return true;
        }

        return false;
      }

      MemberExpression memberExpression = cleaned as MemberExpression;
      if (memberExpression != null && cleaned.Type == typeof(bool)) {
        predicate = BuildFieldPredicateFromBooleanMember(memberExpression, true);
        return true;
      }

      return false;
    }

    /// <summary>
    /// Tries to build a FieldPredicate from a binary comparison expression.
    /// </summary>
    /// <param name="binaryExpression">The binary expression.</param>
    /// <param name="predicate">The resulting predicate.</param>
    /// <returns>True if the expression could be translated; otherwise false.</returns>
    private static bool TryBuildFieldPredicateFromBinary(BinaryExpression binaryExpression, out FieldPredicate predicate) {
      predicate = null;

      Expression left = RemoveConvert(binaryExpression.Left);
      Expression right = RemoveConvert(binaryExpression.Right);

      string leftFieldName = null;
      string rightFieldName = null;

      // LEGACY FIRST: if one side is a plain member field, the other side is treated as value (as in earlier
      // versions) and is NOT inspected for extension field accessors - this keeps the legacy behavior 1:1
      bool leftIsField = IsMemberAccessOnParameter(left as MemberExpression);
      bool rightIsField = IsMemberAccessOnParameter(right as MemberExpression);

      if (leftIsField) {
        leftFieldName = ExtractMemberPath((MemberExpression)left);
      }

      if (rightIsField) {
        rightFieldName = ExtractMemberPath((MemberExpression)right);
      }

      if (!leftIsField && !rightIsField) {
        leftIsField = TryGetFieldName(left, out leftFieldName);
        rightIsField = TryGetFieldName(right, out rightFieldName);
      }

      if (leftIsField && rightIsField) {
        return false;
      }

      Expression fieldExpression = null;
      string fieldName = null;
      Expression valueExpression = null;

      bool valueDeclarationIsReversed = false;
      if (leftIsField) {  // && right.NodeType == ExpressionType.Constant) {
        fieldExpression = left;
        fieldName = leftFieldName;
        valueExpression = right;
      }
      else if (rightIsField) { // && left.NodeType == ExpressionType.Constant) {
        fieldExpression = right;
        fieldName = rightFieldName;
        valueExpression = left;
        valueDeclarationIsReversed = true;
      }
      else {
        return false;
      }

      // the explicit check is only applied to extension fields (new feature) - for plain member fields
      // the failure behavior of earlier versions is kept (the value evaluation below fails as before)
      bool fieldIsPlainMember = IsMemberAccessOnParameter(fieldExpression as MemberExpression);

      if (!fieldIsPlainMember && ReferencesParameter(valueExpression)) {
        throw new NotSupportedException(
          "Unsupported comparison in predicate: the value side of a comparison with field '" + fieldName + "' must not depend on the lambda parameter."
        );
      }

      object value = GetValueFromExpression(valueExpression);

      switch (binaryExpression.NodeType) {
        case ExpressionType.Equal:
          predicate = FieldPredicate.Equal(fieldName, value);
          return true;

        case ExpressionType.NotEqual:
          predicate = FieldPredicate.NotEqual(fieldName, value);
          return true;

        case ExpressionType.GreaterThan:
          if (valueDeclarationIsReversed) {
            predicate = FieldPredicate.Less(fieldName, value);
          }
          else {
            predicate = FieldPredicate.Greater(fieldName, value);
          }
          return true;

        case ExpressionType.GreaterThanOrEqual:
          if (valueDeclarationIsReversed) {
            predicate = FieldPredicate.LessOrEqual(fieldName, value);
          }
          else {
            predicate = FieldPredicate.GreaterOrEqual(fieldName, value);
          }
          return true;

        case ExpressionType.LessThan:
          if (valueDeclarationIsReversed) {
            predicate = FieldPredicate.Greater(fieldName, value);
          }
          else {
            predicate = FieldPredicate.Less(fieldName, value);
          }
          return true;

        case ExpressionType.LessThanOrEqual:
          if (valueDeclarationIsReversed) {
            predicate = FieldPredicate.GreaterOrEqual(fieldName, value);
          }
          else {
            predicate = FieldPredicate.LessOrEqual(fieldName, value);
          }
          return true;
      }

      return false;
    }

    /// <summary>
    /// Tries to build a FieldPredicate from a method call expression
    /// (string.Contains, string.StartsWith, string.EndsWith, Enumerable.Contains for "IN",
    /// element membership on collection-typed fields and boolean extension field accessors).
    /// </summary>
    /// <param name="methodCallExpression">The method call expression.</param>
    /// <param name="predicate">Resulting predicate.</param>
    /// <returns>True if the expression could be translated; otherwise false.</returns>
    private static bool TryBuildFieldPredicateFromMethodCall(MethodCallExpression methodCallExpression, out FieldPredicate predicate) {
      predicate = null;

      // boolean extension field accessors like 'x.GetField<bool>("IsFoo")' are translated into 'IsFoo == true'
      if (methodCallExpression.Type == typeof(bool)) {
        string booleanFieldName;
        if (TryGetExtensionFieldName(methodCallExpression, out booleanFieldName)) {
          predicate = FieldPredicate.Equal(booleanFieldName, true);
          return true;
        }
      }

      if (methodCallExpression.Method.Name == "Contains") {
        return TryBuildFieldPredicateFromContains(methodCallExpression, out predicate);
      }

      if (methodCallExpression.Object != null && methodCallExpression.Object.Type == typeof(string)) {
        string fieldName;
        if (TryGetFieldName(methodCallExpression.Object, out fieldName)) {
          object argumentValue = null;

          if (methodCallExpression.Arguments != null && methodCallExpression.Arguments.Count > 0) {
            argumentValue = GetValueFromExpression(methodCallExpression.Arguments[0]);
          }

          if (methodCallExpression.Method.Name == "StartsWith") {
            predicate = FieldPredicate.StartsWith(fieldName, argumentValue);
            return true;
          }

          if (methodCallExpression.Method.Name == "EndsWith") {
            predicate = FieldPredicate.EndsWith(fieldName, argumentValue);
            return true;
          }
        }
      }

      return false;
    }

    /// <summary>
    /// Tries to build a FieldPredicate from a 'Contains' method call. Supported shapes:
    /// 'x.StringField.Contains(value)' (substring), 'x.CollectionField.Contains(value)' (element membership),
    /// 'Enumerable.Contains(x.CollectionField, value)' (element membership),
    /// 'constantCollection.Contains(x.Field)' and 'Enumerable.Contains(constantCollection, x.Field)' (IN).
    /// </summary>
    /// <param name="methodCallExpression">The 'Contains' method call expression.</param>
    /// <param name="predicate">Resulting predicate.</param>
    /// <returns>True if the expression could be translated; otherwise false.</returns>
    private static bool TryBuildFieldPredicateFromContains(MethodCallExpression methodCallExpression, out FieldPredicate predicate) {
      predicate = null;

      // LEGACY PATHS (kept 1:1 for backward compatibility, including their exception behavior):
      // 'x.StringProp.Contains(value[, ...])' and 'Enumerable.Contains(collection, x.Prop)'
      if (TryBuildLegacyContainsPredicate(methodCallExpression, out predicate)) {
        return true;
      }

      Expression sourceExpression;
      Expression elementExpression;

      if (methodCallExpression.Object != null) {

        if (methodCallExpression.Arguments.Count != 1) {
          return false;
        }

        sourceExpression = methodCallExpression.Object;
        elementExpression = methodCallExpression.Arguments[0];
      }
      else {

        if (methodCallExpression.Arguments.Count == 3) {
          // e.g. 'MemoryExtensions.Contains(span, value, comparer = null)' - only the default comparer is supported
          Expression comparerExpression = methodCallExpression.Arguments[2];
          if (ReferencesParameter(comparerExpression) || GetValueFromExpression(comparerExpression) != null) {
            return false;
          }
        }
        else if (methodCallExpression.Arguments.Count != 2) {
          return false;
        }

        sourceExpression = methodCallExpression.Arguments[0];
        elementExpression = methodCallExpression.Arguments[1];
      }

      sourceExpression = UnwrapSpanConversion(sourceExpression);

      string fieldName;

      // IN: the element is the field, the source is a constant collection
      if (TryGetFieldName(elementExpression, out fieldName)) {

        if (sourceExpression.Type == typeof(string) || ReferencesParameter(sourceExpression)) {
          return false;
        }

        object collectionValue = GetValueFromExpression(sourceExpression);
        object arrayValue = ConvertToObjectArray(collectionValue);

        FieldPredicate inPredicate = new FieldPredicate();
        inPredicate.FieldName = fieldName;
        inPredicate.Operator = FieldOperators.In;
#if NETCOREAPP
        inPredicate.ValueSerialized = System.Text.Json.JsonSerializer.Serialize(arrayValue);
#else
        inPredicate.ValueSerialized = FieldPredicate.SerializeArrayForNetFramework(arrayValue);
#endif

        predicate = inPredicate;
        return true;
      }

      // CONTAINS: the source is the field (substring for strings, element membership for collections)
      if (TryGetFieldName(sourceExpression, out fieldName)) {

        // byte[] (e.g. 'RowVersion'): the shared operator value would be evaluated as value-based 'GreaterOrEqual'
        if (sourceExpression.Type == typeof(byte[])) {
          return false;
        }

        if (ReferencesParameter(elementExpression)) {
          return false;
        }

        object value = GetValueFromExpression(elementExpression);
        predicate = FieldPredicate.Contains(fieldName, value);
        return true;
      }

      return false;
    }

    /// <summary>
    /// Translates exactly those 'Contains' shapes which were already supported before extension field support
    /// was introduced, producing the identical result (backward compatibility guarantee):
    /// 'x.StringProp.Contains(value[, ...])' (additional arguments like a StringComparison are ignored, as before)
    /// and any static 'Contains(collection, x.Prop)' (IN).
    /// Even the failure behavior of these shapes is kept (e.g. a parameter-dependent value still fails during
    /// value evaluation, as before). Span-converted sources (which could never be evaluated before) are not
    /// handled here, so that they are processed by the extended translation instead.
    /// </summary>
    /// <param name="methodCallExpression">The 'Contains' method call expression.</param>
    /// <param name="predicate">Resulting predicate.</param>
    /// <returns>True if the expression is a legacy shape and was translated; otherwise false.</returns>
    private static bool TryBuildLegacyContainsPredicate(MethodCallExpression methodCallExpression, out FieldPredicate predicate) {
      predicate = null;

      if (methodCallExpression.Object != null) {

        if (methodCallExpression.Object.Type != typeof(string) || methodCallExpression.Arguments.Count == 0) {
          return false;
        }

        MemberExpression stringMember = methodCallExpression.Object as MemberExpression;
        if (!IsMemberAccessOnParameter(stringMember)) {
          return false;
        }

        object value = GetValueFromExpression(methodCallExpression.Arguments[0]);
        predicate = FieldPredicate.Contains(ExtractMemberPath(stringMember), value);
        return true;
      }

      if (methodCallExpression.Arguments.Count != 2) {
        return false;
      }

      Expression collectionExpression = methodCallExpression.Arguments[0];
      MemberExpression fieldMember = methodCallExpression.Arguments[1] as MemberExpression;

      if (!IsMemberAccessOnParameter(fieldMember) || IsSpanType(RemoveConvert(collectionExpression).Type)) {
        return false;
      }

      object collectionValue = GetValueFromExpression(collectionExpression);
      object arrayValue = ConvertToObjectArray(collectionValue);

      FieldPredicate inPredicate = new FieldPredicate();
      inPredicate.FieldName = ExtractMemberPath(fieldMember);
      inPredicate.Operator = FieldOperators.In;
#if NETCOREAPP
      inPredicate.ValueSerialized = System.Text.Json.JsonSerializer.Serialize(arrayValue);
#else
      inPredicate.ValueSerialized = FieldPredicate.SerializeArrayForNetFramework(arrayValue);
#endif

      predicate = inPredicate;
      return true;
    }

    /// <summary>
    /// Tries to resolve the FUSE field name addressed by the given expression.
    /// Supported are member access rooted at the lambda parameter ('x.Prop', 'x.Sub.Prop')
    /// and extension field accessors (see 'TryGetExtensionFieldName').
    /// </summary>
    /// <param name="expression">The expression to inspect.</param>
    /// <param name="fieldName">The resulting field name (path).</param>
    /// <returns>True if the expression addresses a field.</returns>
    private static bool TryGetFieldName(Expression expression, out string fieldName) {
      fieldName = null;

      Expression cleaned = UnwrapSpanConversion(expression);

      MemberExpression memberExpression = cleaned as MemberExpression;
      if (memberExpression != null) {

        if (IsMemberAccessOnParameter(memberExpression)) {
          fieldName = ExtractMemberPath(memberExpression);
          return true;
        }

        return false;
      }

      MethodCallExpression methodCallExpression = cleaned as MethodCallExpression;
      if (methodCallExpression != null) {
        return TryGetExtensionFieldName(methodCallExpression, out fieldName);
      }

      return false;
    }

    /// <summary>
    /// Tries to resolve an extension field name from an accessor method call. Supported are:
    /// the instance method 'GetField&lt;TValue&gt;(string fieldName[, TValue defaultValue])',
    /// the string indexer 'this[string fieldName]' and static convenience extension methods
    /// (like 'GetFoo(this TEntity extendee)') whose field name literal is read from their IL body
    /// (see 'ExtensionFieldAccessorAnalyzer').
    /// The accessor must be invoked on the lambda parameter (or on a member path rooted at it).
    /// Field names containing dots are escaped in brackets (see 'ExtensionFieldName').
    /// </summary>
    /// <param name="methodCallExpression">The method call expression.</param>
    /// <param name="fieldName">The resulting field name (path).</param>
    /// <returns>True if the method call is an extension field accessor.</returns>
    private static bool TryGetExtensionFieldName(MethodCallExpression methodCallExpression, out string fieldName) {
      fieldName = null;

      MethodInfo method = methodCallExpression.Method;
      Expression targetExpression;
      Expression nameExpression = null;
      string declaredFieldName = null;
      bool isConvenienceAccessor = false;

      if (!method.IsStatic && (ExtensionFieldAccessorAnalyzer.IsGetFieldAccessor(method) || ExtensionFieldAccessorAnalyzer.IsStringIndexerGetter(method))) {
        targetExpression = methodCallExpression.Object;
        nameExpression = methodCallExpression.Arguments[0];
      }
      else if (method.IsStatic && methodCallExpression.Arguments.Count == 1) {
        targetExpression = methodCallExpression.Arguments[0];
        isConvenienceAccessor = true;
      }
      else {
        return false;
      }

      string targetPath;
      if (!TryGetAccessorTargetPath(targetExpression, out targetPath)) {
        return false;
      }

      if (isConvenienceAccessor) {

        // a static method invoked on the entity: only a trivial accessor body is accepted - never guess
        string rejectionReason;
        if (!ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(method, out declaredFieldName, out rejectionReason)) {
          throw new NotSupportedException(
            "Unsupported method call in predicate: '" + method.Name + "' is not a recognized extension field accessor (" + rejectionReason + ")."
          );
        }
      }

      if (declaredFieldName == null) {

        if (ReferencesParameter(nameExpression)) {
          throw new NotSupportedException(
            "Unsupported extension field access in predicate: the field name argument of '" + method.Name + "' must not depend on the lambda parameter."
          );
        }

        declaredFieldName = GetValueFromExpression(nameExpression) as string;

        if (string.IsNullOrEmpty(declaredFieldName)) {
          throw new NotSupportedException(
            "Unsupported extension field access in predicate: the field name argument of '" + method.Name + "' must evaluate to a non-empty string."
          );
        }
      }

      string escapedFieldName = ExtensionFieldName.Escape(declaredFieldName);

      if (targetPath.Length == 0) {
        fieldName = escapedFieldName;
      }
      else {
        fieldName = targetPath + "." + escapedFieldName;
      }

      return true;
    }

    /// <summary>
    /// Resolves the member path of the object on which an extension field accessor is invoked.
    /// </summary>
    /// <param name="targetExpression">The target expression of the accessor.</param>
    /// <param name="targetPath">Empty string for the lambda parameter itself, otherwise the member path.</param>
    /// <returns>True if the target is the lambda parameter or a member path rooted at it.</returns>
    private static bool TryGetAccessorTargetPath(Expression targetExpression, out string targetPath) {
      targetPath = null;

      Expression cleaned = RemoveConvert(targetExpression);

      if (cleaned is ParameterExpression) {
        targetPath = string.Empty;
        return true;
      }

      MemberExpression memberExpression = cleaned as MemberExpression;
      if (IsMemberAccessOnParameter(memberExpression)) {
        targetPath = ExtractMemberPath(memberExpression);
        return true;
      }

      return false;
    }

    /// <summary>
    /// Removes implicit conversions into 'Span&lt;T&gt;' / 'ReadOnlySpan&lt;T&gt;'
    /// (emitted by newer compilers for 'array.Contains(value)' via 'MemoryExtensions').
    /// </summary>
    /// <param name="expression">The expression to normalize.</param>
    /// <returns>The underlying expression.</returns>
    private static Expression UnwrapSpanConversion(Expression expression) {
      Expression current = RemoveConvert(expression);

      MethodCallExpression methodCallExpression = current as MethodCallExpression;

      if (
        methodCallExpression != null &&
        methodCallExpression.Method.Name == "op_Implicit" &&
        methodCallExpression.Arguments.Count == 1 &&
        IsSpanType(methodCallExpression.Type)
      ) {
        return RemoveConvert(methodCallExpression.Arguments[0]);
      }

      return current;
    }

    /// <summary>
    /// Determines whether the given type is 'System.Span&lt;T&gt;' or 'System.ReadOnlySpan&lt;T&gt;'.
    /// </summary>
    /// <param name="type">The type to inspect.</param>
    /// <returns>True for span types.</returns>
    private static bool IsSpanType(Type type) {

      if (!type.IsGenericType || type.Namespace != "System") {
        return false;
      }

      return type.Name == "Span`1" || type.Name == "ReadOnlySpan`1";
    }

    /// <summary>
    /// Determines whether the given expression references any lambda parameter.
    /// </summary>
    /// <param name="expression">The expression to inspect.</param>
    /// <returns>True if a ParameterExpression is contained.</returns>
    private static bool ReferencesParameter(Expression expression) {

      if (expression == null) {
        return false;
      }

      ParameterReferenceFinder finder = new ParameterReferenceFinder();
      finder.Visit(expression);

      return finder.Found;
    }

    /// <summary>
    /// Detects whether an expression contains a ParameterExpression.
    /// </summary>
    private sealed class ParameterReferenceFinder : ExpressionVisitor {

      private readonly HashSet<ParameterExpression> _NestedLambdaParameters = new HashSet<ParameterExpression>();

      private bool _Found = false;

      /// <summary>
      /// True if a ParameterExpression (not declared by a nested lambda) was visited.
      /// </summary>
      public bool Found {
        get {
          return _Found;
        }
      }

      /// <summary>
      /// Registers the parameters of nested lambdas, which are not considered as outer parameter references.
      /// </summary>
      /// <typeparam name="T">The delegate type.</typeparam>
      /// <param name="node">The lambda node.</param>
      /// <returns>The visited node.</returns>
      protected override Expression VisitLambda<T>(Expression<T> node) {

        foreach (ParameterExpression nestedParameter in node.Parameters) {
          _NestedLambdaParameters.Add(nestedParameter);
        }

        return base.VisitLambda<T>(node);
      }

      /// <summary>
      /// Marks the occurrence of a parameter.
      /// </summary>
      /// <param name="node">The parameter node.</param>
      /// <returns>The unchanged node.</returns>
      protected override Expression VisitParameter(ParameterExpression node) {

        if (!_NestedLambdaParameters.Contains(node)) {
          _Found = true;
        }

        return node;
      }

    }
    /// <summary>
    /// Builds a predicate for a boolean member access like "x => x.IsActive".
    /// This is translated into "Field == true".
    /// </summary>
    /// <param name="memberExpression">The member expression.</param>
    /// <param name="expectedValue">The boolean value to compare against.</param>
    /// <returns>A FieldPredicate representing the boolean comparison.</returns>
    private static FieldPredicate BuildFieldPredicateFromBooleanMember(MemberExpression memberExpression, bool expectedValue) {
      string fieldName = ExtractMemberPath(memberExpression);
      FieldPredicate predicate = FieldPredicate.Equal(fieldName, expectedValue);
      return predicate;
    }

    /// <summary>
    /// Removes Convert/ConvertChecked unary wrappers from an expression.
    /// </summary>
    /// <param name="expression">The expression to normalize.</param>
    /// <returns>The underlying expression without pure conversion nodes.</returns>
    private static Expression RemoveConvert(Expression expression) {
      Expression current = expression;

      while (current is UnaryExpression) {
        UnaryExpression unaryExpression = (UnaryExpression)current;
        if (unaryExpression.NodeType == ExpressionType.Convert ||
            unaryExpression.NodeType == ExpressionType.ConvertChecked) {
          current = unaryExpression.Operand;
        }
        else {
          break;
        }
      }

      return current;
    }

    /// <summary>
    /// Determines whether the given member expression ultimately points to the lambda parameter
    /// (e.g. x.Property or x.Sub.Property).
    /// </summary>
    /// <param name="memberExpression">The member expression.</param>
    /// <returns>True if the access is rooted at a parameter expression.</returns>
    private static bool IsMemberAccessOnParameter(MemberExpression memberExpression) {
      if (memberExpression == null) {
        return false;
      }

      Expression current = memberExpression.Expression;

      while (current is MemberExpression) {
        MemberExpression innerMember = (MemberExpression)current;
        current = innerMember.Expression;
      }

      ParameterExpression parameterExpression = current as ParameterExpression;
      return parameterExpression != null;
    }

    /// <summary>
    /// Extracts a dot-separated member path from a member expression
    /// (e.g. "x.Address.City" becomes "Address.City").
    /// </summary>
    /// <param name="memberExpression">The member expression.</param>
    /// <returns>The extracted member path.</returns>
    private static string ExtractMemberPath(MemberExpression memberExpression) {
      List<string> parts = new List<string>();
      Expression current = memberExpression;

      while (current is MemberExpression) {
        MemberExpression currentMember = (MemberExpression)current;
        parts.Insert(0, currentMember.Member.Name);
        current = currentMember.Expression;
      }

      string path = string.Join(".", parts.ToArray());
      return path;
    }

    /// <summary>
    /// Evaluates an expression to an object value.
    /// Supports constants and arbitrary expressions via a small compiled lambda.
    /// </summary>
    /// <param name="expression">The expression to evaluate.</param>
    /// <returns>The evaluated value.</returns>
    private static object GetValueFromExpression(Expression expression) {

      if (expression is ConstantExpression constantExpression) {
        if (constantExpression != null) {
          return constantExpression.Value;
        }
      }

      Expression converted = Expression.Convert(expression, typeof(object));
      Expression<Func<object>> lambda = Expression.Lambda<Func<object>>(converted);
      Func<object> compiled = lambda.Compile();
      object value = compiled();
      return value;
    }

    /// <summary>
    /// Converts a collection value to an object[] array to be used with FieldOperators.In.
    /// </summary>
    /// <param name="collectionValue">The collection object.</param>
    /// <returns>An object[] containing the collection items.</returns>
    private static object ConvertToObjectArray(object collectionValue) {
      if (collectionValue == null) {
        return new object[0];
      }

      if (collectionValue is string) {
        object[] singleItemArray = new object[1];
        singleItemArray[0] = collectionValue;
        return singleItemArray;
      }

      IEnumerable enumerable = collectionValue as IEnumerable;
      if (enumerable == null) {
        object[] single = new object[1];
        single[0] = collectionValue;
        return single;
      }

      List<object> items = new List<object>();
      IEnumerator enumerator = enumerable.GetEnumerator();
      while (enumerator.MoveNext()) {
        items.Add(enumerator.Current);
      }

      object[] result = items.ToArray();
      return result;
    }

  }

}
