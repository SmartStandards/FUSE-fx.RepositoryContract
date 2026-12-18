using System.Reflection;

namespace System.Data.Fuse.LinqSupport {

  /// <summary>
  /// Value-based comparison of byte arrays (e.g. 'RowVersion'/'timestamp' fields).
  /// These methods are attached as 'Method' to the BinaryExpressions built by the
  /// ExpressionTreeMapper: LINQ-to-Objects calls them, while EF / EF Core ignore
  /// the method and translate the node directly to SQL (e.g. [RowVersion] > @p),
  /// which compares binary values byte by byte as well.
  /// </summary>
  internal static class ByteArrayComparison {

    internal static readonly MethodInfo EqualMethod = typeof(ByteArrayComparison).GetMethod(nameof(AreEqual));
    internal static readonly MethodInfo NotEqualMethod = typeof(ByteArrayComparison).GetMethod(nameof(AreNotEqual));
    internal static readonly MethodInfo GreaterMethod = typeof(ByteArrayComparison).GetMethod(nameof(IsGreater));
    internal static readonly MethodInfo GreaterOrEqualMethod = typeof(ByteArrayComparison).GetMethod(nameof(IsGreaterOrEqual));
    internal static readonly MethodInfo LessMethod = typeof(ByteArrayComparison).GetMethod(nameof(IsLess));
    internal static readonly MethodInfo LessOrEqualMethod = typeof(ByteArrayComparison).GetMethod(nameof(IsLessOrEqual));

    /// <summary>
    /// Lexicographic comparison (unsigned, byte by byte) - same semantics as SQL binary comparison
    /// and equivalent to a numeric comparison of big-endian encoded values with equal length.
    /// </summary>
    public static int Compare(byte[] a, byte[] b) {
      int n = Math.Min(a.Length, b.Length);
      for (int i = 0; i < n; i++) {
        if (a[i] != b[i]) {
          return a[i] < b[i] ? -1 : 1;
        }
      }
      return a.Length.CompareTo(b.Length);
    }

    public static bool AreEqual(byte[] a, byte[] b) {
      if (a == null || b == null) return a == null && b == null;
      return Compare(a, b) == 0;
    }

    public static bool AreNotEqual(byte[] a, byte[] b) {
      return !AreEqual(a, b);
    }

    // ordering comparisons against null never match (like SQL)

    public static bool IsGreater(byte[] a, byte[] b) {
      return a != null && b != null && Compare(a, b) > 0;
    }

    public static bool IsGreaterOrEqual(byte[] a, byte[] b) {
      return a != null && b != null && Compare(a, b) >= 0;
    }

    public static bool IsLess(byte[] a, byte[] b) {
      return a != null && b != null && Compare(a, b) < 0;
    }

    public static bool IsLessOrEqual(byte[] a, byte[] b) {
      return a != null && b != null && Compare(a, b) <= 0;
    }

    /// <summary>
    /// Converts a numeric rowversion (as exposed e.g. via 'ulong' or 'long')
    /// into its 8-byte big-endian binary representation (as stored by SQL Server).
    /// </summary>
    public static byte[] FromUInt64(ulong value) {
      byte[] result = new byte[8];
      for (int i = 7; i >= 0; i--) {
        result[i] = (byte)(value & 0xFF);
        value >>= 8;
      }
      return result;
    }

  }

}
