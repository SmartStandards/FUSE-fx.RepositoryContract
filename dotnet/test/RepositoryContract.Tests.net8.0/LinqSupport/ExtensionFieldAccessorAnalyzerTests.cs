using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Data.Fuse.LinqSupport.ExtensionFieldTesting;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;

namespace System.Data.Fuse.LinqSupport.ExtensionFieldTesting {

  /// <summary>
  /// Accessors used exclusively by the cache tests (so that no other test has analyzed them before).
  /// </summary>
  public static class CacheProbeExtensions {

    public static string GetCacheProbe(this TestWorkItem extendee) {
      return extendee.GetField<string>("CacheProbe");
    }

    public static string GetRejectedCacheProbe(this TestWorkItem extendee) {
      return extendee.GetField<string>("CacheProbe").Trim();
    }

  }

  /// <summary>
  /// Entity used exclusively by the instance accessor cache tests (provides 'GetField').
  /// </summary>
  public class InstanceAccessorProbeEntity {

    public TValue GetField<TValue>(string fieldName) {
      return default(TValue);
    }

  }

  /// <summary>
  /// Entity used exclusively by the instance accessor cache tests (no accessor at all).
  /// </summary>
  public class PlainAccessorProbeEntity {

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
  /// Entity whose 'GetField' violates the convention (constrained type parameter) but which offers a string indexer:
  /// the lookup must robustly skip 'GetField' and fall back to the indexer.
  /// </summary>
  public class ConstrainedGetFieldProbeEntity {

    public TValue GetField<TValue>(string fieldName) where TValue : struct {
      return default(TValue);
    }

    public object this[string fieldName] {
      get {
        return null;
      }
    }

  }

}

namespace System.Data.Fuse.LinqSupport {

  /// <summary>
  /// Tests for 'ExtensionFieldAccessorAnalyzer': recognition of convenience accessors by their IL body,
  /// robustness against compiler-specific IL shapes (hand-written Debug/Release IL) and caching.
  /// </summary>
  [TestClass]
  public class ExtensionFieldAccessorAnalyzerTests {

    // token values used by the hand-written IL (resolved by the injected resolvers)
    private const int _StringToken = 0x70000001;
    private const int _MethodToken = 0x0A000001;
    private const int _TypeToken = 0x01000001;

    // --------------------------------------------------------------------
    // Helpers
    // --------------------------------------------------------------------

    /// <summary>
    /// Returns the static accessor method with the given name.
    /// </summary>
    private static MethodInfo GetAccessor(Type declaringType, string name) {

      MethodInfo method = declaringType.GetMethod(name, BindingFlags.Public | BindingFlags.Static);

      Assert.IsNotNull(method, name);

      return method;
    }

    /// <summary>
    /// Resolves a field name via the (cached) public entry point of the analyzer.
    /// </summary>
    private static string ResolveFieldName(string accessorName) {

      string fieldName;
      string rejectionReason;
      bool isAccessor = ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(
        GetAccessor(typeof(TestWorkItemExtensions), accessorName), out fieldName, out rejectionReason
      );

      if (!isAccessor) {
        Assert.IsNull(fieldName);
        Assert.IsFalse(string.IsNullOrEmpty(rejectionReason), "a rejection must always carry a reason");
        return null;
      }

      Assert.IsNull(rejectionReason);

      return fieldName;
    }

    /// <summary>
    /// Matches hand-written IL whose tokens resolve to the given literal and called method.
    /// </summary>
    private static string MatchHandWrittenIl(byte[] il, MethodBase calledMethod) {

      string fieldName;
      string rejectionReason;

      bool matched = ExtensionFieldAccessorAnalyzer.TryMatchAccessorPattern(
        il,
        (token) => {
          Assert.AreEqual(_StringToken, token);
          return "Custom.Foo";
        },
        (token) => {
          Assert.AreEqual(_MethodToken, token);
          return calledMethod;
        },
        out fieldName,
        out rejectionReason
      );

      if (!matched) {
        Assert.IsFalse(string.IsNullOrEmpty(rejectionReason));
        return null;
      }

      return fieldName;
    }

    /// <summary>
    /// Builds IL from opcode bytes and little-endian 32 bit tokens.
    /// </summary>
    private static byte[] Il(params object[] parts) {

      List<byte> bytes = new List<byte>();

      foreach (object part in parts) {

        if (part is int) {
          bytes.AddRange(BitConverter.GetBytes((int)part));
        }
        else {
          bytes.Add((byte)part);
        }
      }

      return bytes.ToArray();
    }

    private static MethodInfo GetFieldOfString {
      get {
        foreach (MethodInfo method in typeof(TestWorkItem).GetMethods()) {
          if (method.Name == "GetField" && method.GetParameters().Length == 1) {
            return method.MakeGenericMethod(typeof(string));
          }
        }
        throw new InvalidOperationException("GetField<T>(string) not found");
      }
    }

    private static MethodInfo IndexerGetter {
      get {
        return typeof(TestWorkItem).GetProperty("Item").GetGetMethod();
      }
    }

    // --------------------------------------------------------------------
    // Accessor conventions
    // --------------------------------------------------------------------

    [TestMethod]
    public void Analyzer_AccessorConventions_AreRecognized() {

      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.IsGetFieldAccessor(GetFieldOfString));
      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.IsStringIndexerGetter(IndexerGetter));

      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.IsGetFieldAccessor(typeof(TestWorkItem).GetMethod("SetField")));
      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.IsStringIndexerGetter(typeof(TestWorkItem).GetProperty("Title").GetGetMethod()));
    }

    // --------------------------------------------------------------------
    // Real compiled accessors (the IL shape of the current build configuration)
    // --------------------------------------------------------------------

    [TestMethod]
    public void Analyzer_CompiledTrivialAccessors_AreRecognized() {

      Assert.AreEqual("Foo", ResolveFieldName("GetFoo"));
      Assert.AreEqual("Custom.Customer", ResolveFieldName("GetCustomer"));
      Assert.AreEqual("Priority", ResolveFieldName("GetPriority"));
      Assert.AreEqual("Foo", ResolveFieldName("GetFooViaIndexer"));
      Assert.AreEqual("IsBlocked", ResolveFieldName("GetIsBlockedViaIndexer"));
    }

    [TestMethod]
    public void Analyzer_CompiledNonTrivialMethods_AreRejected() {

      Assert.IsNull(ResolveFieldName("GetFooUpperCase"));
      Assert.IsNull(ResolveFieldName("GetFooFromStaticReadonly"));
      Assert.IsNull(ResolveFieldName("GetPriorityWithDefault"));
      Assert.IsNull(ResolveFieldName("GetFooOrBar"));
      Assert.IsNull(ResolveFieldName("GetTitleUpperCase"));
      Assert.IsNull(ResolveFieldName("SetFoo"));
    }

    [TestMethod]
    public void Analyzer_ForeignStaticMethods_AreRejected() {

      string fieldName;
      string rejectionReason;

      // 'Math.Abs' is a static method with one parameter but certainly no accessor
      MethodInfo foreignMethod = typeof(Math).GetMethod("Abs", new Type[] { typeof(int) });

      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(foreignMethod, out fieldName, out rejectionReason));
      Assert.IsNull(fieldName);
      Assert.IsNotNull(rejectionReason);
    }

    // --------------------------------------------------------------------
    // Hand-written IL: Release and Debug shapes must both be recognized
    // --------------------------------------------------------------------

    [TestMethod]
    public void Analyzer_ReleaseShape_IsRecognized() {

      // ldarg.0 / ldstr / callvirt / ret
      byte[] il = Il((byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0x2A);

      Assert.AreEqual("Custom.Foo", MatchHandWrittenIl(il, GetFieldOfString));
    }

    [TestMethod]
    public void Analyzer_DebugShape_IsRecognized() {

      // nop / ldarg.0 / ldstr / callvirt / stloc.0 / br.s +0 / ldloc.0 / ret
      byte[] il = Il(
        (byte)0x00, (byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken,
        (byte)0x0A, (byte)0x2B, (byte)0x00, (byte)0x06, (byte)0x2A
      );

      Assert.AreEqual("Custom.Foo", MatchHandWrittenIl(il, GetFieldOfString));
    }

    [TestMethod]
    public void Analyzer_IndexerWithCasts_IsRecognized() {

      // ldarg.0 / ldstr / callvirt get_Item / castclass / ret
      byte[] castClassIl = Il((byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0x74, _TypeToken, (byte)0x2A);

      // ldarg.0 / ldstr / callvirt get_Item / unbox.any / ret
      byte[] unboxIl = Il((byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0xA5, _TypeToken, (byte)0x2A);

      Assert.AreEqual("Custom.Foo", MatchHandWrittenIl(castClassIl, IndexerGetter));
      Assert.AreEqual("Custom.Foo", MatchHandWrittenIl(unboxIl, IndexerGetter));
    }

    [TestMethod]
    public void Analyzer_DeviatingShapes_AreRejected() {

      // ldarg.1 instead of ldarg.0
      Assert.IsNull(MatchHandWrittenIl(Il((byte)0x03, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0x2A), GetFieldOfString));

      // pop instead of ret (additional instruction afterwards)
      Assert.IsNull(MatchHandWrittenIl(Il((byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0x26, (byte)0x2A), GetFieldOfString));

      // called method is not an accessor ('SetField')
      Assert.IsNull(MatchHandWrittenIl(Il((byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0x2A), typeof(TestWorkItem).GetMethod("SetField")));

      // jump to a NON-following instruction is not treated as debug artifact
      Assert.IsNull(MatchHandWrittenIl(
        Il((byte)0x02, (byte)0x72, _StringToken, (byte)0x6F, _MethodToken, (byte)0x0A, (byte)0x2B, (byte)0x01, (byte)0x06, (byte)0x2A),
        GetFieldOfString
      ));
    }

    [TestMethod]
    public void Analyzer_InvalidIl_IsRejected() {

      // truncated token
      Assert.IsNull(MatchHandWrittenIl(new byte[] { 0x02, 0x72, 0x01 }, GetFieldOfString));

      // undefined opcode
      Assert.IsNull(MatchHandWrittenIl(new byte[] { 0x02, 0xF0, 0x2A }, GetFieldOfString));

      // empty body
      Assert.IsNull(MatchHandWrittenIl(new byte[0], GetFieldOfString));
    }

    // --------------------------------------------------------------------
    // Caching / performance
    // --------------------------------------------------------------------

    [TestMethod]
    public void Analyzer_Result_IsCachedPerMethod() {

      MethodInfo acceptedProbe = GetAccessor(typeof(CacheProbeExtensions), "GetCacheProbe");
      MethodInfo rejectedProbe = GetAccessor(typeof(CacheProbeExtensions), "GetRejectedCacheProbe");

      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.IsAnalysisCached(acceptedProbe));
      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.IsAnalysisCached(rejectedProbe));

      string fieldName;
      string rejectionReason;

      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(acceptedProbe, out fieldName, out rejectionReason));
      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(rejectedProbe, out fieldName, out rejectionReason));

      // rejections are cached as well (no repeated IL decoding for unsupported methods)
      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.IsAnalysisCached(acceptedProbe));
      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.IsAnalysisCached(rejectedProbe));

      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(acceptedProbe, out fieldName, out rejectionReason));
      Assert.AreEqual("CacheProbe", fieldName);
    }

    [TestMethod]
    public void Analyzer_CachedLookups_AreFast() {

      MethodInfo accessor = GetAccessor(typeof(TestWorkItemExtensions), "GetCustomer");

      string fieldName;
      string rejectionReason;

      // warm-up (first call performs the IL analysis)
      ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(accessor, out fieldName, out rejectionReason);

      const int iterations = 100000;
      Stopwatch stopwatch = Stopwatch.StartNew();

      for (int i = 0; i < iterations; i++) {
        ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(accessor, out fieldName, out rejectionReason);
      }

      stopwatch.Stop();

      // a cached lookup is a single dictionary access (~ some ns); the bound is deliberately generous for CI agents
      Assert.IsTrue(stopwatch.ElapsedMilliseconds < 1000, "100.000 cached lookups took " + stopwatch.ElapsedMilliseconds + " ms");
      Assert.AreEqual("Custom.Customer", fieldName);
    }

    [TestMethod]
    public void Analyzer_ConcurrentLookups_ReturnConsistentResults() {

      MethodInfo accessor = GetAccessor(typeof(TestWorkItemExtensions), "GetFoo");
      string[] results = new string[64];

      Parallel.For(0, results.Length, (index) => {

        string fieldName;
        string rejectionReason;

        ExtensionFieldAccessorAnalyzer.TryGetConvenienceAccessorFieldName(accessor, out fieldName, out rejectionReason);
        results[index] = fieldName;
      });

      foreach (string result in results) {
        Assert.AreEqual("Foo", result);
      }
    }

    // --------------------------------------------------------------------
    // Instance accessor lookup (tree -> LINQ)
    // --------------------------------------------------------------------

    [TestMethod]
    public void InstanceAccessor_GetField_IsResolvedAndCached() {

      Type entityType = typeof(InstanceAccessorProbeEntity);

      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.IsInstanceAccessorCached(entityType));

      MethodInfo getFieldMethod;
      PropertyInfo indexerProperty;

      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor(entityType, out getFieldMethod, out indexerProperty));
      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.IsInstanceAccessorCached(entityType));

      Assert.IsNotNull(getFieldMethod);
      Assert.IsNull(indexerProperty);
      Assert.AreEqual(typeof(object), getFieldMethod.ReturnType);

      MethodInfo secondGetFieldMethod;
      PropertyInfo secondIndexerProperty;

      ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor(entityType, out secondGetFieldMethod, out secondIndexerProperty);

      Assert.AreSame(getFieldMethod, secondGetFieldMethod);
    }

    [TestMethod]
    public void InstanceAccessor_PlainEntity_IsNegativeAndCached() {

      Type entityType = typeof(PlainAccessorProbeEntity);

      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.IsInstanceAccessorCached(entityType));

      MethodInfo getFieldMethod;
      PropertyInfo indexerProperty;

      Assert.IsFalse(ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor(entityType, out getFieldMethod, out indexerProperty));
      Assert.IsNull(getFieldMethod);
      Assert.IsNull(indexerProperty);

      // the negative result is cached as well (no repeated reflection for plain entities)
      Assert.IsTrue(ExtensionFieldAccessorAnalyzer.IsInstanceAccessorCached(entityType));
    }

    [TestMethod]
    public void InstanceAccessor_ConstrainedGetField_FallsBackToIndexer() {

      MethodInfo getFieldMethod;
      PropertyInfo indexerProperty;

      bool exists = ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor(
        typeof(ConstrainedGetFieldProbeEntity), out getFieldMethod, out indexerProperty
      );

      Assert.IsTrue(exists);
      Assert.IsNull(getFieldMethod);
      Assert.IsNotNull(indexerProperty);
    }

    [TestMethod]
    public void InstanceAccessor_ConstrainedGetField_IsEvaluatedViaIndexer() {

      ExpressionTree tree = ExpressionTree.Empty();
      tree.MatchAll = true;
      tree.Predicates = new List<FieldPredicate>();
      tree.Predicates.Add(FieldPredicate.Equal("[Custom.Foo]", null));

      Func<ConstrainedGetFieldProbeEntity, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<ConstrainedGetFieldProbeEntity>(
        tree, false
      ).Compile();

      Assert.IsTrue(compiled(new ConstrainedGetFieldProbeEntity()));
    }

  }

}
