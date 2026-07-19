using SqlQuery = global::SqlKata.Query;

namespace SqlKata.JsonQuery;

public static class JsonQueryExtensions
{
    /// <summary>
    /// Validates and applies a JSON query to a clone of a trusted single-relation seed query.
    /// </summary>
    /// <remarks>
    /// The input query is never mutated. The JSON may add only the closed SELECT query vocabulary;
    /// relation choice and mandatory seed predicates remain backend-owned.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, or clause combination is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(this SqlQuery query, string json, QueryColumns columns)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(columns);

        var request = JsonQueryDeserializer.Deserialize(json);
        var validated = JsonQuerySemanticValidator.Validate(request, columns);
        SeedQueryValidator.Validate(query);

        var composed = query.Clone();
        JsonQueryComposer.Apply(composed, validated);
        return composed;
    }
}
