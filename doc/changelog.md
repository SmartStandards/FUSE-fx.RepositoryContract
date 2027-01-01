# Change log
This files contains a version history including all changes relevant for semantic Versioning...

*(it is automatically maintained using the ['KornSW-VersioningUtil'](https://github.com/KornSW/VersioningUtil))*



## Upcoming Changes

* First Ideas for a Caching-Repo



## v 3.1.6
released **2027-01-01**, including:
 - feat: add native synchronous typed and universal repository replication



## v 3.1.5
released **2026-12-31**, including:
 - feat: share FUSE sorting and textual search with schema-driven records



## v 3.1.4
released **2026-12-31**, including:
 - feat: share canonical predicate builder with schema-driven record access



## v 3.1.3
released **2026-12-31**, including:
 - feat: expose canonical query and projection helpers for external repositories



## v 3.1.2
released **2026-12-31**, including:
 - docs: define synchronous repository replication epic



## v 3.1.1
released **2026-12-18**, including:
 - **new Feature**: Byte Array Comparison + more FieldPredicate Factories.
 - **new Feature**: Extension field (custom field) support for queries: `GetField<TValue>(name[, default])`, string indexers and trivial convenience extension methods (like `GetFoo(this T)`) can now be used in LINQ predicates, dotted backend field names are escaped as `[Custom.Foo]`, collection-typed fields support element membership (`x.Tags.Contains("a")`; not applied to `byte[]`, which keeps its value-based comparison) and the in-memory evaluation (`ExpressionTreeMapper.BuildLinqExpressionFromTree`) resolves extension fields (missing field = `null`). Purely additive - all previously supported expressions produce identical trees, results and exceptions (pinned by `BackwardCompatibilityTests`); see [extension-fields.md](./extension-fields.md)
 - Fix: `ExpressionTree.ToString()` no longer throws a `NullReferenceException` when `SubTree` is null



## v 3.0.2
released **2026-08-31**, including:
 - Fix missing null-check in ExpressionTreeMapper



## v 3.0.1
released **2026-08-04**, including:
 - Fix nullable fields



## v 3.0.0
released **2026-07-14**, including:
 - Fix nach Breaking Change



## v 2.0.2
released **2026-07-02**, including:
 - Fix ApplyValuesOnAdd



## v 2.0.1
released **2026-06-18**, including:
 - fixed fieldpredicate serialize



## v 2.0.0
released **2026-05-29**, including:
 - **breaking Change**: removed "Value" property from FieldPredicate



## v 1.1.0
released **2026-05-29**, including:
 - **new Feature**: added AutoValue Feature to repository implementations
 - Fixed Bug in linq ExpressionTreeBuilder (constantValue)



## v 1.0.2
released **2026-05-21**, including:
 - Rebuild



## v 1.0.1

released **2026-05-21**, including:

- **breaking Change**: Removed reference to 'Linq.Dynamic'-Library and changed Behavior of all searchExpression-based methods away from logical expression-parsing to a generic OR-related filtering over all Entity-Field having a 'Content' semantic.
- Removed CSV-Helper and fixed peer-dependency info
- added .net10-Target
- (**MVP**-state is now reached)



## v 0.10.2
released **2026-05-13**, including:
 - new revision without significant changes



## v 0.10.1
released **2026-04-21**, including:
 - new revision without significant changes



## v 0.10.0
released **2026-03-03**, including:
 - Breaking Change: R�ckbau DynamicLinq Schritt1: Entfernung von CompileToDynamicLinq (Filtern)



## v 0.9.5
released **2026-03-03**, including:
 - new revision without significant changes



## v 0.9.4
released **2026-02-10**, including:
 - new revision without significant changes



## v 0.9.3
released **2026-02-09**, including:
 - Fix: UnsetIdentityFields entfernt



## v 0.9.2
released **2026-01-29**, including:
 - Fix: SelectorMapper (special case) and added more UnitTests



## v 0.9.1
released **2026-01-29**, including:
 - Fix: Selector-Predicate was not working for single property



## v 0.9.0
released **2026-01-29**, including:
 - Fix: **new Feature** 'matchStringsCaseInsensitive' had bug when resolving ToLower-MethodInfo



## v 0.8.2
released **2026-01-28**, including:
 - Concretized error-behaviour for 'Get...ByKeys'-Methods: here we want empty fields to keep array-indices constant!



## v 0.8.1
released **2026-01-27**, including:
 - fixed some UnitTests



## v 0.8.0
released **2026-01-23**, including:
 - **new Feature**: added more control for InMemoryRepository regarding the usage of Shared Virtual Dbs
 - centralized redundant Sorting and Paging methods
 - fixed dynamic-link problems
 - refactored parts of several classes to use clean Linq-Expressions instead of strings+Linq.Dynamic



## v 0.7.3
released **2026-01-22**, including:
 - fixed GetEntities can handle 'IN' (Contains) Expressions with Empty Arrays



## v 0.7.2
released **2026-01-22**, including:
 - fixed Linq-Support for variables within expressions



## v 0.7.1
released **2025-12-09**, including:
 - Fixed some query-issues for StartsWith and swapped operators



## v 0.7.0
released **2025-12-08**, including:
 - **new Feature**: Added 'RepositoryExpressionExtensions' (Linq-Support)



## v 0.6.3
released **2025-12-07**, including:
 - new revision without significant changes



## v 0.6.2
released **2025-12-07**, including:
 - new revision without significant changes



## v 0.6.1
released **2025-12-06**, including:
 - new revision without significant changes



## v 0.6.0
released **2025-12-05**, including:
 - Breaking Change: Refactored ModelVsEntityRepository



## v 0.5.16
released **2025-12-02**, including:
 - new revision without significant changes



## v 0.5.15
released **2025-12-02**, including:
 - new revision without significant changes



## v 0.5.14
released **2025-12-02**, including:
 - new revision without significant changes



## v 0.5.13
released **2025-11-03**, including:
 - new revision without significant changes



## v 0.5.12
released **2025-06-03**, including:
 - new revision without significant changes



## v 0.5.11
released **2025-06-03**, including:
 - cleaned solution structure



## v 0.5.10
released **2025-06-01**, including:
 - new revision without significant changes



## v 0.5.9
released **2025-05-29**, including:
 - new revision without significant changes



## v 0.5.8
released **2025-05-23**, including:
 - new revision without significant changes



## v 0.5.7
released **2025-05-17**, including:
 - new revision without significant changes



## v 0.5.6
released **2025-05-17**, including:
 - new revision without significant changes



## v 0.5.5
released **2025-05-17**, including:
 - new revision without significant changes



## v 0.5.4
released **2025-05-16**, including:
 - new revision without significant changes



## v 0.5.3
released **2025-05-07**, including:
 - Package-Updates (and removed major-version-constraint)



## v 0.5.2
released **2025-05-01**, including:
 - new revision without significant changes



## v 0.5.1
released **2025-04-26**, including:
 - new revision without significant changes



## v 0.5.0
released **2025-04-23**, including:
 - Breaking Change: Changed Value (object) in FieldPredicate to ValueSerialized (string)



## v 0.4.16
released **2025-04-23**, including:
 - new revision without significant changes



## v 0.4.15
released **2025-04-08**, including:
 - new revision without significant changes



## v 0.4.14
released **2025-03-23**, including:
 - new revision without significant changes



## v 0.4.13
released **2025-01-22**, including:
 - new revision without significant changes



## v 0.4.12
released **2025-01-21**, including:
 - new revision without significant changes



## v 0.4.11
released **2025-01-19**, including:
 - new revision without significant changes



## v 0.4.10
released **2025-01-19**, including:
 - new revision without significant changes



## v 0.4.9
released **2025-01-11**, including:
 - new revision without significant changes



## v 0.4.8
released **2024-11-16**, including:
 - new revision without significant changes



## v 0.4.7
released **2024-10-28**, including:
 - new revision without significant changes



## v 0.4.6
released **2024-10-25**, including:
 - new revision without significant changes



## v 0.4.5
released **2024-10-25**, including:
 - new revision without significant changes



## v 0.4.4
released **2024-10-12**, including:
 - new revision without significant changes



## v 0.4.3
released **2024-10-10**, including:
 - new revision without significant changes



## v 0.4.2
released **2024-10-09**, including:
 - new revision without significant changes



## v 0.4.1
released **2024-10-08**, including:
 - new revision without significant changes



## v 0.4.0
released **2024-10-08**, including:
 - **breaking Change**: Renamed Local... to InMemeory... Artefacts
 - **new Feature**: added 'IDbContextInstanceProvider' (+common implementations) to get IoC for DbContext lifetime handling
 - **new Feature**: added 'IEntityResolver' (+common implementations)  to get IoC for Resolving Entity-Types



## v 0.3.18
released **2024-10-07**, including:
 - new revision without significant changes



## v 0.3.17
released **2024-09-28**, including:
 - new revision without significant changes



## v 0.3.16
released **2024-09-27**, including:
 - new revision without significant changes



## v 0.3.15
released **2024-09-27**, including:
 - new revision without significant changes



## v 0.3.14
released **2024-09-27**, including:
 - new revision without significant changes



## v 0.3.13
released **2024-09-26**, including:
 - new revision without significant changes



## v 0.3.12
released **2024-09-23**, including:
 - new revision without significant changes



## v 0.3.11
released **2024-09-02**, including:
 - new revision without significant changes



## v 0.3.10
released **2024-07-23**, including:
 - new revision without significant changes



## v 0.3.9
released **2024-07-17**, including:
 - new revision without significant changes



## v 0.3.8
released **2024-07-17**, including:
 - new revision without significant changes



## v 0.3.7
released **2024-07-17**, including:
 - new revision without significant changes



## v 0.3.6
released **2024-05-13**, including:
 - new revision without significant changes



## v 0.3.5
released **2024-04-21**, including:
 - new revision without significant changes



## v 0.3.4
released **2024-04-21**, including:
 - new revision without significant changes



## v 0.3.3
released **2024-04-19**, including:
 - new revision without significant changes



## v 0.3.2
released **2024-04-18**, including:
 - new revision without significant changes



## v 0.3.1
released **2024-04-15**, including:
 - Minor Fixes.



 ## v 0.3.0
released **2024-03-12**, including:
 - **breaking Change**: Refactored contract (js). Implemented convenience + ef layer.




## v 0.2.1
released **2024-03-12**, including:
 - adjusted some details for the ExpressionTree



## v 0.2.0
released **2024-03-11**, including:
 - **breaking Change**: completely refactored the contract



## v 0.1.31
released **2024-02-15**, including:
 - new revision without significant changes



## v 0.1.30
released **2024-02-13**, including:
 - new revision without significant changes



## v 0.1.29
released **2024-02-13**, including:
 - new revision without significant changes



## v 0.1.28
released **2024-02-11**, including:
 - new revision without significant changes



## v 0.1.27
released **2024-02-08**, including:
 - new revision without significant changes



## v 0.1.26
released **2024-02-08**, including:
 - new revision without significant changes



## v 0.1.25
released **2024-02-03**, including:
 - new revision without significant changes



## v 0.1.24
released **2024-02-03**, including:
 - new revision without significant changes



## v 0.1.23
released **2024-01-31**, including:
 - new revision without significant changes



## v 0.1.22
released **2024-01-30**, including:
 - new revision without significant changes



## v 0.1.21
released **2024-01-28**, including:
 - new revision without significant changes



## v 0.1.20
released **2024-01-24**, including:
 - new revision without significant changes



## v 0.1.19
released **2024-01-24**, including:
 - new revision without significant changes



## v 0.1.18
released **2024-01-23**, including:
 - new revision without significant changes



## v 0.1.17
released **2024-01-20**, including:
 - new revision without significant changes



## v 0.1.16
released **2023-10-14**, including:
 - new revision without significant changes



## v 0.1.15
released **2023-10-14**, including:
 - new revision without significant changes



## v 0.1.14
released **2023-10-13**, including:
 - new revision without significant changes



## v 0.1.13
released **2023-10-10**, including:
 - new revision without significant changes



## v 0.1.12
released **2023-09-12**, including:
 - Repository Improvements



## v 0.1.11
released **2023-08-05**, including:
 - SimpleExpressionTree to Dynamic Linq and Sql



## v 0.1.10
released **2023-07-19**, including:
 - new revision without significant changes



## v 0.1.9
released **2023-07-15**, including:
 - new revision without significant changes



## v 0.1.8
released **2023-07-13**, including:
 - new revision without significant changes



## v 0.1.7
released **2023-07-08**, including:
 - DynamicLinqFIlter in IGenericRepository



## v 0.1.6
released **2023-07-05**, including:
 - Fix Simple Expression Tree 3



## v 0.1.5
released **2023-07-05**, including:
 - Fix Simple Expression Tree 2


## v 0.1.4
released **2023-07-05**, including:
 - new revision without significant changes



## v 0.1.3
released **2023-07-05**, including:
 - SimpleExpressionTree



## v 0.1.2
released **2023-06-29**, including:
 - new revision without significant changes



## v 0.1.1
released **2023-06-23**, including:
 - GenericEntityRepo Prototype



## v 0.1.0
released **2023-06-23**, including:
 - reorganized project structure



