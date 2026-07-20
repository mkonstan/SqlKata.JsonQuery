using System.Text.Json;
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
    /// <see cref="JsonQueryLimits.None"/> through the limits overload to restore unlimited
    /// (trusted-caller) structural behavior.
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
    /// enforcing the supplied <paramref name="limits"/>.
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

        return Compose(query, JsonQueryDeserializer.Deserialize(json, limits), columns, limits);
    }

    /// <summary>
    /// Validates and applies an already-parsed JSON query element to a clone of a trusted
    /// single-relation seed query, enforcing <see cref="JsonQueryLimits.Default"/>.
    /// </summary>
    /// <remarks>
    /// Behaves identically to the string overload for the same JSON, except that
    /// <see cref="JsonQueryLimits.MaxJsonLength"/> does not apply — there is no string to
    /// measure and the parse cost it pre-empts has already been paid by the caller.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, clause combination, or structural
    /// shape is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(this SqlQuery query, JsonElement json, QueryColumns columns) =>
        query.WithJsonQuery(json, columns, JsonQueryLimits.Default);

    /// <summary>
    /// Validates and applies an already-parsed JSON query element to a clone of a trusted
    /// single-relation seed query, enforcing the supplied <paramref name="limits"/>.
    /// </summary>
    /// <remarks>
    /// Behaves identically to the string overload for the same JSON, except that
    /// <see cref="JsonQueryLimits.MaxJsonLength"/> does not apply — there is no string to
    /// measure and the parse cost it pre-empts has already been paid by the caller. Raw
    /// document depth beyond 64 levels is rejected regardless of limits, mirroring the
    /// string path's parser guard.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, clause combination, or structural
    /// shape is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(
        this SqlQuery query,
        JsonElement json,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(limits);

        return Compose(query, JsonQueryDeserializer.Deserialize(json, limits), columns, limits);
    }

    /// <summary>
    /// Validates and applies an already-parsed JSON query document to a clone of a trusted
    /// single-relation seed query, enforcing <see cref="JsonQueryLimits.Default"/>.
    /// </summary>
    /// <remarks>
    /// The library only reads the document and never disposes it; the caller retains ownership
    /// and must keep it undisposed for the duration of the call. Otherwise identical to the
    /// <see cref="JsonElement"/> overload of the document's root element.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, clause combination, or structural
    /// shape is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(this SqlQuery query, JsonDocument json, QueryColumns columns) =>
        query.WithJsonQuery(json, columns, JsonQueryLimits.Default);

    /// <summary>
    /// Validates and applies an already-parsed JSON query document to a clone of a trusted
    /// single-relation seed query, enforcing the supplied <paramref name="limits"/>.
    /// </summary>
    /// <remarks>
    /// The library only reads the document and never disposes it; the caller retains ownership
    /// and must keep it undisposed for the duration of the call. Otherwise identical to the
    /// <see cref="JsonElement"/> overload of the document's root element.
    /// </remarks>
    /// <exception cref="JsonQueryException">
    /// The JSON structure, values, columns, capabilities, clause combination, or structural
    /// shape is invalid.
    /// </exception>
    /// <exception cref="ArgumentException">The trusted seed query shape is invalid.</exception>
    public static SqlQuery WithJsonQuery(
        this SqlQuery query,
        JsonDocument json,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(json);

        return query.WithJsonQuery(json.RootElement, columns, limits);
    }

    private static SqlQuery Compose(
        SqlQuery query,
        JsonQueryRequestDto request,
        QueryColumns columns,
        JsonQueryLimits limits)
    {
        var validated = JsonQuerySemanticValidator.Validate(request, columns, limits);
        SeedQueryValidator.Validate(query);

        var composed = query.Clone();
        JsonQueryComposer.Apply(composed, validated);
        return composed;
    }
}
