namespace Dealoware.Api.Tests;

/// <summary>
/// A fact that drives the database through SQLite-only SQL (for example a
/// trigger that forces a fault). The test hosts move to PostgreSQL exactly
/// when <c>DB_HOST</c> is set, so there the test is reported as skipped,
/// with the reason, instead of passing without running.
/// </summary>
public sealed class SqliteOnlyFactAttribute : FactAttribute
{
    public SqliteOnlyFactAttribute()
        : this(reason: null)
    {
    }

    /// <param name="reason">
    /// What the test needs of its database, said in the skip message in place of the default
    /// reason, which speaks of row locks (PostgreSQL) or triggers (SQLite) and would mislead
    /// for other tests, such as T11's search tests.
    /// </param>
    public SqliteOnlyFactAttribute(string? reason)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DB_HOST")))
        {
            Skip = reason ?? "Forces the database fault with a SQLite trigger; DB_HOST is set, so the test host is on PostgreSQL.";
        }
    }
}
