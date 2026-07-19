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
    public void PayloadAtMaxJsonLength_IsAccepted()
    {
        var limits = new JsonQueryLimits { MaxJsonLength = 32 };

        var request = JsonQueryDeserializer.Deserialize("{}".PadRight(32), limits);

        Assert.Empty(request.Filters);
    }

    [Fact]
    public void PayloadOverMaxJsonLength_RejectsBeforeParsing()
    {
        var limits = new JsonQueryLimits { MaxJsonLength = 32 };

        // Malformed on purpose: a length reject proves the guard runs before the parser,
        // otherwise this payload would surface as InvalidJson.
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize("{ not json".PadRight(33), limits));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("$", exception.Path);
        Assert.Contains("33", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("32", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void FilterDepthAtDefaultLimit_IsAccepted()
    {
        var request = JsonQueryDeserializer.Deserialize(NestedAndGroups(8));

        Assert.Single(request.Filters);
    }

    [Fact]
    public void FilterDepthOverDefaultLimit_RejectsAtTheNinthGroupPath()
    {
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(NestedAndGroups(9)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal(
            "filters[0]" + string.Concat(Enumerable.Repeat(".and[0]", 8)) + ".and",
            exception.Path);
        Assert.Contains("9", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("8", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void FilterDepthZero_RejectsAnyGroup()
    {
        var limits = new JsonQueryLimits { MaxFilterDepth = 0 };

        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(NestedAndGroups(1), limits));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[0].and", exception.Path);
        Assert.Contains("1", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("0", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void FlatConditionCountAtDefaultLimit_IsAccepted()
    {
        var request = JsonQueryDeserializer.Deserialize(FlatConditions(50));

        Assert.Equal(50, request.Filters.Count);
    }

    [Fact]
    public void FlatConditionCountOverDefaultLimit_RejectsAtTheFirstOverCapLeaf()
    {
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(FlatConditions(51)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[50]", exception.Path);
        Assert.Contains("51", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("50", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void DistributedConditionCountAtDefaultLimit_IsAccepted()
    {
        var request = JsonQueryDeserializer.Deserialize(GroupPlusFlatConditions(25, 25));

        Assert.Equal(26, request.Filters.Count);
    }

    [Fact]
    public void DistributedConditionCountOverDefaultLimit_RejectsAcrossGroups()
    {
        // 25 leaves inside the group plus 26 at the root: the 51st condition in parse
        // order is the last root leaf, filters[26].
        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(GroupPlusFlatConditions(25, 26)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[26]", exception.Path);
        Assert.Contains("51", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("50", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void StjDocumentDepth_RemainsTheOuterBoundUnderNone()
    {
        // Pins the System.Text.Json seam: each group costs two document-depth levels, so
        // 30 groups parse under None (MaxFilterDepth's ceiling) and a 31st is rejected by
        // the parser itself as a non-teaching InvalidJson at the root.
        var accepted = JsonQueryDeserializer.Deserialize(NestedAndGroups(30), JsonQueryLimits.None);
        Assert.Single(accepted.Filters);

        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQueryDeserializer.Deserialize(NestedAndGroups(31), JsonQueryLimits.None));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
        Assert.Null(exception.Detail);
    }

    private const string Leaf = "{\"col\":\"x\",\"op\":\"eq\",\"value\":1}";

    private static string NestedAndGroups(int depth) =>
        "{\"filters\":["
        + string.Concat(Enumerable.Repeat("{\"and\":[", depth))
        + Leaf
        + string.Concat(Enumerable.Repeat("]}", depth))
        + "]}";

    private static string FlatConditions(int count) =>
        "{\"filters\":[" + string.Join(",", Enumerable.Repeat(Leaf, count)) + "]}";

    private static string GroupPlusFlatConditions(int grouped, int flat) =>
        "{\"filters\":[{\"and\":[" + string.Join(",", Enumerable.Repeat(Leaf, grouped)) + "]},"
        + string.Join(",", Enumerable.Repeat(Leaf, flat)) + "]}";
}
