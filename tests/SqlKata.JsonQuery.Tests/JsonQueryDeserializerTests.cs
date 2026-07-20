using System.Text.Json;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQueryDeserializerTests
{
    [Fact]
    public void EmptyObject_ProducesNeutralDto()
    {
        var request = JsonQueryDeserializer.Deserialize("{}");

        Assert.Empty(request.Select);
        Assert.Empty(request.Filters);
        Assert.Empty(request.GroupBy);
        Assert.Empty(request.Aggregates);
        Assert.Empty(request.OrderBy);
        Assert.Null(request.Limit);
    }

    [Fact]
    public void CompleteRequest_DeserializesWithoutInterpretingValues()
    {
        var request = JsonQueryDeserializer.Deserialize(
            """
            {
              "select": ["security_id", "position_date"],
              "filters": [
                { "col": "account_id", "op": "eq", "value": "A100" },
                { "col": "position_date", "op": "between", "value": ["2025-01-01", "2025-12-31"] },
                { "col": "closed_date", "op": "is_null" }
              ],
              "group_by": [],
              "aggregates": [],
              "order_by": [{ "col": "position_date", "dir": "desc" }],
              "limit": 100
            }
            """);

        Assert.Equal(["security_id", "position_date"], request.Select);
        Assert.Equal(3, request.Filters.Count);
        var accountFilter = Assert.IsType<JsonQueryFilterDto>(request.Filters[0]);
        var positionFilter = Assert.IsType<JsonQueryFilterDto>(request.Filters[1]);
        var closedFilter = Assert.IsType<JsonQueryFilterDto>(request.Filters[2]);
        Assert.Equal(JsonValueKind.String, accountFilter.Value.ValueKind);
        Assert.Equal("A100", accountFilter.Value.GetString());
        Assert.Equal(JsonValueKind.Array, positionFilter.Value.ValueKind);
        Assert.Equal(JsonValueKind.Undefined, closedFilter.Value.ValueKind);
        Assert.Equal("desc", Assert.Single(request.OrderBy).Dir);
        Assert.Equal(100, request.Limit);
    }

    [Fact]
    public void RecursiveLogicalGroups_DeserializeIntoFilterNodeUnion()
    {
        var request = JsonQueryDeserializer.Deserialize(
            """
            {
              "filters": [
                {
                  "or": [
                    { "col": "account_id", "op": "eq", "value": "A100" },
                    {
                      "and": [
                        { "col": "market_value", "op": "gte", "value": 100 },
                        {
                          "or": [
                            { "col": "closed_date", "op": "is_null" }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """);

        var outerOr = Assert.IsType<JsonQueryLogicalFilterDto>(Assert.Single(request.Filters));
        Assert.Equal(JsonLogicalOperator.Or, outerOr.Operator);
        var account = Assert.IsType<JsonQueryFilterDto>(outerOr.Items[0]);
        Assert.Equal("account_id", account.Col);

        var nestedAnd = Assert.IsType<JsonQueryLogicalFilterDto>(outerOr.Items[1]);
        Assert.Equal(JsonLogicalOperator.And, nestedAnd.Operator);
        Assert.Equal("market_value", Assert.IsType<JsonQueryFilterDto>(nestedAnd.Items[0]).Col);

        var nestedOr = Assert.IsType<JsonQueryLogicalFilterDto>(nestedAnd.Items[1]);
        Assert.Equal(JsonLogicalOperator.Or, nestedOr.Operator);
        var nullFilter = Assert.IsType<JsonQueryFilterDto>(Assert.Single(nestedOr.Items));
        Assert.Equal("closed_date", nullFilter.Col);
        Assert.Equal(JsonValueKind.Undefined, nullFilter.Value.ValueKind);
    }

    [Fact]
    public void MissingOrderDirection_DefaultsToAscending()
    {
        var request = JsonQueryDeserializer.Deserialize(
            """{ "order_by": [{ "col": "position_date" }] }""");

        Assert.Equal("asc", Assert.Single(request.OrderBy).Dir);
    }

    [Fact]
    public void GroupedAggregateRequest_DeserializesWithoutGeneratingOutputAliases()
    {
        var request = JsonQueryDeserializer.Deserialize(
            """
            {
              "group_by": ["sector"],
              "aggregates": [{ "fn": "sum", "col": "market_value" }],
              "order_by": [{ "col": "sum_market_value", "dir": "desc" }]
            }
            """);

        Assert.Equal("sector", Assert.Single(request.GroupBy));
        var aggregate = Assert.Single(request.Aggregates);
        Assert.Equal("sum", aggregate.Fn);
        Assert.Equal("market_value", aggregate.Col);
        Assert.Equal("sum_market_value", Assert.Single(request.OrderBy).Col);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ not json }")]
    [InlineData("{ \"limit\": \"ten\" }")]
    [InlineData("{ \"limit\": 1, }")]
    public void InvalidJsonShape_ThrowsOneBoundedException(string json)
    {
        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
    }

    [Fact]
    public void ExcessiveNesting_ThrowsOneBoundedException()
    {
        var json = "{\"filters\":["
            + string.Concat(Enumerable.Repeat("{\"or\":[", 70))
            + "{\"col\":\"x\",\"op\":\"eq\",\"value\":1}"
            + string.Concat(Enumerable.Repeat("]}", 70))
            + "]}";

        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
    }

    [Theory]
    [InlineData("{ \"groupby\": [] }", "$")]
    [InlineData("{ \"GROUP_BY\": [] }", "$")]
    [InlineData("{ \"filters\": [{ \"col\": \"x\", \"op\": \"eq\", \"extra\": 1 }] }", "filters[0].extra")]
    [InlineData("{ \"filters\": [{ \"not\": [{ \"col\": \"x\", \"op\": \"eq\", \"value\": 1 }] }] }", "filters[0].not")]
    public void UnknownOrIncorrectlyCasedProperty_IsRejected(string json, string path)
    {
        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Theory]
    [InlineData("{ \"filters\": [{ \"and\": [] }] }", JsonQueryErrorCode.InvalidStructure, "filters[0].and")]
    [InlineData("{ \"filters\": [{ \"or\": null }] }", JsonQueryErrorCode.InvalidStructure, "filters[0].or")]
    [InlineData("{ \"filters\": [{ \"and\": {} }] }", JsonQueryErrorCode.InvalidStructure, "filters[0].and")]
    [InlineData("{ \"filters\": [{ \"or\": [{ \"and\": [] }] }] }", JsonQueryErrorCode.InvalidStructure, "filters[0].or[0].and")]
    [InlineData("{ \"filters\": [{ \"and\": [], \"or\": [] }] }", JsonQueryErrorCode.InvalidJson, "filters[0]")]
    [InlineData("{ \"filters\": [{ \"or\": [], \"extra\": 1 }] }", JsonQueryErrorCode.InvalidJson, "filters[0].extra")]
    [InlineData("{ \"filters\": [{ \"and\": [], \"col\": \"x\" }] }", JsonQueryErrorCode.InvalidJson, "filters[0].col")]
    [InlineData("{ \"filters\": [{ \"and\": [42] }] }", JsonQueryErrorCode.InvalidJson, "filters[0].and[0]")]
    public void MalformedLogicalGroup_IsRejected(
        string json,
        JsonQueryErrorCode code,
        string path)
    {
        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(code, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Theory]
    [InlineData("{ \"filters\": [{ \"op\": \"eq\", \"value\": 1 }] }", "filters[0].col")]
    [InlineData("{ \"filters\": [{ \"col\": \"x\", \"value\": 1 }] }", "filters[0].op")]
    [InlineData("{ \"aggregates\": [{ \"col\": \"x\" }] }", "$")]
    [InlineData("{ \"order_by\": [{ \"dir\": \"asc\" }] }", "$")]
    public void MissingRequiredNestedProperty_IsRejected(string json, string path)
    {
        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Theory]
    [InlineData("{ \"select\": [\"a\"], \"select\": [\"b\"] }", "select")]
    [InlineData("{ \"filters\": [{ \"col\": \"x\", \"col\": \"y\", \"op\": \"eq\", \"value\": 1 }] }", "filters[0].col")]
    [InlineData("{ \"filters\": [{ \"or\": [], \"or\": [] }] }", "filters[0].or")]
    [InlineData("{ \"filters\": [{ \"and\": [{ \"col\": \"x\", \"op\": \"eq\", \"op\": \"neq\", \"value\": 1 }] }] }", "filters[0].and[0].op")]
    public void DuplicateProperty_IsRejectedAtItsExactPath(string json, string path)
    {
        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Theory]
    [InlineData("{ \"select\": null }", "select")]
    [InlineData("{ \"select\": [null] }", "select[0]")]
    [InlineData("{ \"filters\": [null] }", "filters[0]")]
    [InlineData("{ \"filters\": [{ \"col\": null, \"op\": \"eq\", \"value\": 1 }] }", "filters[0].col")]
    [InlineData("{ \"filters\": [{ \"col\": \"x\", \"op\": \"eq\", \"value\": null }] }", "filters[0].value")]
    [InlineData("{ \"filters\": [{ \"col\": \"x\", \"op\": \"in\", \"value\": [1, null] }] }", "filters[0].value[1]")]
    [InlineData("{ \"filters\": [{ \"or\": [null] }] }", "filters[0].or[0]")]
    [InlineData("{ \"filters\": [{ \"and\": [{ \"or\": [{ \"col\": null, \"op\": \"eq\", \"value\": 1 }] }] }] }", "filters[0].and[0].or[0].col")]
    [InlineData("{ \"aggregates\": [null] }", "aggregates[0]")]
    [InlineData("{ \"order_by\": [{ \"col\": \"x\", \"dir\": null }] }", "order_by[0].dir")]
    public void StructurallyInvalidNull_ReportsOnlyStructuralPath(string json, string path)
    {
        var exception = Assert.Throws<JsonQueryException>(() => JsonQueryDeserializer.Deserialize(json));

        Assert.Equal(JsonQueryErrorCode.InvalidStructure, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Fact]
    public void NullArgument_IsAProgrammerError()
    {
        Assert.Throws<ArgumentNullException>(() => JsonQueryDeserializer.Deserialize(null!));
    }

    [Fact]
    public void NonLimitRejects_CarryNoDetail()
    {
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize("{ not json }"));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Null(exception.Detail);
    }

    [Fact]
    public void PayloadOverMaxJsonLength_IsRejectedBeforeParsing()
    {
        var limits = new JsonQueryLimits { MaxJsonLength = 10 };

        // Malformed on purpose: a parse would throw InvalidJson, so getting the limit
        // reject proves the length check runs before the parser spends any work.
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(new string('{', 50), limits));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("$", exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("50", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("10", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void PayloadAtMaxJsonLength_IsAccepted()
    {
        var json = "{}" + new string(' ', 98);
        var limits = new JsonQueryLimits { MaxJsonLength = 100 };

        var request = JsonQueryDeserializer.Deserialize(json, limits);

        Assert.Empty(request.Filters);
    }

    [Fact]
    public void FilterGroupsAtMaxFilterDepth_AreAccepted()
    {
        var request = JsonQueryDeserializer.Deserialize(NestedGroupJson(8));

        Assert.Single(request.Filters);
    }

    [Fact]
    public void FilterGroupsPastMaxFilterDepth_AreRejectedAtTheGroupPath()
    {
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(NestedGroupJson(9)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal(
            "filters[0]" + string.Concat(Enumerable.Repeat(".and[0]", 8)) + ".and",
            exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("9", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("8", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void DepthZero_RejectsAnyGroup()
    {
        var limits = new JsonQueryLimits { MaxFilterDepth = 0 };

        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(NestedGroupJson(1), limits));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[0].and", exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("1", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("0", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void FlatConditionsAtMaxFilterConditions_AreAccepted()
    {
        var request = JsonQueryDeserializer.Deserialize(FlatConditionsJson(50));

        Assert.Equal(50, request.Filters.Count);
    }

    [Fact]
    public void FlatConditionsPastMaxFilterConditions_AreRejectedAtTheFirstOverCapLeaf()
    {
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(FlatConditionsJson(51)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[50]", exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("51", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("50", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ConditionsDistributedAcrossGroups_CountTowardTheSameCap()
    {
        Assert.NotNull(JsonQueryDeserializer.Deserialize(DistributedConditionsJson(25, 25, 0)));

        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(DistributedConditionsJson(25, 25, 1)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[2]", exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("51", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("50", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void StjParseSeam_UnderNoneLimits_StillRejectsThirtyOneGroupsAsInvalidJson()
    {
        // Documents the known boundary: 31 nested groups exceed System.Text.Json's default
        // parse depth of 64 (each group costs two document levels), so even under None the
        // string path lands safely as InvalidJson at $ before any teaching path runs.
        Assert.NotNull(JsonQueryDeserializer.Deserialize(NestedGroupJson(30), JsonQueryLimits.None));

        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(NestedGroupJson(31), JsonQueryLimits.None));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
    }

    private static string NestedGroupJson(int groups) =>
        "{\"filters\":["
        + string.Concat(Enumerable.Repeat("{\"and\":[", groups))
        + "{\"col\":\"x\",\"op\":\"eq\",\"value\":1}"
        + string.Concat(Enumerable.Repeat("]}", groups))
        + "]}";

    private static string FlatConditionsJson(int count) =>
        "{\"filters\":["
        + string.Join(",", Enumerable.Repeat("{\"col\":\"x\",\"op\":\"eq\",\"value\":1}", count))
        + "]}";

    private static string DistributedConditionsJson(int andLeaves, int orLeaves, int flatLeaves)
    {
        var leaf = "{\"col\":\"x\",\"op\":\"eq\",\"value\":1}";
        var nodes = new List<string>
        {
            "{\"and\":[" + string.Join(",", Enumerable.Repeat(leaf, andLeaves)) + "]}",
            "{\"or\":[" + string.Join(",", Enumerable.Repeat(leaf, orLeaves)) + "]}",
        };
        nodes.AddRange(Enumerable.Repeat(leaf, flatLeaves));
        return "{\"filters\":[" + string.Join(",", nodes) + "]}";
    }
}
