# Epic: Synchronous repository replication and recovery

Status: **planned concept / not yet implemented**. Architecture agreed 2026-12-31.
Companion epic: [JSON filesystem database engine](https://github.com/SmartStandards/FUSE-fx.DynDB-JSONfs/blob/master/doc/epics/epic-jsonfs-database-engine.md).

## 1. Motivation

SmartBroker.G2 runs locally on a Proxmox VM without adequate redundant storage. Its EF/SQL Server data should be mirrored to a NAS-backed repository and recoverable after complete primary loss. The solution must be reusable with any compatible FUSE repository pair, not specific to SmartBroker, SQL or JSON.

## 2. Binding architecture decisions

- Implement a thin decorator in the shared RepositoryContract core, in the existing NuGet package. No new Git repository, no EF, AFS, JSONfs or database-engine dependency.
- Implement the original synchronous `IRepository<TEntity,TKey>` in full. Keep business contracts unchanged and UJMW/WCF transportable.
- Exactly two inner repositories: authoritative primary and secondary mirror. Reads go exclusively to the primary. Writes call the primary first, then the secondary synchronously in the same caller operation. No automatic failover.
- **No queue, background replication, caching, batching scheduler, outbox or asynchronous decoupling in this decorator.** This supersedes the earlier replication-queue proposal. Storage performance and write acknowledgement policies belong to the concrete storage engine (JSONfs in the motivating use case).
- No distributed transaction guarantee in v1. Optional transaction coordination can be evaluated later, only using explicit compatible capabilities.
- Recovery is a generic, explicit administrative operation, not a second application-specific replication implementation. Snapshot creation/retention is external (e.g. NAS).

## 3. Top-down usage (illustrative API, not existing code)

```csharp
IRepository<Trade, Guid> primary = GetPrimaryRepository();
IRepository<Trade, Guid> secondary = GetSecondaryRepository();
IRepository<Trade, Guid> repository =
  new ReplicatingRepository<Trade, Guid>(primary, secondary);
```

Register at the application's typed DataStore/composition root, retaining the original interface for all consumers. SQL-to-SQL, memory-to-JSON, JSON-to-JSON and SQL-to-JSON are equally valid in principle if capabilities and key semantics are compatible. No storage-specific special case in the wrapper.

## 4. Method semantics and correctness

| ID | Requirement |
|---|---|
| R01 | Delegate all GetEntities*, GetEntityRefs*, GetEntityFields*, Count*, ContainsKey and origin identity to primary. |
| R02 | AddOrUpdateEntity / TryUpdateEntity: mirror the authoritative returned entity; do not mirror an unsuccessful/no-op primary result. |
| R03 | AddOrUpdateEntityFields / TryUpdateEntityFields: respect returned-difference semantics; resolve actual key and read authoritative full state before mirroring. Preserve original primary response. |
| R04 | TryAddEntity: use actual returned key and persisted entity; never independently generate a secondary key. Respect existing failure sentinel semantics for each key type. |
| R05 | Massupdate, MassupdateByKeys and MassupdateBySearchExpression: use only primary returned affected keys and their resulting state. Never re-evaluate the filter on the secondary. |
| R06 | TryDeleteEntities: mirror only successfully deleted keys; already absent secondary rows are idempotent success. |
| R07 | TryUpdateKey: mirror successful key change with exact old/new identity and authoritative state. Handle missing old key and collision explicitly; never leave obsolete key silently. |
| R08 | Validate compatible key preservation, schema, upsert, delete and write capabilities. Do not silently advertise a write feature that cannot be mirrored; document derived capabilities. |
| R09 | Serialize concurrent writes across the same configured pair/scope so primary ordering cannot be reversed on secondary. A lock on a single transient wrapper is insufficient. V1 assumes one coordinated writer process; external writes are unsupported unless explicitly reconciled. |
| R10 | A successful call means both inner calls acknowledged according to their own semantics, not necessarily both durable. Return primary result unchanged. |
| R11 | Primary failure: no secondary write. Secondary failure after primary success: surface explicit partial-success error with operation/affected keys and diagnostic state; never pretend rollback or blindly retry the entire primary operation. |
| R12 | No data-specific dependency, no asynchronous public API, no change to current contracts, no hidden worker. |
| R13 | Provide explicit reconciliation/bootstrap and full restore with validation; no automatic deletion of target data without explicit destructive-mode authorization. |

## 5. Consistency, security and failure boundaries

A successful primary write followed by a failed secondary write is inherently possible. A synchronous pair does not make two independent stores atomic. A process crash between calls can also create divergence. Expose diagnostics and require an operator to reconcile from the authoritative primary when available. A caller must not interpret a partial-success exception as proof that the primary operation did not happen. If the primary is lost, only the secondary's durable state is recoverable. JSONfs write-back mode determines its own RPO; the decorator must not promise zero data loss.

Resolve actual primary-generated keys, normalization, timestamps, custom fields and default values. Secondary-generated fields must not silently alter authoritative state. Use existing FUSE key/schema facilities rather than inventing alternative contracts. Exact copying of generated/immutable fields and identity insertion may require an explicit provider capability; reject unsupported pairs. Coordinate with existing MAC epic: authorization must apply before mutations; privileged recovery must be deliberately authorized. No bypass through exposing raw repositories to business callers.

Existing EfDataStore transaction methods are documented as not implemented. Do not rely on them or assume an ambient transaction. Future transaction support requires a separate design, including failure/commit ordering; distributed atomicity is not promised.

## 6. Recovery / initial sync

Provide a reusable service over configured repository pairs (typed or existing IDataStore/schema facilities where appropriate). Quiesce writes and disable mirroring during restore/bootstrap. Enumerate in bounded deterministic pages; preserve identities, schema and relation dependencies; import parents before dependents and handle cycles explicitly. Target may be an empty replacement store. Verify counts, keys, canonical data hashes and referential integrity; report mismatches and resumable failures. A destructive exact-mirror mode requires explicit confirmation. Never overwrite the surviving backup with an empty primary on startup. Support an externally restored NAS snapshot as source; no snapshot scheduler or retention engine. Cross-entity snapshot consistency depends on the source's actual durability/checkpoint guarantees. Restore only data covered by the registered repositories, not SQL server objects or secrets.

## 7. Implementation steps

1. Inspect IRepository, RepositoryCapabilities, schema/key helpers, existing decorators, MAC epic and shared-project targets; define a method coverage matrix and compatible-pair constraints.
2. Implement synchronous forwarding and ordered writes, primary-result preservation, partial-failure diagnostics and tests using fake/in-memory repositories.
3. Add explicit initial copy, reconciliation and recovery with stable paging, dependency order and validation.
4. Integration tests against two SQL stores and, when available, the independent JSONfs engine; verify no storage-specific dependency in the core.
5. Document configuration, limitations and examples; update shared project items, skills and relevant docs. Follow SmartStandards coding rules and existing net48/net8/net10 targets.

## 8. Acceptance tests

Cover every original interface method, unsupported capabilities, generated and composite keys, partial field updates, mass-update affected keys, deletes and key changes; verify no secondary reads for normal queries, no mirror after primary failure, deterministic concurrent write order, explicit partial-success failures, crash-gap detection via reconciliation, bootstrap of existing data and complete recovery into an empty primary. Test duplicate retry/idempotency and unauthorized destructive restore. Demonstrate that no queue or JSON/AFS dependency has been introduced.

## 9. Open decisions

Exact public class/options names, partial-success exception shape, shared synchronization scope and generated-field import mechanisms require contract-level review. Transaction coordination is future scope. SmartBroker integration is a separate later task, not part of this epic's initial implementation.
