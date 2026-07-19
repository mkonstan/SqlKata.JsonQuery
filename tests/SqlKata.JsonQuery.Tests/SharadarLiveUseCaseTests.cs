using Dapper;
using global::SqlKata;
using global::SqlKata.Compilers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class SharadarLiveUseCaseTests
{
    private static readonly SqlServerCompiler Compiler = new() { UseLegacyPagination = true };

    private static readonly QueryColumns CompanyColumns = QueryColumns.CreateBuilder()
        .Text("ticker", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Aggregate | QueryCapability.Sort)
        .Text("name", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Text("sector_name", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Group | QueryCapability.Sort)
        .Text("industry_name", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Group | QueryCapability.Sort)
        .Text("exchange_name", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Bool("isdelisted", QueryCapability.Filter)
        .Build();

    private static readonly QueryColumns ScopedDailyMetricColumns = QueryColumns.CreateBuilder()
        .Text("ticker", QueryCapability.Select)
        .Date("data_date", QueryCapability.Select | QueryCapability.Sort)
        .Number("marketcap", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Number("price", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Number("volume", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Build();

    private static readonly QueryColumns AggregateDailyMetricColumns = QueryColumns.CreateBuilder()
        .Text("ticker", QueryCapability.Filter | QueryCapability.Group | QueryCapability.Sort)
        .Date("data_date", QueryCapability.Aggregate | QueryCapability.Sort)
        .Number("price", QueryCapability.Aggregate)
        .Number("marketcap", QueryCapability.Aggregate)
        .Build();

    private static readonly QueryColumns SectorAggregateColumns = QueryColumns.CreateBuilder()
        .Text("dimension_code", QueryCapability.Select)
        .Date("data_date", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Text("sector_name", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Number("marketcapusd", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Number("pe", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
        .Build();

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task CompanyLookup_NestedOrReturnsProjectedActiveCompanies()
    {
        var query = new Query("dbo.vCompany").WithJsonQuery(
            """
            {
              "select": ["ticker", "name", "sector_name", "industry_name"],
              "filters": [
                {
                  "or": [
                    { "col": "ticker", "op": "eq", "value": "AAPL" },
                    {
                      "and": [
                        { "col": "ticker", "op": "eq", "value": "MSFT" },
                        { "col": "name", "op": "contains", "value": "Microsoft" }
                      ]
                    }
                  ]
                },
                { "col": "isdelisted", "op": "eq", "value": false }
              ],
              "order_by": [{ "col": "ticker" }]
            }
            """,
            CompanyColumns);

        var rows = await ExecuteAsync(query);

        Assert.Equal(["AAPL", "MSFT"], rows.Select(row => Text(row, "ticker")).ToArray());
        Assert.All(rows, row => Assert.Equal(
            ["industry_name", "name", "sector_name", "ticker"],
            row.Keys.Order(StringComparer.Ordinal).ToArray()));
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task ActiveCompanyUniverse_GroupsAndCountsBySector()
    {
        var query = new Query("dbo.vCompany").WithJsonQuery(
            """
            {
              "filters": [{ "col": "isdelisted", "op": "eq", "value": false }],
              "group_by": ["sector_name"],
              "aggregates": [{ "fn": "count", "col": "ticker" }],
              "order_by": [{ "col": "count_ticker", "dir": "desc" }],
              "limit": 20
            }
            """,
            CompanyColumns);

        var rows = await ExecuteAsync(query);
        var counts = rows.Select(row => Number(row, "count_ticker")).ToArray();

        Assert.True(rows.Count >= 5);
        Assert.All(rows, row => Assert.False(string.IsNullOrWhiteSpace(Text(row, "sector_name"))));
        Assert.All(counts, count => Assert.True(count > 0));
        Assert.Equal(counts.OrderDescending().ToArray(), counts);
        Assert.Equal(rows.Count, await ExecuteScalarAsync<int>(query.ToDatasetCountQuery()));
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task DailyMetrics_TrustedTickerAndDateScopeCannotBeEscapedByCallerOr()
    {
        var start = new DateTime(2020, 1, 1);
        var end = new DateTime(2020, 12, 31);
        var query = new Query("dbo.vDailyMetricsWithTicker")
            .Where("ticker", "AAPL")
            .WhereBetween("data_date", start, end)
            .WithJsonQuery(
                """
                {
                  "select": ["ticker", "data_date", "marketcap", "price", "volume"],
                  "filters": [
                    {
                      "or": [
                        { "col": "marketcap", "op": "gt", "value": 0 },
                        {
                          "and": [
                            { "col": "price", "op": "gt", "value": 0 },
                            { "col": "volume", "op": "gt", "value": 0 }
                          ]
                        }
                      ]
                    }
                  ],
                  "order_by": [{ "col": "data_date", "dir": "desc" }],
                  "limit": 5
                }
                """,
                ScopedDailyMetricColumns);

        var rows = await ExecuteAsync(query);
        var dates = rows.Select(row => Date(row, "data_date")).ToArray();

        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.Equal("AAPL", Text(row, "ticker")));
        Assert.All(dates, date => Assert.InRange(date, start, end));
        Assert.Equal(dates.OrderDescending().ToArray(), dates);
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task DailyMetrics_GroupedComparisonReturnsOneSummaryPerTicker()
    {
        var query = new Query("dbo.vDailyMetricsWithTicker")
            .WhereBetween("data_date", new DateTime(2020, 1, 1), new DateTime(2020, 12, 31))
            .WithJsonQuery(
                """
                {
                  "filters": [{ "col": "ticker", "op": "in", "value": ["AAPL", "MSFT"] }],
                  "group_by": ["ticker"],
                  "aggregates": [
                    { "fn": "count", "col": "data_date" },
                    { "fn": "avg", "col": "price" },
                    { "fn": "max", "col": "marketcap" }
                  ],
                  "order_by": [
                    { "col": "count_data_date", "dir": "desc" },
                    { "col": "ticker" }
                  ]
                }
                """,
                AggregateDailyMetricColumns);

        var rows = await ExecuteAsync(query);

        Assert.Equal(["AAPL", "MSFT"], rows.Select(row => Text(row, "ticker")).Order().ToArray());
        Assert.All(rows, row => Assert.True(Number(row, "count_data_date") >= 250));
        Assert.All(rows, row => Assert.True(Number(row, "avg_price") > 0));
        Assert.All(rows, row => Assert.True(Number(row, "max_marketcap") > 0));
    }

    [SharadarLiveFact]
    [Trait("Category", "LiveDb")]
    public async Task SectorAggregate_ReturnsBoundedMonthlyTechnologySeries()
    {
        var start = new DateTime(2019, 1, 1);
        var end = new DateTime(2020, 12, 31);
        var query = new Query("dbo.vSectorAggregate")
            .Where("dimension_code", "MRT")
            .WithJsonQuery(
                """
                {
                  "select": ["data_date", "sector_name", "marketcapusd", "pe"],
                  "filters": [
                    { "col": "data_date", "op": "between", "value": ["2019-01-01", "2020-12-31"] },
                    { "col": "sector_name", "op": "eq", "value": "Technology" },
                    {
                      "or": [
                        { "col": "marketcapusd", "op": "gt", "value": 0 },
                        { "col": "pe", "op": "is_not_null" }
                      ]
                    }
                  ],
                  "order_by": [{ "col": "data_date" }]
                }
                """,
                SectorAggregateColumns);

        var rows = await ExecuteAsync(query);
        var dates = rows.Select(row => Date(row, "data_date")).ToArray();

        Assert.InRange(rows.Count, 20, 24);
        Assert.All(rows, row => Assert.Equal("Technology", Text(row, "sector_name")));
        Assert.All(dates, date => Assert.InRange(date, start, end));
        Assert.Equal(dates.Order().ToArray(), dates);
        Assert.Equal(dates.Length, dates.Select(date => (date.Year, date.Month)).Distinct().Count());
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(Query query)
    {
        var compiled = Compiler.Compile(query);
        await using var connection = await OpenConnectionAsync();
        var rows = await connection.QueryAsync(compiled.Sql, compiled.NamedBindings);
        return rows.Cast<IReadOnlyDictionary<string, object?>>().ToArray();
    }

    private static async Task<T> ExecuteScalarAsync<T>(Query query)
    {
        var compiled = Compiler.Compile(query);
        await using var connection = await OpenConnectionAsync();
        var value = await connection.ExecuteScalarAsync<T>(compiled.Sql, compiled.NamedBindings);
        return value ?? throw new InvalidOperationException("The live scalar query returned null.");
    }

    private static async Task<SqlConnection> OpenConnectionAsync()
    {
        var connectionString = SharadarLiveFactAttribute.ConnectionString;
        Assert.NotNull(connectionString);

        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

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
