namespace SqlKata.JsonQuery;

internal static class JsonQueryVocabulary
{
    internal static readonly string[] Operators =
    [
        "eq", "neq", "in", "not_in", "is_null", "is_not_null",
        "lt", "lte", "gt", "gte", "between", "contains", "like",
    ];

    internal static readonly string[] AggregateFunctions = ["count", "sum", "avg", "min", "max"];

    internal static readonly string[] SortDirections = ["asc", "desc"];

    internal static bool TryParseOperator(string token, out JsonFilterOperator op)
    {
        op = token switch
        {
            "eq" => JsonFilterOperator.Eq,
            "neq" => JsonFilterOperator.Neq,
            "in" => JsonFilterOperator.In,
            "not_in" => JsonFilterOperator.NotIn,
            "is_null" => JsonFilterOperator.IsNull,
            "is_not_null" => JsonFilterOperator.IsNotNull,
            "lt" => JsonFilterOperator.Lt,
            "lte" => JsonFilterOperator.Lte,
            "gt" => JsonFilterOperator.Gt,
            "gte" => JsonFilterOperator.Gte,
            "between" => JsonFilterOperator.Between,
            "contains" => JsonFilterOperator.Contains,
            "like" => JsonFilterOperator.Like,
            _ => default,
        };

        return Operators.Contains(token, StringComparer.Ordinal);
    }

    internal static bool TryParseAggregateFunction(string token, out JsonAggregateFunction fn)
    {
        fn = token switch
        {
            "count" => JsonAggregateFunction.Count,
            "sum" => JsonAggregateFunction.Sum,
            "avg" => JsonAggregateFunction.Avg,
            "min" => JsonAggregateFunction.Min,
            "max" => JsonAggregateFunction.Max,
            _ => default,
        };

        return AggregateFunctions.Contains(token, StringComparer.Ordinal);
    }

    internal static bool TryParseDirection(string token, out bool descending)
    {
        descending = token switch
        {
            "asc" => false,
            "desc" => true,
            _ => default,
        };

        return SortDirections.Contains(token, StringComparer.Ordinal);
    }

    internal static string Token(this JsonAggregateFunction fn) => fn switch
    {
        JsonAggregateFunction.Count => "count",
        JsonAggregateFunction.Sum => "sum",
        JsonAggregateFunction.Avg => "avg",
        JsonAggregateFunction.Min => "min",
        JsonAggregateFunction.Max => "max",
        _ => throw new ArgumentOutOfRangeException(nameof(fn)),
    };
}
