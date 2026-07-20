# API Reference

This document describes the current public API and JSON contract of
`SqlKata.JsonQuery`. Runtime behavior is defined by the implementation and tests;
the generated relation-specific schema is guidance for callers.

## Public Surface

```csharp
[Flags]
public enum QueryCapability

public sealed class QueryColumns
{
    public static QueryColumns.Builder CreateBuilder();

    public sealed class Builder
    {
        public Builder();
        public Builder Text(string name);
        public Builder Text(string name, QueryCapability capabilities);
        public Builder Number(string name);
        public Builder Number(string name, QueryCapability capabilities);
        public Builder Date(string name);
        public Builder Date(string name, QueryCapability capabilities);
        public Builder Bool(string name);
        public Builder Bool(string name, QueryCapability capabilities);
        public QueryColumns Build();
    }
}

public sealed record JsonQueryLimits
{
    public static JsonQueryLimits Default { get; }
    public static JsonQueryLimits None { get; }
    public int MaxJsonLength { get; init; }
    public int MaxFilterDepth { get; init; }
    public int MaxFilterConditions { get; init; }
    public int MaxInValues { get; init; }
    public int? MaxLimit { get; init; }
}

public static class JsonQuerySchema
{
    public static JsonElement Create(QueryColumns columns);
    public static JsonElement Create(QueryColumns columns, JsonQueryLimits limits);
}

public static class JsonQueryExtensions
{
    public static SqlKata.Query WithJsonQuery(
        this SqlKata.Query query,
        string json,
        QueryColumns columns);
    public static SqlKata.Query WithJsonQuery(
        this SqlKata.Query query,
        string json,
        QueryColumns columns,
        JsonQueryLimits limits);
    public static SqlKata.Query WithJsonQuery(
        this SqlKata.Query query,
        JsonElement json,
        QueryColumns columns);
    public static SqlKata.Query WithJsonQuery(
        this SqlKata.Query query,
        JsonElement json,
        QueryColumns columns,
        JsonQueryLimits limits);
    public static SqlKata.Query WithJsonQuery(
        this SqlKata.Query query,
        JsonDocument json,
        QueryColumns columns);
    public static SqlKata.Query WithJsonQuery(
        this SqlKata.Query query,
        JsonDocument json,
        QueryColumns columns,
        JsonQueryLimits limits);
}

public static class DatasetCountExtensions
{
    public static SqlKata.Query ToDatasetCountQuery(this SqlKata.Query query);
}

public enum JsonQueryErrorCode

public sealed class JsonQueryException : Exception
{
    public JsonQueryErrorCode Code { get; }
    public string Path { get; }
    public string? Detail { get; }
}
```

## QueryCapability

`QueryCapability` is a flags enum. It is backend configuration and never appears in
the caller JSON.

| Value | Meaning |
|---|---|
| `None` | No operation. Rejected when adding a column. |
| `Select` | May appear in detail projection. |
| `Filter` | May appear in a filter condition. |
| `Group` | May appear in `group_by`. |
| `Sort` | May be used as an `order_by` source. |
| `Aggregate` | May be used as an aggregate source. |
| `All` | All five operation capabilities. |

The one-argument `Text`, `Number`, `Date`, and `Bool` methods use `All`. The overloads
accept any non-empty combination of the five operation flags.

Use explicit capabilities when a field is controlled by trusted application input:

```csharp
var columns = QueryColumns.CreateBuilder()
    .Text("account_code", QueryCapability.Select)
    .Date("order_date", QueryCapability.Select | QueryCapability.Sort)
    .Number("order_total")
    .Build();
```

Here JSON may select `account_code` and `order_date`, but cannot filter them.

## QueryColumns

`QueryColumns` is an immutable allowlist built with `QueryColumns.Builder`.
`CreateBuilder()` is the intended entry point; the nested builder also has its implicit
public parameterless constructor.

Column names:

- must be non-empty bare ASCII SQL identifiers;
- must begin with `A-Z`, `a-z`, or `_`;
- may continue with those characters or digits;
- must be unique ignoring case;
- are emitted using the exact configured spelling.

Caller references resolve case-insensitively and are canonicalized to the configured
database identifier. The library does not apply snake-case, PascalCase, DTO, Dapper,
attribute, or ORM mapping conventions.

`Build()` requires at least one column.

### Physical types

The four physical types determine accepted JSON values, filter operators, and aggregate
functions.

| Builder method | JSON scalar | Date/value rule |
|---|---|---|
| `Text` | string | Any JSON string. |
| `Number` | number | Must parse as .NET `decimal`. |
| `Date` | string | Exact `yyyy-MM-dd`; converted to `DateTime` with `Kind=Unspecified`. |
| `Bool` | boolean | JSON `true` or `false`, not a string or number. |

JSON `null` is not a scalar value. Use `is_null` or `is_not_null` without a `value`
member.

## JsonQueryLimits

`JsonQueryLimits` bounds the structural shape of a caller payload. It is backend
configuration, never caller input. Since 0.2.0, every `WithJsonQuery` overload without an
explicit limits argument enforces `JsonQueryLimits.Default`; `JsonQueryLimits.None` is the
explicit trusted-caller opt-out that restores the pre-0.2.0 unlimited behavior.

| Property | Bounds | Default | Valid range |
|---|---|---|---|
| `MaxJsonLength` | Payload length in characters, checked before parsing (string input only) | 65,536 | ≥ 1 |
| `MaxFilterDepth` | Nesting depth of `and`/`or` filter groups; `0` means flat filters with no groups | 8 | 0–30 |
| `MaxFilterConditions` | Total leaf conditions across the whole filter tree | 50 | ≥ 1 |
| `MaxInValues` | Raw array length of one `in`/`not_in` value, counted before deduplication | 100 | ≥ 1 |
| `MaxLimit` | Upper bound for the JSON `limit` member; `null` means unbounded | `null` | `null` or ≥ 1 |

```csharp
var limits = new JsonQueryLimits
{
    MaxInValues = 250,   // override one bound; the others stay at Default
    MaxLimit = 5_000,    // null (default) leaves output size to the consumer
};

var query = seed.WithJsonQuery(json, columns, limits);
var schema = JsonQuerySchema.Create(columns, limits);
```

Notes:

- Out-of-range configuration throws `ArgumentOutOfRangeException` at initialization.
  Misconfigured limits are a programmer error, not caller input, so they never surface as
  `JsonQueryException`.
- `MaxFilterDepth` has a hard ceiling of 30 even under `None`. System.Text.Json's default
  parse depth of 64 admits at most ~30 nested groups, so larger values would advertise
  grammar the string path can never parse.
- `MaxInValues` counts the raw array before deduplication, deliberately: counting after
  would let a payload stuff the array with duplicates and still burn full coercion cost.
  150 copies of one value therefore reject even though they deduplicate to one entry.
- `MaxJsonLength` applies to string input only. The `JsonElement`/`JsonDocument` overloads
  receive already-parsed input, so there is no string to measure and the parse cost this
  limit pre-empts has already been paid by the caller; payload-size defense on those paths
  is a transport concern.
- `MaxLimit` defaults to unbounded because an oversized `limit` costs nothing at
  construction; output size is consumer execution policy. The grammar floor `limit >= 1`
  remains `InvalidLimit`.
- Violations reject with `JsonQueryErrorCode.StructuralLimitExceeded`, the offending
  structural `Path`, and a `Detail` string carrying the actual and allowed values.

## JsonQuerySchema.Create

```csharp
JsonElement schema = JsonQuerySchema.Create(columns);
JsonElement boundedSchema = JsonQuerySchema.Create(columns, limits);
```

Returns a Draft 2020-12 JSON Schema derived from the same `QueryColumns` contract used
at runtime. The one-argument overload reflects `JsonQueryLimits.Default`; pass the same
limits to `Create` and `WithJsonQuery` so schema and validator cannot disagree. It
projects:

- clause-specific column enums;
- capability restrictions;
- physical-type-specific operators and value shapes;
- valid aggregate function and column combinations;
- direct sort targets and potential generated aggregate aliases;
- the recursive AND/OR filter grammar;
- the active structural limits: `limit.maximum` reflects `MaxLimit`, membership values get
  `maxItems` from `MaxInValues`, and filter arrays get `maxItems` from
  `MaxFilterConditions`.

The filter-array `maxItems` values are an over-approximation — JSON Schema cannot count
leaves across a recursive tree — so the exact rule ("at most N conditions total across all
groups; groups nest at most D levels") appears as prose in the `filter_node` description.
When `MaxFilterDepth` is `0`, the `and_group`/`or_group` definitions are omitted and
`filter_node` collapses to the bare condition grammar, so the schema never advertises
groups the validator would reject.

The schema is model and client guidance. It is not executed as an authorization or
runtime validation layer. `WithJsonQuery` remains authoritative and enforces
request-dependent cross-clause rules the schema cannot fully express.

The repository also contains `Schema/json-query.schema.json`, which describes the generic
wire grammar without relation-specific columns. Prefer `JsonQuerySchema.Create` when a
model needs to know the fields available for one concrete tool or endpoint.

## WithJsonQuery

```csharp
Query result = seed.WithJsonQuery(json, columns);
Query bounded = seed.WithJsonQuery(json, columns, limits);
```

Processing order:

1. Strictly deserialize the JSON, enforcing the structural limits.
2. Validate and canonicalize it against `QueryColumns`, enforcing the remaining limits.
3. Validate the trusted seed query shape.
4. Clone the seed.
5. Apply the validated filters, projection, grouping, aggregates, ordering, and limit.
6. Return the clone.

The input seed is not mutated, including when validation fails. Overloads without a
limits argument enforce `JsonQueryLimits.Default`.

### Already-parsed input

```csharp
Query fromElement = seed.WithJsonQuery(element, columns, limits);   // JsonElement
Query fromDocument = seed.WithJsonQuery(document, columns, limits); // JsonDocument
```

The `JsonElement` overloads accept an already-parsed object root and run the identical
post-parse pipeline: for any payload within the parser's limits, the string and element
paths produce identical results and identical `JsonQueryException` code, path, and detail.
Differences from the string path:

- `MaxJsonLength` does not apply — there is no string to measure, and the parse cost it
  pre-empts has already been paid by the caller.
- A `default(JsonElement)` or non-object root rejects as `InvalidJson` at `$`.
- Raw document depth beyond 64 levels rejects as `InvalidJson` at `$` regardless of
  limits, mirroring the string path's parser guard. This bound is a safety property of
  the library, not configuration.

The `JsonDocument` overloads read `RootElement` and delegate to the element path. The
library only reads the document and never disposes it; the caller retains ownership and
must keep it undisposed for the duration of the call.

### Accepted seed

The seed must be a plain SELECT query containing:

- exactly one bare or schema-qualified table/view identifier;
- optional top-level, non-raw, value-bearing AND predicates;
- no other query components.

Accepted predicate shapes include ordinary comparisons, boolean equality, `IS NULL`,
`IN`, `BETWEEN`, and value-bearing `LIKE`/`CONTAINS` conditions. Values remain under
SqlKata compiler control; exact binding or safe-literal rendering is provider-specific.

The seed rejects:

- missing, raw, aliased, database-qualified, subquery, or multiple `FROM` sources;
- joins, projection, grouping, ordering, limit, distinct, or query alias;
- write methods;
- raw, OR, NOT, nested, column-to-column, subquery, expression-column, or unsupported
  predicates;
- engine-scoped clauses, variables, parent queries, and other hidden mutable state.

Trusted seed predicates do not need to be present in `QueryColumns`. This allows a
backend to scope by internal tenant or authorization columns that caller JSON cannot
name.

## JSON Message

All top-level properties are optional:

```json
{
  "select": ["column"],
  "filters": [
    { "col": "column", "op": "eq", "value": "value" },
    {
      "or": [
        { "col": "column", "op": "eq", "value": "A" },
        {
          "and": [
            { "col": "amount", "op": "gte", "value": 100 },
            { "col": "active", "op": "eq", "value": true }
          ]
        }
      ]
    }
  ],
  "group_by": ["column"],
  "aggregates": [{ "fn": "count", "col": "column" }],
  "order_by": [{ "col": "column", "dir": "asc" }],
  "limit": 100
}
```

Wire rules:

- Property names are case-sensitive snake_case.
- Unknown properties are rejected at every level.
- Duplicate JSON object members are rejected.
- Top-level arrays may be empty.
- A logical `and` or `or` array must contain at least one node.
- The root `filters` array is implicit AND.
- A filter node is exactly one condition, one `and` group, or one `or` group.
- AND and OR groups may recurse.
- An omitted `order_by.dir` defaults to `asc`.
- There is no NOT, raw SQL, relation, join, HAVING, distinct, offset, expression, or
  caller-defined alias.
- `limit` must be an `Int32` greater than zero. A backend may additionally cap it through
  `JsonQueryLimits.MaxLimit`; the default leaves it unbounded because output size is
  consumer execution policy.
- Structural shape is additionally bounded by the active `JsonQueryLimits` (payload
  length, group nesting depth, total conditions, in-list size).

An empty object is valid. In detail mode, an omitted or empty `select` chooses every
Select-capable configured column in declaration order. It never emits `SELECT *`.

### Filter operators

| Operator | Value | Text | Number | Date | Bool |
|---|---|:---:|:---:|:---:|:---:|
| `eq`, `neq` | one scalar | Yes | Yes | Yes | Yes |
| `in`, `not_in` | non-empty scalar array | Yes | Yes | Yes | Yes |
| `is_null`, `is_not_null` | omit `value` | Yes | Yes | Yes | Yes |
| `lt`, `lte`, `gt`, `gte` | one scalar | No | Yes | Yes | No |
| `between` | exactly two ordered bounds | No | Yes | Yes | No |
| `contains` | one string | Yes | No | No | No |
| `like` | one string pattern | Yes | No | No | No |

`in` and `not_in` deduplicate equal coerced values. `between` rejects descending bounds.

`contains` escapes `\`, `%`, `_`, and `[`, then wraps the value in `%...%`. Escaping `[`
preserves literal substring behavior on SQL Server, where it opens a LIKE character class.
`like` passes the caller pattern to SqlKata without that escaping or wrapping.

### Aggregate functions

| Function | Text | Number | Date | Bool |
|---|:---:|:---:|:---:|:---:|
| `count` | Yes | Yes | Yes | Yes |
| `sum`, `avg` | No | Yes | No | No |
| `min`, `max` | Yes | Yes | Yes | No |

Aliases are generated as `{function}_{canonicalColumn}`. Callers cannot define aliases.
JSON `count` composes as `COUNT(column)`, not `COUNT(*)`; null values in that source
column are excluded by SQL aggregate semantics.

### Query modes and clause combinations

| Mode | Trigger | Projection | Ordering targets |
|---|---|---|---|
| Detail | No `group_by` or `aggregates` | Requested `select`, or every Select-capable column when omitted or empty | Any Sort-capable configured column. It need not be selected. |
| Group-only | Non-empty `group_by`, no aggregates | Group columns | Group outputs only. |
| Aggregate | Non-empty `aggregates`, with optional `group_by` | Group columns plus generated aggregates | Group outputs or generated aggregate aliases only. |

`select` is invalid in group-only and aggregate modes. Every order target must be backed
by a source column with `Sort` capability. Duplicate select, group, aggregate-output, or
order references are rejected ignoring case.

Filters always compose into SQL `WHERE` before grouping. The JSON grammar has no HAVING
clause.

## ToDatasetCountQuery

```csharp
Query countQuery = runnableQuery.ToDatasetCountQuery();
```

Clones and wraps the exact runnable SELECT query as:

```sql
SELECT COUNT(*)
FROM (<runnable query>) AS dataset
```

Semantics:

- detail output rows are counted;
- grouped or aggregate output rows are counted;
- a result-defining limit remains inside the counted dataset;
- order is removed when no limit makes it dataset-defining;
- the input query is not mutated.

This method does not execute the count, compare it to a maximum, truncate results, or
throw a dataset-size exception. Those are consumer execution policies.

The method accepts SELECT queries and rejects other methods. It does not run seed or JSON
validation; call it on the final trusted runnable query.

## JsonQueryException

Invalid caller JSON throws `JsonQueryException` with a stable error `Code`, the best
available structural `Path`, and — for `StructuralLimitExceeded` only — a `Detail` string
carrying the actual and allowed values (for example
`512 values exceed the in limit of 100`). `Detail` is `null` for every other code, and is
a typed property so consumers that regenerate prose from `Code` and `Path` do not lose
the numbers.

Paths use zero-based array indexes and dotted members, for example
`filters[0].or[1].and[0].value`. Deserializer-level failures may report `$`, which denotes
the request root and means the complete payload should be rebuilt. Unknown or duplicate JSON
properties can place caller-supplied property names in `Path`, and the exception message includes
that path. Treat both as untrusted data when logging or rendering them. Caller-supplied values and
query identifier values such as `col`, `op`, `fn`, and `dir` are not echoed.

| Code | Meaning |
|---|---|
| `InvalidJson` | Malformed JSON, unknown or duplicate property, wrong token kind, or invalid logical-object shape. |
| `InvalidStructure` | A list/item is null, a logical array is empty, or a filter value has a disallowed container shape. |
| `UnknownColumn` | Column is absent from `QueryColumns`. |
| `ColumnOperationNotAllowed` | Column lacks the required capability. |
| `InvalidOperator` | Filter operator is unknown or incompatible with the column type. |
| `InvalidAggregateFunction` | Aggregate is unknown or incompatible with the column type. |
| `InvalidSortDirection` | Direction is not `asc` or `desc`. |
| `InvalidValue` | Value is missing, has the wrong scalar type/cardinality, or has descending `between` bounds. |
| `InvalidClauseCombination` | Projection or mode clauses cannot be combined, or detail mode has no selectable output. |
| `InvalidOrderTarget` | Group/aggregate ordering names a non-output target. |
| `DuplicateReference` | A canonical field or generated output is referenced more than once where uniqueness is required. |
| `InvalidLimit` | Limit is less than one. |
| `StructuralLimitExceeded` | A structural limit configured by the backend was exceeded; `Detail` reports the actual and allowed values. |

`StructuralLimitExceeded` was appended in 0.2.0. Appending an enum member is
binary-compatible, but consumer `switch` expressions without a discard arm raise CS8509
until the new arm is added.

Example:

```csharp
try
{
    return seed.WithJsonQuery(json, columns);
}
catch (JsonQueryException exception)
{
    logger.LogInformation(
        "Rejected JSON query: {Code} at {Path}",
        exception.Code,
        exception.Path);
    throw;
}
```

Malformed program arguments and invalid trusted seeds use standard .NET exceptions,
not `JsonQueryException`.

## Execution Ownership

The package returns SqlKata query objects. Consumers own:

- compiler selection and configuration;
- connection and transaction lifetime;
- execution through Dapper, ADO.NET, `SqlKata.Execution`, or another mechanism;
- timeouts and cancellation;
- dataset-size policy;
- transport-specific errors and result serialization;
- authentication, authorization, and database permissions.

The returned SqlKata query is mutable. The construction boundary applies to the query as
returned by `WithJsonQuery`; consumers must not append caller-controlled raw clauses or
identifiers afterward.
