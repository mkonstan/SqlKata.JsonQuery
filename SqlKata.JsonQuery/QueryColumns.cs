namespace SqlKata.JsonQuery;

/// <summary>
/// Declares which JSON query operations a configured database column permits.
/// </summary>
[Flags]
public enum QueryCapability
{
    /// <summary>No operation capabilities.</summary>
    None = 0,

    /// <summary>The column may appear in a detail projection.</summary>
    Select = 1 << 0,

    /// <summary>The column may appear in a filter condition.</summary>
    Filter = 1 << 1,

    /// <summary>The column may appear in a grouping clause.</summary>
    Group = 1 << 2,

    /// <summary>The column may be the source of an ordering target.</summary>
    Sort = 1 << 3,

    /// <summary>The column may be the source of an aggregate.</summary>
    Aggregate = 1 << 4,

    /// <summary>All supported operation capabilities.</summary>
    All = Select | Filter | Group | Sort | Aggregate,
}

/// <summary>
/// Immutable backend allowlist of canonical database column names, physical types, and
/// permitted JSON query operations.
/// </summary>
public sealed class QueryColumns
{
    private readonly QueryColumn[] _ordered;
    private readonly Dictionary<string, QueryColumn> _byName;

    private QueryColumns(IReadOnlyList<QueryColumn> columns)
    {
        _ordered = columns.ToArray();
        _byName = _ordered.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
    }

    internal IReadOnlyList<QueryColumn> Ordered => _ordered;

    internal bool TryResolve(string name, out QueryColumn column) =>
        _byName.TryGetValue(name, out column!);

    /// <summary>Creates a builder for a non-empty column contract.</summary>
    public static Builder CreateBuilder() => new();

    /// <summary>Builds an immutable <see cref="QueryColumns"/> contract.</summary>
    public sealed class Builder
    {
        private readonly List<QueryColumn> _columns = [];
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Adds a text column with <see cref="QueryCapability.All"/>.</summary>
        public Builder Text(string name) => Text(name, QueryCapability.All);

        /// <summary>Adds a text column with the specified operation capabilities.</summary>
        public Builder Text(string name, QueryCapability capabilities) =>
            Add(name, QueryColumnType.Text, capabilities);

        /// <summary>Adds a numeric column with <see cref="QueryCapability.All"/>.</summary>
        public Builder Number(string name) => Number(name, QueryCapability.All);

        /// <summary>Adds a numeric column with the specified operation capabilities.</summary>
        public Builder Number(string name, QueryCapability capabilities) =>
            Add(name, QueryColumnType.Number, capabilities);

        /// <summary>Adds a date column with <see cref="QueryCapability.All"/>.</summary>
        public Builder Date(string name) => Date(name, QueryCapability.All);

        /// <summary>Adds a date column with the specified operation capabilities.</summary>
        public Builder Date(string name, QueryCapability capabilities) =>
            Add(name, QueryColumnType.Date, capabilities);

        /// <summary>Adds a Boolean column with <see cref="QueryCapability.All"/>.</summary>
        public Builder Bool(string name) => Bool(name, QueryCapability.All);

        /// <summary>Adds a Boolean column with the specified operation capabilities.</summary>
        public Builder Bool(string name, QueryCapability capabilities) =>
            Add(name, QueryColumnType.Bool, capabilities);

        /// <summary>Creates the immutable contract from the configured columns.</summary>
        public QueryColumns Build()
        {
            if (_columns.Count == 0)
            {
                throw new InvalidOperationException("At least one query column is required.");
            }

            return new QueryColumns(_columns);
        }

        private Builder Add(string name, QueryColumnType type, QueryCapability capabilities)
        {
            ArgumentNullException.ThrowIfNull(name);

            if (capabilities == QueryCapability.None
                || (capabilities & QueryCapability.All) != capabilities)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(capabilities),
                    "At least one valid query capability is required.");
            }

            if (!IsIdentifier(name))
            {
                throw new ArgumentException(
                    "Column names must be bare ASCII SQL identifiers.",
                    nameof(name));
            }

            if (!_names.Add(name))
            {
                throw new ArgumentException(
                    "Column names must be unique ignoring case.",
                    nameof(name));
            }

            _columns.Add(new QueryColumn(name, type, capabilities));
            return this;
        }

        private static bool IsIdentifier(string value)
        {
            if (value.Length == 0 || !IsLeading(value[0]))
            {
                return false;
            }

            for (var i = 1; i < value.Length; i++)
            {
                if (!IsLeading(value[i]) && !char.IsAsciiDigit(value[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsLeading(char value) =>
            value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
    }
}

internal enum QueryColumnType
{
    Text,
    Number,
    Date,
    Bool,
}

internal sealed record QueryColumn(
    string Name,
    QueryColumnType Type,
    QueryCapability Capabilities)
{
    internal bool Allows(QueryCapability capability) =>
        (Capabilities & capability) == capability;
}
