using System.Collections.Generic;
using System.Linq;
using System.Data.ModelDescription;
using System.Data.ModelDescription.Convenience;

namespace System.Data.Fuse.Convenience {

  /// <summary>
  /// Primary-first synchronous replication. The configured providers must share compatible
  /// schemas and entity representations and preserve authoritative keys and values.
  /// Initial synchronization and recovery are explicit external operations.
  /// </summary>
  public sealed class ReplicatingRepository<TEntity, TKey> : IRepository<TEntity, TKey> where TEntity : class {
    private readonly IRepository<TEntity, TKey> _Primary;
    private readonly IRepository<TEntity, TKey> _Secondary;
    private readonly string[] _KeyFields;
    private readonly bool _AllowProviderGeneratedKeys;

    /// <summary>Infers primary key metadata from the entity model.</summary>
    public ReplicatingRepository(IRepository<TEntity, TKey> primary, IRepository<TEntity, TKey> secondary)
      : this(primary, secondary, ModelReader.GetSchema(new Type[] { typeof(TEntity) }, false)
          .GetPrimaryKeyProperties(typeof(TEntity)).Select((property) => property.Name).ToArray()) {
    }

    /// <summary>Creates a mirror with explicit primary key metadata.
    /// Opt in to generated-key secondary providers only if they preserve supplied keys.</summary>
    public ReplicatingRepository(IRepository<TEntity, TKey> primary, IRepository<TEntity, TKey> secondary,
      string[] keyFields, bool allowProviderGeneratedKeys = false) {
      if (primary == null) { throw new ArgumentNullException(nameof(primary)); }
      if (secondary == null) { throw new ArgumentNullException(nameof(secondary)); }
      if (keyFields == null) { throw new ArgumentNullException(nameof(keyFields)); }
      ReplicationSupport.ValidatePair(primary, secondary, primary.GetOriginIdentity(), secondary.GetOriginIdentity());
      _Primary = primary;
      _Secondary = secondary;
      _KeyFields = (string[])keyFields.Clone();
      _AllowProviderGeneratedKeys = allowProviderGeneratedKeys;
      ReplicationSupport.ValidateKeyFields(_KeyFields);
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
    public EntityRef<TKey>[] GetEntityRefs(ExpressionTree filter, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityRefs(filter, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public EntityRef<TKey>[] GetEntityRefsBySearchExpression(string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityRefsBySearchExpression(searchExpression, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public EntityRef<TKey>[] GetEntityRefsByKey(TKey[] keysToLoad) {
      return _Primary.GetEntityRefsByKey(keysToLoad);
    }

    /// <inheritdoc />
    public TEntity[] GetEntities(ExpressionTree filter, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntities(filter, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public TEntity[] GetEntitiesBySearchExpression(string searchExpression, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntitiesBySearchExpression(searchExpression, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public TEntity[] GetEntitiesByKey(TKey[] keysToLoad) {
      return _Primary.GetEntitiesByKey(keysToLoad);
    }

    /// <inheritdoc />
    public Dictionary<string, object>[] GetEntityFields(ExpressionTree filter, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityFields(filter, includedFieldNames, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public Dictionary<string, object>[] GetEntityFieldsBySearchExpression(string searchExpression, string[] includedFieldNames, string[] sortedBy, int limit = 500, int skip = 0) {
      return _Primary.GetEntityFieldsBySearchExpression(searchExpression, includedFieldNames, sortedBy, limit, skip);
    }

    /// <inheritdoc />
    public Dictionary<string, object>[] GetEntityFieldsByKey(TKey[] keysToLoad, string[] includedFieldNames) {
      return _Primary.GetEntityFieldsByKey(keysToLoad, includedFieldNames);
    }

    /// <inheritdoc />
    public int CountAll() {
      return _Primary.CountAll();
    }

    /// <inheritdoc />
    public int Count(ExpressionTree filter) {
      return _Primary.Count(filter);
    }

    /// <inheritdoc />
    public int CountBySearchExpression(string searchExpression) {
      return _Primary.CountBySearchExpression(searchExpression);
    }

    /// <inheritdoc />
    public bool ContainsKey(TKey key) {
      return _Primary.ContainsKey(key);
    }

    /// <inheritdoc />
    public Dictionary<string, object> AddOrUpdateEntityFields(Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanAddNewEntities || !capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate AddOrUpdateEntityFields.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        Dictionary<string, object> submitted = new Dictionary<string, object>(fields);
        Dictionary<string, object> result = _Primary.AddOrUpdateEntityFields(fields);
        if (result != null) {
          this.AfterPrimary("AddOrUpdateEntityFields", typeof(TEntity).Name, result, () => {
            TKey key = this.ResolveFieldKey(submitted, result);
            this.MirrorKeys(new TKey[] { key });
          });
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TEntity AddOrUpdateEntity(TEntity entity) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanAddNewEntities || !capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate AddOrUpdateEntity.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        TEntity result = _Primary.AddOrUpdateEntity(entity);
        if (result != null) {
          this.AfterPrimary("AddOrUpdateEntity", typeof(TEntity).Name, result, () => this.MirrorEntity(result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public Dictionary<string, object> TryUpdateEntityFields(Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate TryUpdateEntityFields.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        Dictionary<string, object> submitted = new Dictionary<string, object>(fields);
        Dictionary<string, object> result = _Primary.TryUpdateEntityFields(fields);
        if (result != null) {
          this.AfterPrimary("TryUpdateEntityFields", typeof(TEntity).Name, result, () => {
            TKey key = this.ResolveFieldKey(submitted, result);
            this.MirrorKeys(new TKey[] { key });
          });
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TEntity TryUpdateEntity(TEntity entity) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanUpdateContent) {
          throw new NotSupportedException("The configured pair cannot replicate TryUpdateEntity.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        TEntity result = _Primary.TryUpdateEntity(entity);
        if (result != null) {
          this.AfterPrimary("TryUpdateEntity", typeof(TEntity).Name, result, () => this.MirrorEntity(result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TKey TryAddEntity(TEntity entity) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanAddNewEntities) {
          throw new NotSupportedException("The configured pair cannot replicate TryAddEntity.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        TKey result = _Primary.TryAddEntity(entity);
        if (!EqualityComparer<TKey>.Default.Equals(result, default(TKey))) {
          this.AfterPrimary("TryAddEntity", typeof(TEntity).Name, result, () => this.MirrorKeys(new TKey[] { result }));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TKey[] MassupdateByKeys(TKey[] keysToUpdate, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsMassupdate) {
          throw new NotSupportedException("The configured pair cannot replicate MassupdateByKeys.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        TKey[] result = _Primary.MassupdateByKeys(keysToUpdate, fields);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("MassupdateByKeys", typeof(TEntity).Name, result, () => this.MirrorKeys(result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TKey[] Massupdate(ExpressionTree filter, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsMassupdate) {
          throw new NotSupportedException("The configured pair cannot replicate Massupdate.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        TKey[] result = _Primary.Massupdate(filter, fields);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("Massupdate", typeof(TEntity).Name, result, () => this.MirrorKeys(result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TKey[] MassupdateBySearchExpression(string searchExpression, Dictionary<string, object> fields) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsMassupdate || !capabilities.SupportsStringBasedSearchExpressions) {
          throw new NotSupportedException("The configured pair cannot replicate MassupdateBySearchExpression.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        TKey[] result = _Primary.MassupdateBySearchExpression(searchExpression, fields);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("MassupdateBySearchExpression", typeof(TEntity).Name, result, () => this.MirrorKeys(result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public TKey[] TryDeleteEntities(TKey[] keysToDelete) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.CanDeleteEntities) {
          throw new NotSupportedException("The configured pair cannot replicate TryDeleteEntities.");
        }
        TKey[] result = _Primary.TryDeleteEntities(keysToDelete);
        if (result != null && result.Length != 0) {
          this.AfterPrimary("TryDeleteEntities", typeof(TEntity).Name, result, () => this.DeleteKeys(result));
        }
        return result;
      }
    }

    /// <inheritdoc />
    public bool TryUpdateKey(TKey currentKey, TKey newKey) {
      lock (ReplicationSupport.WriteGate) {
        RepositoryCapabilities capabilities = this.GetCapabilities();
        if (!capabilities.SupportsKeyUpdate) {
          throw new NotSupportedException("The configured pair cannot replicate TryUpdateKey.");
        }
        ReplicationSupport.ValidateKeyFields(_KeyFields);
        bool result = _Primary.TryUpdateKey(currentKey, newKey);
        if (result) {
          this.AfterPrimary("TryUpdateKey", typeof(TEntity).Name, new TKey[] { currentKey, newKey }, () => {
            if (!ReplicationSupport.KeysEqual(currentKey, newKey) && _Secondary.ContainsKey(currentKey)) {
              if (_Secondary.ContainsKey(newKey) || !_Secondary.TryUpdateKey(currentKey, newKey)) {
                throw new InvalidOperationException("The secondary could not move the old key.");
              }
            }
            this.MirrorKeys(new TKey[] { newKey });
            if (!ReplicationSupport.KeysEqual(currentKey, newKey) && _Secondary.ContainsKey(currentKey)) {
              throw new InvalidOperationException("The obsolete secondary key still exists.");
            }
          });
        }
        return result;
      }
    }

    /// <summary>Resolves the real primary key using returned differences and submitted key fields.</summary>
    private TKey ResolveFieldKey(Dictionary<string, object> submitted, Dictionary<string, object> differences) {
      string[] names = _KeyFields;
      FieldPredicate[] predicates = new FieldPredicate[names.Length];
      for (int index = 0; index < names.Length; index++) {
        string name = names[index];
        object value;
        if (!differences.TryGetValue(name, out value) && !submitted.TryGetValue(name, out value)) {
          throw new InvalidOperationException("The primary did not return a required key field: " + name);
        }
        predicates[index] = FieldPredicate.Equal(name, value);
      }
      EntityRef<TKey>[] matches = _Primary.GetEntityRefs(ExpressionTree.And(predicates), new string[0], 2, 0);
      if (matches == null || matches.Length != 1 || matches[0] == null) {
        throw new InvalidOperationException("The authoritative key could not be resolved uniquely.");
      }
      return matches[0].Key;
    }

    /// <summary>Loads the authoritative state in one key-based read, then mirrors those records.</summary>
    private void MirrorKeys(TKey[] keys) {
      TEntity[] entities = _Primary.GetEntitiesByKey(keys);
      if (entities == null || entities.Length != keys.Length) {
        throw new InvalidOperationException("The primary did not return the requested key slots.");
      }
      for (int index = 0; index < keys.Length; index++) {
        if (entities[index] == null) {
          throw new InvalidOperationException("An acknowledged primary record could not be loaded.");
        }
        this.MirrorEntity(entities[index]);
        if (!_Secondary.ContainsKey(keys[index])) {
          throw new InvalidOperationException("The secondary did not preserve the authoritative key.");
        }
      }
    }

    /// <summary>Upserts a separate entity instance and checks the acknowledged identity.</summary>
    private void MirrorEntity(TEntity entity) {
      string[] names = _KeyFields;
      object[] expected = ReplicationSupport.ReadKeyFields(entity, names);
      TEntity copy = (TEntity)ReplicationSupport.CopyEntity(entity);
      TEntity mirrored = _Secondary.AddOrUpdateEntity(copy);
      if (mirrored == null || !ReplicationSupport.KeysEqual(expected, ReplicationSupport.ReadKeyFields(mirrored, names))) {
        throw new InvalidOperationException("The secondary rejected the entity or changed its key.");
      }
      ReplicationSupport.VerifyValues(entity, mirrored);
    }

    /// <summary>Deletes acknowledged primary keys; already absent secondary rows are successful.</summary>
    private void DeleteKeys(TKey[] keys) {
      _Secondary.TryDeleteEntities(keys);
      foreach (TKey key in keys) {
        if (_Secondary.ContainsKey(key)) {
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
