using Dapper;
using global::SqlKata;
using global::SqlKata.Compilers;
using Microsoft.Data.SqlClient;
using System.Text.Json;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

/// <summary>
/// Test-only execution proof against a real SQL Server named by SQLKATA_JSONQUERY_LIVE_CONNECTION.
/// It reads SQL Server metadata without modifying the database. The production library remains
/// construction-only and has no Dapper or SQL Server client dependency.
/// </summary>
public sealed class LiveJsonQueryIntegrationTests
{
    [LiveSqlServerFact]
    [Trait("Category", "LiveDb")]
    public async Task Live_RecursiveQueryAndNamedBindings_RoundTripThroughDapper()
    {
        var connectionString = LiveSqlServerFactAttribute.ConnectionString;
        Assert.NotNull(connectionString);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var databaseName = await connection.ExecuteScalarAsync<string>("SELECT DB_NAME();");
        var databaseId = await connection.ExecuteScalarAsync<int>("SELECT DB_ID();");
        Assert.False(string.IsNullOrWhiteSpace(databaseName));
        Assert.True(databaseId > 0);

        var columns = QueryColumns.CreateBuilder()
            .Number("database_id", QueryCapability.Filter)
            .Text("name", QueryCapability.Select | QueryCapability.Filter | QueryCapability.Sort)
            .Build();
        var json = JsonSerializer.Serialize(new
        {
            select = new[] { "name" },
            filters = new object[]
            {
                new
                {
                    or = new object[]
                    {
                        new { col = "database_id", op = "gt", value = 0 },
                        new
                        {
                            and = new object[]
                            {
                                new { col = "name", op = "eq", value = "__not_a_database__" },
                                new
                                {
                                    or = new object[]
                                    {
                                        new { col = "name", op = "eq", value = databaseName },
                                        new { col = "name", op = "eq", value = "__still_not_a_database__" },
                                    },
                                },
                            },
                        },
                    },
                },
            },
            order_by = new[] { new { col = "name" } },
        });
        var query = new Query("sys.databases")
            .Where("database_id", databaseId)
            .WithJsonQuery(json, columns);
        var compiled = new SqlServerCompiler { UseLegacyPagination = true }.Compile(query);
        var countCompiled = new SqlServerCompiler { UseLegacyPagination = true }
            .Compile(query.ToDatasetCountQuery());

        var names = (await connection.QueryAsync<string>(compiled.Sql, compiled.NamedBindings)).ToList();
        var datasetCount = await connection.ExecuteScalarAsync<int>(
            countCompiled.Sql,
            countCompiled.NamedBindings);

        Assert.Equal(databaseName, Assert.Single(names));
        Assert.Equal(1, datasetCount);
    }

    [LiveSqlServerFact]
    [Trait("Category", "LiveDb")]
    public async Task Contains_EscapesSqlServerBracketWildcardAsLiteralText()
    {
        var connectionString = LiveSqlServerFactAttribute.ConnectionString;
        Assert.NotNull(connectionString);

        var columns = QueryColumns.CreateBuilder()
            .Text("name")
            .Build();
        var query = new Query("sys.databases").WithJsonQuery(
            """
            {
              "filters": [{ "col": "name", "op": "contains", "value": "log[2]" }]
            }
            """,
            columns);
        var compiled = new SqlServerCompiler { UseLegacyPagination = true }.Compile(query);
        var pattern = Assert.IsType<string>(Assert.Single(compiled.NamedBindings).Value);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var literalMatch = await connection.ExecuteScalarAsync<int>(
            "SELECT CASE WHEN @candidate LIKE @pattern ESCAPE '\\' THEN 1 ELSE 0 END;",
            new { candidate = "log[2]", pattern });
        var falsePositive = await connection.ExecuteScalarAsync<int>(
            "SELECT CASE WHEN @candidate LIKE @pattern ESCAPE '\\' THEN 1 ELSE 0 END;",
            new { candidate = "log2", pattern });

        Assert.Equal("%log\\[2]%", pattern);
        Assert.Equal(1, literalMatch);
        Assert.Equal(0, falsePositive);
    }
}
