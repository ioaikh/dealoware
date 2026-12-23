using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// What one run of the fill did (T62 task document 2.9): <see cref="Negotiations"/> marked, and
/// <see cref="Copies"/> start copies made among them; T62e: <see cref="Originals"/> whose end-time
/// date was converted to a duration (or cleared beside a duration already held), and
/// <see cref="Clamped"/> among them cut to 525,600 minutes. Counts only: no ID, no value.
/// </summary>
public sealed record StrategyFillResult(int Negotiations, int Copies)
{
    /// <summary>The negotiations and originals whose fill failed in this run (the engine's run only); the next run tries them again.</summary>
    public int Failed { get; init; }

    /// <summary>T62e: the originals whose date was converted or cleared.</summary>
    public int Originals { get; init; }

    /// <summary>T62e: the converted durations cut to the most allowed.</summary>
    public int Clamped { get; init; }

    /// <summary>The run's line for the negotiations. It holds counts and nothing else.</summary>
    public string Line => $"Strategy copies filled: Negotiations={Negotiations}, Copies={Copies}";

    /// <summary>T62e: the run's line for the originals' end times (task document 2.14). Counts only.</summary>
    public string ConversionLine => $"Strategy end times converted: Originals={Originals}, Clamped={Clamped}";
}

/// <summary>
/// T62 (E5.2, PRD decision 112, question 1 (a), task document 2.8, 2.9): the fill of the
/// negotiations whose start did not run the copy step: those started before T62, or by the
/// previous release during a release or after a rollback. For each negotiation that is not
/// soft-deleted, Open or Paused, and unmarked, in a transaction of its own:
/// <list type="number">
/// <item>the listing's row held, whatever its status (as a detach holds it), so a write of the
/// seller's listing copy, which takes that row first, is either wholly before or wholly after;</item>
/// <item>the negotiation's row, by a conditional update that sets the marker where it is false and
/// the negotiation is Open or Paused and not soft-deleted (0 rows: nothing to do; a second run, or
/// a run beside this one, changes nothing). The update moves neither <c>Version</c> nor
/// <c>UpdatedAt</c>: no party changed anything. It holds the row, so a write of a copy on the
/// negotiation, which takes that row first, queues behind it;</item>
/// <item>the seller (the listing's owner, when a party), the seller's live copy on the
/// negotiation, and the seller's live copy on the listing read: when the seller has no live copy
/// on the negotiation (never had one, or detached it) and has one on the listing, a start copy is
/// made from it (<see cref="AttachedStrategy.CopyAtStart"/>: <c>SourceCopyId</c> set,
/// <c>AttachedAt</c> the time of the fill, the end time counted from the negotiation's
/// <c>CreatedAt</c>), its version one more than the highest of the seller's copies there. So the
/// fill freezes exactly the copy that applied to the seller there the moment before, under T21's
/// rule. A negotiation whose listing owner is not a party gets the marker and no copy.</item>
/// </list>
/// Agreed, Closed and Expired negotiations are not touched. The run reads the due negotiations in
/// order of ID, <see cref="ReadSize"/> at a time, through <c>IX_Negotiations_StrategyNotCopied</c>.
/// It needs only the application login's rights. Its callers: the migrate step, right after the
/// migrations (a fault fails the step), and the engine's background run, at start and every 5
/// minutes (a fault in one negotiation is skipped, and the next run tries it again).
/// <para>
/// T62e (PRD decision 118, task document 2.9, "The originals' end times"): the same run converts
/// every original that holds a date (<c>latestEndAt</c>, written under T21) to a duration: the
/// date minus the original's last change (<c>UpdatedAt</c>), rounded down to whole minutes
/// (<see cref="StrategyRules.DurationFrom"/>: none at or before it, 1 under a minute, cut to
/// 525,600), and clears the date, by one conditional update per original that changes it only
/// while it still holds the values read. An original that also holds a duration keeps it, and
/// the date is cleared. Neither <c>Version</c> nor <c>UpdatedAt</c> moves: the person changed
/// nothing. With the same fault rule, and safe to run again: it touches only originals with a date.
/// </para>
/// </summary>
public static class StrategyFill
{
    /// <summary>The most negotiations one read takes.</summary>
    public const int ReadSize = 100;

    /// <summary>
    /// Runs the fill on <paramref name="db"/> to its end. A fault in one negotiation (its
    /// transaction rolled back) goes to <paramref name="negotiationFault"/>, and the run goes on
    /// with the next; with none given, as in the migrate step, it is thrown. A fault in a read of
    /// the due negotiations is always thrown.
    /// </summary>
    public static async Task<StrategyFillResult> RunAsync(
        DealowareDbContext db,
        TimeProvider? clock = null,
        Action<Exception>? negotiationFault = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var time = clock ?? TimeProvider.System;
        var marked = 0;
        var copies = 0;
        var failed = 0;
        Guid? after = null;
        while (true)
        {
            var query = Due(db.Negotiations.AsNoTracking());
            if (after is { } last)
                query = query.Where(n => n.Id.CompareTo(last) > 0);

            var due = await query
                .OrderBy(n => n.Id)
                .Select(n => new { n.Id, n.ArtifactId })
                .Take(ReadSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (due.Count == 0)
                break;

            after = due[^1].Id;
            foreach (var n in due)
            {
                try
                {
                    var (wasMarked, copied) = await FillOneAsync(db, n.Id, n.ArtifactId, time, cancellationToken).ConfigureAwait(false);
                    if (wasMarked)
                        marked++;
                    if (copied)
                        copies++;
                }
                // A cancellation is the run's only when its own token asked for it; any other is
                // this negotiation's fault, and the run goes on.
                catch (Exception ex) when (negotiationFault is not null
                                           && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    db.ChangeTracker.Clear();
                    failed++;
                    negotiationFault(ex);
                }
            }
        }

        var (originals, clamped, conversionFailed) = await ConvertOriginalsAsync(db, negotiationFault, cancellationToken).ConfigureAwait(false);
        return new StrategyFillResult(marked, copies) { Failed = failed + conversionFailed, Originals = originals, Clamped = clamped };
    }

    /// <summary>
    /// T62e (task document 2.9): the originals' end-time dates turned into durations, in order of
    /// ID, <see cref="ReadSize"/> at a time. A fault in one original goes to
    /// <paramref name="fault"/> and the run goes on; with none given, it is thrown.
    /// </summary>
    private static async Task<(int Converted, int Clamped, int Failed)> ConvertOriginalsAsync(
        DealowareDbContext db,
        Action<Exception>? fault,
        CancellationToken cancellationToken)
    {
        var converted = 0;
        var clamped = 0;
        var failed = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.Strategies.AsNoTracking().Where(s => s.LatestEndAt != null);
            if (after is { } last)
                query = query.Where(s => s.Id.CompareTo(last) > 0);

            var due = await query
                .OrderBy(s => s.Id)
                .Select(s => new { s.Id, s.LatestEndAt, s.EndsAfterMinutes, s.UpdatedAt })
                .Take(ReadSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (due.Count == 0)
                break;

            after = due[^1].Id;
            foreach (var s in due)
            {
                try
                {
                    var minutes = s.EndsAfterMinutes;
                    var cut = false;
                    if (minutes is null)
                        (minutes, cut) = StrategyRules.DurationFrom(s.LatestEndAt!.Value, s.UpdatedAt);

                    var date = s.LatestEndAt;
                    var held = s.EndsAfterMinutes;
                    var written = await db.Strategies
                        .Where(x => x.Id == s.Id && x.LatestEndAt == date && x.EndsAfterMinutes == held)
                        .ExecuteUpdateAsync(
                            set => set
                                .SetProperty(x => x.EndsAfterMinutes, minutes)
                                .SetProperty(x => x.LatestEndAt, (DateTimeOffset?)null),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (written == 1)
                    {
                        converted++;
                        if (cut)
                            clamped++;
                    }
                }
                catch (Exception ex) when (fault is not null
                                           && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    failed++;
                    fault(ex);
                }
            }
        }

        return (converted, clamped, failed);
    }

    /// <summary>The negotiations the fill takes: unmarked, Open or Paused, not soft-deleted.</summary>
    private static IQueryable<Negotiation> Due(IQueryable<Negotiation> rows)
        => rows.Where(n => n.StrategyCopiedAtStart == false
                           && n.DeletedAt == null
                           && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused));

    /// <summary>One negotiation, in a transaction of its own: whether this run marked it, and whether it made a copy.</summary>
    private static async Task<(bool Marked, bool Copied)> FillOneAsync(
        DealowareDbContext db,
        Guid negotiationId,
        Guid listingId,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // 1. The listing's row, as a detach holds it: any status, removed or not.
        await db.Artifacts
            .Where(a => a.Id == listingId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken)
            .ConfigureAwait(false);

        // 2. The marker, only while the negotiation is still unmarked and live.
        var marked = await Due(db.Negotiations.Where(n => n.Id == negotiationId))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.StrategyCopiedAtStart, true), cancellationToken)
            .ConfigureAwait(false);
        if (marked == 0)
        {
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (false, false);
        }

        // 3. The seller and the copies, read after the holds.
        var negotiation = await db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId)
            .Select(n => new { n.PartyAParticipantId, n.PartyBParticipantId, n.CreatedAt })
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
        var owner = await db.Artifacts.AsNoTracking()
            .Where(a => a.Id == listingId)
            .Select(a => a.OwnerParticipantId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var copied = false;
        if (owner is not null
            && (owner == negotiation.PartyAParticipantId || owner == negotiation.PartyBParticipantId)
            && !await LiveCopies(db, owner, StrategyTargetKind.Negotiation, negotiationId).AnyAsync(cancellationToken).ConfigureAwait(false)
            && await LiveCopies(db, owner, StrategyTargetKind.Listing, listingId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) is { } listingCopy)
        {
            var highest = await db.AttachedStrategies.AsNoTracking()
                .Where(a => a.OwnerParticipantId == owner && a.TargetKind == StrategyTargetKind.Negotiation && a.TargetId == negotiationId)
                .OrderByDescending(a => a.Version)
                .Select(a => (uint?)a.Version)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
            db.AttachedStrategies.Add(AttachedStrategy.CopyAtStart(
                listingCopy, negotiationId, highest is { } h ? h + 1 : 0u, negotiation.CreatedAt, now));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            copied = true;
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (true, copied);
    }

    private static IQueryable<AttachedStrategy> LiveCopies(DealowareDbContext db, string owner, StrategyTargetKind kind, Guid targetId)
        => db.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == owner && a.TargetKind == kind && a.TargetId == targetId && a.DetachedAt == null);
}
