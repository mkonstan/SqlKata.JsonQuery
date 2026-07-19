namespace SqlKata.JsonQuery;

/// <summary>
/// Backend-configured structural limits on the shape of one caller JSON query.
/// </summary>
/// <remarks>
/// The library bounds input shape — what a hostile payload can make the validator and
/// composer do, and what SQL shape can be emitted. Output size (row caps, count probes,
/// timeouts) remains consumer execution policy. Misconfigured limits are a programmer
/// error and throw <see cref="ArgumentOutOfRangeException"/> at construction; payloads
/// that exceed a configured limit are caller errors and reject with
/// <see cref="JsonQueryErrorCode.StructuralLimitExceeded"/>.
/// </remarks>
public sealed record JsonQueryLimits
{
    /// <summary>
    /// The largest configurable <see cref="MaxFilterDepth"/>.
    /// </summary>
    /// <remarks>
    /// System.Text.Json parses the payload with its default document depth of 64, and each
    /// logical group costs two document levels. Thirty nested groups parse; a thirty-first is
    /// rejected by the parser as <see cref="JsonQueryErrorCode.InvalidJson"/> at <c>$</c>.
    /// Allowing a configured depth past that seam would advertise grammar the parser rejects.
    /// </remarks>
    public const int MaxSupportedFilterDepth = 30;

    private readonly int _maxJsonLength = 65_536;
    private readonly int _maxFilterDepth = 8;
    private readonly int _maxFilterConditions = 50;
    private readonly int _maxInValues = 100;
    private readonly int? _maxLimit;

    /// <summary>Gets the safe defaults enforced by the two-argument entry points.</summary>
    public static JsonQueryLimits Default { get; } = new();

    /// <summary>
    /// Gets the explicit trusted-caller opt-out with every limit at its maximum and no
    /// <see cref="MaxLimit"/>.
    /// </summary>
    public static JsonQueryLimits None { get; } = new()
    {
        MaxJsonLength = int.MaxValue,
        MaxFilterDepth = MaxSupportedFilterDepth,
        MaxFilterConditions = int.MaxValue,
        MaxInValues = int.MaxValue,
        MaxLimit = null,
    };

    /// <summary>
    /// Gets the maximum accepted JSON payload length in characters. Default 65,536; must be
    /// at least one.
    /// </summary>
    /// <remarks>
    /// The only guard that runs before the parser spends CPU. Transport byte-size, rate, and
    /// concurrency caps remain host concerns.
    /// </remarks>
    public int MaxJsonLength
    {
        get => _maxJsonLength;
        init => _maxJsonLength = RequireAtLeastOne(value, nameof(MaxJsonLength));
    }

    /// <summary>
    /// Gets the maximum <c>and</c>/<c>or</c> group nesting depth. Default 8; valid range 0 to
    /// <see cref="MaxSupportedFilterDepth"/>. Zero permits only flat, group-free filters.
    /// </summary>
    public int MaxFilterDepth
    {
        get => _maxFilterDepth;
        init => _maxFilterDepth = value is >= 0 and <= MaxSupportedFilterDepth
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(MaxFilterDepth),
                value,
                $"Filter depth must be between 0 and {MaxSupportedFilterDepth}.");
    }

    /// <summary>
    /// Gets the maximum total number of leaf filter conditions across the whole filter tree.
    /// Default 50; must be at least one.
    /// </summary>
    public int MaxFilterConditions
    {
        get => _maxFilterConditions;
        init => _maxFilterConditions = RequireAtLeastOne(value, nameof(MaxFilterConditions));
    }

    /// <summary>
    /// Gets the maximum raw array length of one <c>in</c>/<c>not_in</c> value. Default 100;
    /// must be at least one.
    /// </summary>
    /// <remarks>
    /// Counted before coercion and deduplication, so duplicate-stuffed lists cannot burn full
    /// coercion cost; a list of identical values past the limit rejects even though its deduped
    /// form would be one entry.
    /// </remarks>
    public int MaxInValues
    {
        get => _maxInValues;
        init => _maxInValues = RequireAtLeastOne(value, nameof(MaxInValues));
    }

    /// <summary>
    /// Gets the optional upper bound for the request <c>limit</c>. Default <see langword="null"/>
    /// (unbounded); when set, must be at least one.
    /// </summary>
    /// <remarks>
    /// Null by default because the library is construction-only: an oversized limit costs
    /// nothing until execution, and output economics belong to the consumer.
    /// </remarks>
    public int? MaxLimit
    {
        get => _maxLimit;
        init => _maxLimit = value is null
            ? null
            : RequireAtLeastOne(value.Value, nameof(MaxLimit));
    }

    private static int RequireAtLeastOne(int value, string name) =>
        value >= 1
            ? value
            : throw new ArgumentOutOfRangeException(name, value, "The limit must be at least one.");
}
