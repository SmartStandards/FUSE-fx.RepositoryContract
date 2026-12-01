using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace System.Data.Fuse.LinqSupport {

  /// <summary>
  /// (from 'FUSE-fx.RepositoryContract')
  /// Knows the accessor conventions for extension fields (custom fields) and resolves the field name
  /// addressed by a CONVENIENCE EXTENSION METHOD by reading the literal from its compiled IL body.
  /// </summary>
  /// <remarks>
  /// <para>
  /// WHY: consumers wrap extension fields in convenience methods like
  /// <code>public static string GetFoo(this WorkItem extendee) { return extendee.GetField&lt;string&gt;("Foo"); }</code>
  /// and want to use them in LINQ predicates ('x =&gt; x.GetFoo() == "a"'). A LINQ expression tree only contains
  /// the CALL of 'GetFoo' - its body is already compiled to IL and therefore invisible to the ExpressionTree builder.
  /// Instead of forcing the consumer to repeat the field name in an attribute (redundant and error-prone),
  /// this class reads the field name directly from the IL of the method body - the single source of truth.
  /// </para>
  /// <para>
  /// WHAT IS ACCEPTED: only one strictly defined, trivial shape is recognized (independent of Debug/Release builds):
  /// <code>
  ///   static TValue AnyName(this TEntity extendee) {
  ///     return extendee.GetField&lt;TValue&gt;("FieldName");        // or: (TValue)extendee["FieldName"]
  ///   }
  /// </code>
  /// which compiles to 'ldarg.0 / ldstr / call(virt) [/ castclass | unbox.any] / ret'.
  /// Debug artifacts ('nop' and the 'stloc / br / ldloc' epilogue for the return value) are ignored.
  /// 'const string' field names are supported, because the compiler inlines them as 'ldstr'.
  /// </para>
  /// <para>
  /// WHAT IS REJECTED (deliberately): everything else - branches, computations, additional calls, field names from
  /// 'static readonly' fields or string concatenation at runtime, 'GetField' overloads with a default value, methods
  /// without an IL body (abstract, extern, dynamic or trimmed). A rejected method is NEVER translated by guessing;
  /// the caller raises a NotSupportedException, so a predicate can never be dropped or altered silently.
  /// </para>
  /// <para>
  /// PERFORMANCE: the IL of a method is analyzed at most ONCE per process. The result (field name OR rejection
  /// reason) is cached per MethodInfo in a thread-safe, lock-free ConcurrentDictionary. Subsequent translations of
  /// predicates using the same accessor cost a single dictionary lookup. The opcode lookup tables are built once
  /// in the static constructor. Bodies larger than '_MaxAnalyzedIlSize' bytes are rejected without decoding,
  /// so unrelated (large) methods are cheap to reject as well. The cache only grows by the (finite) number of
  /// distinct methods ever used inside predicates.
  /// The instance accessor of an entity type (used by tree -&gt; LINQ, see 'TryGetInstanceAccessor') is resolved
  /// once per Type and cached the same way - including the negative result for plain entities.
  /// </para>
  /// <para>
  /// NO SCHEMA FLAG: extension fields are recognized purely dynamically by these conventions; no 'IsExtensionField'
  /// marker in a schema and no attribute is required. Entities or methods not fulfilling the conventions keep
  /// their previous behavior (no breaking change) or are rejected explicitly - they are never guessed.
  /// </para>
  /// </remarks>
  internal static class ExtensionFieldAccessorAnalyzer {

    /// <summary>
    /// Upper bound for the IL size of a convenience accessor. The accepted shape needs at most 22 bytes
    /// (Debug build including cast); everything larger cannot match and is rejected without decoding.
    /// </summary>
    private const int _MaxAnalyzedIlSize = 64;

    private const string _GetFieldMethodName = "GetField";
    private const string _IndexerGetterName = "get_Item";

    private static readonly OpCode[] _SingleByteOpCodes = new OpCode[256];
    private static readonly bool[] _SingleByteOpCodeDefined = new bool[256];
    private static readonly OpCode[] _TwoByteOpCodes = new OpCode[256];
    private static readonly bool[] _TwoByteOpCodeDefined = new bool[256];

    // index in the short form arrays == local variable index ('stloc.0' .. 'stloc.3')
    private static readonly OpCode[] _StoreLocalShortForms = new OpCode[] { OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3 };
    private static readonly OpCode[] _StoreLocalOperandForms = new OpCode[] { OpCodes.Stloc_S, OpCodes.Stloc };
    private static readonly OpCode[] _LoadLocalShortForms = new OpCode[] { OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3 };
    private static readonly OpCode[] _LoadLocalOperandForms = new OpCode[] { OpCodes.Ldloc_S, OpCodes.Ldloc };

    private static readonly ConcurrentDictionary<MethodInfo, AccessorAnalysis> _AnalysisCache = (
      new ConcurrentDictionary<MethodInfo, AccessorAnalysis>()
    );

    /// <summary>
    /// Cached factory delegate (avoids a delegate allocation per cache lookup).
    /// </summary>
    private static readonly Func<MethodInfo, AccessorAnalysis> _AnalyzeFunc = (method) => Analyze(method);

    private static readonly ConcurrentDictionary<Type, InstanceAccessor> _InstanceAccessorCache = (
      new ConcurrentDictionary<Type, InstanceAccessor>()
    );

    /// <summary>
    /// Cached factory delegate for the instance accessor lookup (avoids a delegate allocation per cache lookup).
    /// </summary>
    private static readonly Func<Type, InstanceAccessor> _FindInstanceAccessorFunc = (targetType) => FindInstanceAccessor(targetType);

    /// <summary>
    /// Builds the opcode lookup tables (once per process) from the public 'OpCodes' fields.
    /// </summary>
    static ExtensionFieldAccessorAnalyzer() {

      FieldInfo[] opCodeFields = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static);

      foreach (FieldInfo opCodeField in opCodeFields) {

        if (opCodeField.FieldType != typeof(OpCode)) {
          continue;
        }

        OpCode opCode = (OpCode)opCodeField.GetValue(null);
        ushort value = unchecked((ushort)opCode.Value);

        if (opCode.Size == 1) {
          _SingleByteOpCodes[value] = opCode;
          _SingleByteOpCodeDefined[value] = true;
        }
        else {
          _TwoByteOpCodes[value & 0xFF] = opCode;
          _TwoByteOpCodeDefined[value & 0xFF] = true;
        }
      }

    }

    #region " Accessor conventions "

    /// <summary>
    /// Determines whether the given method matches the instance accessor convention
    /// 'TValue GetField&lt;TValue&gt;(string fieldName[, TValue defaultValue])'.
    /// </summary>
    /// <param name="method">The method to inspect.</param>
    /// <returns>True if the method is a 'GetField' accessor.</returns>
    internal static bool IsGetFieldAccessor(MethodInfo method) {

      if (method.Name != _GetFieldMethodName || !method.IsGenericMethod) {
        return false;
      }

      if (method.GetGenericArguments().Length != 1) {
        return false;
      }

      ParameterInfo[] parameters = method.GetParameters();

      if (parameters.Length < 1 || parameters.Length > 2) {
        return false;
      }

      if (parameters[0].ParameterType != typeof(string)) {
        return false;
      }

      if (parameters.Length == 2 && parameters[1].ParameterType != method.ReturnType) {
        return false;
      }

      return true;
    }

    /// <summary>
    /// Determines whether the given method is the getter of a string indexer ('this[string fieldName]').
    /// </summary>
    /// <param name="method">The method to inspect.</param>
    /// <returns>True if the method is a string indexer getter.</returns>
    internal static bool IsStringIndexerGetter(MethodInfo method) {

      if (method.Name != _IndexerGetterName || !method.IsSpecialName) {
        return false;
      }

      ParameterInfo[] parameters = method.GetParameters();

      return parameters.Length == 1 && parameters[0].ParameterType == typeof(string);
    }

    /// <summary>
    /// Resolves (once per type, cached) the instance accessor which is used to READ extension fields from an
    /// entity when an ExpressionTree is rebuilt into an executable LINQ expression (tree -&gt; LINQ):
    /// a public generic 'GetField&lt;TValue&gt;(string[, TValue])' without generic constraints (preferred,
    /// closed as 'GetField&lt;object&gt;') or a readable public string indexer 'this[string]'.
    /// Types that do not fulfill the convention are NOT an error here: the result is simply 'false'
    /// (cached as well), so the caller can keep the legacy behavior for plain entities.
    /// </summary>
    /// <param name="targetType">The entity (or navigated) type.</param>
    /// <param name="getFieldMethod">The closed 'GetField&lt;object&gt;' method or null.</param>
    /// <param name="indexerProperty">The string indexer property or null (only set if no 'GetField' exists).</param>
    /// <returns>True if the type provides an extension field accessor.</returns>
    internal static bool TryGetInstanceAccessor(Type targetType, out MethodInfo getFieldMethod, out PropertyInfo indexerProperty) {

      if (targetType == null) {
        throw new ArgumentNullException(nameof(targetType));
      }

      InstanceAccessor accessor = _InstanceAccessorCache.GetOrAdd(targetType, _FindInstanceAccessorFunc);

      getFieldMethod = accessor.GetFieldMethod;
      indexerProperty = accessor.IndexerProperty;

      return accessor.Exists;
    }

    /// <summary>
    /// Determines whether the instance accessor lookup for the given type is already cached (for diagnostics/tests).
    /// </summary>
    /// <param name="targetType">The type to look up.</param>
    /// <returns>True if the type has already been inspected.</returns>
    internal static bool IsInstanceAccessorCached(Type targetType) {
      return _InstanceAccessorCache.ContainsKey(targetType);
    }

    /// <summary>
    /// Performs the (uncached) lookup of the instance accessor of a type.
    /// </summary>
    /// <param name="targetType">The type to inspect.</param>
    /// <returns>The lookup result.</returns>
    private static InstanceAccessor FindInstanceAccessor(Type targetType) {

      MethodInfo[] methods = targetType.GetMethods(BindingFlags.Public | BindingFlags.Instance);

      foreach (MethodInfo method in methods) {

        if (!method.IsGenericMethodDefinition || !IsGetFieldAccessor(method)) {
          continue;
        }

        // a constrained type parameter cannot be closed with 'object' -> convention not fulfilled, skip robustly
        Type genericArgument = method.GetGenericArguments()[0];
        if ((genericArgument.GenericParameterAttributes & GenericParameterAttributes.SpecialConstraintMask) != GenericParameterAttributes.None) {
          continue;
        }

        if (genericArgument.GetGenericParameterConstraints().Length > 0) {
          continue;
        }

        return new InstanceAccessor(method.MakeGenericMethod(typeof(object)), null);
      }

      PropertyInfo[] properties = targetType.GetProperties(BindingFlags.Public | BindingFlags.Instance);

      foreach (PropertyInfo property in properties) {

        ParameterInfo[] indexParameters = property.GetIndexParameters();

        if (indexParameters.Length != 1 || indexParameters[0].ParameterType != typeof(string) || !property.CanRead) {
          continue;
        }

        if (property.GetGetMethod() == null) {
          continue;
        }

        return new InstanceAccessor(null, property);
      }

      return new InstanceAccessor(null, null);
    }

    #endregion

    #region " Convenience accessor resolution (cached) "

    /// <summary>
    /// Tries to resolve the extension field name addressed by a static convenience accessor method
    /// (like 'GetFoo(this WorkItem extendee)'). The result is computed once per method and cached.
    /// </summary>
    /// <param name="method">The static method called within the LINQ predicate.</param>
    /// <param name="fieldName">The verbatim extension field name (unescaped) if recognized.</param>
    /// <param name="rejectionReason">A human readable reason if the method is not a recognized accessor.</param>
    /// <returns>True if the method is a recognized convenience accessor.</returns>
    internal static bool TryGetConvenienceAccessorFieldName(MethodInfo method, out string fieldName, out string rejectionReason) {

      if (method == null) {
        throw new ArgumentNullException(nameof(method));
      }

      AccessorAnalysis analysis = _AnalysisCache.GetOrAdd(method, _AnalyzeFunc);

      fieldName = analysis.FieldName;
      rejectionReason = analysis.RejectionReason;

      return analysis.IsAccessor;
    }

    /// <summary>
    /// Determines whether the analysis result for the given method is already cached (for diagnostics/tests).
    /// </summary>
    /// <param name="method">The method to look up.</param>
    /// <returns>True if the method has already been analyzed.</returns>
    internal static bool IsAnalysisCached(MethodInfo method) {
      return _AnalysisCache.ContainsKey(method);
    }

    /// <summary>
    /// Performs the (uncached) analysis of a method: validates the signature, obtains the IL body
    /// and matches it against the accessor pattern.
    /// </summary>
    /// <param name="method">The method to analyze.</param>
    /// <returns>The analysis result.</returns>
    private static AccessorAnalysis Analyze(MethodInfo method) {

      if (!method.IsStatic) {
        return AccessorAnalysis.Rejected("the method must be static (an extension method on the entity)");
      }

      if (method.GetParameters().Length != 1) {
        return AccessorAnalysis.Rejected("the method must have exactly one parameter (the extended entity)");
      }

      if (method.ReturnType == typeof(void)) {
        return AccessorAnalysis.Rejected("the method must return the field value");
      }

      MethodBody body = method.GetMethodBody();
      if (body == null) {
        return AccessorAnalysis.Rejected("the method has no IL body (abstract, extern, dynamic or trimmed)");
      }

      byte[] il = body.GetILAsByteArray();
      if (il == null || il.Length == 0 || il.Length > _MaxAnalyzedIlSize) {
        return AccessorAnalysis.Rejected("the method body is not a trivial field accessor");
      }

      // generic context is required to resolve tokens of generic methods / generic declaring types
      Type[] typeArguments = null;
      if (method.DeclaringType != null && method.DeclaringType.IsGenericType) {
        typeArguments = method.DeclaringType.GetGenericArguments();
      }

      Type[] methodArguments = null;
      if (method.IsGenericMethod) {
        methodArguments = method.GetGenericArguments();
      }

      Module module = method.Module;
      string fieldName;
      string rejectionReason;

      bool matched = TryMatchAccessorPattern(
        il,
        (token) => module.ResolveString(token),
        (token) => module.ResolveMethod(token, typeArguments, methodArguments),
        out fieldName,
        out rejectionReason
      );

      if (!matched) {
        return AccessorAnalysis.Rejected(rejectionReason);
      }

      return AccessorAnalysis.Accepted(fieldName);
    }

    #endregion

    #region " IL pattern matching "

    /// <summary>
    /// Matches raw IL against the accessor pattern
    /// 'ldarg.0 / ldstr "name" / call(virt) GetField&lt;T&gt;(string) | get_Item(string) [/ castclass | unbox.any] / ret'.
    /// Token resolution is injected so the matcher can be tested with hand-written IL (e.g. Release shapes).
    /// </summary>
    /// <param name="il">The IL byte array of the method body.</param>
    /// <param name="resolveString">Resolves a string token ('ldstr' operand).</param>
    /// <param name="resolveMethod">Resolves a method token ('call'/'callvirt' operand).</param>
    /// <param name="fieldName">The field name literal if matched.</param>
    /// <param name="rejectionReason">A human readable reason if not matched.</param>
    /// <returns>True if the IL matches the accessor pattern.</returns>
    internal static bool TryMatchAccessorPattern(
      byte[] il, Func<int, string> resolveString, Func<int, MethodBase> resolveMethod,
      out string fieldName, out string rejectionReason
    ) {

      fieldName = null;
      rejectionReason = null;

      List<IlInstruction> instructions;
      if (!TryDecode(il, out instructions)) {
        rejectionReason = "the method body contains invalid or unknown IL";
        return false;
      }

      List<IlInstruction> normalized = Normalize(instructions);

      // expected: ldarg.0, ldstr, call/callvirt, [castclass | unbox.any], ret
      if (normalized.Count < 4 || normalized.Count > 5) {
        rejectionReason = "the method body is not a trivial field accessor";
        return false;
      }

      if (!IsLoadFirstArgument(normalized[0])) {
        rejectionReason = "the accessor must be invoked directly on the extended entity";
        return false;
      }

      if (normalized[1].OpCode != OpCodes.Ldstr) {
        rejectionReason = "the field name must be a string literal or a 'const string'";
        return false;
      }

      IlInstruction callInstruction = normalized[2];
      if (callInstruction.OpCode != OpCodes.Callvirt && callInstruction.OpCode != OpCodes.Call) {
        rejectionReason = "the method body is not a trivial field accessor";
        return false;
      }

      if (normalized.Count == 5) {
        OpCode castOpCode = normalized[3].OpCode;

        if (castOpCode != OpCodes.Castclass && castOpCode != OpCodes.Unbox_Any) {
          rejectionReason = "only a plain cast of the accessor result is allowed";
          return false;
        }
      }

      if (normalized[normalized.Count - 1].OpCode != OpCodes.Ret) {
        rejectionReason = "the method body is not a trivial field accessor";
        return false;
      }

      MethodInfo calledMethod = resolveMethod.Invoke(callInstruction.Operand) as MethodInfo;
      if (calledMethod == null || calledMethod.IsStatic) {
        rejectionReason = "the called method is not an instance accessor";
        return false;
      }

      if (!IsGetFieldAccessor(calledMethod) && !IsStringIndexerGetter(calledMethod)) {
        rejectionReason = "the called method '" + calledMethod.Name + "' is neither 'GetField<TValue>(string)' nor a string indexer";
        return false;
      }

      string literal = resolveString.Invoke(normalized[1].Operand);
      if (string.IsNullOrEmpty(literal)) {
        rejectionReason = "the field name literal must not be empty";
        return false;
      }

      fieldName = literal;
      return true;
    }

    /// <summary>
    /// Removes compiler artifacts which do not change the semantics of the accessor:
    /// 'nop' and the Debug epilogue 'stloc.N / [br(.s) next] / ldloc.N' preceding 'ret'.
    /// </summary>
    /// <param name="instructions">The decoded instructions.</param>
    /// <returns>The normalized instruction list.</returns>
    private static List<IlInstruction> Normalize(List<IlInstruction> instructions) {

      List<IlInstruction> withoutNops = new List<IlInstruction>(instructions.Count);

      foreach (IlInstruction instruction in instructions) {
        if (instruction.OpCode != OpCodes.Nop) {
          withoutNops.Add(instruction);
        }
      }

      List<IlInstruction> result = new List<IlInstruction>(withoutNops.Count);
      int i = 0;

      while (i < withoutNops.Count) {

        int storedLocal;
        if (TryGetLocalIndex(withoutNops[i], true, out storedLocal)) {

          int next = i + 1;

          // optional jump to the immediately following instruction
          if (IsBranchToFollowingInstruction(withoutNops, next)) {
            next++;
          }

          int loadedLocal;
          if (next < withoutNops.Count && TryGetLocalIndex(withoutNops[next], false, out loadedLocal) && loadedLocal == storedLocal) {
            i = next + 1;
            continue;
          }
        }

        result.Add(withoutNops[i]);
        i++;
      }

      return result;
    }

    /// <summary>
    /// Determines whether the instruction at the given index is an unconditional branch
    /// targeting the directly following instruction (a no-op jump emitted by Debug builds).
    /// </summary>
    /// <param name="instructions">The instruction list.</param>
    /// <param name="index">The index of the instruction to inspect.</param>
    /// <returns>True for a jump to the next instruction.</returns>
    private static bool IsBranchToFollowingInstruction(List<IlInstruction> instructions, int index) {

      if (index + 1 >= instructions.Count) {
        return false;
      }

      IlInstruction instruction = instructions[index];

      if (instruction.OpCode != OpCodes.Br && instruction.OpCode != OpCodes.Br_S) {
        return false;
      }

      return instruction.Operand == instructions[index + 1].Offset;
    }

    /// <summary>
    /// Determines whether the instruction loads the first method argument (the extended entity).
    /// </summary>
    private static bool IsLoadFirstArgument(IlInstruction instruction) {

      if (instruction.OpCode == OpCodes.Ldarg_0) {
        return true;
      }

      if (instruction.OpCode == OpCodes.Ldarg_S || instruction.OpCode == OpCodes.Ldarg) {
        return instruction.Operand == 0;
      }

      return false;
    }

    /// <summary>
    /// Returns the local variable index of a 'stloc*' (isStore = true) or 'ldloc*' (isStore = false) instruction.
    /// </summary>
    /// <param name="instruction">The instruction to inspect.</param>
    /// <param name="isStore">True to match 'stloc*', false to match 'ldloc*'.</param>
    /// <param name="index">The local variable index.</param>
    /// <returns>True if the instruction is a matching local variable access.</returns>
    private static bool TryGetLocalIndex(IlInstruction instruction, bool isStore, out int index) {

      OpCode[] shortForms;
      OpCode[] operandForms;

      if (isStore) {
        shortForms = _StoreLocalShortForms;
        operandForms = _StoreLocalOperandForms;
      }
      else {
        shortForms = _LoadLocalShortForms;
        operandForms = _LoadLocalOperandForms;
      }

      for (int i = 0; i < shortForms.Length; i++) {
        if (instruction.OpCode == shortForms[i]) {
          index = i;
          return true;
        }
      }

      for (int i = 0; i < operandForms.Length; i++) {
        if (instruction.OpCode == operandForms[i]) {
          index = instruction.Operand;
          return true;
        }
      }

      index = -1;
      return false;
    }

    #endregion

    #region " IL decoding "

    /// <summary>
    /// Decodes an IL byte array into instructions. Branch operands are converted into absolute target offsets,
    /// token and index operands are kept as integers. Unknown opcodes or truncated operands fail the decoding.
    /// </summary>
    /// <param name="il">The IL byte array.</param>
    /// <param name="instructions">The decoded instructions.</param>
    /// <returns>True if the IL could be decoded completely.</returns>
    private static bool TryDecode(byte[] il, out List<IlInstruction> instructions) {

      instructions = new List<IlInstruction>();
      int position = 0;

      while (position < il.Length) {

        int offset = position;
        OpCode opCode;
        byte first = il[position];
        position++;

        if (first == 0xFE) {

          if (position >= il.Length) {
            return false;
          }

          byte second = il[position];
          position++;

          if (!_TwoByteOpCodeDefined[second]) {
            return false;
          }

          opCode = _TwoByteOpCodes[second];
        }
        else {

          if (!_SingleByteOpCodeDefined[first]) {
            return false;
          }

          opCode = _SingleByteOpCodes[first];
        }

        int operand = 0;
        int operandSize = GetOperandSize(opCode.OperandType, il, position);

        if (operandSize < 0 || position + operandSize > il.Length) {
          return false;
        }

        switch (opCode.OperandType) {

          case OperandType.ShortInlineBrTarget:
            operand = position + 1 + unchecked((sbyte)il[position]);
            break;

          case OperandType.ShortInlineI:
          case OperandType.ShortInlineVar:
            operand = il[position];
            break;

          case OperandType.InlineVar:
            operand = il[position] | (il[position + 1] << 8);
            break;

          case OperandType.InlineBrTarget:
            operand = position + 4 + ReadInt32(il, position);
            break;

          case OperandType.InlineField:
          case OperandType.InlineI:
          case OperandType.InlineMethod:
          case OperandType.InlineSig:
          case OperandType.InlineString:
          case OperandType.InlineTok:
          case OperandType.InlineType:
            operand = ReadInt32(il, position);
            break;
        }

        position += operandSize;

        instructions.Add(new IlInstruction(offset, opCode, operand));
      }

      return true;
    }

    /// <summary>
    /// Returns the operand size in bytes for the given operand type (or -1 if it cannot be determined).
    /// </summary>
    private static int GetOperandSize(OperandType operandType, byte[] il, int operandPosition) {

      switch (operandType) {

        case OperandType.InlineNone:
          return 0;

        case OperandType.ShortInlineBrTarget:
        case OperandType.ShortInlineI:
        case OperandType.ShortInlineVar:
          return 1;

        case OperandType.InlineVar:
          return 2;

        case OperandType.InlineI8:
        case OperandType.InlineR:
          return 8;

        case OperandType.InlineSwitch:
          if (operandPosition + 4 > il.Length) {
            return -1;
          }
          return 4 + (4 * ReadInt32(il, operandPosition));

        case OperandType.InlineBrTarget:
        case OperandType.InlineField:
        case OperandType.InlineI:
        case OperandType.InlineMethod:
        case OperandType.InlineSig:
        case OperandType.InlineString:
        case OperandType.InlineTok:
        case OperandType.InlineType:
        case OperandType.ShortInlineR:
          return 4;
      }

      return -1;
    }

    /// <summary>
    /// Reads a little-endian Int32 (IL is always little-endian, independent of the platform).
    /// </summary>
    private static int ReadInt32(byte[] il, int position) {
      return il[position] | (il[position + 1] << 8) | (il[position + 2] << 16) | (il[position + 3] << 24);
    }

    #endregion

    #region " Nested types "

    /// <summary>
    /// A decoded IL instruction.
    /// </summary>
    private sealed class IlInstruction {

      private readonly int _Offset;
      private readonly OpCode _OpCode;
      private readonly int _Operand;

      public IlInstruction(int offset, OpCode opCode, int operand) {
        _Offset = offset;
        _OpCode = opCode;
        _Operand = operand;
      }

      /// <summary>
      /// Byte offset of the instruction within the method body.
      /// </summary>
      public int Offset {
        get {
          return _Offset;
        }
      }

      public OpCode OpCode {
        get {
          return _OpCode;
        }
      }

      /// <summary>
      /// Metadata token, local/argument index or absolute branch target offset (depending on the opcode).
      /// </summary>
      public int Operand {
        get {
          return _Operand;
        }
      }

    }

    /// <summary>
    /// Cached (immutable) result of the analysis of one method.
    /// </summary>
    private sealed class AccessorAnalysis {

      private readonly string _FieldName;
      private readonly string _RejectionReason;

      private AccessorAnalysis(string fieldName, string rejectionReason) {
        _FieldName = fieldName;
        _RejectionReason = rejectionReason;
      }

      public static AccessorAnalysis Accepted(string fieldName) {
        return new AccessorAnalysis(fieldName, null);
      }

      public static AccessorAnalysis Rejected(string rejectionReason) {
        return new AccessorAnalysis(null, rejectionReason);
      }

      public bool IsAccessor {
        get {
          return _FieldName != null;
        }
      }

      public string FieldName {
        get {
          return _FieldName;
        }
      }

      public string RejectionReason {
        get {
          return _RejectionReason;
        }
      }

    }

    /// <summary>
    /// Cached (immutable) result of the instance accessor lookup of one type.
    /// </summary>
    private sealed class InstanceAccessor {

      private readonly MethodInfo _GetFieldMethod;
      private readonly PropertyInfo _IndexerProperty;

      public InstanceAccessor(MethodInfo getFieldMethod, PropertyInfo indexerProperty) {
        _GetFieldMethod = getFieldMethod;
        _IndexerProperty = indexerProperty;
      }

      public bool Exists {
        get {
          return _GetFieldMethod != null || _IndexerProperty != null;
        }
      }

      public MethodInfo GetFieldMethod {
        get {
          return _GetFieldMethod;
        }
      }

      public PropertyInfo IndexerProperty {
        get {
          return _IndexerProperty;
        }
      }

    }

    #endregion

  }

}
