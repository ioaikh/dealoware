using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T15 (E3.9): one pass that expires Open and Paused negotiations whose end time
/// has passed, and cancels their open offers. A list read does not do this.
/// <para>
/// It reads the due negotiations in order of ID, <see cref="ReadSize"/> at a time, each read
/// starting after the last ID seen. Each in a transaction of its own: one conditional write to
/// Expired, then its open offers cancelled and their slots released. A write that matches
/// nothing rolls back. A fault in one negotiation rolls it back and goes to the caller's
/// handler, and the pass goes on with the next, as T13's pause-limit pass does; the next pass
/// tries it again.
/// </para>
/// </summary>
public static class NegotiationExpiryPass
{
    public const int ReadSize = 100;

    /// <summary>
    /// Runs the pass on <paramref name="db"/> at <paramref name="now"/>. Returns how many it
    /// ended. A fault in one negotiation goes to <paramref name="negotiationFault"/> and the pass
    /// goes on; with none given, it is thrown. A fault in a read is always thrown.
    /// </summary>
    public static async Task<int> RunAsync(
        DealowareDbContext db,
        DateTimeOffset now,
        Action<Exception>? negotiationFault = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var at = now.ToUniversalTime();
        var ended = 0;
        Guid? after = null;
        while (true)
        {
            var query = Due(db.Negotiations.AsNoTracking(), at);
            if (after is { } last)
                query = query.Where(n => n.Id.CompareTo(last) > 0);

            var due = await query.OrderBy(n => n.Id).Select(n => n.Id).Take(ReadSize).ToListAsync(cancellationToken);
            if (due.Count == 0)
                break;

            after = due[^1];
            foreach (var id in due)
            {
                try
                {
                    if (await EndOneAsync(db, id, at, cancellationToken))
                        ended++;
                }
                // A cancellation is the pass's only when its own token asked for it; any other is
                // this negotiation's fault, and the pass goes on.
                catch (Exception ex) when (negotiationFault is not null
                                           && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    negotiationFault(ex);
                }
            }
        }

        return ended;
    }

    private static IQueryable<Negotiation> Due(IQueryable<Negotiation> rows, DateTimeOffset at)
        => rows.Where(n => n.DeletedAt == null
                           && n.EndsAt != null
                           && n.EndsAt <= at
                           && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused));

    /// <summary>One negotiation, in a transaction of its own. True when this pass ended it.</summary>
    private static async Task<bool> EndOneAsync(DealowareDbContext db, Guid id, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var written = await Due(db.Negotiations.Where(n => n.Id == id), at)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(n => n.Status, NegotiationStatus.Expired)
                        .SetProperty(n => n.Version, n => n.Version + 1)
                        .SetProperty(n => n.UpdatedAt, at),
                    cancellationToken);
            if (written != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await new OfferRepository(db).CancelOpenOffersOfNegotiationsAsync([id], null, at, OfferHistoryEntry.EngineActor, cancellationToken);

            // T16 (E3.7): the cancelled entries, saved before the commit.
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
