using System.Text.Json;
using System.Text.Json.Nodes;

namespace SqlKata.JsonQuery;

/// <summary>
/// Generates model-facing JSON Schema from the same column contract used for runtime validation.
/// </summary>
public static class JsonQuerySchema
{
    /// <summary>
    /// Creates a Draft 2020-12 schema containing the clause-specific fields and operations permitted
    /// by <paramref name="columns"/>, surfacing <see cref="JsonQueryLimits.Default"/>.
    /// </summary>
    /// <remarks>
    /// The result guides callers and models; <see cref="JsonQueryExtensions.WithJsonQuery(global::SqlKata.Query, string, QueryColumns, JsonQueryLimits)"/> remains
    /// the runtime validation authority because cross-clause validity depends on the concrete request.
    /// </remarks>
    public static JsonElement Create(QueryColumns columns) =>
        Create(columns, JsonQueryLimits.Default);

    /// <summary>
    /// Creates a Draft 2020-12 schema containing the clause-specific fields and operations permitted
    /// by <paramref name="columns"/>, surfacing the supplied structural limits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result guides callers and models; <see cref="JsonQueryExtensions.WithJsonQuery(global::SqlKata.Query, string, QueryColumns, JsonQueryLimits)"/> remains
    /// the runtime validation authority because cross-clause validity depends on the concrete request.
    /// Use the same <paramref name="limits"/> instance for both so schema and validator never
    /// silently disagree.
    /// </para>
    /// <para>
    /// Filter-count bounds are over-approximations: JSON Schema cannot count leaves across a
    /// recursive tree, so <c>maxItems</c> caps each array and the exact total-condition and depth
    /// rules travel as the <c>filter_node</c> description. Depth is deliberately not encoded by
    /// unrolling <c>$defs</c>; the schema is guidance, not the authority.
    /// </para>
    /// </remarks>
    public static JsonElement Create(QueryColumns columns, JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(limits);

        var hasFilterColumns = columns.Ordered.Any(column => column.Allows(QueryCapability.Filter));

        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["title"] = "SqlKata JSON Query",
            ["description"] = "A constrained SELECT query over one backend-owned table or view.",
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["select"] = CreateColumnArray(columns, QueryCapability.Select),
                ["filters"] = CreateFilterArray(hasFilterColumns, limits),
                ["group_by"] = CreateColumnArray(columns, QueryCapability.Group),
                ["aggregates"] = CreateAggregateArray(columns),
                ["order_by"] = CreateOrderArray(columns),
                ["limit"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["maximum"] = limits.MaxLimit ?? int.MaxValue,
                },
            },
            ["$defs"] = CreateFilterDefinitions(columns, limits),
        };

        return JsonSerializer.SerializeToElement(schema);
    }

    // Depth 0 prunes the group definitions entirely: the schema must never advertise grammar
    // the validator rejects (the same principle as capability-driven clause pruning).
    private static JsonObject CreateFilterDefinitions(QueryColumns columns, JsonQueryLimits limits) =>
        limits.MaxFilterDepth == 0
            ? new JsonObject
            {
                ["filter"] = CreateFilterDefinition(columns, limits),
                ["filter_node"] = CreateFlatFilterNodeDefinition(limits),
            }
            : new JsonObject
            {
                ["filter"] = CreateFilterDefinition(columns, limits),
                ["filter_node"] = CreateFilterNodeDefinition(limits),
                ["and_group"] = CreateLogicalGroupDefinition("and", limits),
                ["or_group"] = CreateLogicalGroupDefinition("or", limits),
            };

    private static JsonObject CreateColumnArray(QueryColumns columns, QueryCapability capability)
    {
        var names = ColumnNames(columns, capability);
        var schema = new JsonObject
        {
            ["type"] = "array",
            ["uniqueItems"] = true,
            ["items"] = names.Length == 0
                ? JsonValue.Create(false)
                : new JsonObject { ["enum"] = StringArray(names) },
        };

        if (names.Length == 0)
        {
            schema["maxItems"] = 0;
        }

        return schema;
    }

    private static JsonObject CreateFilterArray(bool enabled, JsonQueryLimits limits)
    {
        var schema = new JsonObject
        {
            ["type"] = "array",
            ["items"] = enabled
                ? CreateReference("filter_node")
                : JsonValue.Create(false),
        };

        schema["maxItems"] = enabled ? limits.MaxFilterConditions : 0;

        return schema;
    }

    private static JsonNode CreateFilterDefinition(QueryColumns columns, JsonQueryLimits limits)
    {
        var branches = new JsonArray();
        foreach (var type in Enum.GetValues<QueryColumnType>())
        {
            var names = ColumnNames(columns, QueryCapability.Filter, type);
            if (names.Length > 0)
            {
                branches.Add(CreateFilterBranch(type, names, limits));
            }
        }

        return branches.Count == 0
            ? JsonValue.Create(false)!
            : new JsonObject { ["oneOf"] = branches };
    }

    private static JsonObject CreateFilterNodeDefinition(JsonQueryLimits limits) => new()
    {
        ["description"] = FilterNodeDescription(limits),
        ["oneOf"] = new JsonArray
        {
            CreateReference("filter"),
            CreateReference("and_group"),
            CreateReference("or_group"),
        },
    };

    private static JsonObject CreateFlatFilterNodeDefinition(JsonQueryLimits limits) => new()
    {
        ["description"] = FilterNodeDescription(limits),
        ["$ref"] = "#/$defs/filter",
    };

    private static string FilterNodeDescription(JsonQueryLimits limits) =>
        limits.MaxFilterDepth == 0
            ? $"At most {limits.MaxFilterConditions} conditions; and/or groups are not permitted."
            : $"At most {limits.MaxFilterConditions} conditions total across all groups; "
                + $"groups nest at most {limits.MaxFilterDepth} levels.";

    private static JsonObject CreateLogicalGroupDefinition(string token, JsonQueryLimits limits) => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = StringArray([token]),
        ["properties"] = new JsonObject
        {
            [token] = new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 1,
                ["maxItems"] = limits.MaxFilterConditions,
                ["items"] = CreateReference("filter_node"),
            },
        },
    };

    private static JsonObject CreateReference(string definition) => new()
    {
        ["$ref"] = $"#/$defs/{definition}",
    };

    private static JsonObject CreateFilterBranch(
        QueryColumnType type,
        IReadOnlyList<string> names,
        JsonQueryLimits limits)
    {
        var operators = JsonQueryRules.OperatorsFor(type);
        var noValueOperators = JsonQueryRules.OperatorsFor(type, JsonFilterValueShape.None);
        var membershipOperators = JsonQueryRules.OperatorsFor(type, JsonFilterValueShape.Membership);
        var pairOperators = JsonQueryRules.OperatorsFor(type, JsonFilterValueShape.Pair);
        var scalarOperators = JsonQueryRules.OperatorsFor(type, JsonFilterValueShape.Scalar);

        var valueRules = new JsonArray
        {
            CreateValueRule(noValueOperators, JsonValue.Create(false)!, required: false),
            CreateValueRule(
                membershipOperators,
                new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 1,
                    ["maxItems"] = limits.MaxInValues,
                    ["items"] = CreateScalarSchema(type),
                },
                required: true),
            CreateValueRule(scalarOperators, CreateScalarSchema(type), required: true),
        };

        if (pairOperators.Length > 0)
        {
            valueRules.Add(CreateValueRule(
                pairOperators,
                new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 2,
                    ["maxItems"] = 2,
                    ["items"] = CreateScalarSchema(type),
                },
                required: true));
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = StringArray(["col", "op"]),
            ["properties"] = new JsonObject
            {
                ["col"] = new JsonObject { ["enum"] = StringArray(names) },
                ["op"] = new JsonObject { ["enum"] = StringArray(operators) },
                ["value"] = new JsonObject(),
            },
            ["allOf"] = valueRules,
        };
    }

    private static JsonObject CreateValueRule(
        IReadOnlyList<string> operators,
        JsonNode valueSchema,
        bool required)
    {
        var then = new JsonObject
        {
            ["properties"] = new JsonObject { ["value"] = valueSchema },
        };

        if (required)
        {
            then["required"] = StringArray(["value"]);
        }

        return new JsonObject
        {
            ["if"] = new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["op"] = new JsonObject { ["enum"] = StringArray(operators) },
                },
            },
            ["then"] = then,
        };
    }

    private static JsonObject CreateAggregateArray(QueryColumns columns)
    {
        var branches = new JsonArray();
        foreach (var type in Enum.GetValues<QueryColumnType>())
        {
            var names = ColumnNames(columns, QueryCapability.Aggregate, type);
            if (names.Length == 0)
            {
                continue;
            }

            branches.Add(new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = StringArray(["fn", "col"]),
                ["properties"] = new JsonObject
                {
                    ["fn"] = new JsonObject
                    {
                        ["enum"] = StringArray(JsonQueryRules.AggregateFunctionsFor(type)),
                    },
                    ["col"] = new JsonObject { ["enum"] = StringArray(names) },
                },
            });
        }

        return CreateObjectArray(branches, uniqueItems: true);
    }

    private static JsonObject CreateOrderArray(QueryColumns columns)
    {
        var targets = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var column in columns.Ordered.Where(column => column.Allows(QueryCapability.Sort)))
        {
            AddTarget(column.Name);
        }

        foreach (var column in columns.Ordered.Where(column =>
                     column.Allows(QueryCapability.Sort)
                     && column.Allows(QueryCapability.Aggregate)))
        {
            foreach (var function in JsonQueryRules.AggregateFunctionsFor(column.Type))
            {
                AddTarget($"{function}_{column.Name}");
            }
        }

        JsonNode items = targets.Count == 0
            ? JsonValue.Create(false)!
            : new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = StringArray(["col"]),
                ["properties"] = new JsonObject
                {
                    ["col"] = new JsonObject
                    {
                        ["description"] = "A sortable detail column, selected group output, or generated aggregate alias.",
                        ["enum"] = StringArray(targets),
                    },
                    ["dir"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(JsonQueryVocabulary.SortDirections),
                        ["default"] = "asc",
                    },
                },
            };

        var schema = new JsonObject
        {
            ["type"] = "array",
            ["uniqueItems"] = true,
            ["items"] = items,
        };

        if (targets.Count == 0)
        {
            schema["maxItems"] = 0;
        }

        return schema;

        void AddTarget(string target)
        {
            if (seen.Add(target))
            {
                targets.Add(target);
            }
        }
    }

    private static JsonObject CreateObjectArray(JsonArray branches, bool uniqueItems)
    {
        JsonNode items = branches.Count == 0
            ? JsonValue.Create(false)!
            : new JsonObject { ["oneOf"] = branches };

        var schema = new JsonObject
        {
            ["type"] = "array",
            ["uniqueItems"] = uniqueItems,
            ["items"] = items,
        };

        if (branches.Count == 0)
        {
            schema["maxItems"] = 0;
        }

        return schema;
    }

    private static JsonObject CreateScalarSchema(QueryColumnType type) => type switch
    {
        QueryColumnType.Text => new JsonObject { ["type"] = "string" },
        QueryColumnType.Number => new JsonObject { ["type"] = "number" },
        QueryColumnType.Date => new JsonObject
        {
            ["type"] = "string",
            ["format"] = "date",
            ["pattern"] = "^\\d{4}-\\d{2}-\\d{2}$",
        },
        QueryColumnType.Bool => new JsonObject { ["type"] = "boolean" },
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static string[] ColumnNames(
        QueryColumns columns,
        QueryCapability capability,
        QueryColumnType? type = null) =>
        columns.Ordered
            .Where(column => column.Allows(capability) && (type is null || column.Type == type))
            .Select(column => column.Name)
            .ToArray();

    private static JsonArray StringArray(IEnumerable<string> values) =>
        new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
