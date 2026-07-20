using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlKata.JsonQuery;

internal static class JsonQueryDeserializer
{
    // Hard cap for the duplicate-property scan's recursion, mirroring System.Text.Json's
    // default parse MaxDepth of 64. The string path is bounded by that parse guard, but a
    // caller-supplied JsonElement may have been parsed with a raised MaxDepth — and the scan
    // runs before ParseFilterNode and walks every subtree, so it is the element path's real
    // stack-overflow vector. Exceeding the cap reports InvalidJson at $, byte-for-byte parity
    // with what the string path does when the parser's own guard fires. Not configurable.
    private const int MaxDocumentDepth = 64;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static JsonQueryRequestDto Deserialize(string json) =>
        Deserialize(json, JsonQueryLimits.Default);

    internal static JsonQueryRequestDto Deserialize(string json, JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(limits);

        if (string.IsNullOrWhiteSpace(json))
        {
            throw InvalidJson();
        }

        if (json.Length > limits.MaxJsonLength)
        {
            throw StructuralLimit(
                "$",
                $"{json.Length} characters exceed the payload limit of {limits.MaxJsonLength}");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return Deserialize(document.RootElement, limits);
        }
        catch (JsonException)
        {
            throw InvalidJson();
        }
    }

    internal static JsonQueryRequestDto Deserialize(JsonElement json, JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);

        // Covers default(JsonElement) (ValueKind Undefined) and every non-object root,
        // matching the string path where such roots surface as InvalidJson at $.
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw InvalidJson();
        }

        RejectDuplicateProperties(json, string.Empty, depth: 0);

        JsonQueryWireRequestDto request;
        try
        {
            request = JsonSerializer.Deserialize<JsonQueryWireRequestDto>(json, Options)
                ?? throw InvalidJson();
        }
        catch (JsonException)
        {
            throw InvalidJson();
        }

        return ParseRequest(request, limits);
    }

    private static JsonQueryRequestDto ParseRequest(
        JsonQueryWireRequestDto request,
        JsonQueryLimits limits)
    {
        RequireList(request.Select, "select");
        RequireList(request.GroupBy, "group_by");

        if (request.Filters is null)
        {
            throw InvalidStructure("filters");
        }

        var conditionCount = 0;
        var filters = new JsonQueryFilterNodeDto[request.Filters.Count];
        for (var i = 0; i < request.Filters.Count; i++)
        {
            filters[i] = ParseFilterNode(
                request.Filters[i],
                $"filters[{i}]",
                depth: 0,
                limits,
                ref conditionCount);
        }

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

    private static JsonQueryFilterNodeDto ParseFilterNode(
        JsonElement element,
        string path,
        int depth,
        JsonQueryLimits limits,
        ref int conditionCount)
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

            if (depth >= limits.MaxFilterDepth)
            {
                throw StructuralLimit(
                    itemsPath,
                    $"filter group nesting depth {depth + 1} exceeds the limit of {limits.MaxFilterDepth}");
            }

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

            var items = new JsonQueryFilterNodeDto[itemsElement.GetArrayLength()];
            var index = 0;
            foreach (var item in itemsElement.EnumerateArray())
            {
                items[index] = ParseFilterNode(
                    item,
                    $"{itemsPath}[{index}]",
                    depth + 1,
                    limits,
                    ref conditionCount);
                index++;
            }

            return new JsonQueryLogicalFilterDto(op, items);
        }

        conditionCount++;
        if (conditionCount > limits.MaxFilterConditions)
        {
            throw StructuralLimit(
                path,
                $"{conditionCount} filter conditions exceed the limit of {limits.MaxFilterConditions}");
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

    private static void RejectDuplicateProperties(JsonElement element, string path, int depth)
    {
        if (depth > MaxDocumentDepth)
        {
            throw InvalidJson();
        }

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

                RejectDuplicateProperties(property.Value, propertyPath, depth + 1);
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
            RejectDuplicateProperties(item, $"{path}[{index}]", depth + 1);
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

    private static JsonQueryException StructuralLimit(string path, string detail) =>
        new(JsonQueryErrorCode.StructuralLimitExceeded, path, detail);
}
