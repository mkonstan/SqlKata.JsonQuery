---
agent: csharp-architect
timestamp: 2026-07-19T00:00:00Z
scope: Structural limits for SqlKata.JsonQuery 0.2.0 — bounding untrusted JSON query shape at the validation layer
status: complete
---

# Proposal: Structural Limits (`JsonQueryLimits`)

## Context

The library validates *semantics* (columns, capabilities, types, operators) but nothing bounds
the *shape* of a payload. The primary consumer is an MCP server whose payloads are authored by a
prompt-injectable LLM; today that consumer — and every future consumer — must hand-roll structural
guards. The guards belong here, as validation-layer rejects in the existing typed-error teaching
style. This is a tracked pre-ship item for LLM-facing consumers ("deferred structural
limits: in-list cap, `limit` upper bound, filter/group/aggregate counts").

## Research Findings

Findings 1–3 change the design materially; all verified against the 0.1.0 source at
`SqlKata.JsonQuery/` and empirically where noted.

1. **Deep nesting is already bounded — but opaquely.** `JsonDocument.Parse(json)` in
   `JsonQueryDeserializer.Deserialize` uses System.Text.Json's default `MaxDepth` of **64**.
   Empirically verified (net8 STJ): **30 nested `and`/`or` groups parse; 31 are rejected** by STJ
   (each group costs 2 document-depth levels), surfacing as `InvalidJson` at `$`. So the
   "thousands-deep → stack overflow" scenario is **not reachable today** — recursion in
   `ParseFilterNode`, `RejectDuplicateProperties`, `ValidateFilterNode`, and the composer is capped
   at ~64 frames. Three residual problems: (a) the bound is an *implicit, untested* STJ default the
   library never states; (b) the reject is `InvalidJson` at `$` — a non-teaching dead end for a
   model that needs to know *what to reshape*; (c) 30 levels is still far beyond any legitimate
   query and produces absurd (if valid) SQL.

2. **Breadth is fully unbounded — and this is the real hole.** A 10,000-entry `in` list, a single
   `and` group with 10,000 items, 10,000 root filters, or a multi-megabyte payload all parse,
   validate, and compose. Two concrete failure shapes:
   - **SQL Server's 2,100-parameters-per-command limit**: SqlKata binds every filter value; an
     `in` list past ~2,090 values fails at *execution* with an opaque provider error. A teaching
     reject at validation is strictly better than a downstream provider exception.
   - **Pathological-but-valid SQL**: `JsonQueryComposer` emits one clause per node; SQL text and
     CPU scale linearly with condition count and in-list size, with no ceiling.

3. **`select` / `group_by` / `order_by` / `aggregates` need NO explicit count limits.**
   `JsonQuerySemanticValidator` already rejects repeats via `DuplicateReference`
   (`ValidateColumnList` seen-set, aggregate alias dedup, order seen-set — validator lines 88–90,
   259–262, 322–324). The first repeat throws, so any *accepted* list is inherently bounded by the
   `QueryColumns` contract size (aggregates by contract × 5 functions). Adding explicit caps there
   would be dead configuration — over-engineering. The only residual cost of a giant duplicate-free
   list is parse cost, which the payload-length limit (below) bounds.

4. **`limit` semantics vs. output economics.** `limit` up to `int.MaxValue` is accepted today
   (`InvalidLimit` covers only `< 1`; the generated schema advertises `maximum: 2147483647`). But
   the library is construction-only — an oversized `limit` costs nothing at *construction*; it is
   an *execution* concern, and consumers typically enforce output policy via a
   `ToDatasetCountQuery` COUNT probe with their own row caps (consumer-side).
   This drives the `MaxLimit` default recommendation below.

5. **Dividing line confirmed:** the library bounds **input shape** (what a hostile payload can make
   the validator/composer do, and what SQL shape can be emitted); the consumer owns **output size**
   (row caps, probes, timeouts). No execution dependency is added; the lib stays construction-only.

## Blueprint

### The recommended limit set and defaults

| Limit | Bounds | Default | Valid range | Enforced in |
|---|---|---|---|---|
| `MaxJsonLength` | `json.Length` (chars), pre-parse | **65,536** | ≥ 1 | `JsonQueryDeserializer`, before `JsonDocument.Parse` |
| `MaxFilterDepth` | `and`/`or` group nesting (enclosing groups per node; `0` = flat, no groups) | **8** | 0–30 | `JsonQueryDeserializer.ParseFilterNode` |
| `MaxFilterConditions` | total leaf `{col,op,value}` conditions across the whole filter tree | **50** | ≥ 1 | `JsonQueryDeserializer` (counter threaded through parse) |
| `MaxInValues` | raw array length of one `in`/`not_in` value (pre-dedup — see note) | **100** | ≥ 1 | `JsonQuerySemanticValidator`, Membership case, before the coerce/dedup loop |
| `MaxLimit` | upper bound for `limit` (`int?`; `null` = unbounded) | **null** | null or ≥ 1 | `JsonQuerySemanticValidator`, beside the existing `< 1` check |

Defaults are set roughly one order of magnitude above the largest legitimate query observed in the
calibration set (`docs/ai-integration-guide.md`), and one-plus orders below the pathological floor
(2,100 SQL params; 30-level STJ ceiling).

**Deliberately excluded** (each must NOT appear in the options type):
- `select`/`group_by`/`order_by`/`aggregates` counts — inherently bounded (Finding 3).
- Total node count — implied by `MaxJsonLength` + depth + condition caps.
- Byte-size / rate / concurrency guards — transport and host concerns. The library is not a WAF;
  `MaxJsonLength` is included only because it is the single guard that can run *before* the parser
  spends CPU, and it costs one comparison.

**Pre-dedup note:** `MaxInValues` checks `value.GetArrayLength()` *before* the existing
coerce-and-dedup loop, deliberately. Counting post-dedup would let a hostile payload stuff 100,000
duplicates and still burn full coercion cost. Consequence to document: 150 copies of the same value
reject even though the deduped list would be 1 entry. The teaching message reports the raw count.

### Change 1: `JsonQueryLimits` type
- **File:** `SqlKata.JsonQuery/JsonQueryLimits.cs` (new)
- **What:** Public sealed record with the five init-only properties above, each validated in its
  `init` accessor via an explicit backing field (`ArgumentOutOfRangeException` on violation —
  misconfigured limits are a programmer error, not caller input, so exception not
  `JsonQueryException`; matches the `QueryColumns.Builder` constructor-validated stance). Two
  statics: `Default` (the table above) and `None` (every limit at its maximum / `MaxLimit = null`)
  as the explicit trusted-caller opt-out.
- **Why:** KB 1.5 (the five values travel together — data clump → own type), KB 6.2 (constructor
  validates at creation), KB 2.6 (records default). A fluent builder was considered and rejected:
  five independent optional values with no ordering is exactly the "object initializer is
  sufficient" case (preferences: Proportional Complexity / fluent-builder non-applicability).
- **Approach:** No public constructor gymnastics — `new JsonQueryLimits { MaxInValues = 250 }`
  starts from defaults and overrides one knob. XML docs per member state what each bounds and its
  default; the type `<summary>` carries the shared philosophy (input-shape vs output-size, per the
  doc-comment convention) and the `MaxFilterDepth` remark documents the 30 ceiling and its STJ
  rationale.

### Change 2: error surface
- **File:** `SqlKata.JsonQuery/JsonQueryException.cs`
- **What:** Append one enum member: `StructuralLimitExceeded` — *"A structural limit configured by
  the backend was exceeded."* Add an internal constructor overload
  `(JsonQueryErrorCode code, string path, string detail)` producing
  `"JSON query failed with {code} at {path}: {detail}."`, and a public `string? Detail { get; }`
  (null for all pre-existing codes).
- **Why:** One code, not per-limit codes — the model's repair action is identical ("shrink this
  part"); the *path + detail* carry which limit and actual-vs-allowed
  (e.g. `filters[2].value: 512 values exceed the in limit of 100`). Reusing `InvalidStructure` /
  `InvalidValue` was rejected: it would collapse the teaching distinction between "malformed" and
  "valid but too big — reshape smaller", which is the whole point for a self-correcting model.
  `Detail` is a public property (not message-only) because the known consumer regenerates prose
  from `Code`+`Path`; without a typed detail the numbers would be lost. Existing message format is
  untouched for all current codes.
- **Boundary split kept honest:** `InvalidLimit` remains "limit < 1" (grammar floor);
  `limit > MaxLimit` is `StructuralLimitExceeded` (configured bound).
- **Compat note for release notes:** appending an enum member is binary-compatible, but consumer
  `switch` expressions without a discard arm will raise CS8509.

### Change 3: entry-point overloads
- **Files:** `SqlKata.JsonQuery/JsonQueryExtensions.cs`, `SqlKata.JsonQuery/JsonQuerySchema.cs`
- **What:**
  - `WithJsonQuery(this Query query, string json, QueryColumns columns, JsonQueryLimits limits)` —
    new overload. The existing two-argument overload delegates with `JsonQueryLimits.Default`
    (**defaults ON — behavior change**, see Decisions).
  - `JsonQuerySchema.Create(QueryColumns columns, JsonQueryLimits limits)` — new overload; the
    existing one delegates with `Default` so schema and validator can never silently disagree.
- **Why:** Optional-parameter-on-the-existing-verb is the minimal shape consistent with the lib's
  one-extension-method surface. Alternatives rejected:
  - *Carry limits on `QueryColumns`* (builder `.Limits(...)`) — auto-flows to `Schema.Create`
    (its one real advantage) but conflates the column *contract* with request *policy*; the type
    name would lie. Rejected.
  - *Static mutable default* — global mutable state in a library; untestable, thread-hostile.
    Rejected.
  - *`JsonQueryOptions` bag wrapping columns+limits* — a wrapper for two parameters; proportional-
    complexity violation until a third concern exists. Rejected (revisit only if the tracked
    "string-in overloads / hint hook" work adds more knobs).

### Change 4: deserializer enforcement (depth, conditions, payload length)
- **File:** `SqlKata.JsonQuery/JsonQueryDeserializer.cs`
- **What:** `Deserialize(string json, JsonQueryLimits limits)`.
  1. Before `JsonDocument.Parse`: `json.Length > limits.MaxJsonLength` →
     `StructuralLimitExceeded` at `$`, detail with actual/allowed. The only pre-parse guard.
  2. `ParseFilterNode` gains a `depth` parameter (root array items enter at depth 0; each group
     recurses at `depth + 1`). Entering a group when `depth == MaxFilterDepth` →
     `StructuralLimitExceeded` at that group's items path (e.g. `filters[0].and[2].or`).
  3. A leaf counter (single mutable count threaded through the parse, or a small context struct)
     increments per `{col,op,value}` leaf; crossing `MaxFilterConditions` rejects at the first
     over-cap leaf's path.
- **Why:** Depth and node-count are shape concerns with zero column context — they belong in the
  cheapest, earliest layer, before any semantic work (mirrors the existing split: deserializer =
  shape, validator = meaning). Rejecting mid-parse also caps the parser's own recursion work.
- **Approach note:** with `MaxFilterDepth ≤ 30` enforced by the options type, the STJ-64 seam is
  unreachable through the teaching path; a payload deep enough to trip STJ first (possible only
  under `None`) still safely lands as `InvalidJson` at `$` — pin this with a test, don't hide it.

### Change 5: semantic-validator enforcement (in-list, limit)
- **File:** `SqlKata.JsonQuery/JsonQuerySemanticValidator.cs`
- **What:** `Validate(request, columns, limits)`.
  1. Membership case in `ValidateFilterValues`: after the existing empty/kind check, raw
     `value.GetArrayLength() > limits.MaxInValues` → `StructuralLimitExceeded` at `{path}`
     (pre-dedup, see note above).
  2. Beside the existing `request.Limit is < 1` check: `limits.MaxLimit is { } max &&
     request.Limit > max` → `StructuralLimitExceeded` at `limit`.
- **Why:** The in-list cap needs operator semantics (only the validator knows the array is a
  membership list vs. a malformed scalar); putting op-vocabulary knowledge in the deserializer
  would break the shape/meaning layering. `MaxLimit` sits beside its sibling floor check.

### Change 6: schema surfacing (the model must SEE the bounds)
- **File:** `SqlKata.JsonQuery/JsonQuerySchema.cs`
- **What:** `Create(columns, limits)` reflects active limits:
  - `limit.maximum` = `MaxLimit ?? int.MaxValue` (replaces the hardcoded `int.MaxValue`).
  - `filters.maxItems` = `MaxFilterConditions`; `and`/`or` group item arrays likewise
    (an over-approximation — JSON Schema cannot count leaves across a recursive tree; the exact
    rule goes in a `description` on `filter_node`: *"at most {N} conditions total across all
    groups; groups nest at most {D} levels"*).
  - Membership branch of `CreateValueRule`: `maxItems` = `MaxInValues`.
  - `MaxFilterDepth == 0`: omit `and_group`/`or_group` from `$defs` and collapse `filter_node` to
    the bare `filter` ref — the schema must never advertise grammar the validator rejects (same
    principle as the existing capability-driven pruning). This makes depth-0 a useful
    conservative mode: flat AND-only filters, the pre-0.1.0 grammar.
  - Depth is otherwise **description-only** — do NOT unroll `$defs` N levels to encode it
    structurally; the schema is guidance, `WithJsonQuery` is the authority (existing documented
    contract in `Create`'s remarks).
- **File:** `SqlKata.JsonQuery/Schema/json-query.schema.json` — grammar doc only; add a short
  comment/description noting structural limits exist and instance values surface via
  `JsonQuerySchema.Create`. No instance numbers in the static file.

### Change 7: docs and packaging
- `docs/api-reference.md` — new `JsonQueryLimits` section (after `QueryColumns`); extend
  `WithJsonQuery`, `JsonQuerySchema.Create`, and `JsonQueryException` sections (new code, `Detail`,
  defaults table).
- `docs/ai-integration-guide.md` — Context Bundle §3 (invariant instruction block) gains the
  bounds; Repair Protocol gains the `StructuralLimitExceeded` → "reshape smaller, don't retry
  bigger" rule; note the depth-0 conservative mode.
- `README.md` — one paragraph: safe-by-default structural limits, `None` opt-out.
- `SqlKata.JsonQuery.csproj` — `Version` 0.1.0 → **0.2.0**; release notes must call out the
  behavior change (two-arg `WithJsonQuery` now enforces `Default`) and the enum append.

### Test plan (`tests/SqlKata.JsonQuery.Tests/`)

- **New `JsonQueryLimitsTests.cs`** — option validation (each property rejects out-of-range incl.
  `MaxFilterDepth` 31; depth 0 accepted), `Default` values pinned, `None` extremes accepted.
- **`JsonQueryDeserializerTests.cs`** — payload over `MaxJsonLength` rejects at `$` pre-parse;
  depth: 8 nested groups accepted / 9th rejected with the group's path and actual-vs-allowed
  detail; conditions: 50 accepted / 51 rejected, both flat-root and distributed-across-groups
  shapes; **STJ seam pin**: 31-deep payload under `None` → `InvalidJson` at `$` (documents the
  known boundary, per Finding 1).
- **`JsonQuerySemanticValidatorTests.cs`** — in-list 100 accepted / 101 rejected; 101 *duplicate*
  values rejected (pre-dedup semantics pinned); `MaxLimit`: at-bound accepted / above rejected /
  `null` accepts `int.MaxValue`.
- **`JsonQueryExtensionsTests.cs`** — two-arg overload enforces `Default` (pins the 0.2.0
  behavior change); three-arg with `None` restores 0.1.0 acceptance.
- **`JsonQueryGeneratedSchemaTests.cs`** — `limit.maximum`, membership `maxItems`, filters
  `maxItems`, `filter_node` description text, and the depth-0 group-pruning shape.
- Every reject asserts all three of: `Code == StructuralLimitExceeded`, exact `Path`, and
  `Detail` containing both the actual and the allowed value (the teaching contract).

## Decisions Made

| Decision | Why | KB pattern |
|---|---|---|
| Bound: json length, depth, condition count, in-list size, max limit — nothing else | Finding 3: list counts already bounded by `DuplicateReference` + contract; adding caps = dead config | Proportional Complexity (preferences); KB 1.1 (don't design states that can't occur) |
| `JsonQueryLimits` record, init-validated, `Default`/`None` statics | Values travel together; invalid configs unrepresentable after construction | KB 1.5, 1.6, 6.2, 2.6 |
| Optional param on `WithJsonQuery`, not on `QueryColumns` | Contract ≠ policy; keeps `QueryColumns` honest; one limits object shareable across contracts | general — flagged; nearest KB anchor is 12.2 (separate concerns into dedicated types) |
| **Defaults ON at 0.2.0** (two-arg overload = `Default`) | The lib's entire pitch is untrusted-caller JSON; unlimited-by-default contradicts it; pre-1.0 break allowed; known adopters ≈ 1 (wants the defaults); `None` is the explicit escape hatch | general — safe-by-default; consistent with the lib's fail-closed posture (`SeedQueryValidator`) |
| One new code `StructuralLimitExceeded` + `Detail` property; keep `InvalidLimit` = "< 1" | Repair action identical across limits → one code; numbers must survive consumers that rebuild prose from Code/Path | KB 3.15 (errors as objects), 3.12 (caller error → typed error; config error → exception) |
| Enforce depth/count/length in deserializer, in-list/limit in validator | Matches the existing shape-vs-meaning layering; cheapest layer wins where no column context is needed | KB 6.1 (validation tiers); KB 3.13 (reject at origin) |
| Pre-dedup in-list counting | Post-dedup counting lets duplicate-stuffing burn full coercion cost | general — noted in docs |
| Schema reflects limits; depth via description, not unrolled `$defs` | Model must see bounds; schema is guidance-not-authority per `Create`'s existing contract | general — follows the lib's capability-pruning precedent |

## Risks / Open Questions — Max must rule

1. **`MaxLimit` default: `null` (recommended) vs. a number.** My case: the lib is
   construction-only; an oversized `limit` costs nothing until execution, and output economics are
   consumer policy (a consumer's COUNT-probe/fail-fast layer already owns this). A numeric lib default
   would be arbitrary for every other consumer. Counter-case: "safe-by-default" then has a hole a
   reviewer might expect covered. Ruling needed.
2. **`MaxJsonLength` inclusion** — the closest this proposal gets to the WAF line. Kept because it
   is the only pre-parse guard and costs one comparison; drop it if you judge transport caps
   sufficient.
3. **Default magnitudes** (65,536 / 8 / 50 / 100) — sanity-check against the Sharadar calibration
   set and representative consumer payloads before freezing.
4. **Behavior break at 0.2.0** — two-arg `WithJsonQuery` starts enforcing `Default`; any 0.1.0
   payload within the defaults is unaffected, but this must headline the release notes.
5. **Enum append** — CS8509 in consumer exhaustive switches; release-notes item, not a design
   problem.
6. Out of scope here, still open upstream: the `OPTION (RECOMPILE)` hint hook and string-in
   `WithJsonQuery` overloads (tracked separately).

## Appendix: recommended API shape

```csharp
// Backend configuration — one object, defaults on, every knob optional.
var limits = new JsonQueryLimits
{
    MaxInValues = 250,          // override one bound; others stay at Default
    MaxLimit = 5_000,           // null (default) = consumer owns output size
};

var query = new Query("reporting.vPortfolioHoldings")
    .WhereIn("portfolio_code", portfolios)      // trusted seed — bypasses limits by design
    .Where("position_date", "=", resolved)
    .WithJsonQuery(json, columns, limits);      // 2-arg overload == JsonQueryLimits.Default

var schema = JsonQuerySchema.Create(columns, limits);  // model sees maxItems / maximum

// Reject example (teaching contract):
//   Code:   StructuralLimitExceeded
//   Path:   filters[2].value
//   Detail: 512 values exceed the in limit of 100
```
