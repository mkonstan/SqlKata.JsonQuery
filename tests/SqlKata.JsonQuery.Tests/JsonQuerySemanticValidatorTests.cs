using System.Text.Json;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQuerySemanticValidatorTests
{
    private static readonly QueryColumns Columns = QueryColumns.CreateBuilder()
        .Text("Account_Code")
        .Text("Sector")
        .Number("Market_Value")
        .Date("Position_Date")
        .Bool("Is_Active")
        .Build();

    [Fact]
    public void EmptyRequest_IsDetailWithEveryConfiguredColumn()
    {
        var query = Validate("{}");

        Assert.Equal(JsonQueryMode.Detail, query.Mode);
        Assert.Equal(
            ["Account_Code", "Sector", "Market_Value", "Position_Date", "Is_Active"],
            query.Select);
        Assert.Empty(query.Filters);
        Assert.Empty(query.GroupBy);
        Assert.Empty(query.Aggregates);
        Assert.Empty(query.OrderBy);
        Assert.Null(query.Limit);
    }

    [Fact]
    public void OmittedSelect_UsesOnlySelectableColumns()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("Account_Code", QueryCapability.Select)
            .Date("Position_Date", QueryCapability.Filter | QueryCapability.Sort)
            .Number("Market_Value", QueryCapability.Select | QueryCapability.Aggregate)
            .Build();

        var query = Validate("{}", columns);

        Assert.Equal(["Account_Code", "Market_Value"], query.Select);
    }

    [Fact]
    public void OmittedSelect_RejectsAContractWithoutSelectableColumns()
    {
        var columns = QueryColumns.CreateBuilder()
            .Date("Position_Date", QueryCapability.Filter)
            .Build();

        var exception = ValidateFails("{}", columns);

        Assert.Equal(JsonQueryErrorCode.InvalidClauseCombination, exception.Code);
        Assert.Equal("select", exception.Path);
    }

    [Theory]
    [InlineData("{ \"select\": [\"Value\"] }", QueryCapability.Filter, "select[0]")]
    [InlineData("{ \"filters\": [{ \"col\": \"Value\", \"op\": \"eq\", \"value\": 1 }] }", QueryCapability.Select, "filters[0].col")]
    [InlineData("{ \"group_by\": [\"Value\"] }", QueryCapability.Select, "group_by[0]")]
    [InlineData("{ \"aggregates\": [{ \"fn\": \"sum\", \"col\": \"Value\" }] }", QueryCapability.Select, "aggregates[0].col")]
    [InlineData("{ \"order_by\": [{ \"col\": \"Value\" }] }", QueryCapability.Select, "order_by[0].col")]
    public void ColumnCapabilities_RejectDisallowedJsonOperations(
        string json,
        QueryCapability capabilities,
        string path)
    {
        var columns = QueryColumns.CreateBuilder()
            .Number("Value", capabilities)
            .Build();

        var exception = ValidateFails(json, columns);

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Fact]
    public void CapabilityDenial_PrecedesOperatorValidation()
    {
        var columns = QueryColumns.CreateBuilder()
            .Number("Value", QueryCapability.Select)
            .Build();

        var exception = ValidateFails(
            """{ "filters": [{ "col": "Value", "op": "not_an_operator", "value": 1 }] }""",
            columns);

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal("filters[0].col", exception.Path);
    }

    [Fact]
    public void NestedCapabilityDenial_ReportsFullPathBeforeOperatorValidation()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("Allowed", QueryCapability.Filter)
            .Number("Denied", QueryCapability.Select)
            .Build();

        var exception = ValidateFails(
            """
            {
              "filters": [
                {
                  "or": [
                    { "col": "Allowed", "op": "eq", "value": "yes" },
                    {
                      "and": [
                        { "col": "Denied", "op": "not_an_operator", "value": 1 }
                      ]
                    }
                  ]
                }
              ]
            }
            """,
            columns);

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal("filters[0].or[1].and[0].col", exception.Path);
    }

    [Fact]
    public void GroupedOrdering_RequiresSortOnTheGroupedColumn()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("Sector", QueryCapability.Group)
            .Build();

        var exception = ValidateFails(
            """{ "group_by": ["Sector"], "order_by": [{ "col": "Sector" }] }""",
            columns);

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal("order_by[0].col", exception.Path);
    }

    [Fact]
    public void AggregateAliasOrdering_RequiresSortOnTheAggregateSource()
    {
        var columns = QueryColumns.CreateBuilder()
            .Number("Market_Value", QueryCapability.Aggregate)
            .Build();

        var exception = ValidateFails(
            """
            {
              "aggregates": [{ "fn": "sum", "col": "Market_Value" }],
              "order_by": [{ "col": "sum_Market_Value" }]
            }
            """,
            columns);

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal("order_by[0].col", exception.Path);
    }

    [Fact]
    public void GroupAndAggregate_DoNotImplicitlyRequireSelect()
    {
        var groupColumns = QueryColumns.CreateBuilder()
            .Text("Sector", QueryCapability.Group)
            .Build();
        var aggregateColumns = QueryColumns.CreateBuilder()
            .Number("Market_Value", QueryCapability.Aggregate)
            .Build();

        var grouped = Validate("""{ "group_by": ["Sector"] }""", groupColumns);
        var aggregated = Validate(
            """{ "aggregates": [{ "fn": "sum", "col": "Market_Value" }] }""",
            aggregateColumns);

        Assert.Equal("Sector", Assert.Single(grouped.GroupBy));
        Assert.Equal("Market_Value", Assert.Single(aggregated.Aggregates).Col);
    }

    [Fact]
    public void ColumnReferences_AreCaseInsensitiveAndCanonicalized()
    {
        var query = Validate(
            """
            {
              "select": ["account_code", "MARKET_VALUE"],
              "filters": [{ "col": "position_date", "op": "eq", "value": "2025-01-31" }],
              "order_by": [{ "col": "market_value", "dir": "desc" }]
            }
            """);

        Assert.Equal(["Account_Code", "Market_Value"], query.Select);
        var filter = Assert.IsType<ValidatedJsonFilter>(Assert.Single(query.Filters));
        Assert.Equal("Position_Date", filter.Col);
        Assert.Equal("Market_Value", Assert.Single(query.OrderBy).Col);
    }

    [Fact]
    public void Values_AreCoercedToTheFourApprovedClrTypes()
    {
        var query = Validate(
            """
            {
              "filters": [
                { "col": "Account_Code", "op": "eq", "value": "A100" },
                { "col": "Market_Value", "op": "eq", "value": 123.45 },
                { "col": "Position_Date", "op": "eq", "value": "2025-01-31" },
                { "col": "Is_Active", "op": "eq", "value": true }
              ]
            }
            """);

        var accountFilter = Assert.IsType<ValidatedJsonFilter>(query.Filters[0]);
        var marketValueFilter = Assert.IsType<ValidatedJsonFilter>(query.Filters[1]);
        var positionDateFilter = Assert.IsType<ValidatedJsonFilter>(query.Filters[2]);
        var activeFilter = Assert.IsType<ValidatedJsonFilter>(query.Filters[3]);
        Assert.IsType<string>(accountFilter.Values[0]);
        Assert.Equal(123.45m, Assert.IsType<decimal>(marketValueFilter.Values[0]));
        var date = Assert.IsType<DateTime>(positionDateFilter.Values[0]);
        Assert.Equal(new DateTime(2025, 1, 31), date);
        Assert.Equal(DateTimeKind.Unspecified, date.Kind);
        Assert.True(Assert.IsType<bool>(activeFilter.Values[0]));
    }

    [Fact]
    public void NestedFilters_AreCanonicalizedAndCoercedRecursively()
    {
        var query = Validate(
            """
            {
              "filters": [
                {
                  "or": [
                    { "col": "account_code", "op": "eq", "value": "A100" },
                    {
                      "and": [
                        { "col": "MARKET_VALUE", "op": "gte", "value": 123.45 },
                        {
                          "or": [
                            { "col": "position_date", "op": "between", "value": ["2025-01-01", "2025-12-31"] },
                            { "col": "is_active", "op": "eq", "value": true }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """);

        var outerOr = Assert.IsType<ValidatedJsonFilterGroup>(Assert.Single(query.Filters));
        Assert.Equal(JsonLogicalOperator.Or, outerOr.Operator);

        var account = Assert.IsType<ValidatedJsonFilter>(outerOr.Items[0]);
        Assert.Equal("Account_Code", account.Col);
        Assert.Equal("A100", Assert.IsType<string>(Assert.Single(account.Values)));

        var nestedAnd = Assert.IsType<ValidatedJsonFilterGroup>(outerOr.Items[1]);
        Assert.Equal(JsonLogicalOperator.And, nestedAnd.Operator);
        var marketValue = Assert.IsType<ValidatedJsonFilter>(nestedAnd.Items[0]);
        Assert.Equal("Market_Value", marketValue.Col);
        Assert.Equal(123.45m, Assert.IsType<decimal>(Assert.Single(marketValue.Values)));

        var nestedOr = Assert.IsType<ValidatedJsonFilterGroup>(nestedAnd.Items[1]);
        Assert.Equal(JsonLogicalOperator.Or, nestedOr.Operator);
        var positionDate = Assert.IsType<ValidatedJsonFilter>(nestedOr.Items[0]);
        Assert.Equal("Position_Date", positionDate.Col);
        Assert.Equal(new DateTime(2025, 1, 1), Assert.IsType<DateTime>(positionDate.Values[0]));
        Assert.Equal(new DateTime(2025, 12, 31), Assert.IsType<DateTime>(positionDate.Values[1]));

        var isActive = Assert.IsType<ValidatedJsonFilter>(nestedOr.Items[1]);
        Assert.Equal("Is_Active", isActive.Col);
        Assert.True(Assert.IsType<bool>(Assert.Single(isActive.Values)));
    }

    [Theory]
    [InlineData("Account_Code", "contains", "\"100\"")]
    [InlineData("Account_Code", "like", "\"A%\"")]
    [InlineData("Market_Value", "gte", "100")]
    [InlineData("Position_Date", "between", "[\"2025-01-01\",\"2025-12-31\"]")]
    [InlineData("Is_Active", "neq", "false")]
    [InlineData("Is_Active", "in", "[true,false]")]
    public void ApprovedFilterMatrix_AcceptsValidOperatorTypePairs(string col, string op, string value)
    {
        var query = Validate($$"""{ "filters": [{ "col": "{{col}}", "op": "{{op}}", "value": {{value}} }] }""");

        Assert.Single(query.Filters);
    }

    [Theory]
    [InlineData("Market_Value", "contains", "\"100\"")]
    [InlineData("Account_Code", "lt", "\"B\"")]
    [InlineData("Is_Active", "gte", "true")]
    public void FilterMatrix_RejectsUnsupportedOperatorTypePairs(string col, string op, string value)
    {
        var exception = ValidateFails(
            $$"""{ "filters": [{ "col": "{{col}}", "op": "{{op}}", "value": {{value}} }] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidOperator, exception.Code);
        Assert.Equal("filters[0].op", exception.Path);
    }

    [Theory]
    [InlineData("{ \"filters\": [{ \"and\": [{ \"col\": \"Account_Code\", \"op\": \"eq\", \"value\": \"A\" }, { \"or\": [{ \"col\": \"missing\", \"op\": \"eq\", \"value\": 1 }] }] }] }", JsonQueryErrorCode.UnknownColumn, "filters[0].and[1].or[0].col")]
    [InlineData("{ \"filters\": [{ \"and\": [{ \"col\": \"Account_Code\", \"op\": \"eq\", \"value\": \"A\" }, { \"or\": [{ \"col\": \"Sector\", \"op\": \"gte\", \"value\": \"Z\" }] }] }] }", JsonQueryErrorCode.InvalidOperator, "filters[0].and[1].or[0].op")]
    [InlineData("{ \"filters\": [{ \"and\": [{ \"col\": \"Account_Code\", \"op\": \"eq\", \"value\": \"A\" }, { \"or\": [{ \"col\": \"Position_Date\", \"op\": \"eq\", \"value\": \"not-a-date\" }] }] }] }", JsonQueryErrorCode.InvalidValue, "filters[0].and[1].or[0].value")]
    public void NestedSemanticFailure_ReportsFullPath(
        string json,
        JsonQueryErrorCode code,
        string path)
    {
        var exception = ValidateFails(json);

        Assert.Equal(code, exception.Code);
        Assert.Equal(path, exception.Path);
    }

    [Fact]
    public void NullPredicate_RequiresValueToBeOmitted()
    {
        var valid = Validate(
            """{ "filters": [{ "col": "Account_Code", "op": "is_null" }] }""");
        Assert.Empty(Assert.IsType<ValidatedJsonFilter>(Assert.Single(valid.Filters)).Values);

        var exception = ValidateFails(
            """{ "filters": [{ "col": "Account_Code", "op": "is_null", "value": "x" }] }""");
        Assert.Equal(JsonQueryErrorCode.InvalidValue, exception.Code);
        Assert.Equal("filters[0].value", exception.Path);
    }

    [Fact]
    public void ScalarPredicate_RequiresAValue()
    {
        var exception = ValidateFails(
            """{ "filters": [{ "col": "Account_Code", "op": "eq" }] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidValue, exception.Code);
        Assert.Equal("filters[0].value", exception.Path);
    }

    [Fact]
    public void MembershipList_IsNonEmptyTypedAndDeduplicatedInOrder()
    {
        var query = Validate(
            """{ "filters": [{ "col": "Market_Value", "op": "in", "value": [2, 1, 2] }] }""");

        Assert.Equal([2m, 1m], Assert.IsType<ValidatedJsonFilter>(Assert.Single(query.Filters)).Values);

        var empty = ValidateFails(
            """{ "filters": [{ "col": "Market_Value", "op": "in", "value": [] }] }""");
        Assert.Equal(JsonQueryErrorCode.InvalidValue, empty.Code);
    }

    [Theory]
    [InlineData("100")]
    [InlineData("[1]")]
    [InlineData("[2,1]")]
    public void Between_RequiresTwoOrderedTypedBounds(string value)
    {
        var exception = ValidateFails(
            $$"""{ "filters": [{ "col": "Market_Value", "op": "between", "value": {{value}} }] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidValue, exception.Code);
        Assert.Equal("filters[0].value", exception.Path);
    }

    [Theory]
    [InlineData("\"01/31/2025\"")]
    [InlineData("\"2025-1-31\"")]
    [InlineData("20250131")]
    public void Date_RequiresExactYearMonthDayString(string value)
    {
        var exception = ValidateFails(
            $$"""{ "filters": [{ "col": "Position_Date", "op": "eq", "value": {{value}} }] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidValue, exception.Code);
    }

    [Fact]
    public void GroupOnlyQuery_OwnsItsProjectionAndOrderTargets()
    {
        var query = Validate(
            """
            {
              "group_by": ["sector"],
              "order_by": [{ "col": "SECTOR" }]
            }
            """);

        Assert.Equal(JsonQueryMode.GroupOnly, query.Mode);
        Assert.Empty(query.Select);
        Assert.Equal("Sector", Assert.Single(query.GroupBy));
        Assert.Equal("Sector", Assert.Single(query.OrderBy).Col);
    }

    [Fact]
    public void GroupedOrAggregateQuery_RejectsSelect()
    {
        var exception = ValidateFails(
            """{ "select": ["Sector"], "group_by": ["Sector"] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidClauseCombination, exception.Code);
        Assert.Equal("select", exception.Path);
    }

    [Fact]
    public void AggregateQuery_GeneratesCanonicalAliasAndOrdersByOutput()
    {
        var query = Validate(
            """
            {
              "group_by": ["sector"],
              "aggregates": [{ "fn": "sum", "col": "market_value" }],
              "order_by": [{ "col": "SUM_MARKET_VALUE", "dir": "desc" }]
            }
            """);

        Assert.Equal(JsonQueryMode.Aggregate, query.Mode);
        var aggregate = Assert.Single(query.Aggregates);
        Assert.Equal(JsonAggregateFunction.Sum, aggregate.Fn);
        Assert.Equal("Market_Value", aggregate.Col);
        Assert.Equal("sum_Market_Value", aggregate.Alias);
        var order = Assert.Single(query.OrderBy);
        Assert.Equal("sum_Market_Value", order.Col);
        Assert.True(order.Descending);
    }

    [Theory]
    [InlineData("Account_Code", "count")]
    [InlineData("Account_Code", "min")]
    [InlineData("Account_Code", "max")]
    [InlineData("Market_Value", "count")]
    [InlineData("Market_Value", "sum")]
    [InlineData("Market_Value", "avg")]
    [InlineData("Market_Value", "min")]
    [InlineData("Market_Value", "max")]
    [InlineData("Position_Date", "count")]
    [InlineData("Position_Date", "min")]
    [InlineData("Position_Date", "max")]
    [InlineData("Is_Active", "count")]
    public void ApprovedAggregateMatrix_AcceptsValidFunctionTypePairs(string col, string fn)
    {
        var query = Validate(
            $$"""{ "aggregates": [{ "fn": "{{fn}}", "col": "{{col}}" }] }""");

        Assert.Single(query.Aggregates);
    }

    [Theory]
    [InlineData("min", "Is_Active")]
    [InlineData("sum", "Account_Code")]
    [InlineData("avg", "Position_Date")]
    public void AggregateMatrix_RejectsUnsupportedFunctionTypePairs(string fn, string col)
    {
        var exception = ValidateFails(
            $$"""{ "aggregates": [{ "fn": "{{fn}}", "col": "{{col}}" }] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidAggregateFunction, exception.Code);
        Assert.Equal("aggregates[0].fn", exception.Path);
    }

    [Fact]
    public void AggregateOutputNameCollision_IsRejected()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("sum_Market_Value")
            .Number("Market_Value")
            .Build();
        var request = JsonQueryDeserializer.Deserialize(
            """
            {
              "group_by": ["sum_market_value"],
              "aggregates": [{ "fn": "sum", "col": "market_value" }]
            }
            """);

        var exception = Assert.Throws<JsonQueryException>(
            () => JsonQuerySemanticValidator.Validate(request, columns));

        Assert.Equal(JsonQueryErrorCode.DuplicateReference, exception.Code);
        Assert.Equal("aggregates[0]", exception.Path);
    }

    [Fact]
    public void DuplicateReferences_AreRejectedAfterCanonicalization()
    {
        var select = ValidateFails("""{ "select": ["Sector", "sector"] }""");
        Assert.Equal(JsonQueryErrorCode.DuplicateReference, select.Code);
        Assert.Equal("select[1]", select.Path);

        var aggregate = ValidateFails(
            """
            {
              "aggregates": [
                { "fn": "sum", "col": "Market_Value" },
                { "fn": "sum", "col": "market_value" }
              ]
            }
            """);
        Assert.Equal(JsonQueryErrorCode.DuplicateReference, aggregate.Code);
        Assert.Equal("aggregates[1]", aggregate.Path);
    }

    [Fact]
    public void GroupedOrdering_RejectsSourceColumnsAbsentFromOutput()
    {
        var exception = ValidateFails(
            """{ "group_by": ["Sector"], "order_by": [{ "col": "Market_Value" }] }""");

        Assert.Equal(JsonQueryErrorCode.InvalidOrderTarget, exception.Code);
        Assert.Equal("order_by[0].col", exception.Path);
    }

    [Fact]
    public void TokensAreExactWhileColumnReferencesAreCaseInsensitive()
    {
        var op = ValidateFails(
            """{ "filters": [{ "col": "account_code", "op": "EQ", "value": "A" }] }""");
        Assert.Equal(JsonQueryErrorCode.InvalidOperator, op.Code);

        var direction = ValidateFails(
            """{ "order_by": [{ "col": "account_code", "dir": "DESC" }] }""");
        Assert.Equal(JsonQueryErrorCode.InvalidSortDirection, direction.Code);
    }

    [Fact]
    public void UnknownColumn_ReportsOnlyItsStructuralLocation()
    {
        var exception = ValidateFails("""{ "select": ["not_configured"] }""");

        Assert.Equal(JsonQueryErrorCode.UnknownColumn, exception.Code);
        Assert.Equal("select[0]", exception.Path);
        Assert.DoesNotContain("not_configured", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Limit_MustBePositive(int limit)
    {
        var exception = ValidateFails($$"""{ "limit": {{limit}} }""");

        Assert.Equal(JsonQueryErrorCode.InvalidLimit, exception.Code);
        Assert.Equal("limit", exception.Path);
    }

    [Fact]
    public void MembershipListAtMaxInValues_IsAccepted()
    {
        var query = Validate(MembershipList(Enumerable.Range(1, 100)));

        Assert.Equal(
            100,
            Assert.IsType<ValidatedJsonFilter>(Assert.Single(query.Filters)).Values.Count);
    }

    [Fact]
    public void MembershipListOverMaxInValues_RejectsWithActualVersusAllowed()
    {
        var exception = ValidateFails(MembershipList(Enumerable.Range(1, 101)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[0].value", exception.Path);
        Assert.Contains("101", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("100", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void MembershipListCounting_IsPreDeduplication()
    {
        // 101 copies of one value reject even though the deduplicated list would be a
        // single entry; counting post-dedup would let duplicates burn full coercion cost.
        var exception = ValidateFails(MembershipList(Enumerable.Repeat(1, 101)));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[0].value", exception.Path);
        Assert.Contains("101", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("100", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void LimitAtMaxLimit_IsAccepted()
    {
        var limits = new JsonQueryLimits { MaxLimit = 500 };

        var query = Validate("""{ "limit": 500 }""", Columns, limits);

        Assert.Equal(500, query.Limit);
    }

    [Fact]
    public void LimitOverMaxLimit_RejectsWithActualVersusAllowed()
    {
        var limits = new JsonQueryLimits { MaxLimit = 500 };

        var exception = ValidateFails("""{ "limit": 501 }""", Columns, limits);

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("limit", exception.Path);
        Assert.Contains("501", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("500", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NullMaxLimit_AcceptsTheFullRepresentableRange()
    {
        var query = Validate($$"""{ "limit": {{int.MaxValue}} }""");

        Assert.Equal(int.MaxValue, query.Limit);
    }

    private static string MembershipList(IEnumerable<int> values) =>
        $$"""{ "filters": [{ "col": "Market_Value", "op": "in", "value": [{{string.Join(",", values)}}] }] }""";

    private static ValidatedJsonQuery Validate(string json) =>
        Validate(json, Columns);

    private static ValidatedJsonQuery Validate(string json, QueryColumns columns) =>
        JsonQuerySemanticValidator.Validate(JsonQueryDeserializer.Deserialize(json), columns);

    private static ValidatedJsonQuery Validate(string json, QueryColumns columns, JsonQueryLimits limits) =>
        JsonQuerySemanticValidator.Validate(
            JsonQueryDeserializer.Deserialize(json, limits),
            columns,
            limits);

    private static JsonQueryException ValidateFails(string json) =>
        Assert.Throws<JsonQueryException>(() => Validate(json));

    private static JsonQueryException ValidateFails(string json, QueryColumns columns) =>
        Assert.Throws<JsonQueryException>(() => Validate(json, columns));

    private static JsonQueryException ValidateFails(
        string json,
        QueryColumns columns,
        JsonQueryLimits limits) =>
        Assert.Throws<JsonQueryException>(() => Validate(json, columns, limits));
}
