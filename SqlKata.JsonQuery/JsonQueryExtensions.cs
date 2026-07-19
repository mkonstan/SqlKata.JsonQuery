using SqlQuery = global::SqlKata.Query;

namespace SqlKata.JsonQuery;

public static class JsonQueryExtensions
{
    /// <summary>
    /// Validates and applies a JSON query to a clone of a trusted single-relation seed query,
    /// enforcing <see cref="JsonQueryLimits.Default"/>.
    /// </summary>
    /// <remarks>
    /// The input query is never mutated. The JSON may add only the closed SELECT query vocabulary;
    /// relation choice and mandatory seed predicates remain backend-owned. Pass
    /// <see cref="JsonQueryLimits.None"/> to the three-argument overload to lift the default
    /// structural limits for trusted callers.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, clause combination, or structural
    /// shape is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(this SqlQuery query, string json, QueryColumns columns) =>
        query.WithJsonQuery(json, columns, JsonQueryLimits.Default);

    /// <summary>
    /// Validates and applies a JSON query to a clone of a trusted single-relation seed query,
    /// enforcing the supplied structural limits.
    /// </summary>
    /// <remarks>
    /// The input query is never mutated. The JSON may add only the closed SELECT query vocabulary;
    /// relation choice and mandatory seed predicates remain backend-owned.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, clause combination, or structural
    /// shape is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(
        this SqlQuery query,
        string json,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(limits);

        var request = JsonQueryDeserializer.Deserialize(json, limits);
        var validated = JsonQuerySemanticValidator.Validate(request, columns, limits);
        SeedQueryValidator.Validate(query);

        var composed = query.Clone();
        JsonQueryComposer.Apply(composed, validated);
        return composed;
    }
}
