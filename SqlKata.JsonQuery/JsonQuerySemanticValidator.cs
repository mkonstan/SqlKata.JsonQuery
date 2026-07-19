using System.Globalization;
using System.Text.Json;

namespace SqlKata.JsonQuery;

internal static class JsonQuerySemanticValidator
{
    internal static ValidatedJsonQuery Validate(JsonQueryRequestDto request, QueryColumns columns) =>
        Validate(request, columns, JsonQueryLimits.Default);

    internal static ValidatedJsonQuery Validate(
        JsonQueryRequestDto request,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(columns);

        var mode = request.Aggregates.Count > 0
            ? JsonQueryMode.Aggregate
            : request.GroupBy.Count > 0
                ? JsonQueryMode.GroupOnly
                : JsonQueryMode.Detail;

        if (mode != JsonQueryMode.Detail && request.Select.Count > 0)
        {
            throw Invalid(JsonQueryErrorCode.InvalidClauseCombination, "select");
        }

        var select = ValidateSelect(request.Select, mode, columns);
        var filters = ValidateFilters(request.Filters, columns, limits);
        var groupBy = ValidateColumnList(
            request.GroupBy,
            "group_by",
            QueryCapability.Group,
            columns);
        var aggregates = ValidateAggregates(request.Aggregates, groupBy, columns);
        var orderBy = ValidateOrder(request.OrderBy, mode, groupBy, aggregates, columns);

        if (request.Limit is < 1)
        {
            throw Invalid(JsonQueryErrorCode.InvalidLimit, "limit");
        }

        // InvalidLimit stays the grammar floor ("limit < 1"); exceeding the configured
        // ceiling is a structural-limit reject so the caller learns to shrink, not rebuild.
        if (limits.MaxLimit is { } maxLimit && request.Limit > maxLimit)
        {
            throw StructuralLimit(
                "limit",
                $"limit {request.Limit} exceeds the configured maximum of {maxLimit}");
        }

        return new ValidatedJsonQuery(
            mode,
            select,
            filters,
            groupBy,
            aggregates,
            orderBy,
            request.Limit);
    }

    private static IReadOnlyList<string> ValidateSelect(
        IReadOnlyList<string> requested,
        JsonQueryMode mode,
        QueryColumns columns)
    {
        if (mode != JsonQueryMode.Detail)
        {
            return [];
        }

        if (requested.Count > 0)
        {
            return ValidateColumnList(requested, "select", QueryCapability.Select, columns);
        }

        var selectable = columns.Ordered
            .Where(column => column.Allows(QueryCapability.Select))
            .Select(column => column.Name)
            .ToArray();

        return selectable.Length > 0
            ? selectable
            : throw Invalid(JsonQueryErrorCode.InvalidClauseCombination, "select");
    }

    private static IReadOnlyList<string> ValidateColumnList(
        IReadOnlyList<string> requested,
        string path,
        QueryCapability capability,
        QueryColumns columns)
    {
        var canonical = new List<string>(requested.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < requested.Count; i++)
        {
            var column = ResolveColumn(requested[i], $"{path}[{i}]", columns);
            RequireCapability(column, capability, $"{path}[{i}]");

            if (!seen.Add(column.Name))
            {
                throw Invalid(JsonQueryErrorCode.DuplicateReference, $"{path}[{i}]");
            }

            canonical.Add(column.Name);
        }

        return canonical;
    }

    private static IReadOnlyList<ValidatedJsonFilterNode> ValidateFilters(
        IReadOnlyList<JsonQueryFilterNodeDto> requested,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        var filters = new List<ValidatedJsonFilterNode>(requested.Count);

        for (var i = 0; i < requested.Count; i++)
        {
            filters.Add(ValidateFilterNode(requested[i], $"filters[{i}]", columns, limits));
        }

        return filters;
    }

    private static ValidatedJsonFilterNode ValidateFilterNode(
        JsonQueryFilterNodeDto requested,
        string path,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        if (requested is JsonQueryLogicalFilterDto logical)
        {
            var token = logical.Operator == JsonLogicalOperator.And ? "and" : "or";
            var items = logical.Items
                .Select((item, index) =>
                    ValidateFilterNode(item, $"{path}.{token}[{index}]", columns, limits))
                .ToArray();
            return new ValidatedJsonFilterGroup(logical.Operator, items);
        }

        if (requested is not JsonQueryFilterDto filter)
        {
            throw new InvalidOperationException($"Unsupported filter node {requested.GetType()}.");
        }

        var column = ResolveColumn(filter.Col, $"{path}.col", columns);
        RequireCapability(column, QueryCapability.Filter, $"{path}.col");

        if (!JsonQueryVocabulary.TryParseOperator(filter.Op, out var op)
            || !JsonQueryRules.IsAllowed(column.Type, op))
        {
            throw Invalid(JsonQueryErrorCode.InvalidOperator, $"{path}.op");
        }

        return new ValidatedJsonFilter(
            column.Name,
            op,
            ValidateFilterValues(filter.Value, column.Type, op, $"{path}.value", limits));
    }

    private static IReadOnlyList<object> ValidateFilterValues(
        JsonElement value,
        QueryColumnType type,
        JsonFilterOperator op,
        string path,
        JsonQueryLimits limits)
    {
        switch (JsonQueryRules.ValueShape(op))
        {
            case JsonFilterValueShape.None:
                if (value.ValueKind != JsonValueKind.Undefined)
                {
                    throw Invalid(JsonQueryErrorCode.InvalidValue, path);
                }

                return [];

            case JsonFilterValueShape.Membership:
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
                {
                    throw Invalid(JsonQueryErrorCode.InvalidValue, path);
                }

                var capacity = value.GetArrayLength();

                // Counted pre-dedup so duplicate-stuffed lists cannot burn full coercion cost.
                if (capacity > limits.MaxInValues)
                {
                    throw StructuralLimit(
                        path,
                        $"{capacity} values exceed the in limit of {limits.MaxInValues}");
                }

                var values = new List<object>(capacity);
                var seen = new HashSet<object>(capacity);
                foreach (var item in value.EnumerateArray())
                {
                    var coerced = Coerce(item, type, path);
                    if (seen.Add(coerced))
                    {
                        values.Add(coerced);
                    }
                }

                return values;

            case JsonFilterValueShape.Pair:
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
                {
                    throw Invalid(JsonQueryErrorCode.InvalidValue, path);
                }

                var bounds = value.EnumerateArray().Select(item => Coerce(item, type, path)).ToArray();
                if (((IComparable)bounds[0]).CompareTo(bounds[1]) > 0)
                {
                    throw Invalid(JsonQueryErrorCode.InvalidValue, path);
                }

                return bounds;

            case JsonFilterValueShape.Scalar:
                if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Array)
                {
                    throw Invalid(JsonQueryErrorCode.InvalidValue, path);
                }

                return [Coerce(value, type, path)];

            default:
                throw new InvalidOperationException($"Unsupported filter value shape for {op}.");
        }
    }

    private static object Coerce(JsonElement value, QueryColumnType type, string path)
    {
        switch (type)
        {
            case QueryColumnType.Text when value.ValueKind == JsonValueKind.String:
                return value.GetString()!;

            case QueryColumnType.Number when value.ValueKind == JsonValueKind.Number
                && value.TryGetDecimal(out var number):
                return number;

            case QueryColumnType.Date when value.ValueKind == JsonValueKind.String
                && DateTime.TryParseExact(
                    value.GetString(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date):
                return date;

            case QueryColumnType.Bool when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return value.GetBoolean();

            default:
                throw Invalid(JsonQueryErrorCode.InvalidValue, path);
        }
    }

    private static IReadOnlyList<ValidatedJsonAggregate> ValidateAggregates(
        IReadOnlyList<JsonQueryAggregateDto> requested,
        IReadOnlyList<string> groupBy,
        QueryColumns columns)
    {
        var aggregates = new List<ValidatedJsonAggregate>(requested.Count);
        var outputNames = new HashSet<string>(groupBy, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < requested.Count; i++)
        {
            var aggregate = requested[i];
            var column = ResolveColumn(aggregate.Col, $"aggregates[{i}].col", columns);
            RequireCapability(column, QueryCapability.Aggregate, $"aggregates[{i}].col");

            if (!JsonQueryVocabulary.TryParseAggregateFunction(aggregate.Fn, out var fn)
                || !JsonQueryRules.IsAllowed(column.Type, fn))
            {
                throw Invalid(JsonQueryErrorCode.InvalidAggregateFunction, $"aggregates[{i}].fn");
            }

            var alias = $"{fn.Token()}_{column.Name}";
            if (!outputNames.Add(alias))
            {
                throw Invalid(JsonQueryErrorCode.DuplicateReference, $"aggregates[{i}]");
            }

            aggregates.Add(new ValidatedJsonAggregate(fn, column.Name, alias));
        }

        return aggregates;
    }

    private static IReadOnlyList<ValidatedJsonOrder> ValidateOrder(
        IReadOnlyList<JsonQueryOrderDto> requested,
        JsonQueryMode mode,
        IReadOnlyList<string> groupBy,
        IReadOnlyList<ValidatedJsonAggregate> aggregates,
        QueryColumns columns)
    {
        Dictionary<string, (string Name, QueryColumn Column)>? outputTargets = null;
        if (mode != JsonQueryMode.Detail)
        {
            outputTargets = new Dictionary<string, (string Name, QueryColumn Column)>(
                StringComparer.OrdinalIgnoreCase);

            foreach (var name in groupBy)
            {
                outputTargets.Add(name, (name, ResolveColumn(name, "group_by", columns)));
            }

            foreach (var aggregate in aggregates)
            {
                outputTargets.Add(
                    aggregate.Alias,
                    (aggregate.Alias, ResolveColumn(aggregate.Col, "aggregates", columns)));
            }
        }

        var order = new List<ValidatedJsonOrder>(requested.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < requested.Count; i++)
        {
            var item = requested[i];
            string canonical;
            QueryColumn column;

            if (mode == JsonQueryMode.Detail)
            {
                column = ResolveColumn(item.Col, $"order_by[{i}].col", columns);
                canonical = column.Name;
            }
            else if (outputTargets!.TryGetValue(item.Col, out var outputTarget))
            {
                canonical = outputTarget.Name;
                column = outputTarget.Column;
            }
            else
            {
                throw Invalid(JsonQueryErrorCode.InvalidOrderTarget, $"order_by[{i}].col");
            }

            RequireCapability(column, QueryCapability.Sort, $"order_by[{i}].col");

            if (!seen.Add(canonical))
            {
                throw Invalid(JsonQueryErrorCode.DuplicateReference, $"order_by[{i}].col");
            }

            if (!JsonQueryVocabulary.TryParseDirection(item.Dir, out var descending))
            {
                throw Invalid(JsonQueryErrorCode.InvalidSortDirection, $"order_by[{i}].dir");
            }

            order.Add(new ValidatedJsonOrder(canonical, descending));
        }

        return order;
    }

    private static QueryColumn ResolveColumn(string requested, string path, QueryColumns columns)
    {
        if (!columns.TryResolve(requested, out var column))
        {
            throw Invalid(JsonQueryErrorCode.UnknownColumn, path);
        }

        return column;
    }

    private static void RequireCapability(
        QueryColumn column,
        QueryCapability capability,
        string path)
    {
        if (!column.Allows(capability))
        {
            throw Invalid(JsonQueryErrorCode.ColumnOperationNotAllowed, path);
        }
    }

    private static JsonQueryException Invalid(JsonQueryErrorCode code, string path) => new(code, path);

    private static JsonQueryException StructuralLimit(string path, string detail) =>
        new(JsonQueryErrorCode.StructuralLimitExceeded, path, detail);
}
