using System.Text.Json;

namespace SqlKata.JsonQuery;

internal sealed record JsonQueryWireRequestDto
{
    public IReadOnlyList<string> Select { get; init; } = [];

    public IReadOnlyList<JsonElement> Filters { get; init; } = [];

    public IReadOnlyList<string> GroupBy { get; init; } = [];

    public IReadOnlyList<JsonQueryAggregateDto> Aggregates { get; init; } = [];

    public IReadOnlyList<JsonQueryOrderDto> OrderBy { get; init; } = [];

    public int? Limit { get; init; }
}

internal sealed record JsonQueryRequestDto(
    IReadOnlyList<string> Select,
    IReadOnlyList<JsonQueryFilterNodeDto> Filters,
    IReadOnlyList<string> GroupBy,
    IReadOnlyList<JsonQueryAggregateDto> Aggregates,
    IReadOnlyList<JsonQueryOrderDto> OrderBy,
    int? Limit);

internal abstract record JsonQueryFilterNodeDto;

internal sealed record JsonQueryFilterDto : JsonQueryFilterNodeDto
{
    public required string Col { get; init; }

    public required string Op { get; init; }

    // Undefined distinguishes an omitted value for is_null/is_not_null from an explicit JSON null.
    public JsonElement Value { get; init; }
}

internal sealed record JsonQueryLogicalFilterDto(
    JsonLogicalOperator Operator,
    IReadOnlyList<JsonQueryFilterNodeDto> Items) : JsonQueryFilterNodeDto;

internal sealed record JsonQueryAggregateDto
{
    public required string Fn { get; init; }

    public required string Col { get; init; }
}

internal sealed record JsonQueryOrderDto
{
    public required string Col { get; init; }

    public string Dir { get; init; } = "asc";
}
