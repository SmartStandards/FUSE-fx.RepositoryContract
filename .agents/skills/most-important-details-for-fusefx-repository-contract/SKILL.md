---
name: most-important-details-for-fusefx-repository-contract
description: Project-specific implementation details, constraints and pitfalls for FUSE-fx.RepositoryContract, the central FUSE repository contract and EF support repository. Use before changing code, project files or docs in this repository.
---

# Most important details for FUSE-fx.RepositoryContract

## Repository purpose

FUSE-fx.RepositoryContract is the central contract repository for repository-style data access in FUSE. It defines typed and untyped repositories, universal repositories, data stores, schema providers, query/filter objects, composite keys, report service contracts, and in-memory/simple implementations. The repository also contains the `EfSupport` package, which bridges the contracts to EF6 and EF Core.

## Documentation layout

- Root `readme.md` describes repository/service contracts and UJMW-style call-based access and links all docs.
- `doc/` follows the SmartStandards layout without numeric prefixes: `requirements.md`, `architecture.md`, `quickstart.md`, `ecosystem.md`, `developer-guide.md` (German 2024 draft, translate on next substantial edit), `query-operators.md`, `changelog.md` (pipeline-maintained, only `## Upcoming Changes` may be touched), `decisions/`, `epics/`, `work/backlog.md`, `work/tech-debt.md`.
- `doc/epics/epic-mandatory-access-control.md` holds the MAC concept (derived from the PoC `KornSW.EntityFrameworkCore.DataAccessFilter`, local `C:\GIT-TK\EntityFrameworkCore.DataAccessFilter`). It is not an active requirement yet; it is intended to become a dedicated skill. Read it before working on access control, repository decorators or `EfRepository` query roots.
- `dotnet/FUSE-fx.RepositoryContract.sln` is the solution entry point.
- `dotnet/FUSE-fx.RepositoryContract.nuspec` packages the core contracts.
- `dotnet/FUSE-fx.EfSupport.nuspec` packages EF support.
- Vendor package README files under `dotnet/vendor` are third-party package material and should not be treated as repository documentation.

## Code structure

- Core contracts live in shared-project source under `dotnet/src/RepositoryContract` with target-specific projects for `net48`, `net8.0`, and `net10.0`.
- EF support lives in shared-project source under `dotnet/src/EfSupport` with target-specific projects for `net48`, `net8.0`, and `net10.0`.
- Demo applications and Web APIs live under `dotnet/src/RepositoryContract.Demo*` and `dotnet/src/TechDemo.WebApi`.
- Tests live under `dotnet/test`.
- Important contract types include `IRepository<TEntity,TKey>`, `IUniversalRepository`, `IDataStore`, `ISchemaProvider`, `IEntityResolver`, `RepositoryCapabilities`, `FieldPredicate`, `ExpressionTree`, `GenericListSearchParams`, and composite key types.
- Important EF support types include `EfRepository`, `EfUniversalRepository`, `EfDataStore`, `SqlRepository`, `SqlDataStore`, `SqlSchemaInstaller`, `IDbContextInstanceProvider`, `IDbConnectionProvider`, and `SchemaCache`.

## Contract rules

- Keep public contracts UJMW/WCF-transportable where applicable: synchronous methods, simple DTO shapes, public properties, no callback-based APIs.
- Do not let EF-specific behavior leak into the repository contract surface unless it belongs to `EfSupport`.
- Changes to query/filter DTOs can affect multiple storage implementations and UI tooling.
- Source lives in shared projects; when adding `.cs` files, update the matching `.projitems` file.

## Known state and pitfalls

- The repository has two logical packages: core contracts and EF support. Keep changes scoped accordingly.
- `EfSupport` multi-targets EF6 for .NET Framework and EF Core for modern .NET; metadata APIs and query translation differ.
- Existing generated/versioning artifacts and package files should be changed only when the build/package flow requires it.
- Prefer reading sibling skills before changing cross-repository contract types.

## Extension fields (custom fields) in queries

- User guide: `doc/extension-fields.md`. Background: `doc/epics/epic-custom-field-support.md` (section 10) and `doc/query-operators.md`.
- LINQ -> tree recognizes `GetField<T>(string)`, string indexers and trivial static convenience methods whose field name is read from their IL by `ExtensionFieldAccessorAnalyzer` (cached per MethodInfo, no attribute); deviating shapes throw `NotSupportedException`;
- Tree -> LINQ resolves the entity's instance accessor via `ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor` (cached per Type incl. negative results). No `IsExtensionField` schema flag exists or is needed; entities without accessor keep the legacy behavior (no breaking change).
- Extension field schemas come at runtime from `ISchemaProvider` of the repository/connector - never from reflection over convenience methods (universal entities must stay backend-agnostic).
- Tree -> LINQ resolves bracketed (or non-property) segments via `GetField<object>`/indexer and evaluates them with `ExtensionFieldEvaluator` (missing = null).
- `FieldOperators.Contains` has element semantics on collection-typed fields. Same-field predicates are combined strictly by `MatchAll` (no implicit OR).
- Test entities must offer a `GetField<T>(string)` overload: expression trees reject calls with optional arguments (CS0854).
- Test projects net48 and net8 must use the same MSTest version (currently MSTest 3.9.1 / Microsoft.NET.Test.Sdk 17.13.0): VS loads only one adapter version per run, a mismatch breaks discovery (`EnumerateAssembly` argument count). The legacy net48 project needs an explicit `System.Threading.Tasks.Extensions` 4.2.0.1 reference plus binding redirects in `App.config`.

## EfSupport consumption pattern (designed state for applications)

- Applications consume a **typed DataStore**: an interface `I<Schema>DataStore` with one `IRepository<TEntity, TKey>` property per entity, implemented by `<Schema>EfDataStore : EfDataStore<TDbContext>, I<Schema>DataStore`. Business code never touches `DbContext`/`DbSet` directly.
- Persistence entities are plain POCOs carrying the FUSE ModelDescription attributes (`PrimaryIdentity`, `PropertyGroup`, `UniquePropertyGroup`, `HasLookup`, `HasPrincipal`, `HasDependent`). `EfDataStore` validates every requested entity type against the schema built from these attributes (`SchemaCache`), so keys/indices/relations must be declared as attributes, not only in EF fluent configuration.
- DbContext lifetime is owned by an `IDbContextInstanceProvider`:
  - `ShortLivingDbContextInstanceProvider<TDbContext>` creates and disposes one context per repository operation. Default for services and web hosts; the DataStore itself can then be a singleton.
  - `LongLivingDbContextInstanceProvider<TDbContext>` keeps one context and serializes access with a lock; only for single-user tools or tests.
  - Lazy navigation properties must not be touched after the operation returned when the short-living provider is used (`ObjectDisposedException`).
- `EfDataStore.GetRepository<TEntity, TKey>()` returns a **new** `EfRepository` on every call; typed DataStores may cache the instances.
- `EfDataStore.BeginTransaction/CommitTransaction/RollbackTransaction` currently throw `NotImplementedException`; do not rely on them.
- `ModelVsEntityDataStore` wraps an inner DataStore and maps `(DomainType, EntityType)` pairs, for contracts whose public model differs from the persistence entities.
- Reference application: `dotnet/src/TechDemo.WebApi` (`TechDemoEfDataStore`, `TechDemoMveDataStore`, `TechDemoSqlDataStore`, options constructor on `TechDemoDbContext`).

## Cross-repository map

Active FUSE-fx core repositories and clone URLs:

| Repository | Role | Clone URL |
| --- | --- | --- |
| `FUSE-fx.EntityAnnotations` | Attribute-based entity semantics for relations, lookup/principal/dependent roles, filterability, content, identity, and auto-value metadata. | `https://github.com/SmartStandards/FUSE-fx.EntityAnnotations.git` |
| `FUSE-fx.ModelDescription` | Schema DOM with `SchemaRoot`, `EntitySchema`, `FieldSchema`, `RelationSchema`, indexes, and known values. | `https://github.com/SmartStandards/FUSE-fx.ModelDescription.git` |
| `FUSE-fx.ModelReader` | Reflection reader that converts annotated .NET entity models into `FUSE-fx.ModelDescription` structures. | `https://github.com/SmartStandards/FUSE-fx.ModelReader.git` |
| `FUSE-fx.RepositoryContract` | Central repository contracts, typed/untyped repositories, query/filter objects, schema providers, data stores, and EF support. | `https://github.com/SmartStandards/FUSE-fx.RepositoryContract.git` |
| `FUSE-fx.DynDB-EF` | Entity Framework-backed FUSE repository implementation. | `https://github.com/SmartStandards/FUSE-fx.DynDB-EF.git` |
| `FUSE-fx.DynDB-JSONfs` | JSON filesystem-backed FUSE repository implementation with AFS integration. | `https://github.com/SmartStandards/FUSE-fx.DynDB-JSONfs` |
| `FUSE-fx.DynDB-XLS` | Excel/ClosedXML-backed FUSE repository implementation. | `https://github.com/SmartStandards/FUSE-fx.DynDB-XLS.git` |
| `FUSE-fx.WinForms` | Windows UI controls and presenters for browsing, querying, and editing repository-backed data. | `https://github.com/SmartStandards/FUSE-fx.WinForms.git` |
| `FUSE-fx.ModelDesigner` | Strategic model/schema designer tooling with .NET backend and React schema editor. | `https://github.com/SmartStandards/FUSE-fx.ModelDesigner.git` |

Currently excluded from the active core map: `FUSE-fx.DynDB-SQL`, `FUSE-fx.WordpressHost`, `json-flatfile-datastore.FUSE-fx`, and `LiteDB.FUSE-fx`. Those repositories may still have local skills, but they should not drive assumptions for active core development unless the current task is explicitly inside them.

When a task references another FUSE-fx package, first check whether the sibling repository exists locally, then read its repository-specific skill before inspecting README, docs, solution, and project files. If a referenced FUSE-fx repository is missing locally, suggest cloning it only when the missing source details are necessary for the task.


## Public helpers for external repository implementers

External implementers may and should use the public ExpressionTreeMapper, SelectorMapper, EntityToDictionaryMapper<TEntity>, existing sorting/paging, textual search and ConversionHelper APIs. They are supported shared infrastructure, not private implementation details. Preserve their behavior and signatures; use the original helpers instead of duplicating query semantics. See [repository implementation helpers](../../../doc/repository-implementation-helpers.md).

Native IUniversalRepository implementations are legitimate for schema-agnostic backends (e.g. JSON/document storage) where typed wrappers impose avoidable cost. Share the backend and query semantics with typed adapters; typed IRepository remains preferred for typed business contracts. Generic CLR helpers do not automatically provide native dictionary evaluation. Shared schema-driven untyped evaluation requires its own parity-tested FUSE helper, not separate provider-specific evaluators.
