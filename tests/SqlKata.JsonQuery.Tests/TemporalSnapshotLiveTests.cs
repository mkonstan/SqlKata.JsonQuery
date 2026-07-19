using Dapper;
using global::SqlKata;
using global::SqlKata.Compilers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class TemporalSnapshotLiveTests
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

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task AsOfWeekend_ResolvesAndReturnsOneCompleteTop50Snapshot()
    {
        var asOf = new DateTime(2020, 7, 5);
        await using var connection = await OpenConnectionAsync();

        var effectiveDate = await ExecuteScalarAsync<DateTime>(
            connection,
            new Query("dbo.vDailyMetricsWithTicker")
                .Where("data_date", "<=", asOf)
                .AsMax("data_date"));

        var query = new Query("dbo.vTop50MarketCap")
            .Where("data_date", effectiveDate)
            .WithJsonQuery(
                """
                {
                  "select": ["ticker", "data_date", "marketcap", "price", "marketcap_rank"],
                  "order_by": [{ "col": "marketcap_rank" }]
                }
                """,
                SnapshotColumns);
        var rows = await ExecuteAsync(connection, query);

        Assert.Equal(new DateTime(2020, 7, 2), effectiveDate);
        Assert.Equal(50, rows.Count);
        Assert.All(rows, row => Assert.Equal(effectiveDate, Date(row, "data_date")));
        Assert.Equal(Enumerable.Range(1, 50).Select(value => (decimal)value), rows.Select(Rank));
        Assert.Equal(50, rows.Select(row => Text(row, "ticker")).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            rows.Select(row => Number(row, "marketcap")).OrderDescending(),
            rows.Select(row => Number(row, "marketcap")));
        Assert.Equal(50, await ExecuteScalarAsync<int>(connection, query.ToDatasetCountQuery()));
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task ExactTradingDate_DoesNotSnapBackward()
    {
        var asOf = new DateTime(2020, 7, 1);
        await using var connection = await OpenConnectionAsync();

        var effectiveDate = await ExecuteScalarAsync<DateTime>(
            connection,
            new Query("dbo.vDailyMetricsWithTicker")
                .Where("data_date", "<=", asOf)
                .AsMax("data_date"));

        Assert.Equal(asOf, effectiveDate);
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task AsOfBeforeAvailableHistory_ReturnsNoEffectiveDate()
    {
        await using var connection = await OpenConnectionAsync();

        var effectiveDate = await ExecuteNullableScalarAsync<DateTime>(
            connection,
            new Query("dbo.vDailyMetricsWithTicker")
                .Where("data_date", "<=", new DateTime(1900, 1, 1))
                .AsMax("data_date"));

        Assert.Null(effectiveDate);
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task Between_ReturnsFiftyRowsForEveryTradingDate()
    {
        var start = new DateTime(2020, 6, 29);
        var end = new DateTime(2020, 7, 6);
        await using var connection = await OpenConnectionAsync();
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

        var rows = await ExecuteAsync(connection, query);
        var dateGroups = rows.GroupBy(row => Date(row, "data_date")).ToArray();

        Assert.Equal(5, dateGroups.Length);
        Assert.Equal(250, rows.Count);
        Assert.All(dateGroups, group =>
        {
            Assert.InRange(group.Key, start, end);
            Assert.Equal(50, group.Count());
            Assert.Equal(Enumerable.Range(1, 50).Select(value => (decimal)value), group.Select(Rank));
        });
        Assert.Equal(250, await ExecuteScalarAsync<int>(connection, query.ToDatasetCountQuery()));
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task CallerOrFilter_RemainsInsideTheResolvedSnapshot()
    {
        var effectiveDate = new DateTime(2020, 7, 2);
        await using var connection = await OpenConnectionAsync();
        var query = new Query("dbo.vTop50MarketCap")
            .Where("data_date", effectiveDate)
            .WithJsonQuery(
                """
                {
                  "select": ["ticker", "data_date", "marketcap", "marketcap_rank"],
                  "filters": [
                    {
                      "or": [
                        { "col": "ticker", "op": "in", "value": ["AAPL", "MSFT"] },
                        { "col": "marketcap_rank", "op": "between", "value": [3, 5] }
                      ]
                    }
                  ],
                  "order_by": [{ "col": "marketcap_rank" }]
                }
                """,
                SnapshotColumns);

        var rows = await ExecuteAsync(connection, query);

        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.Equal(effectiveDate, Date(row, "data_date")));
        Assert.Equal([1m, 2m, 3m, 4m, 5m], rows.Select(Rank));
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
        SqlConnection connection,
        Query query)
    {
        var compiled = Compiler.Compile(query);
        var rows = await connection.QueryAsync(compiled.Sql, compiled.NamedBindings);
        return rows.Cast<IReadOnlyDictionary<string, object?>>().ToArray();
    }

    private static async Task<T> ExecuteScalarAsync<T>(SqlConnection connection, Query query)
    {
        var compiled = Compiler.Compile(query);
        var value = await connection.ExecuteScalarAsync<T>(compiled.Sql, compiled.NamedBindings);
        return value ?? throw new InvalidOperationException("The live scalar query returned null.");
    }

    private static async Task<T?> ExecuteNullableScalarAsync<T>(SqlConnection connection, Query query)
        where T : struct
    {
        var compiled = Compiler.Compile(query);
        return await connection.ExecuteScalarAsync<T?>(compiled.Sql, compiled.NamedBindings);
    }

    private static async Task<SqlConnection> OpenConnectionAsync()
    {
        var connectionString = SharadarLiveFactAttribute.ConnectionString;
        Assert.NotNull(connectionString);

        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static decimal Rank(IReadOnlyDictionary<string, object?> row) =>
        Number(row, "marketcap_rank");

    private static string Text(IReadOnlyDictionary<string, object?> row, string column) =>
        Convert.ToString(Value(row, column), System.Globalization.CultureInfo.InvariantCulture)!;

    private static decimal Number(IReadOnlyDictionary<string, object?> row, string column) =>
        Convert.ToDecimal(Value(row, column), System.Globalization.CultureInfo.InvariantCulture);

    private static DateTime Date(IReadOnlyDictionary<string, object?> row, string column) =>
        Convert.ToDateTime(Value(row, column), System.Globalization.CultureInfo.InvariantCulture);

    private static object Value(IReadOnlyDictionary<string, object?> row, string column)
    {
        Assert.True(row.TryGetValue(column, out var value), $"Expected result column '{column}'.");
        return Assert.IsAssignableFrom<object>(value);
    }
}
