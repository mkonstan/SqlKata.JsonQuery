using System.Text.Json.Nodes;
using global::SqlKata;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQueryGeneratedSchemaTests
{
    private static readonly QueryColumns ValueShapeColumns = QueryColumns.CreateBuilder()
        .Text("text_value")
        .Number("number_value")
        .Date("date_value")
        .Bool("bool_value")
        .Build();

    private static readonly ValueShapeCase[] ValueShapeCases =
    [
        new("eq", "text_value", "scalar", "\"alpha\"", "string"),
        new("neq", "bool_value", "scalar", "true", "boolean"),
        new("in", "date_value", "membership", "[\"2025-01-01\"]", "string"),
        new("not_in", "number_value", "membership", "[1]", "number"),
        new("is_null", "bool_value", "none", null, null),
        new("is_not_null", "date_value", "none", null, null),
        new("lt", "number_value", "scalar", "1", "number"),
        new("lte", "date_value", "scalar", "\"2025-01-01\"", "string"),
        new("gt", "number_value", "scalar", "1", "number"),
        new("gte", "date_value", "scalar", "\"2025-01-01\"", "string"),
        new("between", "number_value", "pair", "[1,2]", "number"),
        new("contains", "text_value", "scalar", "\"alpha\"", "string"),
        new("like", "text_value", "scalar", "\"alpha%\"", "string"),
    ];

    private static readonly QueryColumns Columns = QueryColumns.CreateBuilder()
        .Text("symbol", QueryCapability.Select | QueryCapability.Filter)
        .Date("as_of", QueryCapability.Select | QueryCapability.Sort)
        .Number("market_value")
        .Text("company_name", QueryCapability.Aggregate | QueryCapability.Sort)
        .Bool("active", QueryCapability.Filter)
        .Build();

    [Fact]
    public void Create_ProjectsCapabilitiesIntoClauseSpecificChoices()
    {
        var properties = Properties(CreateSchema(Columns));

        Assert.Equal(
            ["symbol", "as_of", "market_value"],
            EnumValues(properties["select"]!["items"]!));
        Assert.Equal(
            ["market_value"],
            EnumValues(properties["group_by"]!["items"]!));

        var filterColumns = FilterBranches(CreateSchema(Columns))
            .SelectMany(branch => EnumValues(Properties(branch)["col"]!))
            .ToArray();
        Assert.Equal(["symbol", "market_value", "active"], filterColumns);

        var aggregateColumns = ObjectBranches(properties["aggregates"]!)
            .SelectMany(branch => EnumValues(Properties(branch)["col"]!))
            .ToArray();
        Assert.Equal(["company_name", "market_value"], aggregateColumns);

        Assert.Equal(
            [
                "as_of",
                "market_value",
                "company_name",
                "count_market_value",
                "sum_market_value",
                "avg_market_value",
                "min_market_value",
                "max_market_value",
                "count_company_name",
                "min_company_name",
                "max_company_name",
            ],
            EnumValues(properties["order_by"]!["items"]!["properties"]!["col"]!));
    }

    [Fact]
    public void Create_ProjectsTypeSpecificOperatorsAndAggregateFunctions()
    {
        var schema = CreateSchema(Columns);
        var properties = Properties(schema);
        var filters = FilterBranches(schema).ToArray();

        Assert.Equal(
            ["eq", "neq", "in", "not_in", "is_null", "is_not_null", "contains", "like"],
            OperatorsFor(filters, "symbol"));
        Assert.Equal(
            [
                "eq", "neq", "in", "not_in", "is_null", "is_not_null",
                "lt", "lte", "gt", "gte", "between",
            ],
            OperatorsFor(filters, "market_value"));
        Assert.Equal(
            ["eq", "neq", "in", "not_in", "is_null", "is_not_null"],
            OperatorsFor(filters, "active"));

        var aggregates = ObjectBranches(properties["aggregates"]!).ToArray();
        Assert.Equal(
            ["count", "min", "max"],
            AggregateFunctionsFor(aggregates, "company_name"));
        Assert.Equal(
            ["count", "sum", "avg", "min", "max"],
            AggregateFunctionsFor(aggregates, "market_value"));
    }

    [Fact]
    public void Create_ProjectsOperatorSpecificValueShapes()
    {
        var filters = FilterBranches(CreateSchema(Columns)).ToArray();
        var numberFilter = BranchForColumn(filters, "market_value");

        var nullValue = ValueSchemaFor(numberFilter, "is_null");
        Assert.False(nullValue.GetValue<bool>());

        var membershipValue = ValueSchemaFor(numberFilter, "in").AsObject();
        Assert.Equal("array", membershipValue["type"]!.GetValue<string>());
        Assert.Equal(1, membershipValue["minItems"]!.GetValue<int>());
        Assert.Equal("number", membershipValue["items"]!["type"]!.GetValue<string>());

        var betweenValue = ValueSchemaFor(numberFilter, "between").AsObject();
        Assert.Equal(2, betweenValue["minItems"]!.GetValue<int>());
        Assert.Equal(2, betweenValue["maxItems"]!.GetValue<int>());

        var scalarValue = ValueSchemaFor(numberFilter, "eq").AsObject();
        Assert.Equal("number", scalarValue["type"]!.GetValue<string>());
    }

    public static IEnumerable<object?[]> OperatorValueShapeCases() =>
        ValueShapeCases.Select(value => new object?[]
        {
            value.Operator,
            value.Column,
            value.Shape,
            value.ValueJson,
            value.ScalarType,
        });

    [Fact]
    public void OperatorValueShapeCases_CoverTheCompleteRuntimeVocabulary()
    {
        Assert.Equal(
            JsonQueryVocabulary.Operators.Order(StringComparer.Ordinal),
            ValueShapeCases.Select(value => value.Operator).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(OperatorValueShapeCases))]
    public void Create_OperatorValueShapesRoundTripThroughRuntime(
        string op,
        string column,
        string shape,
        string? valueJson,
        string? scalarType)
    {
        var filterBranch = BranchForColumn(FilterBranches(CreateSchema(ValueShapeColumns)), column);
        var valueSchema = ValueSchemaFor(filterBranch, op);

        switch (shape)
        {
            case "none":
                Assert.False(valueSchema.GetValue<bool>());
                break;
            case "scalar":
                Assert.Equal(scalarType, valueSchema["type"]!.GetValue<string>());
                break;
            case "membership":
                Assert.Equal("array", valueSchema["type"]!.GetValue<string>());
                Assert.Equal(1, valueSchema["minItems"]!.GetValue<int>());
                Assert.Equal(scalarType, valueSchema["items"]!["type"]!.GetValue<string>());
                break;
            case "pair":
                Assert.Equal("array", valueSchema["type"]!.GetValue<string>());
                Assert.Equal(2, valueSchema["minItems"]!.GetValue<int>());
                Assert.Equal(2, valueSchema["maxItems"]!.GetValue<int>());
                Assert.Equal(scalarType, valueSchema["items"]!["type"]!.GetValue<string>());
                break;
            default:
                throw new InvalidOperationException($"Unknown test value shape {shape}.");
        }

        var valueMember = valueJson is null ? string.Empty : $",\"value\":{valueJson}";
        var json = $"{{\"filters\":[{{\"col\":\"{column}\",\"op\":\"{op}\"{valueMember}}}]}}";

        _ = new Query("dbo.Sample").WithJsonQuery(json, ValueShapeColumns);
    }

    [Fact]
    public void Create_DisablesClausesWithoutPermittedColumns()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("account", QueryCapability.Filter)
            .Build();

        var properties = Properties(CreateSchema(columns));

        foreach (var propertyName in new[] { "select", "group_by", "aggregates", "order_by" })
        {
            var clause = properties[propertyName]!.AsObject();
            Assert.Equal(0, clause["maxItems"]!.GetValue<int>());
            Assert.False(clause["items"]!.GetValue<bool>());
        }

        // Enabled filters carry the structural condition cap instead of the disabled 0.
        Assert.Equal(50, properties["filters"]!["maxItems"]!.GetValue<int>());
    }

    [Fact]
    public void Create_EmitsStrictRecursiveFilterDefinitions()
    {
        var schema = CreateSchema(Columns);
        var definitions = schema["$defs"]!.AsObject();

        Assert.Equal(
            "#/$defs/filter_node",
            Properties(schema)["filters"]!["items"]!["$ref"]!.GetValue<string>());
        Assert.Equal(
            ["#/$defs/filter", "#/$defs/and_group", "#/$defs/or_group"],
            definitions["filter_node"]!["oneOf"]!.AsArray()
                .Select(node => node!["$ref"]!.GetValue<string>())
                .ToArray());

        foreach (var token in new[] { "and", "or" })
        {
            var group = definitions[$"{token}_group"]!.AsObject();
            Assert.False(group["additionalProperties"]!.GetValue<bool>());
            Assert.Equal(token, group["required"]![0]!.GetValue<string>());
            Assert.Equal(1, group["properties"]![token]!["minItems"]!.GetValue<int>());
            Assert.Equal(
                "#/$defs/filter_node",
                group["properties"]![token]!["items"]!["$ref"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Create_DisablesTheEntireFilterTreeWhenNoColumnCanFilter()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("account", QueryCapability.Select)
            .Build();
        var schema = CreateSchema(columns);
        var filters = Properties(schema)["filters"]!.AsObject();

        Assert.Equal(0, filters["maxItems"]!.GetValue<int>());
        Assert.False(filters["items"]!.GetValue<bool>());
        Assert.False(schema["$defs"]!["filter"]!.GetValue<bool>());
    }

    [Fact]
    public void Create_IsDeterministicAndRejectsNullColumns()
    {
        Assert.Equal(
            JsonQuerySchema.Create(Columns).GetRawText(),
            JsonQuerySchema.Create(Columns).GetRawText());
        Assert.Throws<ArgumentNullException>(() => JsonQuerySchema.Create(null!));
        Assert.Throws<ArgumentNullException>(() => JsonQuerySchema.Create(Columns, null!));
    }

    [Fact]
    public void Create_LimitMatchesDtoRange()
    {
        var limit = Properties(CreateSchema(Columns))["limit"]!.AsObject();

        Assert.Equal(1, limit["minimum"]!.GetValue<int>());
        Assert.Equal(int.MaxValue, limit["maximum"]!.GetValue<int>());
    }

    [Fact]
    public void Create_SurfacesDefaultStructuralLimits()
    {
        var schema = CreateSchema(Columns);
        var properties = Properties(schema);
        var definitions = schema["$defs"]!.AsObject();

        Assert.Equal(50, properties["filters"]!["maxItems"]!.GetValue<int>());
        Assert.Equal(int.MaxValue, properties["limit"]!["maximum"]!.GetValue<int>());
        Assert.Equal(
            100,
            ValueSchemaFor(BranchForColumn(FilterBranches(schema), "market_value"), "in")
                ["maxItems"]!.GetValue<int>());
        Assert.Equal(
            "At most 50 conditions total across all groups; groups nest at most 8 levels.",
            definitions["filter_node"]!["description"]!.GetValue<string>());

        foreach (var token in new[] { "and", "or" })
        {
            Assert.Equal(
                50,
                definitions[$"{token}_group"]!["properties"]![token]!["maxItems"]!.GetValue<int>());
        }
    }

    [Fact]
    public void Create_SurfacesConfiguredStructuralLimits()
    {
        var limits = new JsonQueryLimits
        {
            MaxFilterDepth = 2,
            MaxFilterConditions = 5,
            MaxInValues = 7,
            MaxLimit = 500,
        };

        var schema = CreateSchema(Columns, limits);
        var properties = Properties(schema);
        var definitions = schema["$defs"]!.AsObject();

        Assert.Equal(500, properties["limit"]!["maximum"]!.GetValue<int>());
        Assert.Equal(5, properties["filters"]!["maxItems"]!.GetValue<int>());
        Assert.Equal(
            7,
            ValueSchemaFor(BranchForColumn(FilterBranches(schema), "market_value"), "in")
                ["maxItems"]!.GetValue<int>());
        Assert.Equal(
            "At most 5 conditions total across all groups; groups nest at most 2 levels.",
            definitions["filter_node"]!["description"]!.GetValue<string>());
        Assert.Equal(
            5,
            definitions["and_group"]!["properties"]!["and"]!["maxItems"]!.GetValue<int>());
    }

    [Fact]
    public void Create_DepthZeroPrunesTheGroupGrammar()
    {
        var schema = CreateSchema(Columns, new JsonQueryLimits { MaxFilterDepth = 0 });
        var definitions = schema["$defs"]!.AsObject();

        Assert.False(definitions.ContainsKey("and_group"));
        Assert.False(definitions.ContainsKey("or_group"));

        var filterNode = definitions["filter_node"]!.AsObject();
        Assert.Equal("#/$defs/filter", filterNode["$ref"]!.GetValue<string>());
        Assert.Null(filterNode["oneOf"]);
        Assert.Contains(
            "not permitted",
            filterNode["description"]!.GetValue<string>(),
            StringComparison.Ordinal);
        Assert.Equal(
            "#/$defs/filter_node",
            Properties(schema)["filters"]!["items"]!["$ref"]!.GetValue<string>());
    }

    private static JsonObject CreateSchema(QueryColumns columns) =>
        JsonNode.Parse(JsonQuerySchema.Create(columns).GetRawText())!.AsObject();

    private static JsonObject CreateSchema(QueryColumns columns, JsonQueryLimits limits) =>
        JsonNode.Parse(JsonQuerySchema.Create(columns, limits).GetRawText())!.AsObject();

    private static JsonObject Properties(JsonObject schema) => schema["properties"]!.AsObject();

    private static IEnumerable<JsonObject> FilterBranches(JsonObject schema) =>
        schema["$defs"]!["filter"]!["oneOf"]!.AsArray().Select(branch => branch!.AsObject());

    private static IEnumerable<JsonObject> ObjectBranches(JsonNode arraySchema) =>
        arraySchema["items"]!["oneOf"]!.AsArray().Select(branch => branch!.AsObject());

    private static JsonObject BranchForColumn(IEnumerable<JsonObject> branches, string column) =>
        branches.Single(branch => EnumValues(Properties(branch)["col"]!).Contains(column));

    private static string[] OperatorsFor(IEnumerable<JsonObject> branches, string column) =>
        EnumValues(Properties(BranchForColumn(branches, column))["op"]!);

    private static string[] AggregateFunctionsFor(IEnumerable<JsonObject> branches, string column) =>
        EnumValues(Properties(BranchForColumn(branches, column))["fn"]!);

    private static JsonNode ValueSchemaFor(JsonObject filterBranch, string op)
    {
        var rule = filterBranch["allOf"]!.AsArray()
            .Single(candidate => EnumValues(candidate!["if"]!["properties"]!["op"]!).Contains(op));
        return rule!["then"]!["properties"]!["value"]!;
    }

    private static string[] EnumValues(JsonNode node) =>
        node["enum"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray();

    private sealed record ValueShapeCase(
        string Operator,
        string Column,
        string Shape,
        string? ValueJson,
        string? ScalarType);
}
