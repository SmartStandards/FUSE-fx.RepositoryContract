using System.Collections.Generic;
using System.Text;

namespace System.Data.Fuse {

  /// <summary>
  /// (from 'FUSE-fx.RepositoryContract')
  /// Helpers for the representation of extension field names within 'FieldPredicate.FieldName'.
  /// A dot within a field name is interpreted as NAVIGATION PATH separator ('Address.City').
  /// Extension field names which contain dots themselves (like 'Custom.Foo' or 'System.IterationPath')
  /// are therefore enclosed in brackets ('[Custom.Foo]') to be unambiguous.
  /// </summary>
  public static class ExtensionFieldName {

    private const char _OpeningBracket = '[';
    private const char _ClosingBracket = ']';
    private const char _PathSeparator = '.';

    /// <summary>
    /// Escapes the given extension field name by enclosing it in brackets,
    /// if it contains a dot and is not already escaped. Otherwise the name is returned unchanged.
    /// </summary>
    /// <param name="fieldName">The verbatim extension field name.</param>
    /// <returns>The name to be used as (segment of) 'FieldPredicate.FieldName'.</returns>
    public static string Escape(string fieldName) {

      if (string.IsNullOrEmpty(fieldName)) {
        return fieldName;
      }

      if (IsEscaped(fieldName)) {
        return fieldName;
      }

      if (fieldName.IndexOf(_PathSeparator) < 0) {
        return fieldName;
      }

      return _OpeningBracket + fieldName + _ClosingBracket;
    }

    /// <summary>
    /// Returns true, if the given name (or path segment) is enclosed in brackets.
    /// </summary>
    /// <param name="fieldName">The name or path segment to inspect.</param>
    /// <returns>True if the name is escaped.</returns>
    public static bool IsEscaped(string fieldName) {

      if (string.IsNullOrEmpty(fieldName) || fieldName.Length < 2) {
        return false;
      }

      bool startsWithBracket = fieldName[0] == _OpeningBracket;
      bool endsWithBracket = fieldName[fieldName.Length - 1] == _ClosingBracket;

      return startsWithBracket && endsWithBracket;
    }

    /// <summary>
    /// Removes the enclosing brackets from an escaped name (or path segment).
    /// Names which are not escaped are returned unchanged.
    /// </summary>
    /// <param name="fieldName">The name or path segment.</param>
    /// <returns>The verbatim name.</returns>
    public static string Unescape(string fieldName) {

      if (!IsEscaped(fieldName)) {
        return fieldName;
      }

      return fieldName.Substring(1, fieldName.Length - 2);
    }

    /// <summary>
    /// Splits a field path at all dots which are NOT enclosed in brackets.
    /// Escaped segments keep their brackets (use 'IsEscaped' / 'Unescape' to evaluate them).
    /// Example: 'Sub.[Custom.Foo]' -> 'Sub', '[Custom.Foo]'.
    /// </summary>
    /// <param name="fieldPath">The field path (FieldPredicate.FieldName).</param>
    /// <returns>The path segments.</returns>
    public static string[] SplitPath(string fieldPath) {

      if (fieldPath == null) {
        return new string[0];
      }

      List<string> segments = new List<string>();
      StringBuilder currentSegment = new StringBuilder();
      bool insideBrackets = false;

      for (int i = 0; i < fieldPath.Length; i++) {
        char c = fieldPath[i];

        if (c == _OpeningBracket && currentSegment.Length == 0 && !insideBrackets) {
          insideBrackets = true;
          currentSegment.Append(c);
        }
        else if (c == _ClosingBracket && insideBrackets) {
          insideBrackets = false;
          currentSegment.Append(c);
        }
        else if (c == _PathSeparator && !insideBrackets) {
          segments.Add(currentSegment.ToString());
          currentSegment.Clear();
        }
        else {
          currentSegment.Append(c);
        }

      }

      if (insideBrackets) {
        throw new ArgumentException("Unclosed bracket in field path '" + fieldPath + "'.", nameof(fieldPath));
      }

      segments.Add(currentSegment.ToString());

      return segments.ToArray();
    }

  }

}
