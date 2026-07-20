namespace SqlKata.JsonQuery;

/// <summary>Identifies why a caller-supplied JSON query was rejected.</summary>
public enum JsonQueryErrorCode
{
    /// <summary>The JSON is malformed or contains an unknown, duplicate, or invalid member.</summary>
    InvalidJson,

    /// <summary>A JSON member has an invalid structural shape.</summary>
    InvalidStructure,

    /// <summary>A referenced column is absent from the backend column contract.</summary>
    UnknownColumn,

    /// <summary>The column does not permit the requested operation.</summary>
    ColumnOperationNotAllowed,

    /// <summary>The filter operator is unknown or incompatible with the column type.</summary>
    InvalidOperator,

    /// <summary>The aggregate function is unknown or incompatible with the column type.</summary>
    InvalidAggregateFunction,

    /// <summary>The sort direction is not supported.</summary>
    InvalidSortDirection,

    /// <summary>The supplied value has an invalid type, cardinality, format, or ordering.</summary>
    InvalidValue,

    /// <summary>The requested clauses cannot be combined into one supported query mode.</summary>
    InvalidClauseCombination,

    /// <summary>The ordering target is not available in the query output.</summary>
    InvalidOrderTarget,

    /// <summary>A canonical column or generated output is referenced more than once.</summary>
    DuplicateReference,

    /// <summary>The requested limit is less than one.</summary>
    InvalidLimit,

    /// <summary>A structural limit configured by the backend was exceeded.</summary>
    StructuralLimitExceeded,
}

/// <summary>
/// Reports a rejected caller JSON query using a stable error code and the best available
/// structural path.
/// </summary>
public sealed class JsonQueryException : Exception
{
    internal JsonQueryException(JsonQueryErrorCode code, string path)
        : base($"JSON query failed with {code} at {path}.")
    {
        Code = code;
        Path = path;
    }

    internal JsonQueryException(JsonQueryErrorCode code, string path, string detail)
        : base($"JSON query failed with {code} at {path}: {detail}.")
    {
        Code = code;
        Path = path;
        Detail = detail;
    }

    /// <summary>Gets the stable rejection category.</summary>
    public JsonQueryErrorCode Code { get; }

    /// <summary>
    /// Gets the actual-versus-allowed detail for <see cref="JsonQueryErrorCode.StructuralLimitExceeded"/>
    /// rejections, for example <c>512 values exceed the in limit of 100</c>.
    /// <see langword="null"/> for every other code.
    /// </summary>
    /// <remarks>
    /// A typed property rather than message-only text so consumers that regenerate prose
    /// from <see cref="Code"/> and <see cref="Path"/> do not lose the numbers.
    /// </remarks>
    public string? Detail { get; }

    /// <summary>
    /// Gets the best available structural path to the invalid part of the JSON request.
    /// A value of <c>$</c> denotes the request root.
    /// </summary>
    /// <remarks>
    /// Unknown or duplicate JSON properties can place caller-supplied property names in this path.
    /// Treat the path and exception message as untrusted data when logging or rendering them.
    /// </remarks>
    public string Path { get; }
}
