namespace SqlKata.JsonQuery;

internal enum JsonFilterValueShape
{
    None,
    Scalar,
    Membership,
    Pair,
}

internal static class JsonQueryRules
{
    internal static string[] OperatorsFor(QueryColumnType type) =>
        JsonQueryVocabulary.Operators
            .Where(token =>
                JsonQueryVocabulary.TryParseOperator(token, out var op)
                && IsAllowed(type, op))
            .ToArray();

    internal static string[] AggregateFunctionsFor(QueryColumnType type) =>
        JsonQueryVocabulary.AggregateFunctions
            .Where(token =>
                JsonQueryVocabulary.TryParseAggregateFunction(token, out var fn)
                && IsAllowed(type, fn))
            .ToArray();

    internal static string[] OperatorsFor(QueryColumnType type, JsonFilterValueShape valueShape) =>
        JsonQueryVocabulary.Operators
            .Where(token =>
                JsonQueryVocabulary.TryParseOperator(token, out var op)
                && IsAllowed(type, op)
                && ValueShape(op) == valueShape)
            .ToArray();

    // CS8524 covers unnamed enum values. Missing a declared operator remains CS8509 and fails the build.
#pragma warning disable CS8524
    internal static JsonFilterValueShape ValueShape(JsonFilterOperator op) => op switch
    {
        JsonFilterOperator.IsNull or JsonFilterOperator.IsNotNull => JsonFilterValueShape.None,
        JsonFilterOperator.In or JsonFilterOperator.NotIn => JsonFilterValueShape.Membership,
        JsonFilterOperator.Between => JsonFilterValueShape.Pair,
        JsonFilterOperator.Eq or JsonFilterOperator.Neq
            or JsonFilterOperator.Lt or JsonFilterOperator.Lte
            or JsonFilterOperator.Gt or JsonFilterOperator.Gte
            or JsonFilterOperator.Contains or JsonFilterOperator.Like => JsonFilterValueShape.Scalar,
    };
#pragma warning restore CS8524

    internal static bool IsAllowed(QueryColumnType type, JsonFilterOperator op) => op switch
    {
        JsonFilterOperator.Eq or JsonFilterOperator.Neq
            or JsonFilterOperator.In or JsonFilterOperator.NotIn
            or JsonFilterOperator.IsNull or JsonFilterOperator.IsNotNull => true,
        JsonFilterOperator.Contains or JsonFilterOperator.Like => type == QueryColumnType.Text,
        JsonFilterOperator.Lt or JsonFilterOperator.Lte
            or JsonFilterOperator.Gt or JsonFilterOperator.Gte
            or JsonFilterOperator.Between => type is QueryColumnType.Number or QueryColumnType.Date,
        _ => false,
    };

    internal static bool IsAllowed(QueryColumnType type, JsonAggregateFunction fn) => fn switch
    {
        JsonAggregateFunction.Count => true,
        JsonAggregateFunction.Sum or JsonAggregateFunction.Avg => type == QueryColumnType.Number,
        JsonAggregateFunction.Min or JsonAggregateFunction.Max =>
            type is QueryColumnType.Text or QueryColumnType.Number or QueryColumnType.Date,
        _ => false,
    };
}
