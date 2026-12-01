using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace System.Data.Fuse.LinqSupport {

  /// <summary>
  /// (from 'FUSE-fx.RepositoryContract')
  /// Evaluates FieldPredicates against values of EXTENSION FIELDS (custom fields), whose type is not known
  /// at compile time (e.g. values provided by 'GetField&lt;object&gt;(name)' or a string indexer).
  /// The predicate value is converted into the runtime type of the field value, following the same rules
  /// as the FieldPredicate value serialization (numbers, dates, booleans, strings, arrays).
  /// A missing field (null) behaves like SQL NULL: only 'Equal null' (and 'NotEqual non-null') can match.
  /// Collection-valued fields support 'FieldOperators.Contains' with ELEMENT semantics.
  /// Unsupported operator/value combinations raise a NotSupportedException (they are never ignored silently).
  /// </summary>
  public static class ExtensionFieldEvaluator {

    private static readonly MethodInfo _EvaluateMethod = typeof(ExtensionFieldEvaluator).GetMethod(
      nameof(Evaluate), BindingFlags.Public | BindingFlags.Static
    );

    /// <summary>
    /// The MethodInfo of 'Evaluate' (to be used when building LINQ expressions).
    /// </summary>
    internal static MethodInfo EvaluateMethod {
      get {
        return _EvaluateMethod;
      }
    }

    /// <summary>
    /// Evaluates a single FieldPredicate against the given extension field value.
    /// </summary>
    /// <param name="fieldValue">The current value of the extension field (null if missing).</param>
    /// <param name="fieldOperator">The operator (see 'FieldOperators').</param>
    /// <param name="valueSerialized">The JSON-serialized predicate value ('FieldPredicate.ValueSerialized').</param>
    /// <param name="matchStringsCaseInsensitive">True to compare strings case-insensitive.</param>
    /// <returns>True if the value matches the predicate.</returns>
    public static bool Evaluate(object fieldValue, string fieldOperator, string valueSerialized, bool matchStringsCaseInsensitive) {

      object normalizedFieldValue = NormalizeValue(fieldValue);

      if (fieldOperator == FieldOperators.In) {
        string[] tokens = SplitJsonArray(valueSerialized);

        foreach (string token in tokens) {
          string comparand = ParseToken(token);
          if (EvaluateScalar(normalizedFieldValue, FieldOperators.Equal, comparand, matchStringsCaseInsensitive)) {
            return true;
          }
        }

        return false;
      }

      string predicateValue = ParseToken(valueSerialized);

      if (IsCollection(normalizedFieldValue)) {
        return EvaluateCollection((IEnumerable)normalizedFieldValue, fieldOperator, predicateValue, matchStringsCaseInsensitive);
      }

      return EvaluateScalar(normalizedFieldValue, fieldOperator, predicateValue, matchStringsCaseInsensitive);
    }

    /// <summary>
    /// Normalizes values which are provided by JSON extension data bags
    /// (Newtonsoft 'JValue'/'JArray', System.Text.Json 'JsonElement') into plain .NET values.
    /// </summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The normalized value.</returns>
    public static object NormalizeValue(object value) {

      if (value == null || value is DBNull) {
        return null;
      }

      Type valueType = value.GetType();
      string typeName = valueType.FullName;

      if (typeName == "Newtonsoft.Json.Linq.JValue") {
        PropertyInfo valueProperty = valueType.GetProperty("Value");
        return NormalizeValue(valueProperty.GetValue(value, null));
      }

      if (typeName == "Newtonsoft.Json.Linq.JArray") {
        List<object> items = new List<object>();

        foreach (object item in (IEnumerable)value) {
          items.Add(NormalizeValue(item));
        }

        return items.ToArray();
      }

#if NETCOREAPP
      if (value is System.Text.Json.JsonElement) {
        return NormalizeJsonElement((System.Text.Json.JsonElement)value);
      }
#endif

      return value;
    }

#if NETCOREAPP
    /// <summary>
    /// Converts a System.Text.Json JsonElement into a plain .NET value.
    /// </summary>
    /// <param name="element">The JsonElement.</param>
    /// <returns>The plain value.</returns>
    private static object NormalizeJsonElement(System.Text.Json.JsonElement element) {

      switch (element.ValueKind) {

        case System.Text.Json.JsonValueKind.String:
          return element.GetString();

        case System.Text.Json.JsonValueKind.Number:
          long longValue;
          if (element.TryGetInt64(out longValue)) {
            return longValue;
          }

          decimal decimalValue;
          if (element.TryGetDecimal(out decimalValue)) {
            return decimalValue;
          }

          return element.GetDouble();

        case System.Text.Json.JsonValueKind.True:
          return true;

        case System.Text.Json.JsonValueKind.False:
          return false;

        case System.Text.Json.JsonValueKind.Array:
          List<object> items = new List<object>();

          foreach (System.Text.Json.JsonElement item in element.EnumerateArray()) {
            items.Add(NormalizeJsonElement(item));
          }

          return items.ToArray();

        case System.Text.Json.JsonValueKind.Object:
          return element.GetRawText();

        default:
          return null;
      }

    }
#endif

    /// <summary>
    /// Evaluates a predicate against a collection-valued field.
    /// </summary>
    /// <param name="collection">The (normalized) collection value.</param>
    /// <param name="fieldOperator">The operator.</param>
    /// <param name="predicateValue">The parsed predicate value (raw string or null).</param>
    /// <param name="matchStringsCaseInsensitive">True to compare strings case-insensitive.</param>
    /// <returns>True if the collection matches.</returns>
    private static bool EvaluateCollection(IEnumerable collection, string fieldOperator, string predicateValue, bool matchStringsCaseInsensitive) {

      if (fieldOperator == FieldOperators.Contains) {

        foreach (object element in collection) {
          object normalizedElement = NormalizeValue(element);
          if (EvaluateScalar(normalizedElement, FieldOperators.Equal, predicateValue, matchStringsCaseInsensitive)) {
            return true;
          }
        }

        return false;
      }

      if (predicateValue == null) {

        if (fieldOperator == FieldOperators.Equal) {
          return false;
        }

        if (fieldOperator == FieldOperators.NotEqual) {
          return true;
        }
      }

      throw new NotSupportedException(
        "Operator '" + fieldOperator + "' is not supported for collection-valued extension fields (only '" + FieldOperators.Contains + "' with element semantics)."
      );
    }

    /// <summary>
    /// Evaluates a predicate against a scalar field value.
    /// </summary>
    /// <param name="fieldValue">The (normalized) field value.</param>
    /// <param name="fieldOperator">The operator.</param>
    /// <param name="predicateValue">The parsed predicate value (raw string or null).</param>
    /// <param name="matchStringsCaseInsensitive">True to compare strings case-insensitive.</param>
    /// <returns>True if the value matches.</returns>
    private static bool EvaluateScalar(object fieldValue, string fieldOperator, string predicateValue, bool matchStringsCaseInsensitive) {

      EnsureOperatorIsKnown(fieldOperator);

      if (fieldValue == null || predicateValue == null) {

        bool bothAreNull = fieldValue == null && predicateValue == null;

        if (fieldOperator == FieldOperators.Equal) {
          return bothAreNull;
        }

        if (fieldOperator == FieldOperators.NotEqual) {
          return !bothAreNull;
        }

        return false;
      }

      if (fieldValue is string || fieldValue is char) {
        string stringFieldValue = Convert.ToString(fieldValue, CultureInfo.InvariantCulture);
        return EvaluateString(stringFieldValue, fieldOperator, predicateValue, matchStringsCaseInsensitive);
      }

      if (fieldOperator == FieldOperators.StartsWith || fieldOperator == FieldOperators.EndsWith) {
        throw new NotSupportedException(
          "Operator '" + fieldOperator + "' is only supported for string-valued extension fields (value type: " + fieldValue.GetType().Name + ")."
        );
      }

      int comparisonResult;
      if (!TryCompare(fieldValue, predicateValue, out comparisonResult)) {
        // the predicate value cannot be converted into the type of the field value -> no match
        return fieldOperator == FieldOperators.NotEqual;
      }

      return ApplyComparisonResult(fieldOperator, comparisonResult);
    }

    /// <summary>
    /// Evaluates string operators.
    /// </summary>
    /// <param name="fieldValue">The string field value.</param>
    /// <param name="fieldOperator">The operator.</param>
    /// <param name="predicateValue">The predicate value.</param>
    /// <param name="matchStringsCaseInsensitive">True to compare case-insensitive.</param>
    /// <returns>True if the value matches.</returns>
    private static bool EvaluateString(string fieldValue, string fieldOperator, string predicateValue, bool matchStringsCaseInsensitive) {

      if (matchStringsCaseInsensitive) {
        fieldValue = fieldValue.ToLower();
        predicateValue = predicateValue.ToLower();
      }

      if (fieldOperator == FieldOperators.StartsWith) {
        return fieldValue.StartsWith(predicateValue, StringComparison.Ordinal);
      }

      if (fieldOperator == FieldOperators.EndsWith) {
        return fieldValue.EndsWith(predicateValue, StringComparison.Ordinal);
      }

      if (fieldOperator == FieldOperators.Contains) { // == GreaterOrEqual
        return fieldValue.IndexOf(predicateValue, StringComparison.Ordinal) >= 0;
      }

      if (fieldOperator == FieldOperators.SubstringOf) { // == LessOrEqual
        return predicateValue.IndexOf(fieldValue, StringComparison.Ordinal) >= 0;
      }

      int comparisonResult = string.CompareOrdinal(fieldValue, predicateValue);

      return ApplyComparisonResult(fieldOperator, comparisonResult);
    }

    /// <summary>
    /// Throws a NotSupportedException for unknown operators.
    /// </summary>
    /// <param name="fieldOperator">The operator to check.</param>
    private static void EnsureOperatorIsKnown(string fieldOperator) {

      if (
        fieldOperator == FieldOperators.Equal ||
        fieldOperator == FieldOperators.NotEqual ||
        fieldOperator == FieldOperators.Less ||
        fieldOperator == FieldOperators.LessOrEqual ||
        fieldOperator == FieldOperators.Greater ||
        fieldOperator == FieldOperators.GreaterOrEqual ||
        fieldOperator == FieldOperators.StartsWith ||
        fieldOperator == FieldOperators.EndsWith
      ) {
        return;
      }

      throw new NotSupportedException("Unsupported FieldOperator: " + fieldOperator);
    }

    /// <summary>
    /// Maps a comparison result (like IComparable.CompareTo) to the outcome of a comparison operator.
    /// </summary>
    /// <param name="fieldOperator">The operator.</param>
    /// <param name="comparisonResult">The comparison result (field value compared to predicate value).</param>
    /// <returns>True if the operator is satisfied.</returns>
    private static bool ApplyComparisonResult(string fieldOperator, int comparisonResult) {

      switch (fieldOperator) {

        case FieldOperators.Equal:
          return comparisonResult == 0;

        case FieldOperators.NotEqual:
          return comparisonResult != 0;

        case FieldOperators.Less:
          return comparisonResult < 0;

        case FieldOperators.LessOrEqual:
          return comparisonResult <= 0;

        case FieldOperators.Greater:
          return comparisonResult > 0;

        case FieldOperators.GreaterOrEqual:
          return comparisonResult >= 0;

        default:
          throw new NotSupportedException("Unsupported FieldOperator: " + fieldOperator);
      }

    }

    /// <summary>
    /// Compares a non-string field value with a predicate value, which is converted into the type of the field value.
    /// </summary>
    /// <param name="fieldValue">The field value (not null).</param>
    /// <param name="predicateValue">The raw predicate value (not null).</param>
    /// <param name="comparisonResult">The comparison result.</param>
    /// <returns>False if the predicate value cannot be converted.</returns>
    private static bool TryCompare(object fieldValue, string predicateValue, out int comparisonResult) {
      comparisonResult = 0;

      CultureInfo culture = CultureInfo.InvariantCulture;

      if (fieldValue is Enum) {
        long fieldNumber = Convert.ToInt64(fieldValue, culture);
        long predicateNumber;

        if (!long.TryParse(predicateValue, NumberStyles.Integer, culture, out predicateNumber)) {
          try {
            predicateNumber = Convert.ToInt64(Enum.Parse(fieldValue.GetType(), predicateValue, true), culture);
          }
          catch (ArgumentException) {
            return false;
          }
        }

        comparisonResult = fieldNumber.CompareTo(predicateNumber);
        return true;
      }

      if (fieldValue is float || fieldValue is double) {
        double predicateDouble;

        if (!double.TryParse(predicateValue, NumberStyles.Float, culture, out predicateDouble)) {
          return false;
        }

        comparisonResult = Convert.ToDouble(fieldValue, culture).CompareTo(predicateDouble);
        return true;
      }

      if (IsIntegralOrDecimal(fieldValue)) {
        decimal predicateDecimal;

        if (decimal.TryParse(predicateValue, NumberStyles.Float, culture, out predicateDecimal)) {
          comparisonResult = Convert.ToDecimal(fieldValue, culture).CompareTo(predicateDecimal);
          return true;
        }

        double predicateDouble;

        if (double.TryParse(predicateValue, NumberStyles.Float, culture, out predicateDouble)) {
          comparisonResult = Convert.ToDouble(fieldValue, culture).CompareTo(predicateDouble);
          return true;
        }

        return false;
      }

      if (fieldValue is bool) {
        bool predicateBool;

        if (!bool.TryParse(predicateValue, out predicateBool)) {
          return false;
        }

        comparisonResult = ((bool)fieldValue).CompareTo(predicateBool);
        return true;
      }

      if (fieldValue is DateTime) {
        DateTime predicateDate;

        if (!DateTime.TryParse(predicateValue, culture, DateTimeStyles.RoundtripKind, out predicateDate)) {
          return false;
        }

        comparisonResult = ((DateTime)fieldValue).CompareTo(predicateDate);
        return true;
      }

      if (fieldValue is DateTimeOffset) {
        DateTimeOffset predicateDateOffset;

        if (!DateTimeOffset.TryParse(predicateValue, culture, DateTimeStyles.RoundtripKind, out predicateDateOffset)) {
          return false;
        }

        comparisonResult = ((DateTimeOffset)fieldValue).CompareTo(predicateDateOffset);
        return true;
      }

      if (fieldValue is Guid) {
        Guid predicateGuid;

        if (!Guid.TryParse(predicateValue, out predicateGuid)) {
          return false;
        }

        comparisonResult = ((Guid)fieldValue).CompareTo(predicateGuid);
        return true;
      }

      if (fieldValue is TimeSpan) {
        TimeSpan predicateTimeSpan;

        if (!TimeSpan.TryParse(predicateValue, culture, out predicateTimeSpan)) {
          return false;
        }

        comparisonResult = ((TimeSpan)fieldValue).CompareTo(predicateTimeSpan);
        return true;
      }

      string fieldString = Convert.ToString(fieldValue, culture);
      comparisonResult = string.CompareOrdinal(fieldString, predicateValue);

      return true;
    }

    /// <summary>
    /// Determines whether the value is of an integral numeric type or decimal.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>True for integral numbers and decimals.</returns>
    private static bool IsIntegralOrDecimal(object value) {
      return (
        value is byte || value is sbyte ||
        value is short || value is ushort ||
        value is int || value is uint ||
        value is long || value is ulong ||
        value is decimal
      );
    }

    /// <summary>
    /// Determines whether the value is a collection (but not a string).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>True for non-string enumerables.</returns>
    private static bool IsCollection(object value) {

      if (value == null || value is string) {
        return false;
      }

      return value is IEnumerable;
    }

    /// <summary>
    /// Parses a single JSON token into its raw string representation:
    /// null for JSON null, the unescaped content for JSON strings, the raw text otherwise (numbers, booleans).
    /// </summary>
    /// <param name="token">The JSON token.</param>
    /// <returns>The raw value or null.</returns>
    private static string ParseToken(string token) {

      if (token == null) {
        return null;
      }

      string trimmed = token.Trim();

      if (trimmed.Length == 0 || trimmed == "null") {
        return null;
      }

      if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"') {
#if NETCOREAPP
        return System.Text.Json.JsonSerializer.Deserialize<string>(trimmed);
#else
        return (string)FieldPredicate.DeserializeValueForNetFramework(trimmed, typeof(string));
#endif
      }

      return trimmed;
    }

    /// <summary>
    /// Splits a flat JSON array into its element tokens (a non-array value is treated as single element).
    /// </summary>
    /// <param name="json">The JSON array.</param>
    /// <returns>The element tokens.</returns>
    private static string[] SplitJsonArray(string json) {

      if (json == null) {
        return new string[0];
      }

      string trimmed = json.Trim();

      if (trimmed.Length == 0 || trimmed == "null") {
        return new string[0];
      }

      if (trimmed[0] != '[' || trimmed[trimmed.Length - 1] != ']') {
        return new string[] { trimmed };
      }

      List<string> tokens = new List<string>();
      StringBuilder currentToken = new StringBuilder();
      bool insideString = false;
      bool escapeNext = false;
      int depth = 0;

      for (int i = 1; i < trimmed.Length - 1; i++) {
        char c = trimmed[i];

        if (insideString) {
          currentToken.Append(c);

          if (escapeNext) {
            escapeNext = false;
          }
          else if (c == '\\') {
            escapeNext = true;
          }
          else if (c == '"') {
            insideString = false;
          }

          continue;
        }

        if (c == '"') {
          insideString = true;
          currentToken.Append(c);
        }
        else if (c == '[' || c == '{') {
          depth++;
          currentToken.Append(c);
        }
        else if (c == ']' || c == '}') {
          depth--;
          currentToken.Append(c);
        }
        else if (c == ',' && depth == 0) {
          tokens.Add(currentToken.ToString().Trim());
          currentToken.Clear();
        }
        else {
          currentToken.Append(c);
        }

      }

      string lastToken = currentToken.ToString().Trim();

      if (lastToken.Length > 0 || tokens.Count > 0) {
        tokens.Add(lastToken);
      }

      return tokens.ToArray();
    }

  }

}