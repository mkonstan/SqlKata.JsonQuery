namespace SqlKata.JsonQuery;

internal enum JsonQueryMode
{
    Detail,
    GroupOnly,
    Aggregate,
}

internal enum JsonFilterOperator
{
    Eq,
    Neq,
    In,
    NotIn,
    IsNull,
    IsNotNull,
    Lt,
    Lte,
    Gt,
    Gte,
    Between,
    Contains,
    Like,
}

internal enum JsonAggregateFunction
{
    Count,
    Sum,
    Avg,
    Min,
    Max,
}

internal enum JsonLogicalOperator
{
    And,
    Or,
}

internal sealed record ValidatedJsonQuery(
    JsonQueryMode Mode,
    IReadOnlyList<string> Select,
    IReadOnlyList<ValidatedJsonFilterNode> Filters,
    IReadOnlyList<string> GroupBy,
    IReadOnlyList<ValidatedJsonAggregate> Aggregates,
    IReadOnlyList<ValidatedJsonOrder> OrderBy,
    int? Limit);

internal abstract record ValidatedJsonFilterNode;

internal sealed record ValidatedJsonFilter(
    string Col,
    JsonFilterOperator Op,
    IReadOnlyList<object> Values) : ValidatedJsonFilterNode;

internal sealed record ValidatedJsonFilterGroup(
    JsonLogicalOperator Operator,
    IReadOnlyList<ValidatedJsonFilterNode> Items) : ValidatedJsonFilterNode;

internal sealed record ValidatedJsonAggregate(
    JsonAggregateFunction Fn,
    string Col,
    string Alias);

internal sealed record ValidatedJsonOrder(string Col, bool Descending);
