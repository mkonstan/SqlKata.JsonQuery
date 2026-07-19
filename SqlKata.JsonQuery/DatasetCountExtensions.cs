using global::SqlKata;
using SqlQuery = global::SqlKata.Query;

namespace SqlKata.JsonQuery;

public static class DatasetCountExtensions
{
    /// <summary>
    /// Wraps the exact runnable query as a derived table and counts its output rows.
    /// </summary>
    /// <remarks>
    /// A result-defining limit is preserved. Ordering is removed only when no limit makes it part
    /// of the runnable dataset. This method constructs a query; it does not execute or enforce a
    /// dataset-size policy.
    /// </remarks>
    /// <exception cref="ArgumentException">The input query is not a SELECT query.</exception>
    public static SqlQuery ToDatasetCountQuery(this SqlQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!string.Equals(query.Method, "select", StringComparison.Ordinal))
        {
            throw new ArgumentException("Dataset counts require a SELECT query.", nameof(query));
        }

        var runnable = query.Clone();
        if (runnable.GetComponents<LimitClause>("limit").Count == 0)
        {
            runnable.ClearComponent("order");
        }

        return new SqlQuery().From(runnable.As("dataset")).AsCount();
    }
}
