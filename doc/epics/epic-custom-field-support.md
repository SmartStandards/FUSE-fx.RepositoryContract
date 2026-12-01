# Epic: Custom Field (Extension Field) Support

Status: **idea / ready for refinement** (not an active requirement yet, see [requirements](../requirements.md)).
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

A static extension method `TValue GetXxx(this TEntity extendee)` cannot be analyzed reliably (compiled IL), so the field
name must be **declared**:

```csharp
[ExtensionField("Foo")]
public static string GetFoo(this WorkItem extendee) {
	return extendee.GetField<string>("Foo");
}
```

- The attribute (proposed name `ExtensionFieldAttribute`, placement to be decided: `FUSE-fx.EntityAnnotations` is preferred because ModelReader needs it as well) marks the method as accessor for field `Foo`.
- Optional **naming fallback** (opt-in, e.g. via an assembly- or class-level attribute): `Get<Name>(this T)` maps to field `<Name>`. Without opt-in the attribute is mandatory, to avoid accidental matches with ordinary helper methods.
- The matching setter `Set<Name>(this T, TValue)` carries the same attribute; it is not needed for querying, but allows ModelReader to describe the field as writable (G6).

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

- `FieldSchema` gets a flag `IsExtensionField` (name to be decided) plus the declared type name.
- ModelReader discovers extension fields from `[ExtensionField]` accessor methods (getter = readable, setter = writable) and from optional class-level declarations.
- `ISchemaProvider` implementations may additionally return **runtime-discovered** extension fields (e.g. a connector loading the field list of an Azure DevOps organization).

## 6. Requirements

| Id | Requirement | Source |
|---|---|---|
| R1 | `GetField<TValue>(name)` and `this[name]` in predicates produce a `FieldPredicate` with `FieldName = name`. | G1 |
| R2 | `[ExtensionField("Foo")]` accessor extension methods produce `FieldName = "Foo"`. | G2 |
| R3 | Collection-typed fields support element membership via `Contains`. | G3 |
| R4 | In-memory evaluation of extension fields via tree -> LINQ. | G4 |
| R5 | Unambiguous representation of extension field names containing dots. | G5 |
| R6 | Extension fields are describable and discoverable in ModelDescription / ModelReader. | G6 |
| R7 | Unsupported constructs, fields or operators raise `NotSupportedException` in builders and repositories (documented contract rule). | G7 |
| R8 | The same-field-OR rule of `ExpressionTree.Predicates` is verified, tested and documented (or deprecated). | F6 |
| R9 | All rules are covered by MSTest tests in both directions (LINQ -> tree, tree -> LINQ) for net48, net8.0 and net10.0. | quality |

## 7. Affected repositories

| Repository | Change |
|---|---|
| `FUSE-fx.RepositoryContract` | `ExpressionTreeBuilder.2Tree.cs` (accessor recognition, collection membership, name escaping), `ExpressionTreeBuilder.2Linq.cs` (extension field evaluation), `doc/query-operators.md` (semantics, error rule), tests. |
| `FUSE-fx.EntityAnnotations` | `ExtensionFieldAttribute` (if placed there). |
| `FUSE-fx.ModelDescription` | Extension field flag on `FieldSchema`. |
| `FUSE-fx.ModelReader` | Discovery of extension fields from accessor methods / attributes. |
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

- Placement of `ExtensionFieldAttribute` (EntityAnnotations vs. RepositoryContract).
- `Contains` with element semantics vs. a dedicated operator (5.3).
- Escaping syntax for dotted names (5.4) and whether it must be visible on the wire (UJMW clients, TypeScript).
- Is the naming fallback `Get<Name>` (5.2) wanted at all?
- Should `RepositoryCapabilities` advertise extension field support (e.g. `SupportsExtensionFieldFilters`) so that callers can detect it before sending such filters?
