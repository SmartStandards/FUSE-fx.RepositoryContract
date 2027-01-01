# Public repository implementation helpers

External repository implementations are intended consumers of the canonical FUSE helpers. Reuse these public APIs rather than copying or independently implementing FUSE query semantics. This is an additive accessibility change; existing algorithms, namespaces and signatures are unchanged.

| Public helper | Namespace | Purpose |
|---|---|---|
| ExpressionTreeMapper.BuildLinqExpressionFromTree<TEntity> | System.Data.Fuse.LinqSupport | Canonical structured filter evaluation |
| ExpressionTreeMapper.BuildTreeFromLinqExpression<TEntity> | System.Data.Fuse.LinqSupport | LINQ to FUSE filter translation |
| RepositoryExpressionExtensions.ApplySorting / ApplyPaging | System.Data.Fuse.LinqSupport | Canonical sort before paging |
| TextualSearchExpressionHelper.WhereContentContains | System.Data.Fuse.LinqSupport | Canonical text search |
| SelectorMapper | System.Data.Fuse.Convenience | Selector extraction, typed projections and field dictionaries |
| EntityToDictionaryMapper<TEntity> | System.Data.Fuse.Convenience | Cached CLR property getters for typed field projections |
| ConversionHelper | System.Data.Fuse.Convenience | Schema-aware key and label mapping |

Example for a typed local read model:

```csharp
using System;
using System.Collections.Generic;
using System.Data.Fuse;
using System.Data.Fuse.LinqSupport;
using System.Data.Fuse.Convenience;
using System.Linq;

public static class RepositoryQueryExample {
  /// <summary>Executes a FUSE query over detached records.</summary>
  public static Dictionary<string, object>[] Query<TEntity>(
    TEntity[] records, ExpressionTree filter, string[] sortedBy,
    int limit, int skip, string[] fields, bool matchStringsCaseInsensitive
  ) where TEntity : class {
    Func<TEntity, bool> predicate = ExpressionTreeMapper
      .BuildLinqExpressionFromTree<TEntity>(filter, matchStringsCaseInsensitive)
      .Compile();
    EntityToDictionaryMapper<TEntity> mapper = new EntityToDictionaryMapper<TEntity>();
    return records.Where(predicate).ApplySorting(sortedBy).ApplyPaging(limit, skip)
      .Select((entity) => mapper.MapEntityToDictionary(entity, fields)).ToArray();
  }
}
```

The consumer remains responsible for authorization, active schema validation, backend capabilities, consistent case sensitivity, safe candidate reduction, and the original IRepository contract (including ordered missing-key slots). A backend may execute equivalent native queries; verify parity before optimizing. These helpers do not themselves enforce schema visibility or access control.

## Native untyped and universal implementations

IUniversalRepository is the existing contract for schema-agnostic infrastructure. Where a backend already stores schema-described field dictionaries or JSON documents, a native universal implementation is legitimate and may avoid expensive runtime type generation and typed-repository adapters. It must preserve exactly the same FUSE field operators, grouping, null/missing behavior, sorting, paging, key and projection semantics. The typed IRepository remains preferred for statically typed business contracts. Both adapters should share the same backend engine and semantic implementation.

The exposed helpers above are CLR-generic; they are not yet a schema-driven dictionary evaluator. Do not assume that applying them to Dictionary<string, object> provides equivalent field resolution. A shared native untyped query helper is a separate FUSE capability to design and verify with typed/untyped parity tests; do not introduce a competing evaluator in each storage provider. No existing contracts are changed by this accessibility increment.

## Schema-driven filter access

The additive three-argument `ExpressionTreeMapper.BuildLinqExpressionFromTree<TRecord>` overload accepts a typed field-access expression factory. It uses the same grouping and operator implementation as the CLR overload. Native repositories supply schema-validated field expressions, including correct nullable CLR scalar types; they must not implement an independent predicate interpreter. Text search, sorting and extension-field-specific behavior still require separate parity validation.

### Schema-driven sorting and textual search

The public ApplySorting overload accepts a typed field-access expression factory and shares the original sort grammar and LINQ ordering methods. BuildSearchExpression accepts an explicit array of eligible field names and Filterability values plus the same expression factory. It uses the original scalar parsing and property comparison logic. Schema-driven consumers must supply accurate effective filterability metadata; a schema that does not encode CLR annotation fallback cannot establish complete text-search parity. No runtime type generation is required. Cache compiled expressions within the schema lifetime, not globally by record CLR type.
