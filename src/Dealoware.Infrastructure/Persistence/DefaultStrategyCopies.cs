using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T63f (E5.8, PRD decision 127, task document 2.2, 2.3, 2.8, 2.15): the default copies, made at
/// the fixed points only: the start, a detach on an Open or Paused negotiation, and the fill. The
/// one place that reads a side's default and adds its copy, so the three points make a copy the
/// same way. A default is never looked up at a move: once made, the copy stands alone, as every
/// copy does (PRD decision 104).
/// <para>
/// For each side given, in the caller's transaction, after the caller's hold: the side's own
/// default, the original its participant marked, read with the mark in one statement with no
/// lock (<see cref="IDefaultChoicesRepository.GetMarkedOriginalAsync"/>); only when there is
/// none, the platform defaults in use, read once in one statement with no lock
/// (<see cref="IPlatformDefaultStrategyRepository.ListInUseAsync"/>); the choice made by
/// <see cref="DefaultStrategyFinder.Choose"/> (the built-in from the code when no row is read);
/// for an own default the side's profile defaults read (no lock), and the parameters found by
/// <see cref="DefaultCopyParameters.Of"/>; the copy added by
/// <see cref="AttachedStrategy.DefaultCopy"/> for that side's own participant, without asking the
/// policy (as T62's start copy), its version one more than the highest of that side's copies there
/// (0 when none). Nothing here refuses or waits: the copy is a plain insert of what was read, made
/// after every check of the write that called it. The caller's save writes it.
/// </para>
/// <para>
/// <see cref="StageParametersNeededAsync"/> is the one place where the copies just made reach
/// the event that asks a person for what is not set (2.10). Each of the three points calls it
/// once, with the copies it made, after its own events are staged. It stages on the same context
/// as the write (<see cref="EngineEventLog"/>), so the write's save commits the copies and their
/// events together.
/// </para>
/// </summary>
public sealed class DefaultStrategyCopies
{
    private readonly DealowareDbContext _db;
    private readonly DefaultChoicesRepository _choices;
    private readonly PlatformDefaultStrategyRepository _platform;
    private readonly StrategyDefaultsRepository _profiles;
    private readonly EngineEventLog _events;

    public DefaultStrategyCopies(DealowareDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _choices = new DefaultChoicesRepository(db);
        _platform = new PlatformDefaultStrategyRepository(db);
        _profiles = new StrategyDefaultsRepository(db);
        // T30: parameters-needed, the one event staged here, never names a full bot.
        _events = new EngineEventLog(db, asking: null);
    }

    /// <summary>
    /// Adds a default copy on the negotiation for each of <paramref name="sides"/> (their
    /// participants' subs, each a side with no live copy there), and returns them in that order.
    /// <paramref name="negotiationType"/>: the negotiation's type (<see cref="NegotiationTypes.Of(Negotiation)"/>).
    /// <paramref name="at"/>: the time the copies are made, as stored; their end time counts from it.
    /// </summary>
    public async Task<IReadOnlyList<AttachedStrategy>> GiveAsync(
        Guid negotiationId,
        string negotiationType,
        IReadOnlyList<string> sides,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sides);
        var made = new List<AttachedStrategy>(sides.Count);
        IReadOnlyList<PlatformDefaultStrategy>? inUse = null;
        foreach (var sub in sides)
        {
            var own = await _choices.GetMarkedOriginalAsync(sub, cancellationToken).ConfigureAwait(false);
            PlatformDefaultSource? forType = null;
            PlatformDefaultSource? forOther = null;
            if (own is null)
            {
                inUse ??= await _platform.ListInUseAsync(cancellationToken).ConfigureAwait(false);
                forType = PlatformDefaultSource.FromInUse(inUse.FirstOrDefault(p => p.NegotiationType == negotiationType));
                forOther = PlatformDefaultSource.FromInUse(inUse.FirstOrDefault(p => p.NegotiationType == NegotiationTypes.Other));
            }

            var source = DefaultStrategyFinder.Choose(sub, negotiationType, own, forType, forOther);

            // Answer Q5: an own default's parameters fall back to the person's profile defaults;
            // a platform default's never read them (point I).
            var profile = ParameterDefaults.None;
            if (source.Kind == StrategyDefaultKind.Own
                && await _profiles.GetAsync(sub, cancellationToken).ConfigureAwait(false) is { } row)
                profile = row.Defaults;

            var highest = await _db.AttachedStrategies.AsNoTracking()
                .Where(a => a.OwnerParticipantId == sub
                            && a.TargetKind == StrategyTargetKind.Negotiation
                            && a.TargetId == negotiationId)
                .OrderByDescending(a => a.Version)
                .Select(a => (uint?)a.Version)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            var copy = AttachedStrategy.DefaultCopy(
                source,
                sub,
                negotiationId,
                highest is { } h ? h + 1 : 0u,
                at,
                DefaultCopyParameters.Of(source, profile, at));
            _db.AttachedStrategies.Add(copy);
            made.Add(copy);
        }

        return made;
    }

    /// <summary>
    /// T63f (answer Q1, task document 2.12): after the caller's detach of its copy on a
    /// negotiation, in the detach's transaction and after its hold: when the negotiation, read
    /// now, is Open or Paused and not soft-deleted, the caller's side gets its default copy (the
    /// caller's own default, if marked, else the platform's for the negotiation's type), with the
    /// next version; otherwise nothing is made (an ended negotiation takes no move, point F).
    /// </summary>
    public async Task<IReadOnlyList<AttachedStrategy>> GiveAfterDetachAsync(
        Guid negotiationId,
        string sub,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var listingIntent = await _db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId
                        && (n.PartyAParticipantId == sub || n.PartyBParticipantId == sub)
                        && n.DeletedAt == null
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused))
            .Select(n => n.PartyBIntent)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (listingIntent is null)
            return [];

        return await GiveAsync(negotiationId, NegotiationTypes.Of(listingIntent), [sub], at, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// T63f (answer Q3's follow-ups, task document 2.7): the start's two goal rows, written once
    /// and never changed: the buyer's (party A) as <paramref name="buyerGoal"/> gave it, else the
    /// buyer's profile goal; the seller's (party B) its profile goal; each <c>fair-value</c>, not
    /// picked, when none. The profiles read with no lock; the profile is never changed.
    /// </summary>
    public async Task AddStartGoalsAsync(
        Guid negotiationId,
        string buyerSub,
        string? buyerGoal,
        string sellerSub,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var buyerProfile = buyerGoal is null
            ? (await _choices.GetAsync(buyerSub, cancellationToken).ConfigureAwait(false))?.Goal
            : null;
        var sellerProfile = (await _choices.GetAsync(sellerSub, cancellationToken).ConfigureAwait(false))?.Goal;
        _db.NegotiationSideGoals.Add(NegotiationSideGoal.AtStart(negotiationId, NegotiationSideGoal.SideA, buyerGoal, buyerProfile, at));
        _db.NegotiationSideGoals.Add(NegotiationSideGoal.AtStart(negotiationId, NegotiationSideGoal.SideB, null, sellerProfile, at));
    }

    /// <summary>
    /// The default copies just made by one write (the start, a detach or the fill), in its
    /// transaction and under its hold of the negotiation's row, after that write's own events are
    /// staged (at the start, after <c>negotiation-started</c>, so the event follows it in the
    /// order staged): <c>parameters-needed</c> (task document 2.10) staged for each copy with a
    /// parameter not set, none for a copy with all set. Its actor the side's owner
    /// (<see cref="AttachedStrategy.OwnerParticipantId"/>), so it goes to that owner alone
    /// (<see cref="EngineEvent.IsToItsActorOnly"/>); its reason the copy's source; it names the
    /// negotiation and nothing else: no value, no parameter name, no type. Its time the copy's
    /// <see cref="AttachedStrategy.AttachedAt"/>: it is recorded when the copy is made. Once per
    /// copy: its dedupe key (<see cref="EngineEvent.ParametersNeededKey"/>) read before it is
    /// staged; T17's unique index is the last word.
    /// </summary>
    public async Task StageParametersNeededAsync(IReadOnlyList<AttachedStrategy> made, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(made);
        foreach (var copy in made)
        {
            if (copy.NotSetInForce == 0
                || copy.TargetKind != StrategyTargetKind.Negotiation
                || copy.DefaultKind == StrategyDefaultKind.None)
                continue;

            var dedupeKey = EngineEvent.ParametersNeededKey(copy.Id);
            if (await _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, cancellationToken).ConfigureAwait(false))
                continue;

            _events.Stage(EngineEvent.Record(
                EngineEvent.ParametersNeeded,
                copy.AttachedAt,
                copy.OwnerParticipantId,
                negotiationId: copy.TargetId,
                reason: copy.DefaultKind == StrategyDefaultKind.Platform ? EngineEvent.ReasonPlatformDefault : EngineEvent.ReasonOwnDefault,
                dedupeKey: dedupeKey));
        }
    }
}
