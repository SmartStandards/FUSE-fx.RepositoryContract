# Epic: Generic cached repositories

Status: **in progress; not release-ready**. Leading implementation ledger; original target design: [CachedRepository](../CachedRepository.md).

## Scope and invariants

- Transparent synchronous decorators for the current typed contract; native universal variant is a proposed extension, not a prerequisite of the original design.
- Keep provider-specific write-behind, journaling and persistence optimization outside this generic read cache. No changes to the replication decorator.
- Preserve ordered key results including missing slots, projection and paging semantics, authoritative write results, and FUSE capabilities.
- Never cache across different effective authorization scopes. Use only a fixed-visibility inner repository until scope isolation is implemented and tested; place authorization outside the cache only when every access is revalidated and scoped correctly.
- Prefer conservative invalidation over unsafe patching; restore optimized patching only with parity tests.
- No changes to pipeline-managed changelog or versions.

## Work ledger

| ID | Priority | Status | Acceptance / findings |
|---|---|---|---|
| C01 | P0 | Implemented, build pending | Merge master; align default limit 500; preserve missing key positions by delegating key reads. |
| C02 | P0 | Partial | Strict refresh deadlock removed by synchronous refresh under entry lock. Background generation cleanup guarded. Remaining: bounded key TTL, single-flight race and invalidation fencing, safe snapshots, deterministic clock. |
| C03 | P0 | Partial | Length-prefixed query keys use actual predicate values, not debug strings. Projection/key cache temporarily bypassed. Remaining: snapshot mutable request inputs, canonical ordering, projection completeness, composite key parity. |
| C04 | P0 | Partial | Unsafe patching replaced by conservative invalidation after authoritative writes. Remaining: concurrent write/read fencing, generated key and AutoValue tests, safe scoped patching, paging, counts and key change. |
| C05 | P1 | Open | Prefetch currently expires entries only; implement registered query plans, true prefetch and bounded refresh scheduling. |
| C06 | P1 | Open | Public immutable CacheState missing; expected failure handling and logging incomplete. |
| C07 | P2 | Proposed | Native universal decorator sharing a single internal cache engine, subject to scope review. |
| C08 | P0 | Partial | Basic regression tests added; replace timing-based stale test with deterministic coordination. Build/test all targets, including net48. |
| C09 | P1 | Open | Update documentation and FUSE skill to match verified behavior. |

## Known risks and temporary decisions

- Key reads and ContainsKey deliberately delegate to the inner repository: original key maps had no expiration, returned incomplete projections and dropped missing positions. Restore only through shared bounded, lifetime-aware entries.
- Patch mode currently invalidates instead of patching. This is a conservative temporary behavior, not completion of the original performance requirement.
- Decoupled mode intentionally permits stale data. It must not be used where read-after-write consistency is required.
- Query values are currently exposed by reference; callers can mutate cached data. Define a snapshot/ownership policy before release.
- Strict refresh no longer waits for a worker while holding its lock. Background workers still require robust generation/failure and invalidation fencing.
- Prefetch and public metrics remain incomplete; logging calls in the original implementation were commented out.
- Cache keys must not leak data or merge requests from different security contexts. No authorization mechanism is added by this feature.
- No build or test execution has been verified in this increment.

## Progress log

### 2027-01-01 — Stabilization increment 1

Master merged into CacheRepo (821d1a8). Original source audited. Removed unsafe unused key-cache and patching internals, preserved the public options, aligned query defaults, replaced ambiguous query key encoding, repaired strict refresh lock dependency, added positional-key and write/count invalidation regressions. Remaining tasks are tracked above; no milestone is marked fully verified without a successful build and tests.
