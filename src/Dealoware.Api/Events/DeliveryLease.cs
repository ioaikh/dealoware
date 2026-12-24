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
/// <para>
/// T25f (T17 5.4, the first prerequisite): a copy with the Platform's address off never takes or
/// renews the lease while a copy with it set was seen in the last
/// <see cref="EventDeliveryLease.PlatformCopySeenWithin"/>. The condition is part of the same
/// update, so it is read in the transaction of every write the lease guards (each expansion,
/// each record, each drop, the give-up), at the moment of the renewal, and on PostgreSQL that
/// update holds the row until the transaction ends: a copy with the setting on cannot mark
/// itself seen in between. Such a copy stands aside: it expands and sends nothing, hands back a
/// lease it still holds (<see cref="ReleaseAsync"/>), and leaves it all to the copy with the
/// setting on. The rule binds only copies that run this code: a copy of an older release has no
/// such condition.
/// </para>
/// </summary>
public sealed class DeliveryLease
{
    private readonly bool _yieldsToPlatformCopy;

    public DeliveryLease(EventDeliverySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _yieldsToPlatformCopy = settings.PlatformUrl is null;
    }

    public string Holder { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Takes or renews the lease; false when another holder has it, or (T25f) when this copy has
    /// the Platform's address off and a copy with it set was seen in the last 10 minutes. Run it
    /// inside the transaction of the write it guards, so a copy that lost the lease writes nothing.
    /// </summary>
    public async Task<bool> TryTakeAsync(DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var yields = _yieldsToPlatformCopy;
        if (db.Database.IsNpgsql())
        {
            var holder = Holder;
            var within = EventDeliveryLease.PlatformCopySeenWithin;
            return await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE "EventDeliveryLease"
                SET "Holder" = {holder}, "LapsesAt" = now() + interval '2 minutes'
                WHERE "Id" = 1
                  AND ("Holder" IS NULL OR "LapsesAt" IS NULL OR "LapsesAt" <= now() OR "Holder" = {holder})
                  AND (NOT {yields} OR "PlatformSeenAt" IS NULL OR "PlatformSeenAt" <= now() - {within})
                """,
                cancellationToken) == 1;
        }

        var at = now.ToUniversalTime();
        var lapses = at + EventDeliveryLease.Lifetime;
        var seenBefore = at - EventDeliveryLease.PlatformCopySeenWithin;
        var mine = Holder;
        return await db.EventDeliveryLease
            .Where(l => l.Id == EventDeliveryLease.RowId
                        && (l.Holder == null || l.LapsesAt == null || l.LapsesAt <= at || l.Holder == mine)
                        && (!yields || l.PlatformSeenAt == null || l.PlatformSeenAt <= seenBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Holder, mine).SetProperty(l => l.LapsesAt, lapses), cancellationToken) == 1;
    }

    /// <summary>
    /// Owner's decision 2 (review A1) and re-check point 4: a copy with the Platform's address set
    /// calls this at the start of each pass, lease or not. The first call sets the time from which
    /// events go to the Platform, by one conditional update, to the database's clock (<c>now()</c>
    /// on PostgreSQL; on SQLite, used in tests only, the process clock). Nothing clears it, so a
    /// copy with the setting off (during a deploy overlap, or after a rollback) changes nothing,
    /// and events recorded before the address was first seen are never sent to it. Each call also
    /// marks the copy as seen (<see cref="EventDeliveryLease.PlatformSeenAt"/>), so a copy with the
    /// setting off stands aside (T25f).
    /// </summary>
    public static async Task MarkPlatformCopyAsync(DealowareDbContext db, CancellationToken cancellationToken)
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
            return;
        }

        var now = DateTimeOffset.UtcNow;
        await db.EventDeliveryLease
            .Where(l => l.Id == EventDeliveryLease.RowId && l.PlatformDeliveriesFrom == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.PlatformDeliveriesFrom, now), cancellationToken);
        await db.EventDeliveryLease
            .Where(l => l.Id == EventDeliveryLease.RowId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.PlatformSeenAt, now), cancellationToken);
    }

    /// <summary>
    /// T25f (T17 5.4, the second prerequisite): the Platform's start time as the lease row holds it
    /// now. The expansion reads it in each event's transaction, after the lease is renewed, never
    /// from the start of the pass. Null: no copy with the address set has run a pass yet.
    /// </summary>
    public static Task<DateTimeOffset?> PlatformDeliveriesFromAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.EventDeliveryLease.AsNoTracking()
            .Where(l => l.Id == EventDeliveryLease.RowId)
            .Select(l => l.PlatformDeliveriesFrom)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// T25f: a copy that stands aside hands back a lease it still holds, by one
    /// conditional update that matches only while the holder is this copy, so the copy with the
    /// Platform's address set takes it at its next pass rather than when it lapses (up to 2
    /// minutes). Nothing changes when another copy holds it.
    /// </summary>
    public async Task ReleaseAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var mine = Holder;
        await db.EventDeliveryLease
            .Where(l => l.Id == EventDeliveryLease.RowId && l.Holder == mine)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Holder, (string?)null)
                .SetProperty(l => l.LapsesAt, (DateTimeOffset?)null), cancellationToken);
    }

    /// <summary>
    /// T25f: whether a copy with the Platform's address set was seen within
    /// <see cref="EventDeliveryLease.PlatformCopySeenWithin"/>, the case in which a copy with the
    /// address off stands aside. On PostgreSQL by the database's clock (<c>now()</c>), as the
    /// lease's own condition; on SQLite, used in tests only, against <paramref name="now"/>.
    /// </summary>
    public static async Task<bool> PlatformCopySeenAsync(DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.IsNpgsql())
        {
            var within = EventDeliveryLease.PlatformCopySeenWithin;
            return await db.Database.SqlQuery<bool>(
                    $"""
                    SELECT ("PlatformSeenAt" IS NOT NULL AND "PlatformSeenAt" > now() - {within}) AS "Value"
                    FROM "EventDeliveryLease"
                    WHERE "Id" = 1
                    """)
                .SingleOrDefaultAsync(cancellationToken);
        }

        var seen = await db.EventDeliveryLease.AsNoTracking()
            .Where(l => l.Id == EventDeliveryLease.RowId)
            .Select(l => l.PlatformSeenAt)
            .FirstOrDefaultAsync(cancellationToken);
        return seen is { } at && at > now - EventDeliveryLease.PlatformCopySeenWithin;
    }
}
