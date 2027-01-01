using Dealoware.Api.Endpoints;
using Dealoware.Api.Moves;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22f (task document 2.6): what an accept's decision found. A refusal by the accept's rules; or
/// the wait, because a waiting row of the offer is already there (<see cref="WaitingId"/>) or for
/// its <see cref="Reasons"/>, with the stop it is the final move under (<see cref="FinalMoveUnder"/>);
/// or, with none of these, the accept takes effect.
/// </summary>
public sealed record AcceptVerdict(
    ToolRefusal? Refusal,
    WaitingAcceptReasons Reasons,
    string? FinalMoveUnder,
    Guid? WaitingId)
{
    /// <summary>The accept waits for its owner (a new wait, or the one already there).</summary>
    public bool Waits => Refusal is null && (WaitingId is not null || Reasons != WaitingAcceptReasons.None);
}

/// <summary>
/// T22f (E5.5, PRD AST-8; task document 2.6, 2.12, 3.4): the doorway accept's decision and its
/// wait path.
/// <list type="number">
/// <item><b>The decision</b> (<see cref="DecideAsync"/>), in 3.4's order after the route's
/// checks: a waiting row of the offer already there is answered, whatever the setting, the copy
/// or a stop now say; then, from the copy that applies to the caller's side, the end time, the
/// unit and the values (403 <c>endTime</c>, <c>unit</c>, <c>guardrails</c>); the stop rows (the
/// side's final move used: 403 with the stop's last-move text; otherwise the accept is its final
/// move and waits, <c>afterStop</c>); the owner's rejection of this offer (403
/// <c>ownerRejected</c>); then the reasons to wait, each recorded: <c>everyAcceptWaits</c> (the
/// setting's row read once, through the caller's context), <c>strategyAsksOwner</c>,
/// <c>termsNotListed</c>, <c>noStrategy</c>, <c>noAmount</c>, <c>afterStop</c>, and T63e's
/// <c>notSet</c> (the copy has a parameter not set) and <c>platformDefault</c> (the copy came from
/// a platform default, whatever the setting and the copy's flag say). It runs twice:
/// as the first read, with no lock, and again inside the transaction that writes, where every row
/// it reads but the setting's is written only under the negotiation's hold.</item>
/// <item><b>The wait path</b> (<see cref="WaitAsync"/>), one transaction: T16's key claim; the
/// negotiation's hold (<c>ClaimOpenAsync</c>: Open, not lapsed); the offer read again (made to the
/// caller, Open); the decision again (a refusal rolls back and refuses; a waiting row already
/// there is answered, nothing added; a decision that loosened meanwhile still waits, for the
/// reasons found before); the waiting row; the side's final-move row when the wait is its final
/// move; <c>approval-needed</c> to the owner; the receipt.</item>
/// </list>
/// </summary>
public sealed class DoorwayAccepts
{
    /// <summary>3.4: the reason of a doorway accept of an offer its owner rejected accepting.</summary>
    public const string OwnerRejectedReason = "ownerRejected";

    /// <summary>3.4: its text.</summary>
    public const string OwnerRejectedText = "Your owner rejected accepting this offer.";

    /// <summary>The outcome of an accept that waits (3.2).</summary>
    public const string Waits = "waits";

    /// <summary>The fixed text of an accept that waits (3.2).</summary>
    public const string WaitsText = "The accept waits for your owner.";

    /// <summary>The fixed text of an accept that took effect.</summary>
    public const string AcceptedText = "Accepted.";

    public static ToolRefusal OwnerRejected { get; } = ToolRefusal.ByRule(OwnerRejectedReason, OwnerRejectedText);

    private readonly IStrategyResolver _strategies;
    private readonly DealowareDbContext _db;
    private readonly AssistantSettings _settings;
    private readonly IEngineSettingRepository _settingRows;
    private readonly INegotiationRepository _negotiations;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly IEngineEventLog _eventLog;
    private readonly TimeProvider _clock;

    public DoorwayAccepts(
        IStrategyResolver strategies,
        DealowareDbContext db,
        AssistantSettings settings,
        IEngineSettingRepository settingRows,
        INegotiationRepository negotiations,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        TimeProvider clock)
    {
        _strategies = strategies;
        _db = db;
        _settings = settings;
        _settingRows = settingRows;
        _negotiations = negotiations;
        _unitOfWork = unitOfWork;
        _eventLog = eventLog;
        _clock = clock;
    }

    /// <summary>The decision of an accept of <paramref name="offer"/> by <paramref name="sub"/> (2.6; 3.4's order).</summary>
    public async Task<AcceptVerdict> DecideAsync(Negotiation negotiation, Offer offer, string sub, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(negotiation);
        ArgumentNullException.ThrowIfNull(offer);

        // A waiting row already there: the owner has been asked, and decides (2.6).
        var waitingId = await _db.WaitingAccepts.AsNoTracking()
            .Where(w => w.OfferId == offer.Id && w.Status == WaitingAccept.Waiting)
            .Select(w => (Guid?)w.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (waitingId is not null)
            return new AcceptVerdict(null, WaitingAcceptReasons.None, null, waitingId);

        var reasons = WaitingAcceptReasons.None;
        var applied = await _strategies.ForSideAsync(negotiation.Id, sub, cancellationToken);
        var guardrails = applied?.Copy.Guardrails;
        if (applied is null)
        {
            // Point A: with no copy an accept waits; it is never refused for it.
            reasons |= WaitingAcceptReasons.NoStrategy;
        }
        else
        {
            // 2.4's rules for an accept: the end time, the unit, the values.
            var copy = applied.Copy;
            var end = guardrails!.LatestEndAt
                      ?? (copy.EndsAfterMinutes is { } minutes ? StrategyRules.EndOf(negotiation.CreatedAt, minutes) : null);
            if (end is { } endsAt && _clock.GetUtcNow() >= endsAt)
                return Refused(DoorwayRefusals.EndTime);
            if (guardrails.Currency is { } unit && offer.Currency is { } currency
                && !string.Equals(unit, currency, StringComparison.OrdinalIgnoreCase))
                return Refused(DoorwayRefusals.Unit);
            if (offer.Amount is { } amount
                && ((guardrails.LowestValue is { } lowest && amount < lowest)
                    || (guardrails.HighestValue is { } highest && amount > highest)))
                return Refused(DoorwayRefusals.Outside);
        }

        // The stop rows (2.4, rules 7 and 8; question 6): after a stop the accept is the side's
        // final move, and waits; once that move is used it is refused.
        var side = DoorwayGuard.SideOf(negotiation, sub);
        var stops = await _db.DoorwayStops.AsNoTracking()
            .Where(s => s.NegotiationId == negotiation.Id && (s.Side == side || s.Side == DoorwaySide.Both))
            .Select(s => s.Side)
            .ToListAsync(cancellationToken);
        string? finalMoveUnder = null;
        if (stops.Count > 0)
        {
            var stop = stops.Contains(side) ? DoorwayStop.RoundLimit : DoorwayStop.Repeat;
            if (await _db.DoorwayFinalMoves.AsNoTracking().AnyAsync(m => m.NegotiationId == negotiation.Id && m.Side == side, cancellationToken))
                return Refused(DoorwayRefusals.Stopped(stop, finalMoveUsed: true));
            finalMoveUnder = stop;
            reasons |= WaitingAcceptReasons.AfterStop;
        }

        // Question 7 (a): the owner rejected accepting this offer.
        if (await _db.WaitingAccepts.AsNoTracking().AnyAsync(w => w.OfferId == offer.Id && w.Status == WaitingAccept.Rejected, cancellationToken))
            return Refused(OwnerRejected);

        if (await _settings.EveryAcceptWaitsAsync(_settingRows, cancellationToken))
            reasons |= WaitingAcceptReasons.EveryAcceptWaits;
        if (guardrails is { AcceptNeedsOwner: true })
            reasons |= WaitingAcceptReasons.StrategyAsksOwner;
        if (!string.IsNullOrWhiteSpace(offer.Terms) && !(guardrails?.AcceptedTerms ?? AcceptedTerms.None).Lists(offer.Terms))
            reasons |= WaitingAcceptReasons.TermsNotListed;
        if (offer.Amount is null && guardrails is not null
            && (guardrails.LowestValue is not null || guardrails.HighestValue is not null || guardrails.Currency is not null))
            reasons |= WaitingAcceptReasons.NoAmount;

        // T63e (T63 task document 2.8): with a parameter not set no amount could be judged, so the
        // accept waits for the person; it is never refused for it.
        if (applied is not null && applied.Copy.NotSetInForce != 0)
            reasons |= WaitingAcceptReasons.NotSet;

        // T63e (T63 task document 2.9): an engine rule, not only the copy's flag: on a copy made
        // from a platform default every accept waits, until the person attaches their own.
        if (applied is not null && applied.Copy.DefaultKind == StrategyDefaultKind.Platform)
            reasons |= WaitingAcceptReasons.PlatformDefault;

        return new AcceptVerdict(null, reasons, finalMoveUnder, null);
    }

    private static AcceptVerdict Refused(ToolRefusal refusal) => new(refusal, WaitingAcceptReasons.None, null, null);

    /// <summary>
    /// The wait path (2.6, 2.12): one transaction, as the class says. <paramref name="earlier"/> is
    /// the decision that chose this path; its reasons are recorded when the decision made again
    /// finds none (it loosened meanwhile: the accept still waits). Sets
    /// <paramref name="state"/>'s final move, so a lost race on the side's final-move key is
    /// answered as the other final moves' (the runner's catch). The answer's fields are checked
    /// against <paramref name="tool"/>'s declarations before the commit (2.2, step 5), as the
    /// runner's answer of an accept that took effect, so a wait never commits with an answer the
    /// gateway would refuse.
    /// </summary>
    public async Task<MoveResult> WaitAsync(
        AgentTool tool,
        DealKey? key,
        DoorwayCaller caller,
        Guid offerId,
        Guid negotiationId,
        AcceptVerdict earlier,
        DoorwayMoveState state,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(state);

        MoveResult? refused = null;
        MoveResult? answer = null;
        var waited = await _unitOfWork.ExecuteAsync(
            async ct =>
            {
                await DealIdempotency.ClaimAsync(key, ct);
                var now = DateTimeOffset.UtcNow;
                if (await _negotiations.ClaimOpenAsync(negotiationId, now, ct) != 1)
                    return false;

                var negotiation = await _db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId, ct);
                var offer = await _db.Offers.AsNoTracking().SingleOrDefaultAsync(o => o.Id == offerId && o.NegotiationId == negotiationId, ct);
                if (offer is null || offer.ToParticipantId != caller.Sub)
                {
                    refused = MoveResult.NotFound();
                    return false;
                }

                if (offer.Status != OfferStatus.Open)
                {
                    refused = MoveResult.Conflict($"Offer is {offer.Status}, cannot accept");
                    return false;
                }

                var verdict = await DecideAsync(negotiation, offer, caller.Sub, ct);
                state.NegotiationId = negotiationId;
                state.Side = DoorwayGuard.SideOf(negotiation, caller.Sub);
                if (verdict.Refusal is { } refusal)
                {
                    state.Refusal = refusal;
                    refused = MoveResult.Refused(refusal.Status, refusal);
                    return false;
                }

                Guid waitingId;
                if (verdict.WaitingId is { } existing)
                {
                    // One already waiting: answered, nothing added, no one told again.
                    waitingId = existing;
                }
                else
                {
                    var reasons = verdict.Reasons != WaitingAcceptReasons.None ? verdict.Reasons : earlier.Reasons;
                    if (reasons == WaitingAcceptReasons.None)
                        throw new InvalidOperationException("The wait path records the reasons it waits for.");

                    var row = WaitingAccept.Record(offerId, negotiationId, caller.ParticipantId, caller.BotId, reasons, now);
                    _db.WaitingAccepts.Add(row);
                    waitingId = row.Id;

                    // Question 6: the wait is a stopped side's final move; its key refuses a second.
                    if (verdict.FinalMoveUnder is { } stop)
                    {
                        state.FinalMoveUnder = stop;
                        _db.DoorwayFinalMoves.Add(DoorwayFinalMove.Record(
                            negotiationId, state.Side, DoorwayFinalMove.Accept, offerId, caller.BotId, now));
                    }

                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.ApprovalNeeded, now, caller.Sub, negotiationId: negotiationId, offerId: offerId,
                        amount: offer.Amount, currency: offer.Currency, doorwayBotId: caller.BotId));
                }

                var receipt = WaitsReceipt(waitingId, offerId, negotiationId);
                if (!tool.DeclaresAccess(WaitsFieldClass, FieldAction.Read) || !tool.DeclaresAccess(FieldClass.OfferNegotiationId, FieldAction.Read))
                    throw new InvalidOperationException("A doorway move's answer holds a class its tool does not declare.");
                DealIdempotency.Fill(key, StatusCodes.Status200OK, receipt, null, negotiationId, offerId);
                answer = MoveResult.Answered(StatusCodes.Status200OK, receipt);
                return true;
            },
            cancellationToken);

        if (refused is not null)
            return refused;
        if (!waited)
            return MoveResult.Conflict(await OfferEndpoints.LostRaceAnswerAsync(_negotiations, negotiationId, OfferEndpoints.PausedRefusal, cancellationToken));
        return answer!;
    }

    /// <summary>3.2: the class of what an accept that waits answers, but the negotiation's ID.</summary>
    public static FieldClass WaitsFieldClass => FieldClass.DoorwayFacts;

    /// <summary>3.2: an accept that waits answers the waiting accept's ID, the offer's ID and <c>waiting</c>; T67: and the negotiation's ID.</summary>
    public static DoorwayMoveReceipt WaitsReceipt(Guid waitingId, Guid offerId, Guid negotiationId) => new()
    {
        Outcome = Waits,
        Fields =
        [
            new DoorwayStoredField { Name = "waitingAcceptId", FieldClass = WaitsFieldClass.Name, Value = waitingId },
            new DoorwayStoredField { Name = "offerId", FieldClass = WaitsFieldClass.Name, Value = offerId },
            new DoorwayStoredField { Name = "status", FieldClass = WaitsFieldClass.Name, Value = WaitingAccept.Waiting },
            new DoorwayStoredField { Name = "negotiationId", FieldClass = FieldClass.OfferNegotiationId.Name, Value = negotiationId }
        ]
    };
}
