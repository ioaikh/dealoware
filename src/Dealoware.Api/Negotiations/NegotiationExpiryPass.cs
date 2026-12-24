using Dealoware.Domain.Events;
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
/// <para>
/// T17 (E7.1): each expiry stages <c>negotiation-expired</c> by the engine, then an
/// <c>offer-cancelled</c> per offer cancelled. Then the 24-hour warning (task document 2.1):
/// each Open or Paused negotiation whose end is within <see cref="WarningWindow"/> and that has
/// no warning for that end time yet, in a transaction of its own: a claim on its row (while
/// Open or Paused, not deleted, with the end time read), then <c>negotiation-expiring</c> with
/// the dedupe key <see cref="EngineEvent.ExpiringKey"/> under a unique index. A move that got
/// in first makes the claim match nothing; a second pass's copy breaks the index and is dropped.
/// </para>
/// </summary>
public static class NegotiationExpiryPass
{
    public const int ReadSize = 100;

    /// <summary>The warning is written once the end is this close (task document 2.2).</summary>
    public static readonly TimeSpan WarningWindow = TimeSpan.FromHours(24);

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

        await WarnAsync(db, at, negotiationFault, cancellationToken);
        return ended;
    }

    /// <summary>
    /// T17: the 24-hour warnings. Returns how many it wrote. A fault in one negotiation goes to
    /// <paramref name="negotiationFault"/> as for the expiries.
    /// </summary>
    public static async Task<int> WarnAsync(
        DealowareDbContext db,
        DateTimeOffset now,
        Action<Exception>? negotiationFault = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var at = now.ToUniversalTime();
        var until = at + WarningWindow;
        var written = 0;
        Guid? after = null;
        while (true)
        {
            var query = Ending(db.Negotiations.AsNoTracking(), at, until);
            if (after is { } last)
                query = query.Where(n => n.Id.CompareTo(last) > 0);

            var ending = await query
                .OrderBy(n => n.Id)
                .Select(n => new { n.Id, EndsAt = n.EndsAt!.Value })
                .Take(ReadSize)
                .ToListAsync(cancellationToken);
            if (ending.Count == 0)
                break;

            after = ending[^1].Id;
            var keys = ending.Select(n => EngineEvent.ExpiringKey(n.Id, n.EndsAt)).ToList();
            var warned = (await db.EngineEvents.AsNoTracking()
                    .Where(e => e.DedupeKey != null && keys.Contains(e.DedupeKey))
                    .Select(e => e.DedupeKey!)
                    .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var n in ending)
            {
                if (warned.Contains(EngineEvent.ExpiringKey(n.Id, n.EndsAt)))
                    continue;
                try
                {
                    if (await WarnOneAsync(db, n.Id, n.EndsAt, at, cancellationToken))
                        written++;
                }
                catch (Exception ex) when (negotiationFault is not null
                                           && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    negotiationFault(ex);
                }
            }
        }

        return written;
    }

    private static IQueryable<Negotiation> Ending(IQueryable<Negotiation> rows, DateTimeOffset at, DateTimeOffset until)
        => rows.Where(n => n.DeletedAt == null
                           && n.EndsAt != null
                           && n.EndsAt > at
                           && n.EndsAt <= until
                           && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused));

    /// <summary>
    /// One warning, in a transaction of its own. True when this pass wrote it; false when a move
    /// got in first (the claim matched nothing) or another pass wrote it first (the unique index).
    /// </summary>
    private static async Task<bool> WarnOneAsync(DealowareDbContext db, Guid id, DateTimeOffset endsAt, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var claimed = await db.Negotiations
                .Where(n => n.Id == id
                            && n.DeletedAt == null
                            && n.EndsAt == endsAt
                            && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);
            if (claimed != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            db.EngineEvents.Add(EngineEvent.Record(
                EngineEvent.NegotiationExpiring, at, EngineEvent.ActorEngine, negotiationId: id,
                endsAt: endsAt, dedupeKey: EngineEvent.ExpiringKey(id, endsAt)));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (DatabaseErrors.IsUniqueViolationOfIndex(ex, EngineEvent.DedupeIndexName, EngineEvent.DedupeSqliteColumns))
        {
            // Another pass wrote it first: once per end time.
            db.ChangeTracker.Clear();
            return false;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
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

            db.EngineEvents.Add(EngineEvent.Record(EngineEvent.NegotiationExpired, at, EngineEvent.ActorEngine, negotiationId: id));
            await new OfferRepository(db).CancelOpenOffersOfNegotiationsAsync(
                [id], null, at, OfferHistoryEntry.EngineActor, EngineEvent.ReasonNegotiationEnded, doorwayBotId: null, cancellationToken);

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
