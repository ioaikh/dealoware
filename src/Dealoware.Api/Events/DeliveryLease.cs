using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Events;

/// <summary>
/// T17 (S3, task document 2.6): the one row that says which copy of the engine delivers. One
/// conditional update takes or renews it: it matches only when the row is free, lapsed or
/// already this holder's, and sets this holder and a lapse time 2 minutes on. On PostgreSQL the
/// times are the database's clock (<c>now()</c>), so copies with different clocks agree; on
/// SQLite, used in tests only, the engine's clock. The holder is a random ID per process (per
/// test host), made once.
/// </summary>
public sealed class DeliveryLease
{
    public string Holder { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Takes or renews the lease; false when another holder has it. Run it inside the
    /// transaction of the write it guards, so a copy that lost the lease writes nothing.
    /// </summary>
    public async Task<bool> TryTakeAsync(DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.IsNpgsql())
        {
            var holder = Holder;
            return await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE "EventDeliveryLease"
                SET "Holder" = {holder}, "LapsesAt" = now() + interval '2 minutes'
                WHERE "Id" = 1
                  AND ("Holder" IS NULL OR "LapsesAt" IS NULL OR "LapsesAt" <= now() OR "Holder" = {holder})
                """,
                cancellationToken) == 1;
        }

        var at = now.ToUniversalTime();
        var lapses = at + EventDeliveryLease.Lifetime;
        var mine = Holder;
        return await db.EventDeliveryLease
            .Where(l => l.Id == EventDeliveryLease.RowId
                        && (l.Holder == null || l.LapsesAt == null || l.LapsesAt <= at || l.Holder == mine))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Holder, mine).SetProperty(l => l.LapsesAt, lapses), cancellationToken) == 1;
    }

    /// <summary>
    /// Owner's decision 2 (review A1): the time from which events go to the Platform. A copy with
    /// the Platform's address set calls this at the start of each pass: the first call sets it,
    /// by one conditional update, to the database's clock (<c>now()</c> on PostgreSQL; on SQLite,
    /// used in tests only, the process clock), and every later call only reads it. Nothing clears
    /// it, so a copy with the setting off (during a deploy overlap, or after a rollback) changes
    /// nothing, and events recorded before the address was first seen are never sent to it. Each
    /// call also marks the copy as seen (<see cref="EventDeliveryLease.PlatformSeenAt"/>), lease
    /// or not, so a copy with the setting off knows one with it on is running (re-check point 4).
    /// </summary>
    public async Task<DateTimeOffset?> PlatformDeliveriesFromAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE "EventDeliveryLease"
                SET "PlatformDeliveriesFrom" = COALESCE("PlatformDeliveriesFrom", now()), "PlatformSeenAt" = now()
                WHERE "Id" = 1
                """,
                cancellationToken);
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            await db.EventDeliveryLease
                .Where(l => l.Id == EventDeliveryLease.RowId && l.PlatformDeliveriesFrom == null)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.PlatformDeliveriesFrom, now), cancellationToken);
            await db.EventDeliveryLease
                .Where(l => l.Id == EventDeliveryLease.RowId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.PlatformSeenAt, now), cancellationToken);
        }

        return await db.EventDeliveryLease.AsNoTracking()
            .Where(l => l.Id == EventDeliveryLease.RowId)
            .Select(l => l.PlatformDeliveriesFrom)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Re-check point 4, for a copy with the Platform's address off: the time from which it must
    /// leave events unexpanded, for a copy with the address set. That is the Platform's start
    /// time, while such a copy was seen within <see cref="EventDeliveryLease.PlatformCopySeenWithin"/>
    /// of <paramref name="now"/> (a deploy overlap); otherwise null, and it expands everything
    /// (the setting was removed, or the release rolled back).
    /// </summary>
    public static async Task<DateTimeOffset?> LeaveForThePlatformFromAsync(
        DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var row = await db.EventDeliveryLease.AsNoTracking()
            .Where(l => l.Id == EventDeliveryLease.RowId)
            .Select(l => new { l.PlatformDeliveriesFrom, l.PlatformSeenAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (row?.PlatformDeliveriesFrom is not { } from || row.PlatformSeenAt is not { } seen)
            return null;
        return seen > now - EventDeliveryLease.PlatformCopySeenWithin ? from : null;
    }
}
