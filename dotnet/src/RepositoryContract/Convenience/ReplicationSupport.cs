using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace System.Data.Fuse.Convenience {

  /// <summary>Reports failure after the primary has acknowledged its mutation.</summary>
  public sealed class RepositoryReplicationException : InvalidOperationException {
    private readonly string _Operation;
    private readonly string _EntityName;
    private readonly object _PrimaryResult;

    /// <summary>Preserves the original primary response for explicit recovery.</summary>
    public RepositoryReplicationException(string operation, string entityName, object primaryResult, Exception innerException)
      : base("Primary acknowledged " + operation + " for " + entityName + "; replication failed. Reconcile before retrying.", innerException) {
      _Operation = operation;
      _EntityName = entityName;
      _PrimaryResult = primaryResult;
    }

    /// <summary>The acknowledged operation.</summary>
    public string Operation { get { return _Operation; } }
    /// <summary>The affected entity set.</summary>
    public string EntityName { get { return _EntityName; } }
    /// <summary>The original primary response, which may contain affected keys.</summary>
    public object PrimaryResult { get { return _PrimaryResult; } }
  }

  /// <summary>Shared process-local writer coordination and identity checks, without contract adaptation.</summary>
  internal static class ReplicationSupport {
    // All wrapper instances share this gate, including typed and universal entry points.
    // External writers and other processes must be coordinated separately.
    internal static readonly object WriteGate = new object();
    private static readonly MethodInfo _MemberwiseClone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Rejects obvious self-replication.</summary>
    internal static void ValidatePair(object primary, object secondary, string primaryOrigin, string secondaryOrigin) {
      if (ReferenceEquals(primary, secondary) ||
          (!string.IsNullOrEmpty(primaryOrigin) && string.Equals(primaryOrigin, secondaryOrigin, StringComparison.Ordinal))) {
        throw new ArgumentException("Primary and secondary must address distinct stores.");
      }
    }

    /// <summary>Derives capabilities conservatively. Read features depend only on the primary.</summary>
    internal static RepositoryCapabilities Capabilities(RepositoryCapabilities primary, RepositoryCapabilities secondary, bool allowProviderGeneratedKeys) {
      bool upsert = primary.CanReadContent && secondary.CanReadContent &&
        secondary.CanAddNewEntities && secondary.CanUpdateContent &&
        (secondary.RequiresExternalKeys || allowProviderGeneratedKeys);
      return new RepositoryCapabilities {
        CanReadContent = primary.CanReadContent,
        CanAddNewEntities = upsert && primary.CanAddNewEntities,
        CanUpdateContent = upsert && primary.CanUpdateContent,
        CanDeleteEntities = primary.CanDeleteEntities && secondary.CanReadContent && secondary.CanDeleteEntities,
        SupportsMassupdate = upsert && primary.CanUpdateContent && primary.SupportsMassupdate,
        SupportsKeyUpdate = upsert && primary.SupportsKeyUpdate && secondary.SupportsKeyUpdate,
        SupportsStringBasedSearchExpressions = primary.SupportsStringBasedSearchExpressions,
        RequiresExternalKeys = primary.RequiresExternalKeys
      };
    }

    /// <summary>Validates metadata without assuming an Id property.</summary>
    internal static void ValidateKeyFields(string[] fields) {
      if (fields == null || fields.Length == 0 || fields.Any((name) => string.IsNullOrWhiteSpace(name)) ||
          fields.Distinct(StringComparer.Ordinal).Count() != fields.Length) {
        throw new ArgumentException("Explicit and unique primary key fields are required.");
      }
    }

    /// <summary>Extracts key values from native dictionaries or CLR entities.</summary>
    internal static object[] ReadKeyFields(object entity, string[] fields) {
      ValidateKeyFields(fields);
      object[] result = new object[fields.Length];
      IDictionary<string, object> dictionary = entity as IDictionary<string, object>;
      for (int index = 0; index < fields.Length; index++) {
        if (dictionary != null) {
          if (!dictionary.TryGetValue(fields[index], out result[index])) {
            throw new InvalidOperationException("Missing key field: " + fields[index]);
          }
        } else {
          PropertyInfo property = entity.GetType().GetProperty(fields[index]);
          if (property == null) {
            throw new InvalidOperationException("Missing key property: " + fields[index]);
          }
          result[index] = property.GetValue(entity, null);
        }
      }
      return result;
    }

    /// <summary>Compares composite key components instead of relying on hash-only equality.</summary>
    internal static bool KeysEqual(object first, object second) {
      if (first is ICompositeKey firstComposite) { first = firstComposite.GetFields(); }
      if (second is ICompositeKey secondComposite) { second = secondComposite.GetFields(); }
      return StructuralComparisons.StructuralEqualityComparer.Equals(first, second);
    }

    /// <summary>Isolates root-level modifications by the secondary. Providers must not mutate shared nested objects.</summary>
    internal static object CopyEntity(object entity) {
      IDictionary<string, object> fields = entity as IDictionary<string, object>;
      if (fields != null && entity.GetType() == typeof(Dictionary<string, object>)) {
        return new Dictionary<string, object>(fields, ((Dictionary<string, object>)entity).Comparer);
      }
      return _MemberwiseClone.Invoke(entity, null);
    }

    /// <summary>Detects normalized or generated scalar values that differ from the primary acknowledgement.
    /// Nested objects and provider-specific extension fields require compatible provider semantics.</summary>
    internal static void VerifyValues(object primary, object secondary) {
      IDictionary<string, object> fields = primary as IDictionary<string, object>;
      if (fields != null) {
        IDictionary<string, object> mirror = secondary as IDictionary<string, object>;
        if (mirror == null) { throw new InvalidOperationException("Incompatible secondary entity representation."); }
        foreach (KeyValuePair<string, object> pair in fields) {
          object actual;
          if (!mirror.TryGetValue(pair.Key, out actual)) {
            throw new InvalidOperationException("Secondary omitted field: " + pair.Key);
          }
          VerifyScalar(pair.Key, pair.Value, actual);
        }
        return;
      }
      foreach (PropertyInfo property in primary.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)) {
        if (!property.CanRead || property.GetIndexParameters().Length != 0) { continue; }
        Type type = property.PropertyType;
        if (!type.IsValueType && type != typeof(string) && type != typeof(byte[])) { continue; }
        PropertyInfo target = secondary.GetType().GetProperty(property.Name);
        if (target == null) { throw new InvalidOperationException("Secondary omitted field: " + property.Name); }
        VerifyScalar(property.Name, property.GetValue(primary, null), target.GetValue(secondary, null));
      }
    }

    /// <summary>Checks scalar values and byte arrays without traversing navigation graphs.</summary>
    private static void VerifyScalar(string name, object expected, object actual) {
      if (expected == null || expected is string || expected is byte[] || expected.GetType().IsValueType) {
        if (!KeysEqual(expected, actual)) {
          throw new InvalidOperationException("Secondary changed authoritative field: " + name);
        }
      }
    }
  }
}
