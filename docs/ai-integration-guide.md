# AI Integration Guide

This guide explains how to give an AI model enough structure to generate useful
`SqlKata.JsonQuery` payloads without teaching it to write SQL or infer backend policy.

The integration goal is narrow: the model chooses a valid query shape inside a contract
the backend already owns.

## Knowledge Hubs

Organize model context into five coherent hubs. Each hub answers one kind of question;
mixing them into one prose block makes policy and syntax harder to distinguish.

| Hub | Question it answers | Why it is separate |
|---|---|---|
| Relation meaning | What does one row represent? | The model needs semantic grain, not SQL implementation. |
| Allowed query surface | Which fields and operations exist? | This is generated mechanically from `QueryColumns`. |
| Backend-owned scope | Which predicates are already fixed? | The model must not recreate or weaken authorization, account, tenant, or date scope. |
| Query grammar | How are projection, filters, grouping, aggregates, ordering, and limit expressed? | Syntax should be learned from schema and examples, not inferred from SQL. |
| Repair protocol | How should an invalid payload be corrected? | Stable error code and best available path route either local repair or a complete rebuild. |

## Causal Model

The relationships below are directional. They explain not only what exists, but why each
piece is present.

```mermaid
flowchart TD
    A["Database view defines row grain"] -->|"constrains"| B["Tool relation contract"]
    B -->|"selects"| C["QueryColumns"]
    C -->|"generates"| D["Relation-specific JSON Schema"]
    D -->|"guides"| E["Model payload"]
    F["Typed tool arguments"] -->|"become"| G["Trusted seed predicates"]
    G -->|"constrain"| H["Runnable query"]
    E -->|"is validated before it can modify"| H
    H -->|"is compiled into"| I["SQL plus compiler-controlled values"]
    J["Database permissions"] -->|"authorize"| I
    K["Consumer size policy"] -->|"validates output cardinality of"| H
```

Important consequences:

1. The model never chooses the table or view.
2. The model never supplies account, tenant, authorization, or other hard scope unless
   the backend explicitly grants that field `Filter` capability.
3. The model-facing schema guides generation, but runtime validation remains mandatory.
4. Non-raw SqlKata composition keeps values compiler-controlled; most become bindings,
   while a provider may render safe literals such as SQL Server boolean casts. The
   backend allowlist protects identifiers and operations.
5. Database permissions remain authoritative even when the query grammar is SELECT-only.

## Context Bundle

Give the model four artifacts for each query-capable tool or endpoint.

### 1. Relation description

Describe meaning and grain in domain terms:

```text
Relation: Portfolio holdings snapshot
One row: One security position in one account on one available position date.
Backend scope: The requested accounts and effective position date are already applied.
Important semantics: market_value is base-currency value; weight is a decimal fraction.
```

Do not expose joins, physical source tables, indexes, or internal keys unless the model
needs those fields to answer user questions.

### 2. Generated JSON Schema

```csharp
JsonElement querySchema = JsonQuerySchema.Create(columns);
```

Supply the generated schema as the structured-output or tool-input schema supported by
the selected model platform. This is the model's field and operation routing map.

Do not hand-maintain a second list of allowed fields. It will drift from runtime
validation.

### 3. Invariant instruction block

The instruction block teaches the closed boundary and the causal reason for it:

```text
Produce one JSON object that conforms to the supplied query schema.

The backend has already chosen the relation and applied mandatory account, tenant,
authorization, and date scope. Do not output SQL, relation names, joins, aliases,
expressions, or prose.

Use select for detail fields. Use filters only for fields present in the filter schema.
The root filters array is AND. Use explicit {"or":[...]} or {"and":[...]} groups when
needed. Use group_by and aggregates for summaries; do not combine select with either
summary mode. Order grouped output only by grouped fields or generated aggregate aliases.

If the user asks for a field or operation absent from the schema, do not invent it.
Return the smallest valid query that preserves the user's intent. If no valid query can
preserve it, signal through the surrounding tool protocol that the operation is
unavailable; do not emit a fabricated JSON query.

The backend also enforces structural bounds: total payload size, filter group nesting
depth, total filter condition count, in-list size, and optionally a maximum limit. The
supplied schema surfaces the active bounds. Stay well inside them; prefer the smallest
filter tree that expresses the intent.
```

The structural bounds come from `JsonQueryLimits`. Generate the schema with the same
limits instance the endpoint validates with, so the model sees exactly what runtime
enforces. Setting `MaxFilterDepth = 0` is a useful conservative mode for simple tools:
the schema then omits `and`/`or` groups entirely and only flat AND-of-conditions
filters validate.

### 4. Calibration examples

Examples should use the same semantic relation and schema as the request. Pair each user
intent with the smallest correct payload and explain the key decision outside the model's
expected JSON output.

## Calibration Set

Assume the portfolio holdings contract from the README:

- `account_code`: selectable, backend-filtered;
- `position_date`: selectable/sortable, backend-filtered;
- `security_id`: all capabilities;
- `security_name`: select/filter/sort;
- `sector`: select/filter/group/sort;
- `market_value`: all capabilities;
- `weight`: select/filter/sort/aggregate;
- `is_active`: select/filter.

### Detail retrieval

User intent:

```text
Show active technology positions worth at least one million, largest first.
```

Payload:

```json
{
  "select": ["security_id", "security_name", "sector", "market_value", "weight"],
  "filters": [
    { "col": "is_active", "op": "eq", "value": true },
    { "col": "sector", "op": "eq", "value": "Technology" },
    { "col": "market_value", "op": "gte", "value": 1000000 }
  ],
  "order_by": [{ "col": "market_value", "dir": "desc" }]
}
```

Key decision: account and date are absent because the backend already owns them.

### Recursive OR

User intent:

```text
Return energy positions, or active positions with at least a 2 percent weight.
```

Payload:

```json
{
  "select": ["security_id", "security_name", "sector", "weight", "is_active"],
  "filters": [
    {
      "or": [
        { "col": "sector", "op": "eq", "value": "Energy" },
        {
          "and": [
            { "col": "is_active", "op": "eq", "value": true },
            { "col": "weight", "op": "gte", "value": 0.02 }
          ]
        }
      ]
    }
  ],
  "order_by": [{ "col": "weight", "dir": "desc" }]
}
```

Key decision: each explicit logical group is one filter node. The outer hard scope still
remains a top-level backend AND.

### Grouped summary

User intent:

```text
Summarize total market value and non-null security ID count by sector.
```

Payload:

```json
{
  "group_by": ["sector"],
  "aggregates": [
    { "fn": "sum", "col": "market_value" },
    { "fn": "count", "col": "security_id" }
  ],
  "order_by": [{ "col": "sum_market_value", "dir": "desc" }]
}
```

Key decision: summary mode does not use `select`; group fields and aggregate outputs are
projected automatically. `count(security_id)` is a position count only when the relation
contract guarantees `security_id` is non-null. `QueryColumns` does not encode nullability.

### Full snapshot

User intent:

```text
Return every holding in the portfolio as of March 31, 2025.
```

Model payload:

```json
{
  "select": [
    "account_code",
    "position_date",
    "security_id",
    "security_name",
    "sector",
    "market_value",
    "weight"
  ],
  "order_by": [{ "col": "market_value", "dir": "desc" }]
}
```

Backend action:

1. Resolve the latest available `position_date <= 2025-03-31` under trusted account
   scope.
2. Seed the detail query with `position_date = effectiveDate`.
3. Apply the model payload.
4. Optionally count the complete runnable dataset before execution.

Key decision: the model does not emulate as-of semantics with `lte` and `limit`.
For independently scheduled accounts, the backend contract must choose one common date,
separate per-account queries, or a view that owns per-account date resolution.

## Decision Breadcrumbs

Use these trigger phrases to route a model or tool designer to the right rule.

| Trigger phrase | Route to | Relationship |
|---|---|---|
| "Which fields can I use?" | Generated schema | `QueryColumns` generates the answer. |
| "Filter by account/tenant/as-of date" | Typed tool argument and seed predicate | Backend scope constrains caller JSON. |
| "Join holdings to security master" | Database view | View specializes joined data into one relation contract. |
| "Latest available as of" | Resolve date, then exact equality | Date resolution enables a complete snapshot. |
| "Top N" | JSON `order_by` plus `limit` | Ordering constrains which rows the limit retains. |
| "How many output rows?" | User aggregate or dataset count | User count answers a data question; dataset count validates execution size. |
| "Unknown field or operation" | Error code and path | Runtime validation returns the best available repair location. |
| "Can schema validation replace runtime validation?" | No | Generated schema guides; `WithJsonQuery` validates. |

JSON `count` means `COUNT(column)` and excludes null values in that column. A consumer
dataset count wraps the complete runnable query with `COUNT(*)` and counts its output
rows, including any result-defining JSON limit.

## Repair Protocol

Return model-actionable errors as a small structured object derived from
`JsonQueryException`:

```json
{
  "error": "ColumnOperationNotAllowed",
  "path": "filters[0].col",
  "instruction": "Repair the reported path using the schema; rebuild the payload when path is $."
}
```

`Path` is the best location runtime validation can identify. When it is `$`, the failure
was detected at the request root; rebuild the complete payload from the supplied schema
instead of attempting a local edit.

For `StructuralLimitExceeded`, forward `JsonQueryException.Detail` as a `detail` member
(for example `512 values exceed the in limit of 100`). Without it the model knows only
that something was too big, not by how much.

Recommended repair routes:

| Error code | Model repair |
|---|---|
| `InvalidJson`, `InvalidStructure` | Rebuild at the reported path; if it is `$`, rebuild the complete payload using the schema. |
| `UnknownColumn` | Choose a field from the clause-specific enum; do not invent a synonym. |
| `ColumnOperationNotAllowed` | Remove the operation or use a field that exposes that capability. |
| `InvalidOperator`, `InvalidAggregateFunction` | Choose an operation allowed for that field's physical type. |
| `InvalidSortDirection` | Use `asc` or `desc`. |
| `InvalidValue` | Correct scalar type, array cardinality, date format, or bound order. |
| `InvalidClauseCombination` | Choose detail or summary mode; if detail mode has no selectable field, revise the backend contract or request summary output. |
| `InvalidOrderTarget` | In summary mode, order by a group output or generated aggregate alias. |
| `DuplicateReference` | Remove the duplicate canonical field/output. |
| `InvalidLimit` | Use an integer greater than zero or omit the limit. |
| `StructuralLimitExceeded` | Reshape the reported part smaller — fewer conditions, shallower groups, a shorter list, a lower limit. Do not retry bigger; `detail` states the actual and allowed values. |

Do not send invalid seed, database, timeout, authorization, or connectivity failures back
to the model as if changing JSON could repair them.

## Consumer Orchestration

```csharp
public async Task<IReadOnlyList<dynamic>> QueryHoldingsAsync(
    string[] accounts,
    DateTime effectiveDate,
    string json,
    CancellationToken cancellationToken)
{
    var seed = new Query("reporting.vPortfolioHoldings")
        .WhereIn("account_code", accounts)
        .Where("position_date", effectiveDate);

    var query = seed.WithJsonQuery(json, HoldingsColumns);
    var compiled = Compiler.Compile(query);

    var command = new CommandDefinition(
        compiled.Sql,
        compiled.NamedBindings,
        cancellationToken: cancellationToken);

    var rows = await Connection.QueryAsync(command);
    return rows.ToList();
}
```

This example intentionally keeps the relation, trusted scope, compiler, connection,
and execution policy outside the model message.

## Calibration Tests

A model integration should be evaluated with paired intent/payload cases before release.
At minimum test:

1. A simple detail projection.
2. A nested AND/OR request.
3. A grouped aggregate ordered by a generated alias.
4. An attempt to filter a backend-owned field.
5. An unknown field and an invalid type/operator combination.
6. An as-of request that requires backend date resolution.
7. A request for a join or expression that the protocol must decline.
8. A large-result request that triggers consumer size policy.

Validate accepted payloads with `WithJsonQuery`, not only against JSON Schema. For each
rejected payload, verify the expected `JsonQueryErrorCode` and `Path`. This makes the
documentation, model examples, generated schema, and runtime contract one testable causal
chain.
