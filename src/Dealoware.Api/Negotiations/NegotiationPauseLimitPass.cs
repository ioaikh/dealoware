using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T13 (spec §9.2, points 3, 4 and 6): one pass of the pause-limit task.
/// <list type="number">
/// <item>It reads the setting (<see cref="EngineSetting.PauseLimitKey"/>; a missing row or a bad
/// value gives <see cref="EngineSetting.PauseLimitDefaultDays"/>), once.</item>
/// <item>It reads the due negotiations in order of ID, up to <see cref="ReadSize"/> at a time,
/// each read starting after the last ID seen, and ends when a read returns none. Due: Paused,
/// not soft-deleted, and lapsed, or paused at or before now minus the limit, or with no
/// <c>PausedAt</c>. So each due row is tried at most once a pass; a soft-deleted one is never
/// read.</item>
/// <item>Each in a transaction of its own: one conditional write on its ID, still Paused, not
/// deleted and still due; lapsed → Expired, otherwise Closed; the next version and the time of
/// change; <c>PausedAt</c> kept. Then its open, not soft-deleted offers Cancelled. A write that
/// matches nothing (a reopen, a complete, a close or another pass got there first) is skipped,
/// with nothing said. A fault rolls that negotiation back and goes to the caller's handler, and
/// the pass goes on; the next pass tries it again.</item>
/// <item>It never takes the listing row.</item>
/// </list>
/// </summary>
public static class NegotiationPauseLimitPass
{
    /// <summary>The most due negotiations one read takes (spec §9.2, point 3).</summary>
    public const int ReadSize = 100;

    /// <summary>
    /// Runs the pass on <paramref name="db"/> at <paramref name="now"/>. A fault in one
    /// negotiation goes to <paramref name="negotiationFault"/> and the pass goes on; with none
    /// given, it is thrown. A fault in a read is always thrown. <paramref name="negotiationEnded"/>
    /// is called as each negotiation is ended, so a caller knows the count even when a later read
    /// throws.
    /// </summary>
    public static async Task<NegotiationPauseLimitResult> RunAsync(
        DealowareDbContext db,
        DateTimeOffset now,
        Action<Exception>? negotiationFault = null,
        CancellationToken cancellationToken = default,
        Action? negotiationEnded = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var at = now.ToUniversalTime();
        var limitDays = EngineSetting.PauseLimitDaysFrom(
            await new EngineSettingRepository(db).GetValueAsync(EngineSetting.PauseLimitKey, cancellationToken).ConfigureAwait(false));
        var cutoff = at.AddDays(-limitDays);

        var ended = 0;
        var failed = 0;
        Guid? after = null;
        while (true)
        {
            var due = await DueAsync(db, after, at, cutoff, cancellationToken).ConfigureAwait(false);
            if (due.Count == 0)
                break;

            after = due[^1];
            foreach (var id in due)
            {
                try
                {
                    if (await EndOneAsync(db, id, at, cutoff, cancellationToken).ConfigureAwait(false))
                    {
                        ended++;
                        negotiationEnded?.Invoke();
                    }
                }
                // A cancellation is the pass's only when its own token asked for it; any other is
                // this negotiation's fault, and the pass goes on.
                catch (Exception ex) when (negotiationFault is not null
                                           && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    failed++;
                    negotiationFault(ex);
                }
            }
        }

        return new NegotiationPauseLimitResult(ended, failed);
    }

    /// <summary>The due rows' IDs after <paramref name="after"/>, lowest first.</summary>
    private static Task<List<Guid>> DueAsync(
        DealowareDbContext db, Guid? after, DateTimeOffset at, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var rows = Due(db.Negotiations.AsNoTracking(), at, cutoff);
        if (after is { } last)
            rows = rows.Where(n => n.Id.CompareTo(last) > 0);
        return rows
            .OrderBy(n => n.Id)
            .Select(n => n.Id)
            .Take(ReadSize)
            .ToListAsync(cancellationToken);
    }

    private static IQueryable<Negotiation> Due(IQueryable<Negotiation> rows, DateTimeOffset at, DateTimeOffset cutoff)
        => rows.Where(n => n.Status == NegotiationStatus.Paused
                           && n.DeletedAt == null
                           && ((n.EndsAt != null && n.EndsAt <= at)
                               || n.PausedAt == null
                               || n.PausedAt <= cutoff));

    /// <summary>One negotiation, in a transaction of its own. True when this pass ended it.</summary>
    private static async Task<bool> EndOneAsync(
        DealowareDbContext db, Guid id, DateTimeOffset at, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // T17 (task document 2.1): one conditional write per outcome, the lapsed one first, so
            // the write that matched names the outcome of the row this transaction now holds.
            var outcome = NegotiationStatus.Expired;
            var written = await EndAsync(
                Due(db.Negotiations.Where(n => n.Id == id), at, cutoff).Where(n => n.EndsAt != null && n.EndsAt <= at),
                outcome, at, cancellationToken).ConfigureAwait(false);
            if (written == 0)
            {
                outcome = NegotiationStatus.Closed;
                written = await EndAsync(
                    Due(db.Negotiations.Where(n => n.Id == id), at, cutoff).Where(n => n.EndsAt == null || n.EndsAt > at),
                    outcome, at, cancellationToken).ConfigureAwait(false);
            }

            if (written != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            db.EngineEvents.Add(outcome == NegotiationStatus.Expired
                ? EngineEvent.Record(EngineEvent.NegotiationExpired, at, EngineEvent.ActorEngine, negotiationId: id)
                : EngineEvent.Record(
                    EngineEvent.NegotiationClosed, at, EngineEvent.ActorEngine, negotiationId: id, reason: EngineEvent.ReasonPauseLimit));

            await new OfferRepository(db).CancelOpenOffersOfNegotiationsAsync(
                [id], null, at, OfferHistoryEntry.EngineActor, EngineEvent.ReasonNegotiationEnded, doorwayBotId: null, cancellationToken).ConfigureAwait(false);

            // T16 (E3.7): the cancelled entries, saved before the commit.
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private static Task<int> EndAsync(IQueryable<Negotiation> row, NegotiationStatus to, DateTimeOffset at, CancellationToken cancellationToken)
        => row.ExecuteUpdateAsync(
            s => s
                .SetProperty(n => n.Status, to)
                .SetProperty(n => n.Version, n => n.Version + 1)
                .SetProperty(n => n.UpdatedAt, at),
            cancellationToken);
}

/// <summary>What one pass did: how many negotiations it ended, and how many faulted.</summary>
public sealed record NegotiationPauseLimitResult(int Ended, int Failed);
