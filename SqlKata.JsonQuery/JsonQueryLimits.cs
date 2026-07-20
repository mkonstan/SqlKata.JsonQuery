namespace SqlKata.JsonQuery;

/// <summary>
/// Bounds the structural shape a caller-supplied JSON query may take before semantic
/// validation accepts it.
/// </summary>
/// <remarks>
/// <para>
/// The library bounds input shape — what a hostile payload can make the validator and
/// composer do, and what SQL shape can be emitted. Output size (row caps, count probes,
/// timeouts) remains a consumer execution concern; that division is why
/// <see cref="MaxLimit"/> defaults to unbounded while every shape limit defaults on.
/// </para>
/// <para>
/// Misconfigured limits are a programmer error, not caller input, so each property
/// rejects out-of-range values with <see cref="ArgumentOutOfRangeException"/> at
/// initialization instead of <see cref="JsonQueryException"/>.
/// </para>
/// </remarks>
public sealed record JsonQueryLimits
{
    // MaxFilterDepth's hard ceiling. System.Text.Json's default parse depth of 64 admits at
    // most ~30 nested groups (each group costs two document levels), so any larger value
    // would advertise grammar the string entry path can never parse.
    private const int FilterDepthCeiling = 30;

    /// <summary>Gets the limit set enforced when no explicit limits are supplied.</summary>
    public static JsonQueryLimits Default { get; } = new();

    /// <summary>
    /// Gets the explicit trusted-caller opt-out: every limit at its maximum and
    /// <see cref="MaxLimit"/> unbounded.
    /// </summary>
    /// <remarks>
    /// Even under <see cref="None"/>, filter groups cannot nest past 30 levels and raw
    /// document depth cannot exceed 64 — those ceilings are safety bounds of the parser,
    /// not configuration.
    /// </remarks>
    public static JsonQueryLimits None { get; } = new()
    {
        MaxJsonLength = int.MaxValue,
        MaxFilterDepth = FilterDepthCeiling,
        MaxFilterConditions = int.MaxValue,
        MaxInValues = int.MaxValue,
        MaxLimit = null,
    };

    private readonly int _maxJsonLength = 65_536;
    private readonly int _maxFilterDepth = 8;
    private readonly int _maxFilterConditions = 50;
    private readonly int _maxInValues = 100;
    private readonly int? _maxLimit;

    /// <summary>
    /// Gets the maximum JSON payload length in characters, checked before parsing.
    /// Default 65,536; must be at least 1.
    /// </summary>
    /// <remarks>
    /// This is the only pre-parse guard, and it applies to the string entry path only.
    /// The <see cref="System.Text.Json.JsonElement"/> and
    /// <see cref="System.Text.Json.JsonDocument"/> overloads of
    /// <see cref="JsonQueryExtensions.WithJsonQuery(global::SqlKata.Query, string, QueryColumns, JsonQueryLimits)"/>
    /// receive already-parsed input, so there is no string to measure and the parse cost
    /// this limit pre-empts has already been paid by the caller; payload-size defense on
    /// those paths is a transport concern.
    /// </remarks>
    public int MaxJsonLength
    {
        get => _maxJsonLength;
        init => _maxJsonLength = value >= 1
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value), value, "MaxJsonLength must be at least 1.");
    }

    /// <summary>
    /// Gets the maximum nesting depth of <c>and</c>/<c>or</c> filter groups.
    /// <c>0</c> means flat filters with no groups. Default 8; valid range 0–30.
    /// </summary>
    /// <remarks>
    /// The 30 ceiling is a hard range cap, not a tunable: System.Text.Json's default parse
    /// depth of 64 admits at most ~30 nested groups on the string path, and on the
    /// element path the library's own document-depth bound provides the same envelope.
    /// At <c>0</c> the generated schema also stops advertising group grammar, giving a
    /// conservative flat AND-only filter mode.
    /// </remarks>
    public int MaxFilterDepth
    {
        get => _maxFilterDepth;
        init => _maxFilterDepth = value is >= 0 and <= FilterDepthCeiling
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value), value, "MaxFilterDepth must be between 0 and 30.");
    }

    /// <summary>
    /// Gets the maximum total number of leaf filter conditions across the whole filter
    /// tree. Default 50; must be at least 1.
    /// </summary>
    public int MaxFilterConditions
    {
        get => _maxFilterConditions;
        init => _maxFilterConditions = value >= 1
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value), value, "MaxFilterConditions must be at least 1.");
    }

    /// <summary>
    /// Gets the maximum raw array length of one <c>in</c>/<c>not_in</c> value.
    /// Default 100; must be at least 1.
    /// </summary>
    /// <remarks>
    /// Counted before deduplication, deliberately: counting after would let a hostile
    /// payload stuff the array with duplicates and still burn full coercion cost. A list
    /// of 150 copies of one value therefore rejects even though it would deduplicate to a
    /// single entry; the rejection detail reports the raw count.
    /// </remarks>
    public int MaxInValues
    {
        get => _maxInValues;
        init => _maxInValues = value >= 1
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value), value, "MaxInValues must be at least 1.");
    }

    /// <summary>
    /// Gets the upper bound for the JSON <c>limit</c> member, or <see langword="null"/>
    /// for unbounded. Default <see langword="null"/>; when set, must be at least 1.
    /// </summary>
    /// <remarks>
    /// Defaults to unbounded because an oversized <c>limit</c> costs nothing at
    /// construction — output size is consumer execution policy (see the type remarks).
    /// The grammar floor of <c>limit &gt;= 1</c> is enforced separately as
    /// <see cref="JsonQueryErrorCode.InvalidLimit"/>.
    /// </remarks>
    public int? MaxLimit
    {
        get => _maxLimit;
        init => _maxLimit = value is null or >= 1
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value), value, "MaxLimit must be null or at least 1.");
    }
}
