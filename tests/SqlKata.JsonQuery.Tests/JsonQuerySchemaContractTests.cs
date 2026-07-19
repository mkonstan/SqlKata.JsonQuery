using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQuerySchemaContractTests
{
    private static readonly JsonObject Schema = LoadSchema();

    [Fact]
    public void Schema_IsDraft202012_AndRejectsUnknownProperties()
    {
        Assert.Equal(
            "https://json-schema.org/draft/2020-12/schema",
            Schema["$schema"]!.GetValue<string>());
        Assert.False(Schema["additionalProperties"]!.GetValue<bool>());

        var definitions = Schema["$defs"]!.AsObject();
        foreach (var definitionName in new[] { "filter", "and_group", "or_group", "aggregate", "order" })
        {
            Assert.False(definitions[definitionName]!["additionalProperties"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void SchemaPropertyNames_MatchDtoWireNames()
    {
        Assert.Equal(
            JsonNames<JsonQueryWireRequestDto>(),
            PropertyNames(Schema["properties"]!.AsObject()));

        var definitions = Schema["$defs"]!.AsObject();
        Assert.Equal(
            JsonNames<JsonQueryFilterDto>(),
            PropertyNames(definitions["filter"]!["properties"]!.AsObject()));
        Assert.Equal(
            JsonNames<JsonQueryAggregateDto>(),
            PropertyNames(definitions["aggregate"]!["properties"]!.AsObject()));
        Assert.Equal(
            JsonNames<JsonQueryOrderDto>(),
            PropertyNames(definitions["order"]!["properties"]!.AsObject()));
    }

    [Fact]
    public void SchemaFilterNode_IsAStrictRecursiveAndOrUnion()
    {
        var definitions = Schema["$defs"]!.AsObject();
        Assert.Equal(
            ["#/$defs/filter", "#/$defs/and_group", "#/$defs/or_group"],
            definitions["filter_node"]!["oneOf"]!.AsArray()
                .Select(node => node!["$ref"]!.GetValue<string>())
                .ToArray());

        Assert.Equal(
            "#/$defs/filter_node",
            Schema["properties"]!["filters"]!["items"]!["$ref"]!.GetValue<string>());

        foreach (var token in new[] { "and", "or" })
        {
            var group = definitions[$"{token}_group"]!.AsObject();
            Assert.Equal([token], RequiredNames(group));
            Assert.Equal([token], PropertyNames(group["properties"]!.AsObject()));

            var items = group["properties"]![token]!;
            Assert.Equal("array", items["type"]!.GetValue<string>());
            Assert.Equal(1, items["minItems"]!.GetValue<int>());
            Assert.Equal("#/$defs/filter_node", items["items"]!["$ref"]!.GetValue<string>());
        }
    }

    [Fact]
    public void SchemaRequiredMembers_MatchDtoRequiredMembers()
    {
        var definitions = Schema["$defs"]!.AsObject();

        Assert.Equal(
            RequiredJsonNames<JsonQueryFilterDto>(),
            RequiredNames(definitions["filter"]!.AsObject()));
        Assert.Equal(
            RequiredJsonNames<JsonQueryAggregateDto>(),
            RequiredNames(definitions["aggregate"]!.AsObject()));
        Assert.Equal(
            RequiredJsonNames<JsonQueryOrderDto>(),
            RequiredNames(definitions["order"]!.AsObject()));
    }

    [Fact]
    public void SchemaVocabulary_MatchesTheRuntimeVocabulary()
    {
        var definitions = Schema["$defs"]!.AsObject();

        Assert.Equal(
            JsonQueryVocabulary.Operators,
            EnumValues(definitions["filter"]!["properties"]!["op"]!));
        Assert.Equal(
            JsonQueryVocabulary.AggregateFunctions,
            EnumValues(definitions["aggregate"]!["properties"]!["fn"]!));
        Assert.Equal(
            JsonQueryVocabulary.SortDirections,
            EnumValues(definitions["order"]!["properties"]!["dir"]!));
    }

    [Fact]
    public void SchemaLimit_MatchesDtoRange()
    {
        var limit = Schema["properties"]!["limit"]!;

        Assert.Equal(1, limit["minimum"]!.GetValue<int>());
        Assert.Equal(int.MaxValue, limit["maximum"]!.GetValue<int>());
    }

    private static JsonObject LoadSchema()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Schema", "json-query.schema.json");
        return JsonNode.Parse(File.ReadAllText(path))?.AsObject()
            ?? throw new InvalidOperationException("JSON query schema is empty.");
    }

    private static string[] JsonNames<T>() =>
        typeof(T).GetProperties()
            .Select(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name))
            .Order()
            .ToArray();

    private static string[] RequiredJsonNames<T>() =>
        typeof(T).GetProperties()
            .Where(property => property.GetCustomAttribute<RequiredMemberAttribute>() is not null)
            .Select(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name))
            .Order()
            .ToArray();

    private static string[] PropertyNames(JsonObject properties) =>
        properties.Select(property => property.Key).Order().ToArray();

    private static string[] RequiredNames(JsonObject definition) =>
        definition["required"]?.AsArray().Select(value => value!.GetValue<string>()).Order().ToArray() ?? [];

    private static string[] EnumValues(JsonNode node) =>
        node["enum"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray();
}
