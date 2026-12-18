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

  internal static partial class ExpressionTreeMapper {

    /// <summary>
    /// Rebuilds a LINQ Expression&lt;Func&lt;TEntity,bool&gt;&gt; from a FUSE ExpressionTree.
    /// </summary>
    public static Expression<Func<TEntity, bool>> BuildLinqExpressionFromTree<TEntity>(ExpressionTree tree, bool matchStringsCaseInsensitive) {
      if (tree == null) {
        throw new ArgumentNullException("tree");
      }

      ParameterExpression param = Expression.Parameter(typeof(TEntity), "p");

      Expression body = BuildExpressionFromNode(tree, param, matchStringsCaseInsensitive);

      if (body == null) {
        body = Expression.Constant(true);
      }

      return Expression.Lambda<Func<TEntity, bool>>(body, param);
    }

    //=====================================================================
    //  Rebuild tree recursively
    //=====================================================================
    private static Expression BuildExpressionFromNode(ExpressionTree node, ParameterExpression param, bool matchStringsCaseInsensitive) {
      Expression baseExpression = null;

      List<Expression> elements = new List<Expression>();

      // Field predicates → atomic expressions
      if (node.Predicates != null) {
        for (int i = 0; i < node.Predicates.Count; i++) {
          FieldPredicate pred = node.Predicates[i];
          Expression expr = BuildPredicateExpression(pred, param, matchStringsCaseInsensitive);
          elements.Add(expr);
        }
      }

      // Sub-trees → recursive group expressions
      if (node.SubTree != null) {
        for (int i = 0; i < node.SubTree.Count; i++) {
          Expression sub = BuildExpressionFromNode(node.SubTree[i], param, matchStringsCaseInsensitive);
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
    private static Expression BuildPredicateExpression(FieldPredicate predicate, ParameterExpression param, bool matchStringsCaseInsensitive) {
      string fieldName = predicate.FieldName;

      Expression member = BuildMemberAccess(param, fieldName);
      Type memberType = member.Type;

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
    //  Member Access: "Address.City" → p.Address.City
    //=====================================================================
    private static Expression BuildMemberAccess(ParameterExpression param, string path) {
      string[] parts = path.Split('.');

      Expression current = param;

      for (int i = 0; i < parts.Length; i++) {
        PropertyInfo prop = current.Type.GetProperty(parts[i]);
        if (prop == null) {
          throw new InvalidOperationException(
              "Property not found: " + parts[i] + " on type " + current.Type.FullName
          );
        }

        current = Expression.Property(current, prop);
      }

      return current;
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
