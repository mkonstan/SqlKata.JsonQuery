using System.Text.Json;
using global::SqlKata;
using global::SqlKata.Compilers;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

/// <summary>
/// Pins the <see cref="JsonElement"/>/<see cref="JsonDocument"/> entry path. Element input
/// bypasses System.Text.Json's parse-depth guard, so the library's own document-depth cap and
/// the MaxFilterDepth ceiling are the recursion boundary here — the deep-hostile-element pins
/// are load-bearing safety tests, not conveniences.
/// </summary>
public sealed class JsonQueryElementInputTests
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
    public void DeepHostileElement_UnderNoneLimits_IsRejectedCleanlyWithoutOverflow()
    {
        // 300 nested arrays cannot be parsed from a string (STJ MaxDepth 64), but a caller
        // may hand over an element parsed with a raised MaxDepth. The duplicate scan's hard
        // 64-level document cap must reject it as InvalidJson at $ — exact parity with the
        // string path's parser guard — instead of recursing to a stack overflow.
        var json = "{\"filters\":" + new string('[', 300) + new string(']', 300) + "}";
        using var document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { MaxDepth = 512 });

        var exception = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(
                document.RootElement,
                Columns,
                JsonQueryLimits.None));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
        Assert.Null(exception.Detail);
    }

    [Fact]
    public void ThirtyOneGroupElement_UnderNoneLimits_HitsTheMaxFilterDepthCeiling()
    {
        // Companion pin: 31 nested groups with an empty innermost items array stay within the
        // 64-level document envelope, so the scan passes and MaxFilterDepth's hard 30 ceiling
        // is the live boundary — proving depth enforcement does not depend on STJ's parser.
        var json = "{\"filters\":["
            + string.Concat(Enumerable.Repeat("{\"or\":[", 31))
            + string.Concat(Enumerable.Repeat("]}", 31))
            + "]}";
        using var document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { MaxDepth = 128 });

        var exception = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(
                document.RootElement,
                Columns,
                JsonQueryLimits.None));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, exception.Code);
        Assert.Equal(
            "filters[0]" + string.Concat(Enumerable.Repeat(".or[0]", 30)) + ".or",
            exception.Path);
        Assert.NotNull(exception.Detail);
        Assert.Contains("31", exception.Detail, StringComparison.Ordinal);
        Assert.Contains("30", exception.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ \"select\": [\"a\"], \"select\": [\"b\"] }")]
    [InlineData("{ \"filters\": [{ \"col\": \"x\", \"col\": \"y\", \"op\": \"eq\", \"value\": 1 }] }")]
    public void DuplicateProperty_ReportsTheExactSamePathAsTheStringPath(string json)
    {
        var stringException = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(json, Columns));

        using var document = JsonDocument.Parse(json);
        var elementException = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(document.RootElement, Columns));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, elementException.Code);
        Assert.Equal(stringException.Code, elementException.Code);
        Assert.Equal(stringException.Path, elementException.Path);
    }

    [Fact]
    public void DocumentOverload_DelegatesToTheElementPathAndNeverDisposes()
    {
        var json = """
            {
              "select": ["account_code"],
              "filters": [{ "col": "sector", "op": "eq", "value": "Energy" }],
              "limit": 5
            }
            """;
        using var document = JsonDocument.Parse(json);

        var fromDocument = new Query("dbo.Holdings").WithJsonQuery(document, Columns);
        var fromElement = new Query("dbo.Holdings").WithJsonQuery(document.RootElement, Columns);

        Assert.Equal(
            Compiler.Compile(fromElement).Sql,
            Compiler.Compile(fromDocument).Sql);

        // The caller's document must remain usable: GetRawText would throw
        // ObjectDisposedException if the library had disposed it.
        Assert.NotEmpty(document.RootElement.GetRawText());
    }

    [Fact]
    public void MaxJsonLength_DoesNotApplyToElementInput()
    {
        var json = """{ "filters": [{ "col": "sector", "op": "eq", "value": "Energy" }] }""";
        var limits = new JsonQueryLimits { MaxJsonLength = 1 };

        // The same limits reject the same payload on the string path, proving the
        // element-path acceptance is the documented inapplicability, not a dead knob.
        var stringException = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(json, Columns, limits));
        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, stringException.Code);

        using var document = JsonDocument.Parse(json);
        var query = new Query("dbo.Holdings").WithJsonQuery(document.RootElement, Columns, limits);

        Assert.Contains("[Sector] =", Compiler.Compile(query).Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultElement_IsRejectedAtTheRoot()
    {
        var exception = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(default(JsonElement), Columns));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("null")]
    public void NonObjectRootElement_IsRejectedAtTheRoot(string json)
    {
        using var document = JsonDocument.Parse(json);

        var exception = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(document.RootElement, Columns));

        Assert.Equal(JsonQueryErrorCode.InvalidJson, exception.Code);
        Assert.Equal("$", exception.Path);
    }

    [Fact]
    public void StringAndElementPaths_ProduceIdenticalAcceptedQueries()
    {
        var json = """
            {
              "select": ["account_code", "position_date"],
              "filters": [
                { "col": "market_value", "op": "gte", "value": 100 },
                {
                  "or": [
                    { "col": "sector", "op": "eq", "value": "Energy" },
                    { "col": "is_active", "op": "eq", "value": true }
                  ]
                }
              ],
              "order_by": [{ "col": "position_date", "dir": "desc" }],
              "limit": 25
            }
            """;

        var fromString = Compiler.Compile(
            new Query("dbo.Holdings").WithJsonQuery(json, Columns));
        using var document = JsonDocument.Parse(json);
        var fromElement = Compiler.Compile(
            new Query("dbo.Holdings").WithJsonQuery(document.RootElement, Columns));

        Assert.Equal(fromString.Sql, fromElement.Sql);
        Assert.Equal(fromString.NamedBindings, fromElement.NamedBindings);
    }

    [Fact]
    public void StringAndElementPaths_ProduceIdenticalStructuralRejects()
    {
        var json = $$"""
            { "filters": [{ "col": "Market_Value", "op": "in", "value": [{{string.Join(",", Enumerable.Range(0, 101))}}] }] }
            """;

        var stringException = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(json, Columns));
        using var document = JsonDocument.Parse(json);
        var elementException = Assert.Throws<JsonQueryException>(
            () => new Query("dbo.Holdings").WithJsonQuery(document.RootElement, Columns));

        Assert.Equal(JsonQueryErrorCode.StructuralLimitExceeded, elementException.Code);
        Assert.Equal(stringException.Code, elementException.Code);
        Assert.Equal(stringException.Path, elementException.Path);
        Assert.Equal(stringException.Detail, elementException.Detail);
        Assert.NotNull(elementException.Detail);
        Assert.Contains("101", elementException.Detail, StringComparison.Ordinal);
        Assert.Contains("100", elementException.Detail, StringComparison.Ordinal);
    }
}
