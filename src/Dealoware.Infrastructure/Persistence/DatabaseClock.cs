using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T17 (review B5): the database's clock, so copies of the engine with different clocks agree on
/// the delivery task's times. On PostgreSQL <c>now()</c>; on SQLite, used in tests and in
/// development only, the process clock.
/// </summary>
public static class DatabaseClock
{
    public static async Task<DateTimeOffset> NowAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!db.Database.IsNpgsql())
            return DateTimeOffset.UtcNow;
        var now = await db.Database
            .SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"")
            .SingleAsync(cancellationToken);
        return now.ToUniversalTime();
    }
}
