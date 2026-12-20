using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T15 (E3.9): one pass that expires Open and Paused negotiations whose end time
/// has passed, and cancels their open offers. A list read does not do this.
/// </summary>
public static class NegotiationExpiryPass
{
    public const int ReadSize = 100;

    public static async Task<int> RunAsync(DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var at = now.ToUniversalTime();
        await WarnExpiringAsync(db, at, cancellationToken);
        var ended = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.Negotiations.AsNoTracking()
                .Where(n => n.DeletedAt == null
                            && n.EndsAt != null
                            && n.EndsAt <= at
                            && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused));
            if (after is { } last)
                query = query.Where(n => n.Id.CompareTo(last) > 0);

            var due = await query.OrderBy(n => n.Id).Select(n => n.Id).Take(ReadSize).ToListAsync(cancellationToken);
            if (due.Count == 0)
                break;

            after = due[^1];
            foreach (var id in due)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var written = await db.Negotiations
                    .Where(n => n.Id == id
                                && n.DeletedAt == null
                                && n.EndsAt != null
                                && n.EndsAt <= at
                                && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused))
                    .ExecuteUpdateAsync(
                        s => s
                            .SetProperty(n => n.Status, NegotiationStatus.Expired)
                            .SetProperty(n => n.Version, n => n.Version + 1)
                            .SetProperty(n => n.UpdatedAt, at),
                        cancellationToken);
                if (written == 1)
                {
                    await new OfferRepository(db).CancelOpenOffersOfNegotiationsAsync([id], null, at, cancellationToken);
                    EngineEventLog.Add(db, "negotiation-expired", at, "engine", id);
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    ended++;
                }
                else
                {
                    await transaction.RollbackAsync(cancellationToken);
                }
            }
        }

        return ended;
    }

    /// <summary>
    /// T17 (E7.1): one event when an open or paused negotiation will end within 24 hours.
    /// A second pass does not write it again.
    /// </summary>
    private static async Task WarnExpiringAsync(DealowareDbContext db, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var until = at.AddHours(24);
        var due = await db.Negotiations.AsNoTracking()
            .Where(n => n.DeletedAt == null
                        && n.EndsAt != null
                        && n.EndsAt > at
                        && n.EndsAt <= until
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                        && !db.EngineEvents.Any(e => e.NegotiationId == n.Id && e.Type == "negotiation-expiring-within-24h"))
            .OrderBy(n => n.EndsAt)
            .Select(n => new { n.Id, n.ArtifactId })
            .Take(ReadSize)
            .ToListAsync(cancellationToken);
        if (due.Count == 0)
            return;

        foreach (var n in due)
            EngineEventLog.Add(db, "negotiation-expiring-within-24h", at, "engine", n.Id, artifactId: n.ArtifactId);
        await db.SaveChangesAsync(cancellationToken);
    }
}
