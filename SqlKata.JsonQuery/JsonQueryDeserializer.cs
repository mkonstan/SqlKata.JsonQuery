using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlKata.JsonQuery;

internal static class JsonQueryDeserializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static JsonQueryRequestDto Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        if (string.IsNullOrWhiteSpace(json))
        {
            throw InvalidJson();
        }

        JsonQueryWireRequestDto request;
        try
        {
            using var document = JsonDocument.Parse(json);
            RejectDuplicateProperties(document.RootElement, string.Empty);

            request = JsonSerializer.Deserialize<JsonQueryWireRequestDto>(document, Options)
                ?? throw InvalidJson();
        }
        catch (JsonException)
        {
            throw InvalidJson();
        }

        return ParseRequest(request);
    }

    private static JsonQueryRequestDto ParseRequest(JsonQueryWireRequestDto request)
    {
        RequireList(request.Select, "select");
        RequireList(request.GroupBy, "group_by");

        if (request.Filters is null)
        {
            throw InvalidStructure("filters");
        }

        var filters = request.Filters
            .Select((filter, index) => ParseFilterNode(filter, $"filters[{index}]"))
            .ToArray();

        if (request.Aggregates is null)
        {
            throw InvalidStructure("aggregates");
        }

        for (var i = 0; i < request.Aggregates.Count; i++)
        {
            var aggregate = request.Aggregates[i];
            if (aggregate is null)
            {
                throw InvalidStructure($"aggregates[{i}]");
            }

            RequireString(aggregate.Fn, $"aggregates[{i}].fn");
            RequireString(aggregate.Col, $"aggregates[{i}].col");
        }

        if (request.OrderBy is null)
        {
            throw InvalidStructure("order_by");
        }

        for (var i = 0; i < request.OrderBy.Count; i++)
        {
            var order = request.OrderBy[i];
            if (order is null)
            {
                throw InvalidStructure($"order_by[{i}]");
            }

            RequireString(order.Col, $"order_by[{i}].col");
            RequireString(order.Dir, $"order_by[{i}].dir");
        }

        return new JsonQueryRequestDto(
            request.Select,
            filters,
            request.GroupBy,
            request.Aggregates,
            request.OrderBy,
            request.Limit);
    }

    private static JsonQueryFilterNodeDto ParseFilterNode(JsonElement element, string path)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw InvalidStructure(path);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw InvalidJson(path);
        }

        var hasAnd = element.TryGetProperty("and", out var andItems);
        var hasOr = element.TryGetProperty("or", out var orItems);
        if (hasAnd || hasOr)
        {
            if (hasAnd == hasOr)
            {
                throw InvalidJson(path);
            }

            var op = hasAnd ? JsonLogicalOperator.And : JsonLogicalOperator.Or;
            var token = hasAnd ? "and" : "or";
            var itemsElement = hasAnd ? andItems : orItems;
            var itemsPath = $"{path}.{token}";

            foreach (var property in element.EnumerateObject())
            {
                if (property.Name != token)
                {
                    throw InvalidJson($"{path}.{property.Name}");
                }
            }

            if (itemsElement.ValueKind != JsonValueKind.Array || itemsElement.GetArrayLength() == 0)
            {
                throw InvalidStructure(itemsPath);
            }

            var items = itemsElement
                .EnumerateArray()
                .Select((item, index) => ParseFilterNode(item, $"{itemsPath}[{index}]"))
                .ToArray();

            return new JsonQueryLogicalFilterDto(op, items);
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name is not "col" and not "op" and not "value")
            {
                throw InvalidJson($"{path}.{property.Name}");
            }
        }

        if (!element.TryGetProperty("col", out var col))
        {
            throw InvalidJson($"{path}.col");
        }

        if (!element.TryGetProperty("op", out var filterOp))
        {
            throw InvalidJson($"{path}.op");
        }

        var colValue = RequireString(col, $"{path}.col");
        var opValue = RequireString(filterOp, $"{path}.op");
        var value = element.TryGetProperty("value", out var suppliedValue)
            ? suppliedValue
            : default;

        RequireValueShape(value, $"{path}.value");
        return new JsonQueryFilterDto
        {
            Col = colValue,
            Op = opValue,
            Value = value,
        };
    }

    private static void RequireList(IReadOnlyList<string>? values, string path)
    {
        if (values is null)
        {
            throw InvalidStructure(path);
        }

        for (var i = 0; i < values.Count; i++)
        {
            RequireString(values[i], $"{path}[{i}]");
        }
    }

    private static void RequireString(string? value, string path)
    {
        if (value is null)
        {
            throw InvalidStructure(path);
        }
    }

    private static string RequireString(JsonElement value, string path)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            throw InvalidStructure(path);
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw InvalidJson(path);
        }

        return value.GetString()!;
    }

    private static void RejectDuplicateProperties(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                var propertyPath = string.IsNullOrEmpty(path)
                    ? property.Name
                    : $"{path}.{property.Name}";
                if (!names.Add(property.Name))
                {
                    throw InvalidJson(propertyPath);
                }

                RejectDuplicateProperties(property.Value, propertyPath);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            RejectDuplicateProperties(item, $"{path}[{index}]");
            index++;
        }
    }

    private static void RequireValueShape(JsonElement value, string path)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                if (!IsScalar(item.ValueKind))
                {
                    throw InvalidStructure($"{path}[{index}]");
                }

                index++;
            }

            return;
        }

        if (!IsScalar(value.ValueKind))
        {
            throw InvalidStructure(path);
        }
    }

    private static bool IsScalar(JsonValueKind kind) =>
        kind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;

    private static JsonQueryException InvalidJson(string path = "$") =>
        new(JsonQueryErrorCode.InvalidJson, path);

    private static JsonQueryException InvalidStructure(string path) =>
        new(JsonQueryErrorCode.InvalidStructure, path);
}
