using Microsoft.Data.SqlClient;
using Xunit;

namespace SqlKata.JsonQuery.Tests;

/// <summary>
/// A fact that runs only when the SQLKATA_JSONQUERY_LIVE_CONNECTION environment variable names a
/// reachable SQL Server; otherwise it is visibly skipped instead of silently passing. xUnit v2 has
/// no runtime skip, so the connectivity probe runs in the attribute constructor and sets
/// <see cref="FactAttribute.Skip"/>; the probe result is cached so multiple live tests and
/// repeated discovery passes probe at most once per process.
/// </summary>
public sealed class LiveSqlServerFactAttribute : FactAttribute
{
    internal const string ConnectionVariable = "SQLKATA_JSONQUERY_LIVE_CONNECTION";

    internal static string? ConnectionString { get; } = LiveSqlServerGate.ReadConnectionString(ConnectionVariable);

    private static readonly Lazy<string?> SkipReason = new(
        () => LiveSqlServerGate.EvaluateSkipReason(ConnectionVariable, ConnectionString));

    public LiveSqlServerFactAttribute()
    {
        if (SkipReason.Value is { } reason)
        {
            Skip = reason;
        }
    }

}

/// <summary>
/// A fact that runs only when SQLKATA_JSONQUERY_SHARADAR_CONNECTION names the private Sharadar
/// reference deployment. Setting the portable live-test connection does not opt into these tests.
/// </summary>
public sealed class SharadarLiveFactAttribute : FactAttribute
{
    internal const string ConnectionVariable = "SQLKATA_JSONQUERY_SHARADAR_CONNECTION";

    internal static string? ConnectionString { get; } = LiveSqlServerGate.ReadConnectionString(ConnectionVariable);

    private static readonly Lazy<string?> SkipReason = new(
        () => LiveSqlServerGate.EvaluateSkipReason(ConnectionVariable, ConnectionString));

    public SharadarLiveFactAttribute()
    {
        if (SkipReason.Value is { } reason)
        {
            Skip = reason;
        }
    }
}

internal static class LiveSqlServerGate
{
    internal static string? ReadConnectionString(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // Catches all probe failures (including a malformed caller-supplied connection string) because
    // an exception escaping the attribute constructor would abort test discovery instead of skipping.
    internal static string? EvaluateSkipReason(string variable, string? connectionString)
    {
        if (connectionString is null)
        {
            return $"Set {variable} to run these live SQL Server tests.";
        }

        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 2 };
            using var connection = new SqlConnection(builder.ConnectionString);
            connection.Open();
            return null;
        }
        catch (Exception exception)
        {
            return $"Live SQL Server unreachable: {exception.Message}";
        }
    }
}
