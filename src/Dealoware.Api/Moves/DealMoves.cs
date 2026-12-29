using System.Text.Json.Nodes;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Platform;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Moves;

/// <summary>
/// T22b (task document 2.2, "The same code as the public API (E5.3)"; 2.16, the first row): the
/// six deal moves, moved out of their route handlers unchanged: place
/// (<c>POST /negotiations/{id}/offers</c>), counter, accept, decline, withdraw (question 20 (a))
/// and close. Each holds exactly its route's checks, its statements and their order, after
/// sign-in and T16's <c>Begin</c>, which stay in the route with the binding of the body and the
/// mapping of the result to its answer; and each answers a neutral <see cref="MoveResult"/>. So
/// the doorway (T22e1, T22f) and the routes run the same code, and no public answer changes
/// (T22-27).
/// <para>
/// Each move takes a <see cref="MoveOrigin"/>: by hand (every public route), or the doorway, with
/// the assistant bot written to the history's <c>DoorwayBotId</c> and, from T64, to the move's own
/// event (E7.1), and the hooks at their fixed points (after the replay, the guard, the final-move
/// write, the answer builder, the accept's decision hook, the approval's final write). By hand,
/// every hook is a no-op and both columns are null. The doorway close alone takes the
/// negotiation's hold first in its transaction
/// (<see cref="INegotiationRepository.HoldAnyStatusAsync"/>; 2.4, point L); the public close is
/// unchanged.
/// </para>
/// </summary>
public sealed class DealMoves
{
    private readonly INegotiationRepository _negotiations;
    private readonly IOfferRepository _offers;
    private readonly IArtifactRepository _artifacts;
    private readonly IListingReservationRepository _reservations;
    private readonly IAcceptGrantRepository _acceptGrants;
    private readonly IAfterDealRule _afterDealRule;
    private readonly IParticipantRepository _participants;
    private readonly IFieldPolicy _fieldPolicy;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly DealowareDbContext _db;
    private readonly IEngineEventLog _eventLog;
    private readonly EventSigner _signer;
    private readonly PlatformSettings _platform;
    private readonly IListingHoldRepository _holds;

    public DealMoves(
        INegotiationRepository negotiations,
        IOfferRepository offers,
        IArtifactRepository artifacts,
        IListingReservationRepository reservations,
        IAcceptGrantRepository acceptGrants,
        IAfterDealRule afterDealRule,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        EventSigner signer,
        PlatformSettings platform,
        IListingHoldRepository holds)
    {
        _negotiations = negotiations;
        _offers = offers;
        _artifacts = artifacts;
        _reservations = reservations;
        _acceptGrants = acceptGrants;
        _afterDealRule = afterDealRule;
        _participants = participants;
        _fieldPolicy = fieldPolicy;
        _unitOfWork = unitOfWork;
        _db = db;
        _eventLog = eventLog;
        _signer = signer;
        _platform = platform;
        _holds = holds;
    }

    /// <summary>The holding index's columns as SQLite's message names them (T13 spec §4.3).</summary>
    private const string HoldingIndexColumns = ListingReservation.TableName + "." + nameof(ListingReservation.ArtifactId);

    /// <summary>T13 spec §12, row 5, as the accept answers a lost reservation.</summary>
    private static string AgreedElsewhere => OfferEndpoints.AgreedElsewhere;

    // ---- place ----------------------------------------------------------------------------------

    /// <summary>
    /// The place of <c>POST /negotiations/{id}/offers</c>, as its handler ran it (T10, T13, T15,
    /// T16, T17): the party read (404); T16's replay; the after-replay hook; the expiry on read and
    /// the status refusals (409); the caller's open offer (400); the offer made (400 for its faults);
    /// then one transaction: the key's claim, the listing's claim at the content version read, the
    /// negotiation's hold (<c>ClaimOpenAsync</c>), <b>the guard</b>, the offer, the open-offer slot,
    /// the <c>placed</c> entry, <c>offer-placed</c>, the receipt. 201 with the offer.
    /// </summary>
    public async Task<MoveResult> PlaceAsync(
        MoveOrigin origin,
        string sub,
        Guid negotiationId,
        decimal? amount,
        string? currency,
        string? terms,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);

        var negotiation = await _negotiations.GetByIdForPartyAsync(negotiationId, sub, cancellationToken);
        if (negotiation is null)
            return MoveResult.NotFound();

        // T16 (E3.4): a stored answer, once the caller is known to see the negotiation.
        if (await DealIdempotency.ReplayAsync(origin.Key, cancellationToken) is { } replay)
            return MoveResult.Replayed(replay);

        var point = new MovePoint(DealMove.Place, sub, negotiation, null, null);
        if (await origin.AfterReplay(point, cancellationToken) is { } afterReplay)
            return afterReplay;

        if (await ExpiryOnRead.ApplyAsync(negotiation, _db, cancellationToken))
        {
            return MoveResult.Conflict("Negotiation has expired");
        }

        if (OfferEndpoints.StatusRefusal(negotiation.Status) is { } statusRefusal)
            return MoveResult.Conflict(statusRefusal);

        if (negotiation.Status != NegotiationStatus.Open)
            return MoveResult.Conflict($"Negotiation is {negotiation.Status}, cannot place offer");

        if (negotiation.HasOpenOfferFrom(sub))
            return MoveResult.Invalid(["You already have an open offer in this negotiation"]);

        var toParticipantId = negotiation.GetOtherParty(sub)!;

        // T10 (spec §5.8, §11.3): the offer records the listing's content version it is made
        // against, and that version is what its transaction claims on the listing row.
        var contentVersion = await _artifacts.GetContentVersionAsync(negotiation.ArtifactId, cancellationToken);

        var (offer, errors) = Offer.Create(
            negotiation.Id,
            sub,
            toParticipantId,
            amount,
            currency,
            terms,
            contentVersion);

        if (errors.Count > 0)
            return MoveResult.Invalid(errors.ToArray());

        // One transaction whose first statement claims the listing at that content version. A
        // material edit that got in first makes the claim match nothing: the transaction rolls
        // back and the engine answers 409 (ListingClaims). One that comes after waits for this
        // commit, and its cancel then sees this offer. T13 (spec §6.1): then the negotiation is
        // claimed while Open and not lapsed, so no offer gets into a negotiation that has just
        // become Agreed or Paused; matching nothing, it rolls back and the answer is read again
        // from the negotiation (§6.2). T15 (E3.8): the offer holds the party's open-offer slot in
        // the same transaction, after freeing a slot the previous release left held for an offer
        // no longer Open; a second offer that passed the check above at the same time breaks the
        // slot's unique index and gets the check's answer. T16: a key's claim comes before the
        // listing's; the offer's placed entry and the key's answer are saved with the offer.
        // T22b: the guard's point is right after the negotiation's hold (task document 2.4).
        var response = NegotiationMapper.ToOfferResponse(offer!);
        var location = $"/offers/{offer!.Id}";
        point = point with { NewOffer = offer };
        MoveResult? refused = null;
        MoveResult? answer = null;
        bool placed;
        try
        {
            placed = await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await DealIdempotency.ClaimAsync(origin.Key, ct);
                    await ListingClaims.ForOfferAsync(_artifacts, negotiation.ArtifactId, contentVersion, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await _negotiations.ClaimOpenAsync(negotiation.Id, now, ct) != 1)
                        return false;
                    if (await origin.Guard(point, ct) is { } guardRefusal)
                    {
                        refused = guardRefusal;
                        return false;
                    }

                    await _offers.AddAsync(offer!, ct);
                    await _offers.ReleaseStaleOpenSlotAsync(offer!.NegotiationId, offer.FromParticipantId, now, ct);
                    _offers.HoldOpenSlot(OfferOpenSlot.Hold(offer.NegotiationId, offer.FromParticipantId, offer.Id, now));
                    _offers.RecordHistory(offer, OfferHistoryEntry.Placed, sub, now, origin.DoorwayBotId);
                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.OfferPlaced, now, sub, negotiationId: offer.NegotiationId, offerId: offer.Id,
                        amount: offer.Amount, currency: offer.Currency, doorwayBotId: origin.DoorwayBotId));
                    answer = Fill(origin, new MoveAnswer(point, StatusCodes.Status201Created, response, location, offer.NegotiationId, offer.Id), null);
                    return true;
                },
                cancellationToken);
        }
        catch (Exception ex) when (OfferEndpoints.IsOpenSlotTaken(ex))
        {
            return MoveResult.Invalid(["You already have an open offer in this negotiation"]);
        }

        if (refused is not null)
            return refused;

        if (!placed)
            return MoveResult.Conflict(await OfferEndpoints.LostRaceAnswerAsync(_negotiations, negotiation.Id, OfferEndpoints.PausedRefusal, cancellationToken));

        return answer!;
    }

    // ---- counter --------------------------------------------------------------------------------

    /// <summary>
    /// The counter of <c>POST /offers/{id}/counter</c>, as its handler ran it (T10, T13, T15, T16,
    /// T17): the offer and negotiation read for the party, the offer made to the caller (404);
    /// T16's replay; the after-replay hook; the expiry on read, the status refusals and the offer
    /// Open (409); the caller's other open offer (400); the counter made (400 for its faults); then
    /// one transaction: the key's claim, the listing's claim, the negotiation's hold, <b>the
    /// guard</b>, the original to Superseded, the counter, the open-offer slot, the
    /// <c>countered</c> entry, <c>offer-countered</c>, the receipt. 201 with the counter.
    /// </summary>
    public async Task<MoveResult> CounterAsync(
        MoveOrigin origin,
        string sub,
        Guid offerId,
        decimal? amount,
        string? currency,
        string? terms,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var id = offerId;

        var offer = await _offers.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return MoveResult.NotFound();

        var negotiation = await _negotiations.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return MoveResult.NotFound();

        if (offer.ToParticipantId != sub)
            return MoveResult.NotFound();

        if (await DealIdempotency.ReplayAsync(origin.Key, cancellationToken) is { } replay)
            return MoveResult.Replayed(replay);

        var point = new MovePoint(DealMove.Counter, sub, negotiation, offer, null);
        if (await origin.AfterReplay(point, cancellationToken) is { } afterReplay)
            return afterReplay;

        if (await ExpiryOnRead.ApplyAsync(negotiation, _db, cancellationToken))
        {
            return MoveResult.Conflict("Negotiation has expired");
        }

        if (OfferEndpoints.StatusRefusal(negotiation.Status) is { } statusRefusal)
            return MoveResult.Conflict(statusRefusal);

        if (negotiation.Status != NegotiationStatus.Open)
            return MoveResult.Conflict($"Negotiation is {negotiation.Status}, cannot counter offer");

        if (offer.Status != OfferStatus.Open)
            return MoveResult.Conflict($"Offer is {offer.Status}, cannot counter");

        var existingOpenOffer = (await _offers.GetOpenByNegotiationAsync(negotiation.Id, cancellationToken))
            .FirstOrDefault(o => o.FromParticipantId == sub && o.Id != id);
        if (existingOpenOffer is not null)
            return MoveResult.Invalid(["You already have an open offer. Cancel or have it declined/countered first."]);

        // T10 (spec §5.8, §11.3): the counter records the listing's content version it is made
        // against, and that version is what its transaction claims on the listing row.
        var contentVersion = await _artifacts.GetContentVersionAsync(negotiation.ArtifactId, cancellationToken);

        var (counterOffer, errors) = Offer.Create(
            negotiation.Id,
            sub,
            offer.FromParticipantId,
            amount,
            currency,
            terms,
            contentVersion);

        if (errors.Count > 0)
            return MoveResult.Invalid(errors.ToArray());

        // One transaction whose first statement claims the listing at that content version. A
        // material edit that got in first makes the claim match nothing (and has cancelled the
        // original): the transaction rolls back, no counter is stored, and the engine answers
        // 409. T13 (spec §6.1): then the negotiation is claimed while Open and not lapsed, and
        // the original is superseded by a conditional write at the version read (moved inside
        // the transaction); either matching nothing rolls back, and the answer is read again
        // from the negotiation (§6.2). T15 (E3.8): the counter holds the counterer's open-offer
        // slot in the same transaction, after freeing a slot the previous release left held for
        // an offer no longer Open; the superseded offer's slot is released by its move.
        // T16: a key's claim before the listing's; a superseded entry for the original and a
        // countered entry for the counter, both by the counterer. T22b: the guard's point is right
        // after the negotiation's hold, before the original is superseded (task document 2.4).
        var negotiationId = negotiation.Id;
        var originalVersion = offer.Version;
        var response = NegotiationMapper.ToOfferResponse(counterOffer!);
        var location = $"/offers/{counterOffer!.Id}";
        point = point with { NewOffer = counterOffer };
        MoveResult? refused = null;
        MoveResult? answer = null;
        bool countered;
        try
        {
            countered = await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await DealIdempotency.ClaimAsync(origin.Key, ct);
                    await ListingClaims.ForOfferAsync(_artifacts, negotiation.ArtifactId, contentVersion, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await _negotiations.ClaimOpenAsync(negotiationId, now, ct) != 1)
                        return false;
                    if (await origin.Guard(point, ct) is { } guardRefusal)
                    {
                        refused = guardRefusal;
                        return false;
                    }

                    if (await _offers.MoveOpenOfferAsync(id, originalVersion, OfferStatus.Superseded, now, sub, origin.DoorwayBotId, ct) != 1)
                        return false;

                    await _offers.AddAsync(counterOffer!, ct);
                    await _offers.ReleaseStaleOpenSlotAsync(counterOffer!.NegotiationId, counterOffer.FromParticipantId, now, ct);
                    _offers.HoldOpenSlot(OfferOpenSlot.Hold(
                        counterOffer.NegotiationId, counterOffer.FromParticipantId, counterOffer.Id, now));
                    _offers.RecordHistory(counterOffer, OfferHistoryEntry.Countered, sub, now, origin.DoorwayBotId);
                    // T17 (E7.1): one event for the counter: the new offer, and the one it replaces.
                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.OfferCountered, now, sub, negotiationId: negotiationId, offerId: counterOffer.Id,
                        replacesOfferId: id, amount: counterOffer.Amount, currency: counterOffer.Currency,
                        doorwayBotId: origin.DoorwayBotId));
                    answer = Fill(origin, new MoveAnswer(point, StatusCodes.Status201Created, response, location, negotiationId, counterOffer.Id), null);
                    return true;
                },
                cancellationToken);
        }
        catch (Exception ex) when (OfferEndpoints.IsOpenSlotTaken(ex))
        {
            return MoveResult.Invalid(["You already have an open offer. Cancel or have it declined/countered first."]);
        }

        if (refused is not null)
            return refused;

        if (!countered)
            return MoveResult.Conflict(await OfferEndpoints.LostRaceAnswerAsync(_negotiations, negotiationId, OfferEndpoints.PausedRefusal, cancellationToken));

        return answer!;
    }

    // ---- accept ---------------------------------------------------------------------------------

    /// <summary>
    /// The accept of <c>POST /offers/{id}/accept</c>, T13's single path as its handler ran it (with
    /// T16, T17, T20 and T21): the offer and negotiation read for the party, the offer made to the
    /// caller (404); T16's replay; the after-replay hook; the expiry on read, the status refusals
    /// and the offer Open (409); the verified-email rule (403, 409); then one transaction: the key's
    /// claim, the listing's claim and read, T61's open hold (409), the negotiation to Agreed at the version read,
    /// <b>the decision hook</b>, the after-deal rule, the single path (the reservation, the other
    /// negotiations paused and expired, their offers cancelled), the offer to Accepted and the
    /// others cancelled, the two contact grants, the signed deal, <b>the approval's final
    /// write</b>, the answer and the receipt (without the other party's contact). 200 with the
    /// accept's answer.
    /// </summary>
    public async Task<MoveResult> AcceptAsync(
        MoveOrigin origin,
        string sub,
        Guid offerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var id = offerId;
        var verifiedEmailRule = _platform.VerifiedEmailRuleApplies;

        var offer = await _offers.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return MoveResult.NotFound();

        var negotiation = await _negotiations.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return MoveResult.NotFound();

        if (offer.ToParticipantId != sub)
            return MoveResult.NotFound();

        if (await DealIdempotency.ReplayAsync(origin.Key, cancellationToken) is { } replay)
            return MoveResult.Replayed(replay);

        var point = new MovePoint(DealMove.Accept, sub, negotiation, offer, null);
        if (await origin.AfterReplay(point, cancellationToken) is { } afterReplay)
            return afterReplay;

        if (await ExpiryOnRead.ApplyAsync(negotiation, _db, cancellationToken))
        {
            return MoveResult.Conflict("Negotiation has expired");
        }

        if (OfferEndpoints.StatusRefusal(negotiation.Status) is { } statusRefusal)
            return MoveResult.Conflict(statusRefusal);

        if (negotiation.Status != NegotiationStatus.Open)
            return MoveResult.Conflict($"Negotiation is {negotiation.Status}, cannot accept offer");

        if (offer.Status != OfferStatus.Open)
            return MoveResult.Conflict($"Offer is {offer.Status}, cannot accept");

        // T22f: the accept's first read, after the route's checks and before the verified-email
        // rule (task document 2.6, 3.4). No-op by hand.
        if (await origin.AcceptFirstRead(point, cancellationToken) is { } firstRead)
            return firstRead;

        if (await VerifiedEmailRefusalAsync(sub, offer.FromParticipantId, cancellationToken) is { } unverified)
            return unverified;

        var negotiationId = negotiation.Id;
        var negotiationVersion = negotiation.Version;
        var offerVersion = offer.Version;
        var artifactId = negotiation.ArtifactId;
        var partyA = negotiation.PartyAParticipantId;
        var partyB = negotiation.PartyBParticipantId;
        var offeror = offer.FromParticipantId;
        var amount = offer.Amount;
        var currency = offer.Currency;
        var terms = offer.Terms;
        string? refusal = null;
        MoveResult? refused = null;
        MoveResult? answer = null;

        bool agreed;
        try
        {
            agreed = await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    // T16 (E3.4): a key's claim first, so a twin of this request waits on it.
                    await DealIdempotency.ClaimAsync(origin.Key, ct);
                    var now = DateTimeOffset.UtcNow;

                    // 1 and 2: the listing row, claimed in any status while not removed, then
                    // its status, kind and owner, from the claimed row.
                    if (await _artifacts.ClaimForAcceptAsync(artifactId, ct) != 1)
                        return false;
                    var listing = await _artifacts.GetClaimedForAcceptAsync(artifactId, ct);
                    if (listing is null)
                        return false;

                    // T61 (task document 2.6): no accept while the listing has an open hold, for
                    // a single item and a repeatable listing, Held or Paused, by hand, at the
                    // doorway and at an approval; before the after-deal rule is asked. Every write
                    // of a hold takes the listing's row first, which the claim above holds.
                    if (await _holds.GetOpenAsync(artifactId, ct) is not null)
                    {
                        refusal = OfferEndpoints.ListingOnHold;
                        return false;
                    }

                    // 3: the negotiation to Agreed, at the version read, Open, not lapsed.
                    if (await _negotiations.AgreeAsync(negotiationId, negotiationVersion, now, ct) != 1)
                        return false;

                    // T28 (E4.1, E4.3): the row is held, so no change of a side's contact email comes
                    // after this read; one that came first is seen. From here on these are the deal's.
                    var contacts = await FixContactsAsync(negotiationId, verifiedEmailRule, ct);

                    // T22b: the decision hook, right after AgreeAsync holds the negotiation (task
                    // document 2.6, 2.12).
                    if (await origin.AcceptDecision(point, ct) is { } decision)
                    {
                        refused = decision;
                        return false;
                    }

                    // 4: single by its kind; a repeatable one only when the after-deal rule says so.
                    var single = listing.Kind == ListingKind.Single;
                    var reason = ReservationReason.ListingKind;
                    if (!single)
                    {
                        single = await _afterDealRule.TreatAsSingleAsync(
                            new AfterDealQuestion(artifactId, listing.OwnerParticipantId, negotiationId, id), ct);
                        reason = ReservationReason.AfterDealRule;
                    }

                    // 5: the single path.
                    if (single)
                    {
                        if (listing.Status == ListingStatus.Reserved)
                        {
                            refusal = AgreedElsewhere;
                            return false;
                        }

                        var ownerIsAParty = listing.OwnerParticipantId == partyA || listing.OwnerParticipantId == partyB;
                        if (!ownerIsAParty || !listing.Reserve(now))
                        {
                            refusal = OfferEndpoints.CannotReserve;
                            return false;
                        }

                        await _reservations.HoldAsync(
                            ListingReservation.Hold(artifactId, negotiationId, id, reason, now), ct);
                        // T17 (E7.1): the events in the order of the moves. The acceptor
                        // reserved the listing and paused the others; the end time expired
                        // the lapsed ones, and their offers end with them.
                        _eventLog.StageListing(EngineEvent.ListingReserved, artifactId, now, sub);
                        var paused = await _negotiations.PauseOthersOnListingAsync(artifactId, negotiationId, now, ct);
                        foreach (var other in paused)
                            _eventLog.Stage(EngineEvent.Record(EngineEvent.NegotiationPaused, now, sub, negotiationId: other));
                        var expired = await _negotiations.ExpireLapsedOthersOnListingAsync(artifactId, negotiationId, now, ct);
                        _eventLog.StageMoved(new NegotiationsMoved(expired, [], []), now, sub, EngineEvent.ReasonNegotiationEnded);
                        await _offers.CancelOpenOffersOfNegotiationsAsync(
                            expired, null, now, OfferHistoryEntry.EngineActor, EngineEvent.ReasonNegotiationEnded, doorwayBotId: null, ct);
                    }

                    // 6 and 7: the offer to Accepted; the negotiation's other open offers cancelled.
                    // T16 (E3.7): an accepted entry by the acceptor, a cancelled one by the engine for each other.
                    if (await _offers.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Accepted, now, sub, origin.DoorwayBotId, ct) != 1)
                        return false;
                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.OfferAccepted, now, sub, negotiationId: negotiationId, offerId: id,
                        amount: amount, currency: currency, doorwayBotId: origin.DoorwayBotId));
                    await _offers.CancelOpenOffersOfNegotiationsAsync(
                        [negotiationId], id, now, OfferHistoryEntry.EngineActor, EngineEvent.ReasonOtherOfferAccepted, doorwayBotId: null, ct);

                    // 8: the two contact grants, saved by the unit of work before it commits.
                    var (acceptorToOfferor, offerorToAcceptor) = AcceptGrant.CreatePair(id, negotiationId, sub, offeror);
                    await _acceptGrants.AddRangeAsync(new[] { acceptorToOfferor, offerorToAcceptor }, ct);

                    // T17 (E4.4): the signed deal and its event, with the emails the grants
                    // just made release.
                    await SignedDeal.StageAsync(
                        _db, _eventLog, _signer, _artifacts, _participants, _fieldPolicy, verifiedEmailRule,
                        new SignedDeal.Accepted(
                            negotiationId, id, artifactId, now, amount, currency, terms,
                            partyA, partyB, listing.OwnerParticipantId, sub),
                        [acceptorToOfferor, offerorToAcceptor],
                        contacts,
                        ct);

                    // T22b: the approval's final write, in the accept's transaction after its
                    // writes (task document 2.6, 2.12).
                    if (await origin.ApprovalWrite(point, ct) is { } approval)
                    {
                        refused = approval;
                        return false;
                    }

                    // The answer, built before the commit so a key's receipt holds it; the stored
                    // copy without the other party's contact email. T22f (T22b's hand-off): at the
                    // doorway, whose answer builder keeps only the offer's own fields, the other
                    // party is not read: the offer's answer, shown Accepted (2.3: no contact to an
                    // assistant).
                    var routeAnswer = origin.IsDoorway
                        ? AcceptedOffer(offer)
                        : await AcceptAnswerAsync(offer, contacts, verifiedEmailRule, ct);
                    answer = Fill(origin, new MoveAnswer(point, StatusCodes.Status200OK, routeAnswer, null, negotiationId, id), OfferEndpoints.WithoutContactEmail);
                    return true;
                },
                cancellationToken);
        }
        catch (Exception ex) when (DatabaseErrors.IsUniqueViolationOfIndex(ex, ListingReservation.HoldingIndexName, HoldingIndexColumns))
        {
            // Another accept reserved the item first (spec §4.3, "The unique violation").
            return MoveResult.Conflict(AgreedElsewhere);
        }

        if (refused is not null)
            return refused;

        if (!agreed)
            return MoveResult.Conflict(refusal ?? await OfferEndpoints.LostRaceAnswerAsync(_negotiations, negotiationId, AgreedElsewhere, cancellationToken));

        return answer!;
    }

    /// <summary>
    /// T20 (question 2 (a), PRD CON-5, task document 2.7): under the verified-email rule, an accept
    /// that would otherwise pass is refused while either party has no verified mark, before anything
    /// is stored (T16 stores no refusal): 403 when the accepting caller has none, 409 when the
    /// offer's maker has none. A mark is never removed, so what is read here holds to the commit.
    /// T22f (task document 2.6): also asked before a waiting accept is recorded. Null when the rule
    /// does not apply or both are marked.
    /// </summary>
    public async Task<MoveResult?> VerifiedEmailRefusalAsync(string sub, string offeror, CancellationToken cancellationToken)
    {
        if (!_platform.VerifiedEmailRuleApplies)
            return null;
        if (!await _participants.HasVerifiedContactEmailAsync(sub, cancellationToken))
            return MoveResult.Forbidden(OfferEndpoints.VerifiedEmailNeededToAccept);
        if (!await _participants.HasVerifiedContactEmailAsync(offeror, cancellationToken))
            return MoveResult.Conflict(OfferEndpoints.CannotBeAcceptedNow);
        return null;
    }

    /// <summary>
    /// T61 (task document 2.6): the accept's refusal while the listing has an open hold, for an
    /// accept that would wait for its owner: the owner is not asked to approve what the engine would
    /// refuse. Read without a claim: the approval reads the hold again, under the claim.
    /// </summary>
    public async Task<MoveResult?> OnHoldRefusalAsync(Guid artifactId, CancellationToken cancellationToken)
        => (await _holds.GetOpenOfAsync([artifactId], cancellationToken)).Count > 0
            ? MoveResult.Conflict(OfferEndpoints.ListingOnHold)
            : null;

    /// <summary>
    /// T28 (E4.1, E4.3): the contact email of each side as the deal fixes it, read while the accept
    /// holds the negotiation. Under the verified-email rule a side that is empty, of a negotiation
    /// started before T28, is filled first, from its participant as stored now: the copy the request
    /// loaded before may hold an older address.
    /// </summary>
    private async Task<NegotiationContacts?> FixContactsAsync(Guid negotiationId, bool verifiedEmailRule, CancellationToken cancellationToken)
    {
        var contacts = await _negotiations.GetContactsAsync(negotiationId, cancellationToken);
        if (contacts is null || !verifiedEmailRule)
            return contacts;

        foreach (var party in new[] { contacts.PartyA, contacts.PartyB })
        {
            if (contacts.Of(party) is not null || await _participants.GetVerifiedContactAsync(party, cancellationToken) is not { } own)
                continue;
            await _negotiations.SetContactAsync(negotiationId, party, own, updatedAt: null, cancellationToken);
            contacts = contacts.With(party, own);
        }

        return contacts;
    }

    /// <summary>The read copy of the offer shown Accepted: the accept's answer when the other party is not read.</summary>
    private static OfferResponse AcceptedOffer(Offer offer)
    {
        var accepted = NegotiationMapper.ToOfferResponse(offer);
        accepted.Status = nameof(OfferStatus.Accepted);
        return accepted;
    }

    /// <summary>
    /// The accept's answer, as built: the read copy shown Accepted (the copy itself is not changed,
    /// so nothing saves it again), with the other party's contact as the field policy allows. A
    /// deleted other party gives the offer's own answer, sealed.
    /// </summary>
    private async Task<object> AcceptAnswerAsync(Offer offer, NegotiationContacts? contacts, bool verifiedEmailRule, CancellationToken cancellationToken)
    {
        var counterparty = await _participants.GetBySubAsync(offer.FromParticipantId, cancellationToken);
        if (counterparty is null)
            return AcceptedOffer(offer);

        var response = NegotiationMapper.ToAcceptOfferResponse(offer, counterparty, _fieldPolicy, hasAcceptGrant: true);
        response.Status = nameof(OfferStatus.Accepted);
        // T20 (task document 2.7, 3.5): the email by T20's release rule, with its verified member.
        var released = ContactRelease.ForGrantor(_fieldPolicy, offer.ToParticipantId, counterparty, contacts, verifiedEmailRule);
        if (response.IncludesContactEmail)
        {
            response.CounterpartyContactEmail = released.Allowed ? released.ContactEmail : null;
            response.CounterpartyContactEmailVerified = released.Allowed && released.Verified;
        }

        return response;
    }

    // ---- decline --------------------------------------------------------------------------------

    /// <summary>
    /// The decline of <c>POST /offers/{id}/decline</c>, as its handler ran it (T13 spec §6.1, T16,
    /// T17): the offer and negotiation read for the party, the offer made to the caller (404);
    /// T16's replay; the after-replay hook; the expiry on read, the status refusals and the offer
    /// Open (409); then one transaction, negotiation then offer, the listing not claimed: the key's
    /// claim, the negotiation's hold, <b>the guard</b>, the offer to Declined at the version read
    /// with its <c>declined</c> entry, <b>the final-move write</b>, <c>offer-declined</c>, the
    /// receipt. 200 with the offer shown declined.
    /// </summary>
    public async Task<MoveResult> DeclineAsync(
        MoveOrigin origin,
        string sub,
        Guid offerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var id = offerId;

        var offer = await _offers.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return MoveResult.NotFound();

        var negotiation = await _negotiations.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return MoveResult.NotFound();

        if (offer.ToParticipantId != sub)
            return MoveResult.NotFound();

        if (await DealIdempotency.ReplayAsync(origin.Key, cancellationToken) is { } replay)
            return MoveResult.Replayed(replay);

        var point = new MovePoint(DealMove.Decline, sub, negotiation, offer, null);
        if (await origin.AfterReplay(point, cancellationToken) is { } afterReplay)
            return afterReplay;

        if (await ExpiryOnRead.ApplyAsync(negotiation, _db, cancellationToken))
        {
            return MoveResult.Conflict("Negotiation has expired");
        }

        if (OfferEndpoints.StatusRefusal(negotiation.Status) is { } statusRefusal)
            return MoveResult.Conflict(statusRefusal);

        if (negotiation.Status != NegotiationStatus.Open)
            return MoveResult.Conflict($"Negotiation is {negotiation.Status}, cannot decline offer");

        if (offer.Status != OfferStatus.Open)
            return MoveResult.Conflict($"Offer is {offer.Status}, cannot decline");

        // The answer, as built: the read copy shown declined. The copy itself is not changed.
        var response = NegotiationMapper.ToOfferResponse(offer);
        response.Status = nameof(OfferStatus.Declined);

        var negotiationId = negotiation.Id;
        var offerVersion = offer.Version;
        var offerAmount = offer.Amount;
        var offerCurrency = offer.Currency;
        MoveResult? refused = null;
        MoveResult? answer = null;
        var declined = await _unitOfWork.ExecuteAsync(
            async ct =>
            {
                await DealIdempotency.ClaimAsync(origin.Key, ct);
                var now = DateTimeOffset.UtcNow;
                if (await _negotiations.ClaimOpenAsync(negotiationId, now, ct) != 1)
                    return false;
                if (await origin.Guard(point, ct) is { } guardRefusal)
                {
                    refused = guardRefusal;
                    return false;
                }

                if (await _offers.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Declined, now, sub, origin.DoorwayBotId, ct) != 1)
                    return false;

                // T22b: the final-move write, after the move's own writes (task document 2.5, 2.12).
                if (await origin.FinalMoveWrite(point, ct) is { } finalMove)
                {
                    refused = finalMove;
                    return false;
                }

                _eventLog.Stage(EngineEvent.Record(
                    EngineEvent.OfferDeclined, now, sub, negotiationId: negotiationId, offerId: id,
                    amount: offerAmount, currency: offerCurrency, doorwayBotId: origin.DoorwayBotId));

                answer = Fill(origin, new MoveAnswer(point, StatusCodes.Status200OK, response, null, negotiationId, id), null);
                return true;
            },
            cancellationToken);
        if (refused is not null)
            return refused;

        if (!declined)
            return MoveResult.Conflict(await OfferEndpoints.LostRaceAnswerAsync(_negotiations, negotiationId, OfferEndpoints.PausedRefusal, cancellationToken));

        return answer!;
    }

    // ---- withdraw -------------------------------------------------------------------------------

    /// <summary>
    /// The withdraw of <c>POST /offers/{id}/withdraw</c>, as its handler ran it (T15, E3.3; T16,
    /// T17): the maker withdraws their own open offer, only while it is Open; a receiver, like a
    /// stranger, gets 404. The offer read for the party and made by the caller, the negotiation
    /// read (404); T16's replay; the after-replay hook; the expiry on read, the status refusals and
    /// the offer Open (409); then one transaction: the key's claim, the negotiation's hold,
    /// <b>the guard</b>, the offer to Withdrawn at the version read (which releases its open-offer
    /// slot, E3.8) with its <c>withdrawn</c> entry, <c>offer-withdrawn</c>, the receipt. Never a
    /// final move (question 20 (a)). 200 with the offer shown withdrawn.
    /// </summary>
    public async Task<MoveResult> WithdrawAsync(
        MoveOrigin origin,
        string sub,
        Guid offerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var id = offerId;

        var offer = await _offers.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null || offer.FromParticipantId != sub)
            return MoveResult.NotFound();

        var negotiation = await _negotiations.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return MoveResult.NotFound();

        if (await DealIdempotency.ReplayAsync(origin.Key, cancellationToken) is { } replay)
            return MoveResult.Replayed(replay);

        var point = new MovePoint(DealMove.Withdraw, sub, negotiation, offer, null);
        if (await origin.AfterReplay(point, cancellationToken) is { } afterReplay)
            return afterReplay;

        if (await ExpiryOnRead.ApplyAsync(negotiation, _db, cancellationToken))
        {
            return MoveResult.Conflict("Negotiation has expired");
        }

        if (OfferEndpoints.StatusRefusal(negotiation.Status) is { } statusRefusal)
            return MoveResult.Conflict(statusRefusal);

        if (negotiation.Status != NegotiationStatus.Open)
            return MoveResult.Conflict($"Negotiation is {negotiation.Status}, cannot withdraw offer");

        if (offer.Status != OfferStatus.Open)
            return MoveResult.Conflict($"Offer is {offer.Status}, cannot withdraw");

        // The answer, as built: the read copy shown withdrawn. The copy itself is not changed.
        var response = NegotiationMapper.ToOfferResponse(offer);
        response.Status = nameof(OfferStatus.Withdrawn);

        var negotiationId = negotiation.Id;
        var offerVersion = offer.Version;
        var offerAmount = offer.Amount;
        var offerCurrency = offer.Currency;
        MoveResult? refused = null;
        MoveResult? answer = null;
        var withdrawn = await _unitOfWork.ExecuteAsync(
            async ct =>
            {
                await DealIdempotency.ClaimAsync(origin.Key, ct);
                var now = DateTimeOffset.UtcNow;
                if (await _negotiations.ClaimOpenAsync(negotiationId, now, ct) != 1)
                    return false;
                if (await origin.Guard(point, ct) is { } guardRefusal)
                {
                    refused = guardRefusal;
                    return false;
                }

                if (await _offers.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Withdrawn, now, sub, origin.DoorwayBotId, ct) != 1)
                    return false;

                _eventLog.Stage(EngineEvent.Record(
                    EngineEvent.OfferWithdrawn, now, sub, negotiationId: negotiationId, offerId: id,
                    amount: offerAmount, currency: offerCurrency, doorwayBotId: origin.DoorwayBotId));

                answer = Fill(origin, new MoveAnswer(point, StatusCodes.Status200OK, response, null, negotiationId, id), null);
                return true;
            },
            cancellationToken);
        if (refused is not null)
            return refused;

        if (!withdrawn)
            return MoveResult.Conflict(await OfferEndpoints.LostRaceAnswerAsync(_negotiations, negotiationId, OfferEndpoints.PausedRefusal, cancellationToken));

        return answer!;
    }

    // ---- close ----------------------------------------------------------------------------------

    /// <summary>
    /// A party's close of <c>POST /negotiations/{id}/close</c>, as its handler ran it (T13 spec
    /// §3.3, §6.1; T16, T17): the negotiation read for the party (404); T16's replay; the
    /// after-replay hook; the expiry on read, Agreed refused with row 4, and a status that cannot
    /// close (409); then one transaction, the listing not claimed: the key's claim; <b>for the
    /// doorway only, the negotiation's hold whatever its status</b>
    /// (<see cref="INegotiationRepository.HoldAnyStatusAsync"/>; task document 2.4, point L);
    /// <b>the guard</b>; the negotiation to Closed by a conditional write at the status and version
    /// read, not soft-deleted and not lapsed; <c>negotiation-closed</c>; its open, not soft-deleted
    /// offers cancelled, the frozen ones of a Paused negotiation included, each with a
    /// <c>cancelled</c> entry by the closer and <c>offer-cancelled</c>; <b>the final-move
    /// write</b>; the receipt. A write that matches nothing rolls back and is answered by reading
    /// the negotiation again (§6.2): Agreed → row 4, anything else → the engine's 409. 200 with the
    /// negotiation shown closed. The public close takes no hold before <c>CloseAsync</c>, as built.
    /// </summary>
    public async Task<MoveResult> CloseAsync(
        MoveOrigin origin,
        string sub,
        Guid negotiationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var id = negotiationId;

        var negotiation = await _negotiations.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return MoveResult.NotFound();

        if (await DealIdempotency.ReplayAsync(origin.Key, cancellationToken) is { } replay)
            return MoveResult.Replayed(replay);

        var point = new MovePoint(DealMove.Close, sub, negotiation, null, null);
        if (await origin.AfterReplay(point, cancellationToken) is { } afterReplay)
            return afterReplay;

        if (await ExpiryOnRead.ApplyAsync(negotiation, _db, cancellationToken))
        {
            return MoveResult.Conflict("Negotiation has expired");
        }

        if (negotiation.Status == NegotiationStatus.Agreed)
            return MoveResult.Conflict(OfferEndpoints.AgreedRefusal);

        if (!NegotiationMoves.IsAllowed(negotiation.Status, NegotiationStatus.Closed))
            return MoveResult.Conflict($"Cannot close negotiation in status {negotiation.Status}");

        var statusRead = negotiation.Status;
        var version = negotiation.Version;
        MoveResult? refused = null;
        MoveResult? answer = null;
        var closed = await _unitOfWork.ExecuteAsync(
            async ct =>
            {
                await DealIdempotency.ClaimAsync(origin.Key, ct);
                var now = DateTimeOffset.UtcNow;

                // T22b (task document 2.4, "Where it runs", point L): the doorway close takes the
                // negotiation's hold first, right after the key's claim, whatever its status; the
                // hold changes no value, so CloseAsync below decides at the status and version
                // read, as built. The public close takes no hold.
                if (origin.IsDoorway && await _negotiations.HoldAnyStatusAsync(id, ct) != 1)
                    return false;
                if (await origin.Guard(point, ct) is { } guardRefusal)
                {
                    refused = guardRefusal;
                    return false;
                }

                if (await _negotiations.CloseAsync(id, statusRead, version, now, ct) != 1)
                    return false;
                _eventLog.Stage(EngineEvent.Record(
                    EngineEvent.NegotiationClosed, now, sub, negotiationId: id, reason: EngineEvent.ReasonParty,
                    doorwayBotId: origin.DoorwayBotId));
                await _offers.CancelOpenOffersOfNegotiationsAsync([id], null, now, sub, EngineEvent.ReasonNegotiationEnded, origin.DoorwayBotId, ct);

                // T22b: the final-move write, after CloseAsync and the open offers it cancels
                // (task document 2.4, "Where it runs"; 2.12).
                if (await origin.FinalMoveWrite(point, ct) is { } finalMove)
                {
                    refused = finalMove;
                    return false;
                }

                // The answer, as built: the read copy, shown closed with its open offers
                // cancelled, at the write's time, which the write found not lapsed. Built on the
                // answer, not on the tracked copy, which nothing saves again.
                var response = ClosedAnswer(negotiation);
                answer = Fill(origin, new MoveAnswer(point, StatusCodes.Status200OK, response, null, id, null), null);
                return true;
            },
            cancellationToken);
        if (refused is not null)
            return refused;

        if (!closed)
            return MoveResult.Conflict(await OfferEndpoints.LostRaceAnswerAsync(_negotiations, id, null, cancellationToken));

        return answer!;
    }

    /// <summary>The close's answer: the negotiation as read, Closed, its open offers Cancelled.</summary>
    private static NegotiationResponse ClosedAnswer(Negotiation negotiation)
    {
        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        response.Status = nameof(NegotiationStatus.Closed);
        foreach (var offer in response.Offers ?? [])
        {
            if (offer.Status == nameof(OfferStatus.Open))
                offer.Status = nameof(OfferStatus.Cancelled);
        }

        return response;
    }

    // ---- the answer -----------------------------------------------------------------------------

    /// <summary>
    /// The move's answer, by the origin's answer builder, written into T16's receipt before the
    /// commit (<c>Fill</c>). By hand, the route's answer as built; the doorway's, its field list
    /// (task document 2.2: never the route's answer object, which <see cref="MoveOrigin.BuildAnswer"/>
    /// refuses for a doorway origin, never a <c>rewrite</c>). The route's <paramref name="scrub"/>
    /// of the stored copy (the accept's contact; T16's decision 4) is applied to either: it blanks
    /// only members a field list does not hold, so it changes nothing there and fails closed.
    /// </summary>
    private static MoveResult Fill(MoveOrigin origin, MoveAnswer routeAnswer, Action<JsonObject>? scrub)
    {
        var answer = origin.BuildAnswer(routeAnswer);
        DealIdempotency.Fill(
            origin.Key, answer.StatusCode, answer.Answer, answer.Location, answer.NegotiationId, answer.OfferId, scrub);
        return MoveResult.Answered(answer.StatusCode, answer.Answer, answer.Location);
    }
}
