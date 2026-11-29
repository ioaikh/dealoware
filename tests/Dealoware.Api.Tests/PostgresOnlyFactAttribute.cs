namespace Dealoware.Api.Tests;

/// <summary>
/// A fact about two transactions that overlap, which only row locks settle.
/// The SQLite test store runs whole write transactions one at a time, so
/// there the test would pass without showing anything; it is reported as
/// skipped, with the reason, unless <c>DB_HOST</c> is set and the test hosts
/// are on PostgreSQL (the PostgreSQL CI job). The mirror of
/// <see cref="SqliteOnlyFactAttribute"/>.
/// </summary>
public sealed class PostgresOnlyFactAttribute : FactAttribute
{
    public PostgresOnlyFactAttribute()
        : this(reason: null)
    {
    }

    /// <param name="reason">
    /// What the test needs of its database, said in the skip message in place of the default
    /// reason, which speaks of row locks (PostgreSQL) or triggers (SQLite) and would mislead
    /// for other tests, such as T11's search tests.
    /// </param>
    public PostgresOnlyFactAttribute(string? reason)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DB_HOST")))
        {
            Skip = reason ?? "Two overlapping transactions are settled by PostgreSQL row locks; DB_HOST is not set, so the test host is on SQLite.";
        }
    }
}
