# Epic: Custom Field (Extension Field) Support

Status: **implemented in FUSE-fx.RepositoryContract** (R1-R5, R7-R9); R6 (ModelDescription / ModelReader) is a follow-up
in the respective repositories - see section 10.
Origin: hardening of the Azure DevOps connector in `UniversalWorkItem` (local: `C:\GIT-TK\UniversalWorkItem`), which must
query and write numerous backend-specific custom fields of work items.

## 1. Motivation

Many FUSE entities are **open contracts**: besides their well-known properties they carry an extension bag
(`[JsonExtensionData] IDictionary<string, object> AdditionalFields`) for fields that are not known at compile time -
schema extensions, customer-specific fields, or fields of a foreign backend (e.g. Azure DevOps `Custom.Xyz`,
`Microsoft.VSTS.Common.Priority`, `WEF_<guid>_Kanban.Column`).

Such entities expose a **standard accessor pattern**:

```csharp
public TValue GetField<TValue>(string fieldName, TValue defaultValue = default(TValue));
public void SetField<TValue>(string fieldName, TValue value);
public object this[string fieldName] { get; set; }
```

and consumers usually wrap the field names in **convenience extension methods** that declare the field name once:

```csharp
public static string GetFoo(this WorkItem extendee) {
	return extendee.GetField<string>("Foo");
}

public static void SetFoo(this WorkItem extendee, string value) {
	extendee.SetField<string>("Foo", value);
}
```

Today none of these patterns can be used in FUSE queries. Extension fields can only be addressed by building
`ExpressionTree`/`FieldPredicate` objects manually with a string field name, which is error-prone, untyped and
invisible to schema-driven tooling (UShell filters, ModelDescription, ModelReader).

## 2. Current state (findings, FUSE-fx.RepositoryContract 3.0.2)

| # | Area | Finding | Impact |
|---|---|---|---|
| F1 | LINQ -> tree (`ExpressionTreeBuilder.2Tree.cs`) | Fields are recognized only as member access rooted at the lambda parameter (`x.Prop`, `x.Sub.Prop`, `IsMemberAccessOnParameter`). | `x.GetField<string>("Foo") == "a"`, `x["Foo"]`, `x.GetFoo()` throw `NotSupportedException("Unsupported method call in predicate: ...")`. Good: nothing is silently dropped. |
| F2 | LINQ -> tree | `Contains` is supported for `string.Contains` (field is the instance) and `Enumerable.Contains(constantCollection, x.Field)` (IN). | `x.Tags.Contains("urgent")` (collection-typed **field** containing a constant) is not supported - tag queries are impossible via LINQ. |
| F3 | Tree -> LINQ (`ExpressionTreeBuilder.2Linq.cs`) | Field names are resolved strictly via `Type.GetProperty` along a dot path; unknown names throw `InvalidOperationException`. | In-memory / LINQ-based repositories cannot evaluate extension fields at all. |
| F4 | Field naming | A dot in `FieldPredicate.FieldName` means **navigation path** (`Sub.Prop`). | Backend reference names that contain dots (Azure DevOps `Custom.Foo`, `System.IterationPath`) collide with the navigation-path syntax. |
| F5 | Operator semantics | `FieldOperators.Contains` is documented as "valid for STRINGs (other types: GreaterOrEqual)". | No defined semantics for collection-typed fields (tags, multi-value fields). |
| F6 | Operator semantics | `ExpressionTree.Predicates`: multiple predicates with the same `FieldName` and `MatchAll=true` are documented to form a subordinated OR. | Surprising rule that repository implementations easily get wrong (the UWI Azure DevOps connector joins them with AND). Must be verified against `2Linq` and documented prominently, or deprecated in favour of explicit `SubTree`s. |
| F7 | Schema | `FUSE-fx.ModelDescription` `FieldSchema` has no notion of extension fields; `FUSE-fx.ModelReader` only reflects properties. | Extension fields are invisible to schema-driven UIs and validators. |
| F8 | Versions | `UniversalWorkItem` still references `FUSE-fx.RepositoryContract` **1.0.2** (`FieldPredicate.Value`, `ExpressionTreeMapper`), while this repository is at **3.0.2** (`FieldPredicate.ValueSerialized`, `ExpressionTreeBuilder`). | Consumers must upgrade to benefit; the upgrade itself is a breaking change for connectors reading `FieldPredicate.Value`. |

## 3. Goals

- **G1** Extension fields can be used in LINQ predicates via `GetField<TValue>(name[, default])` and the string indexer `this[name]`.
- **G2** Extension fields can be used via **convenience extension methods** that declare the field name (`GetFoo(this T)`), so that call sites never repeat magic strings.
- **G3** Collection-typed fields (well-known or extension) support element membership: `x.Tags.Contains("a")`, `x.GetField<string[]>("Labels").Contains("a")`.
- **G4** Tree -> LINQ evaluates extension fields for in-memory repositories (missing field = `null`, same semantics as SQL `NULL`).
- **G5** Field names with dots that are **not** navigation paths can be expressed unambiguously.
- **G6** Extension fields can be declared in the schema (ModelDescription) and discovered by ModelReader (from attributes and/or accessor extension methods), so UIs can offer them as filter/sort/column candidates.
- **G7** Hard error semantics are a documented guarantee for builders **and** for repository implementations: an unsupported construct, field or operator must raise `NotSupportedException`; it must never be dropped silently (silently dropped predicates broaden AND queries and narrow OR queries).

## 4. Non-goals

- Change tracking of entities.
- Automatic type inference of extension fields from data; the type comes from the accessor (`TValue`) or from the schema.
- Backend-specific name mapping (e.g. `Foo` -> `Custom.Foo` in Azure DevOps). This stays in the repository implementation; FUSE only transports the declared field name.

## 5. Conventions (proposal)

### 5.1 Accessor method convention (G1)

An instance method is treated as a **field accessor** when all of the following hold:

| Rule | Detail |
|---|---|
| Name | `GetField` (exact) |
| Shape | generic with one type argument `TValue`; first parameter `string`; optional second parameter `TValue` (default) |
| Field name argument | must evaluate to a constant (closure captures allowed, same as values today) |
| Target | rooted at the lambda parameter (same rule as `IsMemberAccessOnParameter`) |

The string indexer (`get_Item(string)`) is treated identically with `TValue = object`.
The resulting `FieldPredicate.FieldName` is the given field name **verbatim** (see 5.4 for dots).
The default value argument is ignored for querying (a missing field compares as `null`).

### 5.2 Convenience extension methods (G2)

Consumers declare the field name **once** - inside the body of their convenience method:

```csharp
public static string GetFoo(this WorkItem extendee) {
	return extendee.GetField<string>("Foo");
}
```

A LINQ expression tree only contains the *call* of `GetFoo`, not its body. The builder therefore reads the field name
directly from the compiled **IL** of the method (`LinqSupport/ExtensionFieldAccessorAnalyzer.cs`) - no attribute, no
duplicated field name, no naming convention guessing:

- Accepted is only the trivial shape `ldarg.0 / ldstr "Foo" / call(virt) GetField<T>(string) | get_Item(string) [/ cast] / ret`
	(Debug artifacts `nop`, `stloc/br/ldloc` are ignored; `const string` names are inlined by the compiler and therefore supported).
- Everything else is **rejected** with `NotSupportedException` (computations, branches, `static readonly` names,
	`GetField` overloads with default value, methods without IL body) - never guessed.
- Each method is analyzed **once per process**; accepted and rejected results are cached in a lock-free
	`ConcurrentDictionary<MethodInfo, ...>`, so repeated translations cost a single dictionary lookup.
- Rejected alternatives: a declaring attribute `[ExtensionField("Foo")]` (duplicates the field name),
	a naming fallback `Get<Name>` (guessing, may silently produce wrong filters).

### 5.3 Collection membership (G3)

- `Enumerable.Contains(x.CollectionField, constant)` and instance `ICollection<T>.Contains(constant)` on a collection-typed field translate to `FieldOperators.Contains` with **element** semantics, documented in `query-operators.md`:
	- string field: substring match (unchanged),
	- collection field: "collection contains an element equal to value".
- Alternative to decide: a dedicated operator (e.g. `HasElement`) to keep `Contains` purely string-based. Decision criterion: compatibility of existing repository implementations that only know `Contains` for strings.
- `x.Tags.Any((t) => t == "a")` may be added later with the same translation.

### 5.4 Field names with dots (G5)

Proposal (to be decided):

1. **Resolution order** in tree -> LINQ: navigation path first; if the first segment is not a property, treat the whole name as extension field.
2. **Explicit escaping**: an extension field name is enclosed in brackets, e.g. `[Custom.Foo]` (same visual syntax as WIQL/SQL), produced automatically by the accessor convention whenever the name contains a dot.

Option 2 is unambiguous and recommended; option 1 is a fallback for hand-written trees.

### 5.5 Tree -> LINQ evaluation (G4)

- Extension field access is emitted as a call to the entity's `GetField<object>` (or indexer) and compared through a value converter that applies the same rules as `FieldPredicate` value deserialization (numbers, dates, booleans, strings, arrays).
- Missing field = `null`; comparisons follow the existing null semantics of `2Linq`.
- Entities without accessor convention: unchanged behavior (`InvalidOperationException` for unknown fields).

### 5.6 Schema (G6)

- **No schema flag** (`IsExtensionField` or similar) is required (decided). Recognition is purely dynamic via the
  accessor conventions (`GetField<T>`, string indexer, trivial convenience methods); runtime-provided extension
  fields appear as ordinary `FieldSchema` entries. Entities not fulfilling the conventions keep their previous
  behavior (no breaking change); non-conforming accessors are rejected with `NotSupportedException`, never guessed.
- Extension fields are installation/tenant specific and only known **at runtime**. Their schema is therefore provided
  by `ISchemaProvider` implementations of the repository / connector (e.g. loading the field list of an Azure DevOps
  organization) - **not** by reflecting convenience methods (ModelReader). Otherwise universal entities would be
  polluted with the specifics of one backend installation.

## 6. Requirements

| Id | Requirement | Source |
|---|---|---|
| R1 | `GetField<TValue>(name)` and `this[name]` in predicates produce a `FieldPredicate` with `FieldName = name`. | G1 |
| R2 | Trivial convenience accessor extension methods (`GetFoo(this T)` returning `GetField<T>("Foo")`) produce `FieldName = "Foo"`; the name is read from the IL body. | G2 |
| R3 | Collection-typed fields support element membership via `Contains`. | G3 |
| R4 | In-memory evaluation of extension fields via tree -> LINQ. | G4 |
| R5 | Unambiguous representation of extension field names containing dots. | G5 |
| R6 | Extension fields are provided at runtime by `ISchemaProvider` implementations as ordinary `FieldSchema` entries (no schema flag). | G6 |
| R7 | Unsupported constructs, fields or operators raise `NotSupportedException` in builders and repositories (documented contract rule). | G7 |
| R8 | The same-field-OR rule of `ExpressionTree.Predicates` is verified, tested and documented (or deprecated). | F6 |
| R9 | All rules are covered by MSTest tests in both directions (LINQ -> tree, tree -> LINQ) for net48, net8.0 and net10.0. | quality |

## 7. Affected repositories

| Repository | Change |
|---|---|
| `FUSE-fx.RepositoryContract` | `ExpressionTreeBuilder.2Tree.cs` (accessor recognition, collection membership, name escaping), `ExpressionTreeBuilder.2Linq.cs` (extension field evaluation), `doc/query-operators.md` (semantics, error rule), tests. |
| `FUSE-fx.ModelDescription` | No change (no schema flag required). |
| Repository / connector implementations | Runtime schema of extension fields via `ISchemaProvider`. |
| Consumers (e.g. `UniversalWorkItem`) | Upgrade from `FUSE-fx.RepositoryContract` 1.0.2 to 3.x (`FieldPredicate.Value` -> `ValueSerialized`), backend name mapping, connector-side `NotSupportedException` guarantee. |

## 8. Acceptance examples

```csharp
// G1
ExpressionTree t1 = ExpressionTreeBuilder.BuildTreeFromLinqExpression<WorkItem>(
	(x) => x.GetField<string>("Custom.Customer") == "ACME" && !(x.ProgressState == "Done")
);
// -> AND( [Custom.Customer] = "ACME", NOT( ProgressState = "Done" ) )

// G2
ExpressionTree t2 = ExpressionTreeBuilder.BuildTreeFromLinqExpression<WorkItem>(
	(x) => x.GetFoo().Contains("bar") || x.GetFoo() == null
);
// -> OR( Foo contains "bar", Foo = null )

// G3
ExpressionTree t3 = ExpressionTreeBuilder.BuildTreeFromLinqExpression<WorkItem>(
	(x) => x.Tags.Contains("urgent") && !x.Tags.Contains("blocked")
);
// -> AND( Tags contains-element "urgent", NOT( Tags contains-element "blocked" ) )
```

## 9. Open questions

- `Contains` with element semantics vs. a dedicated operator (5.3).
- Escaping syntax for dotted names (5.4) and whether it must be visible on the wire (UJMW clients, TypeScript).
- Is the naming fallback `Get<Name>` (5.2) wanted at all? -> No (decided, see 5.2).
- Should `RepositoryCapabilities` advertise extension field support (e.g. `SupportsExtensionFieldFilters`) so that callers can detect it before sending such filters?

## 10. Implementation status (decisions taken)

| Item | Decision / implementation |
|---|---|
| Convenience accessors (R2) | No attribute. `LinqSupport/ExtensionFieldAccessorAnalyzer.cs` reads the field name literal from the IL body of trivial accessor methods (see 5.2); results (accepted and rejected) are cached per `MethodInfo`. Verified with real Debug and Release builds plus hand-written IL shapes. |
| Accessor recognition (R1) | `ExpressionTreeBuilder.2Tree.cs`: `GetField<T>(name[, default])`, string indexer and convenience accessors; also on navigation paths (`x.Parent.GetField<..>(..)` -> `Parent.[Custom.Foo]`). Boolean accessors -> `== true`. Naming fallback `Get<Name>` was **not** implemented. Note: C# expression trees reject calls using *optional* arguments (CS0854), so entities should offer `GetField<T>(string)` as overload instead of an optional default parameter. |
| Collection membership (R3) | Reuses `FieldOperators.Contains` with element semantics (no new operator) - only for member types where the legacy `GreaterOrEqual` interpretation is not applicable (cached probe), so existing behavior is unchanged. `byte[]` is excluded explicitly, because it has a dedicated value-based comparison (`RowVersion >= x`). |
| Dotted names (R5) | Bracket escaping (`[Custom.Foo]`) via `ExtensionFieldName`; tree -> LINQ additionally falls back to an extension field when a segment is no property. |
| Tree -> LINQ (R4) | `ExpressionTreeBuilder.2Linq.cs` + `LinqSupport/ExtensionFieldEvaluator.cs` (type-aware comparison, JSON value normalization, missing = null, null navigation = null). |
| Error rule (R7) | Documented in `doc/query-operators.md`; builders throw `NotSupportedException` for the NEW constructs (non-trivial convenience methods, parameter-dependent extension field names/values, unsupported operators on extension fields). Unresolvable field paths keep the legacy `InvalidOperationException`, and all legacy expression shapes keep their legacy failure behavior. |
| Same-field rule (R8) | Deprecated: predicates are combined strictly according to `MatchAll` (matches the existing `2Linq` behavior); XML doc fixed. The output format of `ExpressionTree.ToString()` is kept unchanged (only the null-`SubTree` crash was fixed). |
| Backward compatibility | Guaranteed purely additive: legacy shapes are translated by legacy-first paths before extension field detection. Pinned by `BackwardCompatibilityTests` (verified against the original 3.0.2 sources: all pass except the intended null-`SubTree` bugfix). |
(net8: 282 tests / 0 failed; net48: 85 tests / 0 failed)
| Schema (R6) | Decided - no `IsExtensionField` flag; recognition is dynamic via conventions. Runtime schema is provided by the repository / connector via `ISchemaProvider` as ordinary fields (no reflection-based discovery). The tree -> LINQ instance accessor lookup is cached per type (`ExtensionFieldAccessorAnalyzer.TryGetInstanceAccessor`, including negative results). |
| Capabilities flag | Not added. |
