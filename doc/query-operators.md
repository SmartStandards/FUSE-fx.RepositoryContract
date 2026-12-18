# Query Operator Description

Behaviors per DataType:

| Operator | Numeric | String | Date | Bool | Collection (e.g. Tags) |
|----------|---------|--------|------|------|------------------------|
| ==       | **Equal** | **Equal** | **Equal** | **Equal** | *invalid* (only `== null`) |
| !=       | **NotEqual** | **NotEqual** | **NotEqual** | **NotEqual** | *invalid* (only `!= null`) |
| <           | **Less** | *invalid*  | **Less**| *invalid* | *invalid* |
| <=           | **LessOrEqual** | **SubstringOf** | **LessOrEqual** | *invalid* | *invalid* |
| >           | **Greater** | *invalid*  | **Greater** | *invalid* | *invalid* |
| >=          | **GreaterOrEqual** | **Contains** | **GreaterOrEqual** | *invalid* | **Contains element** |
| \|\*         | *invalid* | **StartsWith** | *invalid* | *invalid* | *invalid* |
| \*\|        | *invalid* | **EndsWith** | *invalid* | *invalid* | *invalid* |
| in         | \*array-only | \*array-only | \*array-only | \*array-only | *invalid* |

## Combination of predicates

All `Predicates` and `SubTree`s of an `ExpressionTree` node are combined strictly according to `MatchAll`
(AND for `true`, OR for `false`) and then negated if `Negate` is set. This also applies to multiple predicates
with the same `FieldName` - there is **no** implicit OR for the same field. Use an explicit `SubTree` with
`MatchAll = false` to express alternatives for one field.

> This is how all FUSE evaluators have always behaved. Only the debug output of `ExpressionTree.ToString()`
> groups same-field predicates visually with `||` (unchanged legacy format) - it is not a semantic reference.

## Field names and extension fields (custom fields)

- A dot in `FieldName` is a **navigation path** separator (`Address.City`).
- **Extension fields** (fields which are not known at compile time, e.g. backend-specific custom fields) are
  addressed by their name verbatim. Names containing dots are enclosed in **brackets** (`[Custom.Foo]`,
  `Sub.[Custom.Foo]`), see `ExtensionFieldName.Escape/Unescape/SplitPath`.
- LINQ -> tree (`BuildTreeFromLinqExpression`) recognizes these accessors on the lambda parameter
  (or on a navigation path rooted at it):
  - `x.GetField<TValue>("Name"[, defaultValue])` (the default value is ignored for querying),
  - the string indexer `x["Name"]`,
  - static convenience extension methods like `x.GetFoo()` - **no attribute needed**: the field name is read
    from the compiled IL body of the method (`ExtensionFieldAccessorAnalyzer`, analyzed once per method and cached).
    Only the trivial shape `return extendee.GetField<T>("Name");` or `return (T)extendee["Name"];` is accepted
    (literal or `const string`); any other body (computations, branches, `static readonly` names, `GetField`
    overloads with default value) raises a `NotSupportedException` naming the method and the reason.
  Boolean accessors used as predicate (`x.GetField<bool>("IsFoo")`) are translated into `IsFoo == true`.
- Collection-typed fields (well-known or extension) support element membership:
  `x.Tags.Contains("a")`, `Enumerable.Contains(x.Tags, "a")`, `x.GetField<string[]>("Labels").Contains("a")`
  are translated into `FieldOperators.Contains` (element semantics).
- `byte[]` fields (e.g. `RowVersion`) are **not** treated as collections: all comparison operators (including
  `>=`, which shares its value with `Contains`) compare the arrays by value (unsigned, big-endian; a plain number
  is accepted as numeric rowversion). Element membership on a `byte[]` field (`x.RowVersion.Contains(b)`) raises a
  `NotSupportedException` in LINQ -> tree.
- Tree -> LINQ (`BuildLinqExpressionFromTree`, used by in-memory/LINQ based repositories) resolves a bracketed
  segment - or, as fallback for hand-written trees, a segment which is not a property - through the entity's
  `GetField<object>(name)` method or string indexer and evaluates it via `ExtensionFieldEvaluator`
  (type-aware comparison, JSON bag values like `JValue`/`JArray`/`JsonElement` are normalized).
  A **missing** extension field is `null` (SQL `NULL` semantics: only `== null` / `!= value` match).

## Error semantics (contract rule)

Builders and repository implementations must raise a `NotSupportedException` for any unsupported construct,
field or operator. A predicate must **never be dropped silently** - this would broaden AND queries and narrow
OR queries.

> Backward compatibility: for expression shapes that were already handled before extension field support,
> the existing exception types are kept (e.g. `InvalidOperationException` for unknown field paths).

