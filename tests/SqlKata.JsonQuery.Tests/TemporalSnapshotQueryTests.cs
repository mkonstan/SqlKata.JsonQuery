using global::SqlKata;
using global::SqlKata.Compilers;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class TemporalSnapshotQueryTests
{
    private static readonly SqlServerCompiler Compiler = new() { UseLegacyPagination = true };

    private static readonly QueryColumns SnapshotColumns = QueryColumns.CreateBuilder()
        .Text("ticker", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Date("data_date", QueryCapability.Select | QueryCapability.Sort)
        .Number("marketcap", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Number("price", QueryCapability.Select)
        .Number("volume", QueryCapability.Select)
        .Number("marketcap_rank", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Build();

    [Fact]
    public void AsOfResolver_IsASeparateBackendScopedMaxQuery()
    {
        var asOf = new DateTime(2020, 7, 5);
        var resolver = new Query("dbo.vDailyMetricsWithTicker")
            .Where("data_date", "<=", asOf)
            .AsMax("data_date");

        var compiled = Compiler.Compile(resolver);

        Assert.Contains("SELECT MAX([data_date])", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("FROM [dbo].[vDailyMetricsWithTicker]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("WHERE [data_date] <=", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP", compiled.Sql, StringComparison.Ordinal);
        Assert.Equal([asOf], BindingValues(compiled));
    }

    [Fact]
    public void ResolvedSnapshot_UsesExactDateBeforeJsonAndCountsTheCompleteResult()
    {
        var effectiveDate = new DateTime(2020, 7, 2);
        var query = new Query("dbo.vTop50MarketCap")
            .Where("data_date", effectiveDate)
            .WithJsonQuery(
                """
                {
                  "select": ["ticker", "data_date", "marketcap", "marketcap_rank"],
                  "filters": [{ "col": "marketcap", "op": "gt", "value": 0 }],
                  "order_by": [{ "col": "marketcap_rank" }]
                }
                """,
                SnapshotColumns);

        var detail = Compiler.Compile(query);
        var count = Compiler.Compile(query.ToDatasetCountQuery());

        Assert.Contains("WHERE [data_date] =", detail.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("[data_date] <=", detail.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP", detail.Sql, StringComparison.Ordinal);
        Assert.Contains("[marketcap] >", detail.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [marketcap_rank]", detail.Sql, StringComparison.Ordinal);
        Assert.Contains(effectiveDate, BindingValues(detail));

        Assert.Contains("SELECT COUNT(*) AS [count] FROM (SELECT", count.Sql, StringComparison.Ordinal);
        Assert.Contains("WHERE [data_date] =", count.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ORDER BY", count.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP", count.Sql, StringComparison.Ordinal);
        Assert.Contains(effectiveDate, BindingValues(count));
    }

    [Fact]
    public void SnapshotDate_CannotBeOverriddenByCallerJson()
    {
        var seed = new Query("dbo.vTop50MarketCap")
            .Where("data_date", new DateTime(2020, 7, 2));

        var exception = Assert.Throws<JsonQueryException>(
            () => seed.WithJsonQuery(
                """
                {
                  "filters": [
                    { "col": "data_date", "op": "lte", "value": "2020-07-05" }
                  ]
                }
                """,
                SnapshotColumns));

        Assert.Equal(JsonQueryErrorCode.ColumnOperationNotAllowed, exception.Code);
        Assert.Equal("filters[0].col", exception.Path);
    }

    [Fact]
    public void BetweenQuery_UsesTrustedInclusiveRangeWithoutAnImplicitLimit()
    {
        var start = new DateTime(2020, 6, 29);
        var end = new DateTime(2020, 7, 6);
        var query = new Query("dbo.vTop50MarketCap")
            .WhereBetween("data_date", start, end)
            .WithJsonQuery(
                """
                {
                  "select": ["ticker", "data_date", "marketcap", "marketcap_rank"],
                  "order_by": [
                    { "col": "data_date" },
                    { "col": "marketcap_rank" }
                  ]
                }
                """,
                SnapshotColumns);

        var compiled = Compiler.Compile(query);

        Assert.Contains("WHERE [data_date] BETWEEN", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [data_date], [marketcap_rank]", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains(start, BindingValues(compiled));
        Assert.Contains(end, BindingValues(compiled));
    }

    [Fact]
    public void ScalarSubquerySnapshotSeed_IsRejectedInFavorOfResolvedValue()
    {
        var asOf = new DateTime(2020, 7, 5);
        var resolver = new Query("dbo.vDailyMetricsWithTicker")
            .Where("data_date", "<=", asOf)
            .AsMax("data_date");
        var seed = new Query("dbo.vTop50MarketCap")
            .Where("data_date", "=", resolver);

        var exception = Assert.Throws<ArgumentException>(
            () => seed.WithJsonQuery("{}", SnapshotColumns));

        Assert.Equal("query", exception.ParamName);
    }

    private static object?[] BindingValues(SqlResult result) =>
        result.NamedBindings.Values.Cast<object?>().ToArray();
}
