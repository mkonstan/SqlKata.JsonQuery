using System.Text.Json;
using global::SqlKata;
using global::SqlKata.Compilers;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQueryExtensionsTests
{
    private static readonly QueryColumns Columns = QueryColumns.CreateBuilder()
        .Text("Account_Code")
        .Text("Sector")
        .Number("Market_Value")
        .Date("Position_Date")
        .Bool("Is_Active")
        .Build();

    private static readonly SqlServerCompiler Compiler = new() { UseLegacyPagination = true };

    [Fact]
    public void WithJsonQuery_ClonesSeedAndPreservesHardPredicates()
    {
        var seed = new Query("dbo.Holdings").Where("Tenant_Id", 7);
        var seedBefore = Compiler.Compile(seed);

        var result = seed.WithJsonQuery(
            """
            {
              "select": ["account_code", "position_date"],
              "filters": [{ "col": "account_code", "op": "eq", "value": "A100" }],
              "order_by": [{ "col": "position_date", "dir": "desc" }],
              "limit": 10
            }
            """,
            Columns);

        var seedAfter = Compiler.Compile(seed);
        var compiled = Compiler.Compile(result);

        Assert.NotSame(seed, result);
        Assert.Equal(seedBefore.Sql, seedAfter.Sql);
        Assert.Equal(seedBefore.NamedBindings, seedAfter.NamedBindings);
        Assert.Contains("[Account_Code]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Position_Date]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Tenant_Id] =", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Account_Code] =", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [Position_Date] DESC", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains(7, BindingValues(compiled));
        Assert.Contains("A100", BindingValues(compiled));
        Assert.Contains(10, BindingValues(compiled));
    }

    [Fact]
    public void EmptyJson_SelectsConfiguredColumnsInDeclarationOrder()
    {
        var compiled = Compiler.Compile(new Query("dbo.Holdings").WithJsonQuery("{}", Columns));

        Assert.Contains(
            "SELECT [Account_Code], [Sector], [Market_Value], [Position_Date], [Is_Active]",
            compiled.Sql,
            StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT *", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void GroupOnlyQuery_ProjectsAndGroupsTheCanonicalColumns()
    {
        var compiled = Compiler.Compile(
            new Query("dbo.Holdings").WithJsonQuery(
                """
                {
                  "group_by": ["sector"],
                  "order_by": [{ "col": "SECTOR" }]
                }
                """,
                Columns));

        Assert.Contains("SELECT [Sector]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY [Sector]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [Sector]", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void AggregateQuery_UsesGeneratedAliasesAsOrderTargets()
    {
        var compiled = Compiler.Compile(
            new Query("dbo.Holdings").WithJsonQuery(
                """
                {
                  "group_by": ["sector"],
                  "aggregates": [
                    { "fn": "sum", "col": "market_value" },
                    { "fn": "count", "col": "account_code" }
                  ],
                  "order_by": [{ "col": "SUM_MARKET_VALUE", "dir": "desc" }]
                }
                """,
                Columns));

        Assert.Contains("[Sector]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("SUM([Market_Value]) AS [sum_Market_Value]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("COUNT([Account_Code]) AS [count_Account_Code]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY [Sector]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [sum_Market_Value] DESC", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Filters_MapToBoundNonRawSqlKataConditions()
    {
        var compiled = Compiler.Compile(
            new Query("dbo.Holdings").WithJsonQuery(
                """
                {
                  "filters": [
                    { "col": "Account_Code", "op": "eq", "value": "A100" },
                    { "col": "Sector", "op": "neq", "value": "Energy" },
                    { "col": "Account_Code", "op": "in", "value": ["A100", "A200"] },
                    { "col": "Sector", "op": "not_in", "value": ["Utilities", "Cash"] },
                    { "col": "Sector", "op": "is_null" },
                    { "col": "Account_Code", "op": "is_not_null" },
                    { "col": "Market_Value", "op": "lt", "value": 1000 },
                    { "col": "Market_Value", "op": "lte", "value": 900 },
                    { "col": "Market_Value", "op": "gt", "value": 10 },
                    { "col": "Market_Value", "op": "gte", "value": 20 },
                    { "col": "Position_Date", "op": "between", "value": ["2025-01-01", "2025-12-31"] },
                    { "col": "Account_Code", "op": "contains", "value": "50%_x\\y[2]" },
                    { "col": "Sector", "op": "like", "value": "Tech%_" },
                    { "col": "Is_Active", "op": "eq", "value": true }
                  ]
                }
                """,
                Columns));

        Assert.Contains("[Account_Code] =", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Sector] !=", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Account_Code] IN", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Sector] NOT IN", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Sector] IS NULL", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Account_Code] IS NOT NULL", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Market_Value] <", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Market_Value] <=", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Market_Value] >", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Market_Value] >=", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Position_Date] BETWEEN", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains(" ESCAPE '\\'", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("A100", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("Tech%_", compiled.Sql, StringComparison.Ordinal);

        var values = BindingValues(compiled);
        Assert.Contains("%50\\%\\_x\\\\y\\[2]%", values);
        Assert.Contains("Tech%_", values);
        Assert.Contains(new DateTime(2025, 1, 1), values);
        Assert.Contains(new DateTime(2025, 12, 31), values);
    }

    [Fact]
    public void RecursiveFilters_PreserveGroupingUnderTrustedSeedScope()
    {
        var query = new Query("dbo.Holdings")
            .Where("Tenant_Id", 7)
            .WithJsonQuery(
                """
                {
                  "filters": [
                    {
                      "or": [
                        { "col": "Sector", "op": "eq", "value": "Energy" },
                        {
                          "and": [
                            { "col": "Account_Code", "op": "contains", "value": "A" },
                            {
                              "or": [
                                { "col": "Market_Value", "op": "gte", "value": 100 },
                                { "col": "Is_Active", "op": "eq", "value": true }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                }
                """,
                Columns);

        var compiled = Compiler.Compile(query);

        Assert.Contains(
            "WHERE [Tenant_Id] = @p0 AND (([Sector] = @p1) OR "
            + "(([Account_Code] like @p2 ESCAPE '\\') AND "
            + "(([Market_Value] >= @p3) OR ([Is_Active] = cast(1 as bit)))))",
            compiled.Sql,
            StringComparison.Ordinal);
        Assert.DoesNotContain("OR [Tenant_Id]", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("Energy", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("%A%", compiled.Sql, StringComparison.Ordinal);

        Assert.Equal(
            [7, "Energy", "%A%", 100m],
            BindingValues(compiled));
    }

    [Fact]
    public void PendingSeedOr_CannotEscapeTrustedScopeAfterClone()
    {
        var seed = new Query("dbo.Holdings")
            .Where("Tenant_Id", 7)
            .Or();

        var query = seed.WithJsonQuery(
            """
            {
              "filters": [{ "col": "Sector", "op": "eq", "value": "Energy" }]
            }
            """,
            Columns);
        var compiled = Compiler.Compile(query);

        Assert.Contains(
            "WHERE [Tenant_Id] = @p0 AND [Sector] = @p1",
            compiled.Sql,
            StringComparison.Ordinal);
        Assert.DoesNotContain("OR [Sector]", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void SeedAcceptsSimpleBoundAndPredicates()
    {
        var seed = new Query("dbo.Holdings")
            .Where("Tenant_Id", "=", 7)
            .Where("Is_Visible", true)
            .WhereNull("Closed_Date")
            .WhereIn("Kind_Id", new[] { 1, 2 })
            .WhereBetween("Start_Date", new DateTime(2025, 1, 1), new DateTime(2025, 12, 31))
            .WhereLike("Scope_Code", "A%", caseSensitive: true);

        var result = seed.WithJsonQuery("{}", Columns);

        Assert.NotNull(result);
    }

    [Fact]
    public void SeedOwnedScopeColumns_CannotBeFilteredByJson()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("Account_Code", QueryCapability.Select | QueryCapability.Sort)
            .Date("Position_Date", QueryCapability.Select | QueryCapability.Sort)
            .Number("Market_Value")
            .Build();
        var seed = new Query("dbo.Holdings")
            .WhereIn("Account_Code", new[] { "A100", "A200" })
            .WhereBetween(
                "Position_Date",
                new DateTime(2025, 1, 1),
                new DateTime(2025, 12, 31));

        var result = seed.WithJsonQuery(
            """{ "select": ["Account_Code", "Position_Date", "Market_Value"] }""",
            columns);
        var compiled = Compiler.Compile(result);

        Assert.Contains("[Account_Code] IN", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[Position_Date] BETWEEN", compiled.Sql, StringComparison.Ordinal);

        var exception = Assert.Throws<JsonQueryException>(
            () => seed.WithJsonQuery(
                """{ "filters": [{ "col": "Account_Code", "op": "eq", "value": "A100" }] }""",
                columns));

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal("filters[0].col", exception.Path);
    }

    [Theory]
    [InlineData("missing_from")]
    [InlineData("raw_from")]
    [InlineData("aliased_from")]
    [InlineData("database_qualified_from")]
    [InlineData("subquery_from")]
    [InlineData("multiple_from")]
    [InlineData("projection")]
    [InlineData("grouping")]
    [InlineData("ordering")]
    [InlineData("limit")]
    [InlineData("join")]
    [InlineData("distinct")]
    [InlineData("query_alias")]
    [InlineData("engine_scope")]
    [InlineData("engine_clause")]
    [InlineData("variables")]
    [InlineData("parent")]
    [InlineData("write_method")]
    [InlineData("raw_where")]
    [InlineData("or_where")]
    [InlineData("not_where")]
    [InlineData("nested_where")]
    [InlineData("column_comparison")]
    [InlineData("unsupported_operator")]
    [InlineData("expression_column")]
    public void UnsafeSeedShape_IsRejected(string shape)
    {
        var seed = InvalidSeed(shape);

        var exception = Assert.Throws<ArgumentException>(() => seed.WithJsonQuery("{}", Columns));

        Assert.Equal("query", exception.ParamName);
    }

    [Fact]
    public void InvalidRequestDoesNotMutateSeed()
    {
        var seed = new Query("dbo.Holdings").Where("Tenant_Id", 7);
        var before = Compiler.Compile(seed);

        Assert.Throws<JsonQueryException>(
            () => seed.WithJsonQuery("""{ "select": ["not_configured"] }""", Columns));

        var after = Compiler.Compile(seed);
        Assert.Equal(before.Sql, after.Sql);
        Assert.Equal(before.NamedBindings, after.NamedBindings);
    }

    [Fact]
    public void NullArguments_AreProgrammerErrors()
    {
        var seed = new Query("dbo.Holdings");

        Assert.Throws<ArgumentNullException>(() => JsonQueryExtensions.WithJsonQuery(null!, "{}", Columns));
        Assert.Throws<ArgumentNullException>(() => seed.WithJsonQuery((string)null!, Columns));
        Assert.Throws<ArgumentNullException>(() => seed.WithJsonQuery("{}", null!));
        Assert.Throws<ArgumentNullException>(() => seed.WithJsonQuery("{}", Columns, null!));
        Assert.Throws<ArgumentNullException>(() => seed.WithJsonQuery((JsonDocument)null!, Columns));
    }

    [Fact]
    public void TwoArgumentOverload_EnforcesDefaultLimits()
    {
        // Pins the 0.2.0 behavior change: WithJsonQuery(json, columns) now applies
        // JsonQueryLimits.Default instead of accepting unbounded structural shape.
        var seed = new Query("dbo.Holdings");

        var exception = Assert.Throws<JsonQueryException>(
            () => seed.WithJsonQuery(OversizedInListJson(), Columns));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal("filters[0].value", exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("101", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("100", exception.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NoneLimits_RestorePriorAcceptance()
    {
        var seed = new Query("dbo.Holdings");

        var query = seed.WithJsonQuery(OversizedInListJson(), Columns, JsonQueryLimits.None);

        var compiled = Compiler.Compile(query);
        Assert.Contains("[Market_Value] IN", compiled.Sql, StringComparison.Ordinal);
    }

    private static string OversizedInListJson() =>
        $$"""
        { "filters": [{ "col": "Market_Value", "op": "in", "value": [{{string.Join(",", Enumerable.Range(0, 101))}}] }] }
        """;

    [Fact]
    public void DatasetCount_WrapsDetailQueryAndDropsIrrelevantOrder()
    {
        var data = new Query("dbo.Holdings").WithJsonQuery(
            """
            {
              "filters": [{ "col": "Account_Code", "op": "eq", "value": "A100" }],
              "order_by": [{ "col": "Position_Date", "dir": "desc" }]
            }
            """,
            Columns);
        var dataBefore = Compiler.Compile(data);

        var count = data.ToDatasetCountQuery();
        var compiled = Compiler.Compile(count);

        Assert.Contains("SELECT COUNT(*) AS [count] FROM (SELECT", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("FROM [dbo].[Holdings]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("WHERE [Account_Code] =", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains(") AS [dataset]", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ORDER BY", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("A100", BindingValues(compiled));
        Assert.Equal(dataBefore.Sql, Compiler.Compile(data).Sql);
        Assert.Equal(dataBefore.NamedBindings, Compiler.Compile(data).NamedBindings);
    }

    [Fact]
    public void DatasetCount_RetainsLimitAndItsDefiningOrder()
    {
        var data = new Query("dbo.Holdings").WithJsonQuery(
            """
            {
              "select": ["Account_Code"],
              "order_by": [{ "col": "Position_Date", "dir": "desc" }],
              "limit": 5
            }
            """,
            Columns);

        var compiled = Compiler.Compile(data.ToDatasetCountQuery());

        Assert.Contains("SELECT TOP (", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [Position_Date] DESC", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains(5, BindingValues(compiled));
    }

    [Fact]
    public void DatasetCount_CountsGroupedOutputRows()
    {
        var data = new Query("dbo.Holdings").WithJsonQuery(
            """
            {
              "group_by": ["Sector"],
              "aggregates": [{ "fn": "sum", "col": "Market_Value" }]
            }
            """,
            Columns);

        var compiled = Compiler.Compile(data.ToDatasetCountQuery());

        Assert.Contains("SUM([Market_Value]) AS [sum_Market_Value]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY [Sector]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains(") AS [dataset]", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void DatasetCount_RejectsNullAndNonSelectQueries()
    {
        Assert.Throws<ArgumentNullException>(() => DatasetCountExtensions.ToDatasetCountQuery(null!));

        var write = new Query("dbo.Holdings") { Method = "delete" };
        var exception = Assert.Throws<ArgumentException>(() => write.ToDatasetCountQuery());
        Assert.Equal("query", exception.ParamName);
    }

    private static object?[] BindingValues(SqlResult result) =>
        result.NamedBindings.Values.Cast<object?>().ToArray();

    private static Query InvalidSeed(string shape)
    {
        var seed = new Query("dbo.Holdings");

        return shape switch
        {
            "missing_from" => new Query(),
            "raw_from" => new Query().FromRaw("dbo.Holdings"),
            "aliased_from" => new Query("dbo.Holdings as h"),
            "database_qualified_from" => new Query("OtherDb.dbo.Holdings"),
            "subquery_from" => new Query().From(new Query("dbo.Holdings").As("h")),
            "multiple_from" => AddSecondFrom(seed),
            "projection" => seed.Select("Account_Code"),
            "grouping" => seed.GroupBy("Account_Code"),
            "ordering" => seed.OrderBy("Account_Code"),
            "limit" => seed.Limit(10),
            "join" => seed.Join("dbo.Other", "Other_Id", "Id"),
            "distinct" => seed.Distinct(),
            "query_alias" => seed.As("h"),
            "engine_scope" => SetEngineScope(seed),
            "engine_clause" => seed.For("sqlserver", query => query.Where("Tenant_Id", 7)),
            "variables" => AddVariable(seed),
            "parent" => SetParent(seed),
            "write_method" => SetMethod(seed, "delete"),
            "raw_where" => seed.WhereRaw("Tenant_Id = ?", 7),
            "or_where" => seed.OrWhere("Tenant_Id", 7),
            "not_where" => seed.WhereNotNull("Closed_Date"),
            "nested_where" => seed.Where(query => query.Where("Tenant_Id", 7)),
            "column_comparison" => seed.WhereColumns("Tenant_Id", "=", "Other_Id"),
            "unsupported_operator" => seed.Where("Tenant_Id", "contains sql", 7),
            "expression_column" => seed.Where("LOWER(Tenant_Id)", "=", 7),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
    }

    private static Query AddSecondFrom(Query query)
    {
        query.Clauses.Add(new FromClause { Component = "from", Table = "dbo.Other" });
        return query;
    }

    private static Query SetEngineScope(Query query)
    {
        query.EngineScope = "sqlserver";
        return query;
    }

    private static Query AddVariable(Query query)
    {
        query.Variables.Add("tenant", 7);
        return query;
    }

    private static Query SetParent(Query query)
    {
        query.Parent = new Query("dbo.Parent");
        return query;
    }

    private static Query SetMethod(Query query, string method)
    {
        query.Method = method;
        return query;
    }
}
