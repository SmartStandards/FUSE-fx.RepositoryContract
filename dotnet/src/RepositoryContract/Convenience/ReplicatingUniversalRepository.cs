using System.Collections.Generic;
using System.Linq;

namespace System.Data.Fuse.Convenience {

  /// <summary>
  /// Primary-first synchronous replication. The configured providers must share compatible
  /// schemas and entity representations and preserve authoritative keys and values.
  /// Initial synchronization and recovery are explicit external operations.
  /// </summary>
  public sealed class ReplicatingUniversalRepository : IUniversalRepository {
    private readonly IUniversalRepository _Primary;
    private readonly IUniversalRepository _Secondary;
    private readonly Func<string, string[]> _KeyFields;
    private readonly bool _AllowProviderGeneratedKeys;

    /// <summary>Creates a mirror with explicit primary key metadata.
    /// Opt in to generated-key secondary providers only if they preserve supplied keys.</summary>
    public ReplicatingUniversalRepository(IUniversalRepository primary, IUniversalRepository secondary,
      Func<string, string[]> keyFields, bool allowProviderGeneratedKeys = false) {
      if (primary == null) { throw new ArgumentNullException(nameof(primary)); }
      if (secondary == null) { throw new ArgumentNullException(nameof(secondary)); }
      if (keyFields == null) { throw new ArgumentNullException(nameof(keyFields)); }
      ReplicationSupport.ValidatePair(primary, secondary, primary.GetOriginIdentity(), secondary.GetOriginIdentity());
      _Primary = primary;
      _Secondary = secondary;
      _KeyFields = keyFields;
      _AllowProviderGeneratedKeys = allowProviderGeneratedKeys;
    }

    /// <inheritdoc />
    public string GetOriginIdentity() {
      return _Primary.GetOriginIdentity();
    }

    /// <inheritdoc />
    public RepositoryCapabilities GetCapabilities() {
      return ReplicationSupport.Capabilities(_Primary.GetCapabilities(), _Secondary.GetCapabilities(), _AllowProviderGeneratedKeys);
    }

    /// <inheritdoc />
    public string[] GetEntityNames() {
      return _Primary.GetEntityNames();
    }

    /// <inheritdoc />
    public EntityRef[] GetEntityRefs(string entityName, ExpressionTree filter, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityRefs(entityName, filter, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public EntityRef[] GetEntityRefsBySearchExpression(string entityName, string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityRefsBySearchExpression(entityName, searchExpression, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public EntityRef[] GetEntityRefsByKey(string entityName, object[] keysToLoad) {
      return _Primary.GetEntityRefsByKey(entityName, keysToLoad);
    }

    /// <inheritdoc />
    public object[] GetEntities(string entityName, ExpressionTree filter, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntities(entityName, filter, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public object[] GetEntitiesBySearchExpression(string entityName, string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntitiesBySearchExpression(entityName, searchExpression, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public object[] GetEntitiesByKey(string entityName, object[] keysToLoad) {
      return _Primary.GetEntitiesByKey(entityName, keysToLoad);
    }

    /// <inheritdoc />
    public Dictionary<string, object>[] GetEntityFields(string entityName, ExpressionTree filter, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityFields(entityName, filter, includedFieldNames, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public Dictionary<string, object>[] GetEntityFieldsBySearchExpression(string entityName, string searchExpression, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityFieldsBySearchExpression(entityName, searchExpression, includedFieldNames, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public Dictionary<string, object>[] GetEntityFieldsByKey(string entityName, object[] keysToLoad, string[] includedFieldNames) {
      return _Primary.GetEntityFieldsByKey(entityName, keysToLoad, includedFieldNames);
    }

    /// <inheritdoc />
    public int CountAll(string entityName) {
      return _Primary.CountAll(entityName);
    }

    /// <inheritdoc />
    public int Count(string entityName, ExpressionTree filter) {
      return _Primary.Count(entityName, filter);
    }

    /// <inheritdoc />
    public int CountBySearchExpression(string entityName, string searchExpression) {
      return _Primary.CountBySearchExpression(entityName, searchExpression);
    }

    /// <inheritdoc />
    public bool ContainsKey(string entityName, object key) {
      return _Primary.ContainsKey(entityName, key);
    }

    /// <inheritdoc />
    public Dictionary<string, object> AddOrUpdateEntityFields(string entityName, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanAddNewEntities || !capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate AddOrUpdateEntityFields.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        Dictionary<string, object> submitted = new Dictionary<string, object>(fields);
        Dictionary<string, object> result = _Primary.AddOrUpdateEntityFields(entityName, fields);
        if (result != null) {
          this.AfterPrimary("AddOrUpdateEntityFields", entityName, result, () => {
            object key = this.ResolveFieldKey(entityName, submitted, result);
            this.MirrorKeys(entityName, new object[] { key });
          });
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object AddOrUpdateEntity(string entityName, object entity) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanAddNewEntities || !capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate AddOrUpdateEntity.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        object result = _Primary.AddOrUpdateEntity(entityName, entity);
        if (result != null) {
          this.AfterPrimary("AddOrUpdateEntity", entityName, result, () => this.MirrorEntity(entityName, result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public Dictionary<string, object> TryUpdateEntityFields(string entityName, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate TryUpdateEntityFields.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        Dictionary<string, object> submitted = new Dictionary<string, object>(fields);
        Dictionary<string, object> result = _Primary.TryUpdateEntityFields(entityName, fields);
        if (result != null) {
          this.AfterPrimary("TryUpdateEntityFields", entityName, result, () => {
            object key = this.ResolveFieldKey(entityName, submitted, result);
            this.MirrorKeys(entityName, new object[] { key });
          });
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object TryUpdateEntity(string entityName, object entity) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate TryUpdateEntity.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        object result = _Primary.TryUpdateEntity(entityName, entity);
        if (result != null) {
          this.AfterPrimary("TryUpdateEntity", entityName, result, () => this.MirrorEntity(entityName, result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object TryAddEntity(string entityName, object entity) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanAddNewEntities) {
          throw new NotSupportedException("The configured pair cannot replicate TryAddEntity.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        object result = _Primary.TryAddEntity(entityName, entity);
        if (!EqualityComparer<object>.Default.Equals(result, default(object))) {
          this.AfterPrimary("TryAddEntity", entityName, result, () => this.MirrorKeys(entityName, new object[] { result }));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object[] MassupdateByKeys(string entityName, object[] keysToUpdate, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsMassupdate) {
          throw new NotSupportedException("The configured pair cannot replicate MassupdateByKeys.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        object[] result = _Primary.MassupdateByKeys(entityName, keysToUpdate, fields);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("MassupdateByKeys", entityName, result, () => this.MirrorKeys(entityName, result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object[] Massupdate(string entityName, ExpressionTree filter, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsMassupdate) {
          throw new NotSupportedException("The configured pair cannot replicate Massupdate.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        object[] result = _Primary.Massupdate(entityName, filter, fields);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("Massupdate", entityName, result, () => this.MirrorKeys(entityName, result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object[] MassupdateBySearchExpression(string entityName, string searchExpression, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsMassupdate || !capabilities.SupportsStringBasedSearchExpressions) {
          throw new NotSupportedException("The configured pair cannot replicate MassupdateBySearchExpression.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        object[] result = _Primary.MassupdateBySearchExpression(entityName, searchExpression, fields);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("MassupdateBySearchExpression", entityName, result, () => this.MirrorKeys(entityName, result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public object[] TryDeleteEntities(string entityName, object[] keysToDelete) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanDeleteEntities) {
          throw new NotSupportedException("The configured pair cannot replicate TryDeleteEntities.");
        }
        object[] result = _Primary.TryDeleteEntities(entityName, keysToDelete);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("TryDeleteEntities", entityName, result, () => this.DeleteKeys(entityName, result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public bool TryUpdateKey(string entityName, object currentKey, object newKey) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsKeyUpdate) {
          throw new NotSupportedException("The configured pair cannot replicate TryUpdateKey.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields(entityName));
        bool result = _Primary.TryUpdateKey(entityName, currentKey, newKey);
        if (result) {
          this.AfterPrimary("TryUpdateKey", entityName, new object[] { currentKey, newKey }, () => {
            if (!ReplicationSupport.KeysEqual(currentKey, newKey) && _Secondary.ContainsKey(entityName, currentKey)) {
              if (_Secondary.ContainsKey(entityName, newKey) || !_Secondary.TryUpdateKey(entityName, currentKey, newKey)) {
                throw new InvalidOperationException("The secondary could not move the old key.");
              }
            }
            this.MirrorKeys(entityName, new object[] { newKey });
            if (!ReplicationSupport.KeysEqual(currentKey, newKey) && _Secondary.ContainsKey(entityName, currentKey)) {
              throw new InvalidOperationException("The obsolete secondary key still exists.");
            }
          });
        }
        return result;
      }
    }

    /// <summary>Resolves the real primary key using returned differences and submitted key fields.</summary>
    private object ResolveFieldKey(string entityName, Dictionary<string, object> submitted, Dictionary<string, object> differences) {
      string[] names = _KeyFields(entityName);
      FieldPredicate[] predicates = new FieldPredicate[names.Length];
      for (int index = 0; index < names.Length; index++) {
        string name = names[index];
        object value;
        if (!differences.TryGetValue(name, out value) && !submitted.TryGetValue(name, out value)) {
          throw new InvalidOperationException("The primary did not return a required key field: " + name);
        }
        predicates[index] = FieldPredicate.Equal(name, value);
      }
      EntityRef[] matches = _Primary.GetEntityRefs(entityName, ExpressionTree.And(predicates), new string[0], 2, 0);
      if (matches == null || matches.Length != 1 || matches[0] == null) {
        throw new InvalidOperationException("The authoritative key could not be resolved uniquely.");
      }
      return matches[0].Key;
    }

    /// <summary>Loads the authoritative state in one key-based read, then mirrors those records.</summary>
    private void MirrorKeys(string entityName, object[] keys) {
      object[] entities = _Primary.GetEntitiesByKey(entityName, keys);
      if (entities == null || entities.Length != keys.Length) {
        throw new InvalidOperationException("The primary did not return the requested key slots.");
      }
      for (int index = 0; index < keys.Length; index++) {
        if (entities[index] == null) {
          throw new InvalidOperationException("An acknowledged primary record could not be loaded.");
        }
        this.MirrorEntity(entityName, entities[index]);
        if (!_Secondary.ContainsKey(entityName, keys[index])) {
          throw new InvalidOperationException("The secondary did not preserve the authoritative key.");
        }
      }
    }

    /// <summary>Upserts a separate entity instance and checks the acknowledged identity.</summary>
    private void MirrorEntity(string entityName, object entity) {
      string[] names = _KeyFields(entityName);
      object[] expected = ReplicationSupport.ReadKeyFields(entity, names);
      object copy = (object)ReplicationSupport.CopyEntity(entity);
      object mirrored = _Secondary.AddOrUpdateEntity(entityName, copy);
      if (mirrored == null || !ReplicationSupport.KeysEqual(expected, ReplicationSupport.ReadKeyFields(mirrored, names))) {
        throw new InvalidOperationException("The secondary rejected the entity or changed its key.");
      }
      ReplicationSupport.VerifyValues(entity, mirrored);
    }

    /// <summary>Deletes acknowledged primary keys; already absent secondary rows are successful.</summary>
    private void DeleteKeys(string entityName, object[] keys) {
      _Secondary.TryDeleteEntities(entityName, keys);
      foreach (object key in keys) {
        if (_Secondary.ContainsKey(entityName, key)) {
          throw new InvalidOperationException("An acknowledged deletion could not be mirrored.");
        }
      }
    }

    /// <summary>Distinguishes failures after primary acknowledgement from primary failures.</summary>
    private void AfterPrimary(string operation, string entityName, object result, Action mirror) {
      try {
        mirror();
      } catch (Exception ex) {
        // Deliberate partial-success boundary: do not retry an already acknowledged mutation.
        throw new RepositoryReplicationException(operation, entityName, result, ex);
      }
    }
  }
}
