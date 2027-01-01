using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
#if !NETCOREAPP
using System.Globalization;
#endif

namespace System.Data.Fuse.LinqSupport {

  public static partial class ExpressionTreeMapper {

    /// <summary>
    /// Rebuilds a LINQ Expression&lt;Func&lt;TEntity,bool&gt;&gt; from a FUSE ExpressionTree.
    /// </summary>
    public static Expression<Func<TEntity, bool>> BuildLinqExpressionFromTree<TEntity>(ExpressionTree tree, bool matchStringsCaseInsensitive) {
      if (tree == null) {
        throw new ArgumentNullException("tree");
      }

      ParameterExpression param = Expression.Parameter(typeof(TEntity), "p");

      Expression body = BuildExpressionFromNode(tree, param, matchStringsCaseInsensitive, null);

      if (body == null) {
        body = Expression.Constant(true);
      }

      return Expression.Lambda<Func<TEntity, bool>>(body, param);
    }

    /// <summary>
    /// Builds the canonical FUSE predicate using a caller-supplied typed field accessor.
    /// Intended for schema-driven repositories whose records are not CLR entity instances.
    /// The accessor must return the actual declared field type (including nullable value types)
    /// and validate schema visibility. Grouping and operators remain owned by FUSE.
    /// </summary>
    public static Expression<Func<TRecord, bool>> BuildLinqExpressionFromTree<TRecord>(
      ExpressionTree tree, bool matchStringsCaseInsensitive,
      Func<ParameterExpression, string, Expression> fieldAccess
    ) {
      if (tree == null) { throw new ArgumentNullException(nameof(tree)); }
      if (fieldAccess == null) { throw new ArgumentNullException(nameof(fieldAccess)); }
      ParameterExpression parameter = Expression.Parameter(typeof(TRecord), "record");
      Expression body = BuildExpressionFromNode(tree, parameter, matchStringsCaseInsensitive, fieldAccess);
      return Expression.Lambda<Func<TRecord, bool>>(body, parameter);
    }

    //=====================================================================
    //  Rebuild tree recursively
    //=====================================================================
    private static Expression BuildExpressionFromNode(ExpressionTree node, ParameterExpression param, bool matchStringsCaseInsensitive, Func<ParameterExpression, string, Expression> fieldAccess) {
      Expression baseExpression = null;

      List<Expression> elements = new List<Expression>();

      // Field predicates → atomic expressions
      if (node.Predicates != null) {
        for (int i = 0; i < node.Predicates.Count; i++) {
          FieldPredicate pred = node.Predicates[i];
          Expression expr = BuildPredicateExpression(pred, param, matchStringsCaseInsensitive, fieldAccess);
          elements.Add(expr);
        }
      }

      // Sub-trees → recursive group expressions
      if (node.SubTree != null) {
        for (int i = 0; i < node.SubTree.Count; i++) {
          Expression sub = BuildExpressionFromNode(node.SubTree[i], param, matchStringsCaseInsensitive, fieldAccess);
          elements.Add(sub);
        }
      }

      // No content → return TRUE
      if (elements.Count == 0) {
        baseExpression = Expression.Constant(true);
      } else {
        baseExpression = elements[0];

        for (int i = 1; i < elements.Count; i++) {
          if (node.MatchAll) {
            baseExpression = Expression.AndAlso(baseExpression, elements[i]);
          } else {
            baseExpression = Expression.OrElse(baseExpression, elements[i]);
          }
        }
      }

      // Apply negation
      if (node.Negate) {
        baseExpression = Expression.Not(baseExpression);
      }

      return baseExpression;
    }

    private static MethodInfo _StringToLowerMethod = typeof(string).GetMethod(nameof(string.ToLower), new Type[] { });

    //=====================================================================
    // Build one predicate: FieldOperators.* + IN + string ops
    //=====================================================================
    private static Expression BuildPredicateExpression(FieldPredicate predicate, ParameterExpression param, bool matchStringsCaseInsensitive, Func<ParameterExpression, string, Expression> fieldAccess) {
      string fieldName = predicate.FieldName;

      bool isExtensionField = false;
      Expression member;
      if (fieldAccess == null) {
        member = BuildFieldAccess(param, fieldName, out isExtensionField);
      } else {
        member = fieldAccess(param, fieldName);
      }

      if (isExtensionField) {
        return BuildExtensionFieldPredicate(member, predicate, matchStringsCaseInsensitive);
      }

      Type memberType = member.Type;

      // element membership for collection-typed fields (FieldOperators.Contains has the same value as GreaterOrEqual);
      // only applied if the legacy 'GreaterOrEqual' interpretation is impossible for the type (backward compatibility);
      // byte[] (e.g. 'RowVersion') is excluded, because it has a dedicated value-based comparison (see 'BuildByteArrayComparison')
      if (predicate.Operator == FieldOperators.Contains && memberType != typeof(byte[]) && !SupportsGreaterOrEqual(memberType)) {
        Type collectionElementType = GetCollectionElementType(memberType);
        if (collectionElementType != null) {
          return BuildCollectionContains(member, collectionElementType, predicate.ValueSerialized, matchStringsCaseInsensitive);
        }
      }

      if (matchStringsCaseInsensitive && memberType == typeof(string)) {
        member = BuildNullSafeToLowerExpression(member);
      }

      if (predicate.Operator == FieldOperators.In) {
        Type elementType = Nullable.GetUnderlyingType(memberType) ?? memberType;
        object[] inValues = DeserializeAsObjectArray(predicate.ValueSerialized, elementType);
        return BuildInOperator(member, inValues, matchStringsCaseInsensitive);
      }

      Type nullableMemberType = Nullable.GetUnderlyingType(memberType);
      Type targetType = nullableMemberType ?? memberType;
      bool useNullConstant = nullableMemberType != null
          && (string.IsNullOrEmpty(predicate.ValueSerialized) || predicate.ValueSerialized == "null");
      object constantValue;
      if (useNullConstant) {
        constantValue = null;
      } else if (targetType == typeof(byte[])) {
        constantValue = DeserializeByteArray(predicate.ValueSerialized);
      } else {
        constantValue = DeserializeScalar(predicate.ValueSerialized, targetType);
      }
      Expression constExpr = constantValue == null
          ? Expression.Constant(null, memberType)
          : Expression.Constant(constantValue);

      if (matchStringsCaseInsensitive && constExpr.Type == typeof(string)) {
        constExpr = BuildNullSafeToLowerExpression(constExpr);
      }

      if (memberType == typeof(byte[])) {
        return BuildByteArrayComparison(predicate.Operator, member, constExpr);
      }

      switch (predicate.Operator) {
        case FieldOperators.Equal:
          return Expression.Equal(member, Expression.Convert(constExpr, memberType));

        case FieldOperators.NotEqual:
          return Expression.NotEqual(member, Expression.Convert(constExpr, memberType));

        case FieldOperators.Greater:
          return Expression.GreaterThan(member, Expression.Convert(constExpr, memberType));

        case FieldOperators.GreaterOrEqual: // + FieldOperators.Contains
          if (memberType == typeof(string)) {
            return BuildStringCall(member, "Contains", constExpr);
          }
          return Expression.GreaterThanOrEqual(member, Expression.Convert(constExpr, memberType));

        case FieldOperators.Less:
          return Expression.LessThan(member, Expression.Convert(constExpr, memberType));

        case FieldOperators.LessOrEqual: //TODO_Krn: SubstringOf ?
          return Expression.LessThanOrEqual(member, Expression.Convert(constExpr, memberType));

        case FieldOperators.StartsWith:
          return BuildStringCall(member, "StartsWith", constExpr);

        case FieldOperators.EndsWith:
          return BuildStringCall(member, "EndsWith", constExpr);

        default:
          throw new NotSupportedException("Unsupported FieldOperator: " + predicate.Operator.ToString());
      }
    }

#if NETCOREAPP
    private static object DeserializeScalar(string valueSerialized, Type type) {
      if (string.IsNullOrEmpty(valueSerialized) || valueSerialized == "null") {
        return type.IsValueType ? Activator.CreateInstance(type) : null;
      }
      return System.Text.Json.JsonSerializer.Deserialize(valueSerialized, type);
    }

    private static object[] DeserializeAsObjectArray(string valueSerialized, Type elementType) {
      if (string.IsNullOrEmpty(valueSerialized) || valueSerialized == "null") {
        return new object[0];
      }
      Array typedArray = (Array)System.Text.Json.JsonSerializer.Deserialize(valueSerialized, elementType.MakeArrayType());
      object[] result = new object[typedArray.Length];
      for (int i = 0; i < typedArray.Length; i++) {
        result[i] = typedArray.GetValue(i);
      }
      return result;
    }
#else
    private static object DeserializeScalar(string valueSerialized, Type type) {
      return FieldPredicate.DeserializeValueForNetFramework(valueSerialized, type);
    }

    private static object[] DeserializeAsObjectArray(string valueSerialized, Type elementType) {
      return FieldPredicate.DeserializeArrayForNetFramework(valueSerialized, elementType);
    }
#endif

    /// <summary>
    /// Deserializes the value for a byte[] field (e.g. 'RowVersion').
    /// Beside the regular (base64-string) representation, a plain JSON number is accepted
    /// and interpreted as numeric rowversion (8 bytes, big-endian like SQL Server 'rowversion').
    /// </summary>
    private static byte[] DeserializeByteArray(string valueSerialized) {
      if (string.IsNullOrEmpty(valueSerialized) || valueSerialized == "null") {
        return null;
      }
      string trimmed = valueSerialized.Trim();
      if (trimmed.Length > 0 && char.IsDigit(trimmed[0])) {
        ulong numericValue = ulong.Parse(trimmed, System.Globalization.CultureInfo.InvariantCulture);
        return ByteArrayComparison.FromUInt64(numericValue);
      }
      return (byte[])DeserializeScalar(trimmed, typeof(byte[]));
    }

    //=====================================================================
    //  byte[] (e.g. 'RowVersion'): value-based comparison
    //=====================================================================
    private static Expression BuildByteArrayComparison(string @operator, Expression member, Expression constExpr) {
      // The method is used for LINQ-to-Objects, EF/EF Core translate the node type to SQL directly
      switch (@operator) {
        case FieldOperators.Equal:
          return Expression.Equal(member, constExpr, false, ByteArrayComparison.EqualMethod);
        case FieldOperators.NotEqual:
          return Expression.NotEqual(member, constExpr, false, ByteArrayComparison.NotEqualMethod);
        case FieldOperators.Greater:
          return Expression.GreaterThan(member, constExpr, false, ByteArrayComparison.GreaterMethod);
        case FieldOperators.GreaterOrEqual:
          return Expression.GreaterThanOrEqual(member, constExpr, false, ByteArrayComparison.GreaterOrEqualMethod);
        case FieldOperators.Less:
          return Expression.LessThan(member, constExpr, false, ByteArrayComparison.LessMethod);
        case FieldOperators.LessOrEqual:
          return Expression.LessThanOrEqual(member, constExpr, false, ByteArrayComparison.LessOrEqualMethod);
        default:
          throw new NotSupportedException(
            "FieldOperator '" + @operator + "' is not supported for byte[] member " + member.ToString()
          );
      }
    }

    private static Expression BuildNullSafeToLowerExpression(Expression expression) {
      return Expression.Condition(
          Expression.Equal(expression, Expression.Constant(null, typeof(string))),
          Expression.Constant(null, typeof(string)),
          Expression.Call(expression, _StringToLowerMethod)
      );
    }

    //=====================================================================
    //  Field Access: "Address.City" → p.Address.City
    //                "[Custom.Foo]" → p.GetField<object>("Custom.Foo") / p["Custom.Foo"]
    //=====================================================================

    /// <summary>
    /// Builds the access expression for a field path. Path segments are resolved as properties (navigation).
    /// A segment enclosed in brackets (see 'ExtensionFieldName') addresses an extension field.
    /// As fallback for hand-written trees, a segment which is not a property is resolved
    /// (together with all following segments) as extension field, if the type provides an accessor
    /// ('GetField&lt;TValue&gt;(string[, TValue])' or 'this[string]').
    /// </summary>
    /// <param name="param">The lambda parameter.</param>
    /// <param name="path">The field path (FieldPredicate.FieldName).</param>
    /// <param name="isExtensionField">True if the path ends in an extension field access (typed as object).</param>
    /// <returns>The access expression.</returns>
    private static Expression BuildFieldAccess(ParameterExpression param, string path, out bool isExtensionField) {
      isExtensionField = false;

      string[] segments;

      try {
        segments = ExtensionFieldName.SplitPath(path);
      }
      catch (ArgumentException ex) {
        // earlier versions reported any unresolvable path as 'Property not found' (InvalidOperationException)
        throw new InvalidOperationException("Property not found: " + path + " on type " + param.Type.FullName, ex);
      }

      Expression current = param;

      for (int i = 0; i < segments.Length; i++) {
        string segment = segments[i];
        bool segmentIsEscaped = ExtensionFieldName.IsEscaped(segment);

        if (!segmentIsEscaped) {
          PropertyInfo prop = current.Type.GetProperty(segment);
          if (prop != null) {
            // identical to earlier versions (including their failure for indexed properties)
            current = Expression.Property(current, prop);
            continue;
          }
        }

        string extensionFieldName;

        if (segmentIsEscaped) {

          if (i < segments.Length - 1) {
            // InvalidOperationException: same exception type as earlier versions for unresolvable paths
            throw new InvalidOperationException(
              "Navigation below the extension field '" + segment + "' is not supported (field path '" + path + "')."
            );
          }

          extensionFieldName = ExtensionFieldName.Unescape(segment);
        }
        else {
          extensionFieldName = string.Join(".", segments, i, segments.Length - i);
        }

        Expression extensionFieldAccess = TryBuildExtensionFieldAccess(current, extensionFieldName);

        if (extensionFieldAccess == null) {

          if (segmentIsEscaped) {
            // InvalidOperationException: same exception type as earlier versions for unresolvable paths
            throw new InvalidOperationException(
              "Extension field '" + extensionFieldName + "' cannot be evaluated: type " + current.Type.FullName +
              " provides no extension field accessor ('GetField<TValue>(string)' or 'this[string]')."
            );
          }

          throw new InvalidOperationException(
              "Property not found: " + segment + " on type " + current.Type.FullName
          );
        }

        isExtensionField = true;

        // a missing navigation target (null) behaves like a missing extension field (null)
        if (current != param && !current.Type.IsValueType) {
          return Expression.Condition(
            Expression.Equal(current, Expression.Constant(null, current.Type)),
            Expression.Constant(null, extensionFieldAccess.Type),
            extensionFieldAccess
          );
        }

        return extensionFieldAccess;
      }

      return current;
    }

    /// <summary>
    /// Builds an access to an extension field via the accessor convention of the given target type:
    /// 'GetField&lt;object&gt;(name[, null])' (preferred) or the string indexer 'this[name]'.
    /// The accessor lookup is cached per type (see 'ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor').
    /// </summary>
    /// <param name="target">The expression of the entity (or navigated object) providing the extension field.</param>
    /// <param name="extensionFieldName">The verbatim extension field name.</param>
    /// <returns>The access expression (typed as object) or null if the type provides no accessor.</returns>
    private static Expression TryBuildExtensionFieldAccess(Expression target, string extensionFieldName) {

      MethodInfo getFieldMethod;
      PropertyInfo indexerProperty;

      if (!ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor(target.Type, out getFieldMethod, out indexerProperty)) {
        return null;
      }

      Expression nameConstant = Expression.Constant(extensionFieldName, typeof(string));

      if (getFieldMethod != null) {

        if (getFieldMethod.GetParameters().Length == 1) {
          return Expression.Call(target, getFieldMethod, nameConstant);
        }

        return Expression.Call(target, getFieldMethod, nameConstant, Expression.Constant(null, typeof(object)));
      }

      Expression indexerAccess = Expression.Property(target, indexerProperty, nameConstant);

      if (indexerAccess.Type != typeof(object)) {
        indexerAccess = Expression.Convert(indexerAccess, typeof(object));
      }

      return indexerAccess;
    }

    /// <summary>
    /// Builds the evaluation of a predicate against an extension field value (typed as object),
    /// delegating the type-aware comparison to 'ExtensionFieldEvaluator.Evaluate'.
    /// </summary>
    /// <param name="extensionFieldAccess">The extension field access expression.</param>
    /// <param name="predicate">The predicate.</param>
    /// <param name="matchStringsCaseInsensitive">True to compare strings case-insensitive.</param>
    /// <returns>The boolean evaluation expression.</returns>
    private static Expression BuildExtensionFieldPredicate(Expression extensionFieldAccess, FieldPredicate predicate, bool matchStringsCaseInsensitive) {
      Expression valueAsObject = extensionFieldAccess;

      if (valueAsObject.Type != typeof(object)) {
        valueAsObject = Expression.Convert(valueAsObject, typeof(object));
      }

      return Expression.Call(
        ExtensionFieldEvaluator.EvaluateMethod,
        valueAsObject,
        Expression.Constant(predicate.Operator, typeof(string)),
        Expression.Constant(predicate.ValueSerialized, typeof(string)),
        Expression.Constant(matchStringsCaseInsensitive)
      );
    }

    //=====================================================================
    //  Collection membership: x.Tags contains "a"
    //=====================================================================

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> _SupportsGreaterOrEqualCache = (
      new System.Collections.Concurrent.ConcurrentDictionary<Type, bool>()
    );

    /// <summary>
    /// Determines whether 'Expression.GreaterThanOrEqual' can be applied to the given type
    /// (which is how earlier versions interpreted 'FieldOperators.Contains' for non-string types).
    /// The result is cached per type, because the probe is based on an exception.
    /// </summary>
    /// <param name="type">The member type.</param>
    /// <returns>True if the legacy interpretation is applicable.</returns>
    private static bool SupportsGreaterOrEqual(Type type) {
      return _SupportsGreaterOrEqualCache.GetOrAdd(type, ProbeGreaterOrEqual);
    }

    /// <summary>
    /// Uncached probe for 'SupportsGreaterOrEqual'.
    /// </summary>
    /// <param name="type">The member type.</param>
    /// <returns>True if 'Expression.GreaterThanOrEqual' can be built for the type.</returns>
    private static bool ProbeGreaterOrEqual(Type type) {

      try {
        ParameterExpression probe = Expression.Parameter(type, "probe");
        Expression.GreaterThanOrEqual(probe, probe);
        return true;
      }
      catch (InvalidOperationException) {
        return false;
      }

    }

    /// <summary>
    /// Returns the element type of a collection type (arrays and IEnumerable&lt;T&gt; implementations),
    /// or null for non-collection types and strings.
    /// </summary>
    /// <param name="type">The type to inspect.</param>
    /// <returns>The element type or null.</returns>
    private static Type GetCollectionElementType(Type type) {

      if (type == typeof(string)) {
        return null;
      }

      if (type.IsArray) {
        return type.GetElementType();
      }

      if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)) {
        return type.GetGenericArguments()[0];
      }

      foreach (Type implementedInterface in type.GetInterfaces()) {
        if (implementedInterface.IsGenericType && implementedInterface.GetGenericTypeDefinition() == typeof(IEnumerable<>)) {
          return implementedInterface.GetGenericArguments()[0];
        }
      }

      return null;
    }

    /// <summary>
    /// Builds a null-safe 'Enumerable.Contains(member, value)' expression (element semantics).
    /// </summary>
    /// <param name="member">The collection-typed member.</param>
    /// <param name="elementType">The element type of the collection.</param>
    /// <param name="valueSerialized">The serialized element value.</param>
    /// <param name="matchStringsCaseInsensitive">True to compare string elements case-insensitive.</param>
    /// <returns>The boolean expression.</returns>
    private static Expression BuildCollectionContains(Expression member, Type elementType, string valueSerialized, bool matchStringsCaseInsensitive) {

      object elementValue = DeserializeScalar(valueSerialized, elementType);
      Expression elementConstant = Expression.Constant(elementValue, elementType);

      Type enumerableType = typeof(IEnumerable<>).MakeGenericType(elementType);
      Expression source = Expression.Convert(member, enumerableType);

      Expression containsCall;

      if (matchStringsCaseInsensitive && elementType == typeof(string)) {
        MethodInfo containsWithComparer = typeof(Enumerable).GetMethods()
          .Where((m) => m.Name == "Contains" && m.GetParameters().Length == 3)
          .First()
          .MakeGenericMethod(elementType);

        containsCall = Expression.Call(
          null, containsWithComparer, source, elementConstant,
          Expression.Constant(StringComparer.OrdinalIgnoreCase, typeof(IEqualityComparer<string>))
        );
      }
      else {
        MethodInfo containsMethod = typeof(Enumerable).GetMethods()
          .Where((m) => m.Name == "Contains" && m.GetParameters().Length == 2)
          .First()
          .MakeGenericMethod(elementType);

        containsCall = Expression.Call(null, containsMethod, source, elementConstant);
      }

      if (member.Type.IsValueType) {
        return containsCall;
      }

      return Expression.AndAlso(
        Expression.NotEqual(member, Expression.Constant(null, member.Type)),
        containsCall
      );
    }

    //=====================================================================
    //  String methods
    //=====================================================================
    private static Expression BuildStringCall(Expression member, string method, Expression constatExpression) {
      if (member.Type != typeof(string)) {
        throw new InvalidOperationException(
            "String operator '" + method + "' used on non-string member " + member.ToString()
        );
      }

      MethodInfo mi = typeof(string).GetMethod(method, new Type[] { typeof(string) });

      return Expression.Call(member, mi, constatExpression);
    }

    //=====================================================================
    //  IN operator →   array.Contains(member)
    //=====================================================================
    private static Expression BuildInOperator(
      Expression member, object arrayOfValues, bool transformElementsToLowerCase
    ) {
      object[] array = arrayOfValues as object[];

      if (array == null) {
        throw new InvalidOperationException("IN operator expects an object[] array.");
      }

      MethodInfo containsMethod =
          typeof(Enumerable).GetMethods()
          .Where(m => m.Name == "Contains" && m.GetParameters().Length == 2)
          .First()
          .MakeGenericMethod(member.Type);

      // Create a properly typed array using reflection
      Array typedArray = Array.CreateInstance(member.Type, array.Length);

      for (int i = 0; i < array.Length; i++) {
        object element = Convert.ChangeType(array[i], member.Type);
        if (element is string && transformElementsToLowerCase) {
          element = ((string)element).ToLower();
        }
        typedArray.SetValue(element, i);
      }

      //TODO_Krn: Review
      // array.Select(x => Convert.ChangeType(x, member.Type)).ToArray() => das ChangeType reicht nicht,
      // der innere Typ des resultierenden Arrays wäre object, muss aber auch member.Type sein,
      // damit die Contains-Methode funktioniert.
      // Deshalb wird hier ein Array mit dem richtigen Typ erstellt und befüllt, gehts besser?
      Expression convertedArray = Expression.Constant(
        typedArray,
        typeof(IEnumerable<>).MakeGenericType(member.Type)
      );

      return Expression.Call(null, containsMethod, convertedArray, member);
    }

  }

}
