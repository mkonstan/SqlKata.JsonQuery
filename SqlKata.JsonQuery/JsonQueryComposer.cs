using SqlQuery = global::SqlKata.Query;

namespace SqlKata.JsonQuery;

internal static class JsonQueryComposer
{
    internal static void Apply(SqlQuery query, ValidatedJsonQuery request)
    {
        ApplyFilters(query, request.Filters);
        ApplyProjection(query, request);

        foreach (var order in request.OrderBy)
        {
            if (order.Descending)
            {
                query.OrderByDesc(order.Col);
            }
            else
            {
                query.OrderBy(order.Col);
            }
        }

        if (request.Limit is { } limit)
        {
            query.Limit(limit);
        }
    }

    private static void ApplyProjection(SqlQuery query, ValidatedJsonQuery request)
    {
        if (request.Mode == JsonQueryMode.Detail)
        {
            query.Select(request.Select.ToArray());
            return;
        }

        if (request.GroupBy.Count > 0)
        {
            query.Select(request.GroupBy.ToArray());
            query.GroupBy(request.GroupBy.ToArray());
        }

        foreach (var aggregate in request.Aggregates)
        {
            query.SelectAggregate(
                aggregate.Fn.Token(),
                $"{aggregate.Col} as {aggregate.Alias}",
                (SqlQuery?)null);
        }
    }

    private static void ApplyFilters(SqlQuery query, IReadOnlyList<ValidatedJsonFilterNode> filters)
    {
        foreach (var filter in filters)
        {
            ApplyRootFilter(query, filter);
        }
    }

    private static void ApplyRootFilter(SqlQuery query, ValidatedJsonFilterNode filter)
    {
        if (filter is ValidatedJsonFilter condition)
        {
            ApplyCondition(query, condition);
            return;
        }

        var group = (ValidatedJsonFilterGroup)filter;
        query.Where(nested => ApplyGroup(nested, group));
    }

    private static SqlQuery ApplyGroup(SqlQuery query, ValidatedJsonFilterGroup group)
    {
        for (var i = 0; i < group.Items.Count; i++)
        {
            var item = group.Items[i];
            if (group.Operator == JsonLogicalOperator.Or && i > 0)
            {
                query.OrWhere(nested => ApplyNestedFilter(nested, item));
            }
            else
            {
                query.Where(nested => ApplyNestedFilter(nested, item));
            }
        }

        return query;
    }

    private static SqlQuery ApplyNestedFilter(SqlQuery query, ValidatedJsonFilterNode filter)
    {
        if (filter is ValidatedJsonFilter condition)
        {
            ApplyCondition(query, condition);
            return query;
        }

        return ApplyGroup(query, (ValidatedJsonFilterGroup)filter);
    }

    private static void ApplyCondition(SqlQuery query, ValidatedJsonFilter filter)
    {
        switch (filter.Op)
        {
            case JsonFilterOperator.Eq:
                query.Where(filter.Col, "=", filter.Values[0]);
                break;
            case JsonFilterOperator.Neq:
                query.Where(filter.Col, "!=", filter.Values[0]);
                break;
            case JsonFilterOperator.In:
                query.WhereIn(filter.Col, filter.Values);
                break;
            case JsonFilterOperator.NotIn:
                query.WhereNotIn(filter.Col, filter.Values);
                break;
            case JsonFilterOperator.IsNull:
                query.WhereNull(filter.Col);
                break;
            case JsonFilterOperator.IsNotNull:
                query.WhereNotNull(filter.Col);
                break;
            case JsonFilterOperator.Lt:
                query.Where(filter.Col, "<", filter.Values[0]);
                break;
            case JsonFilterOperator.Lte:
                query.Where(filter.Col, "<=", filter.Values[0]);
                break;
            case JsonFilterOperator.Gt:
                query.Where(filter.Col, ">", filter.Values[0]);
                break;
            case JsonFilterOperator.Gte:
                query.Where(filter.Col, ">=", filter.Values[0]);
                break;
            case JsonFilterOperator.Between:
                query.WhereBetween(filter.Col, filter.Values[0], filter.Values[1]);
                break;
            case JsonFilterOperator.Contains:
                query.WhereLike(
                    filter.Col,
                    ContainsPattern((string)filter.Values[0]),
                    caseSensitive: true,
                    escapeCharacter: "\\");
                break;
            case JsonFilterOperator.Like:
                query.WhereLike(filter.Col, (string)filter.Values[0], caseSensitive: true);
                break;
            default:
                throw new InvalidOperationException($"Unmapped JSON filter operator {filter.Op}.");
        }
    }

    private static string ContainsPattern(string value)
    {
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);

        return $"%{escaped}%";
    }
}
