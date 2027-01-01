# Extension Fields (Custom Fields) in Queries

## Abstract and motivation

Many backends (ticket systems, CRMs, DMS, dynamic EF models) allow fields that are **not known at compile time**:
custom fields, additional attributes, tenant-specific columns. Entities usually expose them through a field bag,
for example `GetField<T>(string)` or a string indexer.

FUSE-fx supports these fields end-to-end in the query pipeline:

- **LINQ -> `ExpressionTree`**: predicates like `x => x.GetField<string>("Customer") == "ACME"` are translated into
	transportable `ExpressionTree`/`FieldPredicate` DTOs that can be sent to any `IRepository<TEntity, TKey>`
	(including remote access via UJMW).
- **`ExpressionTree` -> LINQ**: received trees are turned back into executable predicates, so in-memory
	repositories and LINQ providers can evaluate extension fields too.

The design goal: **dynamic, convention-based, no attributes, no schema flags, no breaking change.** Entities that
do not follow the conventions keep their previous behavior; invalid conventions are rejected with a clear error
instead of producing silently wrong filters.

## Why this approach

| Alternative | Problem | FUSE-fx approach |
|---|---|---|
| `[ExtensionField("Customer")]` attribute on convenience methods | Duplicates the field-name literal; pollutes universal entities and schemas with backend knowledge | The field name is read from the compiled IL of the convenience method |
| `IsExtensionField` flag in `FieldSchema` | Static schema pollution; schemas of universal entities must stay backend-agnostic | Extension fields are ordinary `FieldSchema` entries delivered at runtime by the repository's `ISchemaProvider` |
| Reflection over convenience methods to build schemas | Ties the schema to a specific client assembly | Schema comes only from the backend/connector at runtime |
| Guessing on unknown method bodies | Silently wrong filters | Strict shape validation, `NotSupportedException` with method name and reason |
| Re-analyzing per query | Reflection/IL cost on every call | Results (positive and negative) are cached per `MethodInfo` and per entity `Type` |

## Getting started

### 1. Give the entity a field accessor

Provide **one** of the following (both is fine; `GetField` is preferred):

```csharp
public class WorkItem {

	private Dictionary<string, object> _AdditionalFields = new Dictionary<string, object>();

	// Overloads instead of an optional parameter:
	// C# expression trees reject calls with optional arguments (CS0854).
	public TValue GetField<TValue>(string fieldName) {
		return this.GetField<TValue>(fieldName, default(TValue));
	}

	public TValue GetField<TValue>(string fieldName, TValue defaultValue) {

		object value;
		if (!_AdditionalFields.TryGetValue(fieldName, out value) || value == null) {
			return defaultValue;
		}

		return (TValue)value;
	}

	public object this[string fieldName] {
		get {
			return this.GetField<object>(fieldName);
		}
	}

}
```

### 2. Query with LINQ

```csharp
Expression<Func<WorkItem, bool>> predicate = (x) => x.GetField<string>("Customer") == "ACME";
ExpressionTree tree = ExpressionTreeMapper.BuildTreeFromLinqExpression(predicate);
```

The tree contains a `FieldPredicate` with `FieldName = "Customer"`, operator `=` and value `"ACME"`.

### 3. Evaluate a received tree

```csharp
Func<WorkItem, bool> compiled = ExpressionTreeMapper.BuildLinqExpressionFromTree<WorkItem>(tree, false).Compile();
WorkItem[] result = items.Where(compiled).ToArray();
```

## Supported accessor forms (LINQ -> tree)

| Form | Example | Notes |
|---|---|---|
| Generic accessor | `x.GetField<string>("Customer")` | Field name may also come from a captured variable/closure |
| Accessor with default | `x.GetField<int>("Prio", 3)` | The default value is ignored for querying |
| String indexer | `(string)x["Customer"]` | Casts are allowed |
| Convenience extension method | `x.GetCustomer()` | See conventions below |
| Navigation path | `x.Parent.GetField<string>("Customer")` | Produces `Parent.Customer` |
| Boolean predicate | `x.GetField<bool>("IsUrgent")` / `!x.GetIsUrgent()` | Translated to `IsUrgent == true` / `== false` |
| Collection membership | `x.GetField<string[]>("Labels").Contains("a")` | Element semantics, also `Enumerable.Contains(...)` |

All regular operators (comparison, `In`, string operators such as `StartsWith`/`Contains`/`EndsWith`) work on
extension fields exactly as on normal properties; see [query operators](query-operators.md).

## Convenience extension methods - the convention

Convenience methods make business code readable without any attribute:

```csharp
public static class WorkItemExtensions {

	public const string CustomerFieldName = "Custom.Customer";

	public static string GetCustomer(this WorkItem extendee) {
		return extendee.GetField<string>(CustomerFieldName);
	}

	public static int GetPriority(this WorkItem extendee) {
		return (int)extendee["Priority"];
	}

}
```

The method is accepted **only** if its body has exactly this trivial shape:

- `return extendee.GetField<T>("Name");` or
- `return (T)extendee["Name"];` (casts/unboxing allowed)
- the field name is a string literal or a `const string` (the compiler inlines it)
- Debug and Release compilation shapes are both recognized.

Anything else is **rejected** with a `NotSupportedException` naming the method and the reason, e.g.:

- computations, branches, additional calls, string concatenation
- names from `static readonly` fields, properties or method parameters
- a `GetField` call on an object other than the extendee
- values depending on additional parameters

Rejection is intentional: an unknown method cannot be translated to a backend filter safely.

## Field names with dots

Extension field names may contain dots (`Custom.Customer`). Inside an `ExpressionTree` such names are enclosed in
brackets to distinguish them from navigation paths:

| Name | Path | Escaped form |
|---|---|---|
| `Customer` | root | `Customer` |
| `Custom.Customer` | root | `[Custom.Customer]` |
| `Custom.Customer` | via `Parent` | `Parent.[Custom.Customer]` |

Use `ExtensionFieldName.Escape`, `Unescape` and `SplitPath` when building or parsing names manually.
On evaluation, an unescaped dotted name that is no navigation path is accepted as fallback.

## Evaluation semantics (tree -> LINQ)

- The accessor is resolved once per entity `Type` and cached (also negative results): `GetField<object>(string)`
	is preferred, a readable string indexer is the fallback.
- Bracketed segments and segments that are no CLR property are read through that accessor and compared by
	`ExtensionFieldEvaluator`:
	- numeric values are compared by value, independent of the storage type (`int` vs. `long` vs. `decimal`)
	- dates and booleans are compared semantically; case-insensitive string comparison is honored
	- **a missing field is `null`** (SQL `NULL` semantics: only `== null` and `!= value` match)
	- `Contains` on collection-typed values has element semantics
- Several predicates on the same field are combined strictly by `MatchAll` (no implicit OR).
- Entities **without** an accessor keep the legacy behavior: an unknown property or an escaped name raises
	`InvalidOperationException` (exactly as before).
- `Contains` on a normal (non-extension) field keeps its legacy meaning (substring for strings, `GreaterOrEqual`
	for comparable types); element semantics apply only to collection types, which were not supported before.
	`byte[]` (e.g. `RowVersion`) is excluded and keeps its value-based comparison (`>=` = `GreaterOrEqual`).
- All previously supported LINQ expressions produce identical trees, results and exceptions
	(pinned by `BackwardCompatibilityTests`).

## Schemas

There is **no** `IsExtensionField` flag and no attribute. Extension fields are ordinary `FieldSchema` entries
which the repository or connector returns at runtime through its `ISchemaProvider`. Clients (UI, tooling) do
not need to know whether a field is static or dynamic. Never derive schemas from convenience methods via
reflection - universal entities must stay backend-agnostic.

## Advanced example

A UI client filters work items of a ticket backend by a tenant-specific custom field and a label, sends the
tree via UJMW, and the in-memory test double evaluates it identically:

```csharp
Expression<Func<WorkItem, bool>> predicate = (x) =>
	x.Parent.GetCustomer() == "ACME" &&
	x.GetField<string[]>("Labels").Contains("urgent") &&
	x.GetField<decimal>("Budget") >= 1000;

ExpressionTree tree = ExpressionTreeMapper.BuildTreeFromLinqExpression(predicate);
// -> Parent.[Custom.Customer] = 'ACME' AND Labels contains 'urgent' AND Budget >= 1000

WorkItem[] remoteResult = repository.GetEntities(tree, new string[0], 100, 0);

Func<WorkItem, bool> local = ExpressionTreeMapper.BuildLinqExpressionFromTree<WorkItem>(tree, true).Compile();
WorkItem[] localResult = inMemoryItems.Where(local).ToArray();
```

Rationale: business code stays strongly readable (`GetCustomer()`), the field name exists exactly once (in the
`const`), the wire format stays a plain DTO, and both the backend and local evaluation share the same semantics.

## Requirements

| # | Requirement | Realized by |
|---|---|---|
| R1 | No attribute, field name defined only once | IL analysis of convenience methods |
| R2 | No schema pollution / no `IsExtensionField` | Runtime `FieldSchema` via `ISchemaProvider` |
| R3 | No breaking change for entities without accessor | Fallback to legacy property resolution |
| R4 | Robustness on violated conventions | `NotSupportedException` with method name and reason |
| R5 | Performance | Cached analysis per `MethodInfo` and accessor lookup per `Type`, including negative results |
| R6 | Dotted names | Bracket escaping via `ExtensionFieldName` |
| R7 | Collection fields | Element semantics for `Contains` |
| R8 | Missing fields | Evaluated as `null` |
| R9 | Target frameworks | `net48`, `net8.0`, `net10.0` (C# 7.3 compatible source) |

## Most important artifacts (bottom-up)

| Artifact | Responsibility |
|---|---|
| `ExtensionFieldName` | Escapes, unescapes and splits dotted field names / paths |
| `ExtensionFieldEvaluator` | Type-tolerant runtime comparison of extension field values (null, numeric, date, collection) |
| `ExtensionFieldAccessorAnalyzer` | Recognizes `GetField`/indexer accessors, reads field names from the IL of convenience methods, caches results per `MethodInfo` and resolves/caches the instance accessor per `Type` |
| `ExpressionTreeBuilder` (LINQ -> tree) | Translates accessor calls into `FieldPredicate`s |
| `ExpressionTreeBuilder` (tree -> LINQ) | Builds accessor calls for extension segments and evaluates them via `ExtensionFieldEvaluator` |
| `ExpressionTreeMapper` | Public entry points `BuildTreeFromLinqExpression` and `BuildLinqExpressionFromTree<T>` |

See also: [query operators](query-operators.md), [epic: custom field support](epics/epic-custom-field-support.md).
