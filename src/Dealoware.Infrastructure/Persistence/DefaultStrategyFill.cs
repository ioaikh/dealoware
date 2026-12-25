using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// What one run of the default fill did (T63 task document 2.13): <see cref="Negotiations"/>
/// passed (the engine's run: marked by it; the migrate step's full pass: every Open or Paused
/// negotiation held), and <see cref="Copies"/> default copies made among them. Counts only: no ID,
/// no value.
/// </summary>
public sealed record DefaultStrategyFillResult(int Negotiations, int Copies)
{
    /// <summary>The negotiations whose fill failed in this run (the engine's run only); the next run tries them again.</summary>
    public int Failed { get; init; }

    /// <summary>The migrate step's full pass: the copies whose not-set bits it cleared beside a value.</summary>
    public int Cleared { get; init; }

    /// <summary>The run's line. It holds counts and nothing else (task document 2.13).</summary>
    public string Line => $"Strategy defaults given: Negotiations={Negotiations}, Copies={Copies}";
}

/// <summary>
/// T63f (E5.8, task document 2.13, 2.15): the fill of the default copies, for the negotiations no
/// start from T63 made: those open when T63 is released, those the previous release starts during
/// a release or after a rollback, and those whose side its detach leaves without a copy. It runs
/// after T62's fill (<see cref="StrategyFill"/>), so an unmarked negotiation gets its listing copy
/// first, and after the seed of the built-ins (<see cref="PlatformDefaultSeed"/>). For each
/// negotiation, in a transaction of its own: the negotiation's row taken by a conditional update;
/// each party's live copy on it read; each side with none given its default copy
/// (<see cref="DefaultStrategyCopies"/>), its version one more than the highest of that side's
/// copies there; then <see cref="DefaultStrategyCopies.StageParametersNeededAsync"/>. Agreed,
/// Closed and Expired negotiations, and soft-deleted ones, are never touched.
/// <list type="bullet">
/// <item><b>The engine's run</b> (<see cref="RunAsync"/>, with <c>full</c> false): the
/// negotiations whose new marker (<c>StrategyDefaultsGiven</c>) is false, through
/// <c>IX_Negotiations_DefaultsNotGiven</c>, <see cref="ReadSize"/> at a time in order of ID; the
/// conditional update sets the marker where it is false and the negotiation is Open or Paused and
/// not soft-deleted (0 rows: nothing to do). A fault in one negotiation goes to the caller and is
/// skipped.</item>
/// <item><b>The migrate step's full pass</b> (<c>full</c> true): every Open or Paused negotiation,
/// marked or not, so a side that the previous release's detach left without a copy gets one
/// before the release serves; the row held by <c>SET "Version" = "Version"</c> with the marker set,
/// where it is Open or Paused and not soft-deleted (0 rows: skipped); and on its copies a
/// <c>NotSet</c> bit whose value column holds a value cleared (task document 2.8: a value can
/// only be the person's, written by the previous release's edit). A fault fails the pass.</item>
/// </list>
/// The marker update moves neither <c>Version</c> nor <c>UpdatedAt</c>: no party changed
/// anything, so the database check leaves the new marker out of its hash
/// (<see cref="DatabaseCheck.UnhashedColumns"/>). The bit clear sets the cleared copy's
/// <c>UpdatedAt</c> to the pass's clock, not its <c>Version</c>, so a copy's <c>NotSet</c> stays in
/// the database check's hash: a copy cleared after the cutoff is left out of the live side's known
/// records (the owner's answer of 25 December 2026, 17:48 ET). Safe to run again: a side with a
/// copy gets none, and a copy with no bit to clear is not written.
/// </summary>
public static class DefaultStrategyFill
{
    /// <summary>The most negotiations one read takes.</summary>
    public const int ReadSize = 100;

    /// <summary>
    /// Runs the fill on <paramref name="db"/> to its end: the engine's run, or with
    /// <paramref name="full"/> the migrate step's full pass. A fault in one negotiation (its
    /// transaction rolled back) goes to <paramref name="negotiationFault"/>, and the run goes on
    /// with the next; with none given, as in the migrate step, it is thrown. A fault in a read of
    /// the due negotiations is always thrown.
    /// </summary>
    public static async Task<DefaultStrategyFillResult> RunAsync(
        DealowareDbContext db,
        bool full,
        TimeProvider? clock = null,
        Action<Exception>? negotiationFault = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var time = clock ?? TimeProvider.System;
        var passed = 0;
        var copies = 0;
        var cleared = 0;
        var failed = 0;
        Guid? after = null;
        while (true)
        {
            var query = Live(db.Negotiations.AsNoTracking());
            if (!full)
                query = query.Where(n => n.StrategyDefaultsGiven == false);
            if (after is { } last)
                query = query.Where(n => n.Id.CompareTo(last) > 0);

            var due = await query
                .OrderBy(n => n.Id)
                .Select(n => n.Id)
                .Take(ReadSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (due.Count == 0)
                break;

            after = due[^1];
            foreach (var id in due)
            {
                try
                {
                    var (wasPassed, made, wasCleared) = await FillOneAsync(db, id, full, time, cancellationToken).ConfigureAwait(false);
                    if (wasPassed)
                        passed++;
                    copies += made;
                    cleared += wasCleared;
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

        return new DefaultStrategyFillResult(passed, copies) { Failed = failed, Cleared = cleared };
    }

    /// <summary>The negotiations a default copy serves: Open or Paused, not soft-deleted.</summary>
    private static IQueryable<Negotiation> Live(IQueryable<Negotiation> rows)
        => rows.Where(n => n.DeletedAt == null
                           && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused));

    /// <summary>One negotiation, in a transaction of its own: whether it was passed, the copies made, the copies whose bits were cleared.</summary>
    private static async Task<(bool Passed, int Made, int Cleared)> FillOneAsync(
        DealowareDbContext db,
        Guid negotiationId,
        bool full,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // The negotiation's row: the engine's run sets the marker only while it is false; the full
        // pass holds the row whatever the marker, and sets it. Neither moves the negotiation's
        // Version or UpdatedAt.
        var target = Live(db.Negotiations.Where(n => n.Id == negotiationId));
        if (!full)
            target = target.Where(n => n.StrategyDefaultsGiven == false);
        var taken = await target
            .ExecuteUpdateAsync(
                s => s.SetProperty(n => n.Version, n => n.Version).SetProperty(n => n.StrategyDefaultsGiven, true),
                cancellationToken)
            .ConfigureAwait(false);
        if (taken == 0)
        {
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (false, 0, 0);
        }

        // The parties, read after the hold. Every read and write of the copies below names them,
        // so each is served by an index that leads with the owner (IX_AttachedStrategies_Side,
        // IX_AttachedStrategies_Live), not by a scan of every copy.
        var negotiation = await db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId)
            .Select(n => new { n.PartyAParticipantId, n.PartyBParticipantId, n.PartyBIntent })
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
        var parties = new[] { negotiation.PartyAParticipantId, negotiation.PartyBParticipantId };

        // The pass's clock: a default copy's AttachedAt, and a cleared copy's UpdatedAt.
        var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());

        // The full pass: a not-set bit beside a value the person wrote is no longer in force
        // (task document 2.8), so it is cleared, on the parties' copies on this negotiation. Only
        // a copy with a bit to clear is written: its UpdatedAt set to the pass's clock, its
        // Version kept, so NotSet stays in the database check's hash (the owner's answer of
        // 25 December 2026, 17:48 ET).
        var cleared = 0;
        if (full)
        {
            cleared = await db.AttachedStrategies
                .Where(a => parties.Contains(a.OwnerParticipantId)
                            && a.TargetKind == StrategyTargetKind.Negotiation
                            && a.TargetId == negotiationId
                            && (((a.NotSet & StrategyParameters.EndTimeBit) != 0 && (a.LatestEndAt != null || a.EndsAfterMinutes != null))
                                || ((a.NotSet & StrategyParameters.LowestValueBit) != 0 && a.LowestValue != null)
                                || ((a.NotSet & StrategyParameters.HighestValueBit) != 0 && a.HighestValue != null)))
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(
                            a => a.NotSet,
                            a => a.NotSet
                                 & ~((a.LatestEndAt != null || a.EndsAfterMinutes != null ? StrategyParameters.EndTimeBit : 0)
                                     | (a.LowestValue != null ? StrategyParameters.LowestValueBit : 0)
                                     | (a.HighestValue != null ? StrategyParameters.HighestValueBit : 0)))
                        .SetProperty(a => a.UpdatedAt, (DateTimeOffset?)now),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        // The parties' live copies.
        var withCopy = await db.AttachedStrategies.AsNoTracking()
            .Where(a => a.TargetKind == StrategyTargetKind.Negotiation
                        && a.TargetId == negotiationId
                        && a.DetachedAt == null
                        && parties.Contains(a.OwnerParticipantId))
            .Select(a => a.OwnerParticipantId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var withoutCopy = parties.Where(p => !withCopy.Contains(p, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();

        var made = 0;
        if (withoutCopy.Count > 0)
        {
            var defaults = new DefaultStrategyCopies(db);
            var copies = await defaults.GiveAsync(negotiationId, NegotiationTypes.Of(negotiation.PartyBIntent), withoutCopy, now, cancellationToken).ConfigureAwait(false);
            await defaults.StageParametersNeededAsync(copies, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            made = copies.Count;
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (true, made, cleared);
    }
}
