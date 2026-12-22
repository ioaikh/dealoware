using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Api.Auth;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Offer API endpoints with fail-closed authentication.
/// 
/// All endpoints require valid Authorization header (Bearer JWT or ApiKey).
/// Party-only access: non-party requests return 404 (no information leak).
/// 
/// D8 Implementation:
/// - Accept: Offer → Accepted, other Open offers → Cancelled
/// - Decline: Offer → Declined
/// - Counter: Prior → Superseded, new Offer created from counterparty
/// 
/// Caller must be the Offer's ToParticipantId (recipient) for accept/decline/counter.
/// No contact or PII in any response, except the accept's answer and a later
/// read of the accepted offer by one of its two parties (T14, E4.3).
///
/// T10 (spec §5.8, §11.3): countering claims the listing at the content
/// version the counter records; 409 when the listing changed during the
/// request. Accept, decline and the reads are as they were.
/// </summary>
public static class OfferEndpoints
{
    /// <summary>T13 spec §12, row 3: place, counter, accept or decline in a Paused negotiation.</summary>
    public const string PausedRefusal =
        "This negotiation is paused: the item was agreed in another negotiation. It can only be closed, until the owner reopens the listing.";

    /// <summary>T13 spec §12, row 4: place, counter, accept, decline or close in an Agreed negotiation.</summary>
    public const string AgreedRefusal =
        "This negotiation is Agreed: the deal is made. Nothing more can be offered, accepted, declined, countered or closed in it.";

    /// <summary>
    /// T13 spec §12, row 5: the accept finds the listing Reserved, the unique index refuses its
    /// reservation, or its read again finds its negotiation Paused.
    /// </summary>
    public const string AgreedElsewhere = "This item has just been agreed in another negotiation.";

    /// <summary>
    /// T13 spec §12, row 6: the accept, on a single deal, finds the listing Held or Completed,
    /// or the owner not a party.
    /// </summary>
    public const string CannotReserve = "This listing cannot be reserved now, so the offer cannot be accepted.";

    /// <summary>The holding index's columns as SQLite's message names them (spec §4.3).</summary>
    private const string HoldingIndexColumns = ListingReservation.TableName + "." + nameof(ListingReservation.ArtifactId);

    public static void MapOfferEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/offers");

        group.MapGet("/", ListOffers)
            .WithName("ListOffers")
            .Produces<PartyListResponse<OfferResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapGet("/{id:guid}", GetOffer)
            .WithName("GetOffer")
            .Produces<OfferResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/accept", AcceptOffer)
            .WithName("AcceptOffer")
            .Produces<AcceptOfferResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/withdraw", WithdrawOffer)
            .WithName("WithdrawOffer")
            .Produces<OfferResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/decline", DeclineOffer)
            .WithName("DeclineOffer")
            .Produces<OfferResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/counter", CounterOffer)
            .WithName("CounterOffer")
            .Produces<OfferResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListOffers(
        HttpContext context,
        IOfferRepository offerRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        // T15 (E3.10): one page, newest first, sent and received.
        if (!PartyList.TryRead(context.Request, out var limit, out var statusText, out var after, out var error))
            return Results.BadRequest(new { error });

        OfferStatus? status = null;
        if (statusText is not null)
        {
            // A comma list (or a repeated status=) would parse as the OR of two values: refused.
            if (statusText.Contains(',') || !Enum.TryParse<OfferStatus>(statusText, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                return Results.BadRequest(new { error = "status is not an offer status." });
            status = parsed;
        }

        var rows = await offerRepository.PageForPartyAsync(sub, status, limit + 1, after, cancellationToken);
        return Results.Ok(PartyList.Page(
            rows,
            limit,
            o => new PartyListPlace(o.CreatedAt, o.Id),
            NegotiationMapper.ToOfferResponse));
    }

    private static async Task<IResult> GetOffer(
        HttpContext context,
        Guid id,
        IOfferRepository offerRepository,
        IAcceptGrantRepository acceptGrantRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        Dealoware.Api.Platform.PlatformSettings platform,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return Results.NotFound();

        var response = NegotiationMapper.ToOfferResponse(offer);
        if (offer.Status == OfferStatus.Accepted)
        {
            var released = await ContactRelease.ForAcceptedOfferAsync(
                acceptGrantRepository, participantRepository, fieldPolicy, offer.Id, sub, platform.VerifiedEmailRuleApplies, cancellationToken);
            if (released.Allowed)
                NegotiationMapper.ReleaseContact(response, released.ContactEmail, released.Verified);
        }

        return Results.Ok(response);
    }

    /// <summary>
    /// Accepts an offer and creates Accept grants for contact sharing.
    /// Stage B (#42): Contact on accept - counterparty ContactEmail revealed.
    /// <para>
    /// T13 (spec §4): the accept makes the deal. Pre-checks on the read copies (§4.2), then one
    /// transaction in the order of §4.3: the listing row claimed, in any status; its status,
    /// kind and owner read; the negotiation to Agreed; for a single item (or a repeatable one
    /// the after-deal rule makes single), the listing reserved, the reservation held, the other
    /// live negotiations paused and the lapsed ones expired; the offer to Accepted; the
    /// negotiation's other open offers cancelled; the two contact grants. Every write is a
    /// conditional statement; one that matches nothing rolls the whole back, and the answer is
    /// read again from the negotiation (§4.5). The answer is unchanged, field for field.
    /// </para>
    /// </summary>
    private static async Task<IResult> AcceptOffer(
        HttpContext context,
        Guid id,
        IOfferRepository offerRepository,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IListingReservationRepository reservationRepository,
        IAcceptGrantRepository acceptGrantRepository,
        IAfterDealRule afterDealRule,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        EventSigner signer,
        Dealoware.Api.Platform.PlatformSettings platform,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var verifiedEmailRule = platform.VerifiedEmailRuleApplies;

        // T16 (E3.4): the key, before every other check. A repeat's answer gets the other party's
        // contact read again, by T14's rule (decision 4 of 20 December 2026): the stored copy holds none.
        var json = DealIdempotency.JsonOf(context);
        if (DealIdempotency.Begin(
                context, sub, null, receipts, out var key,
                (prior, ct) => AcceptReplayBodyAsync(prior, sub, acceptGrantRepository, participantRepository, fieldPolicy, verifiedEmailRule, json, ct)) is { } badKey)
        {
            return badKey;
        }

        return await DealIdempotency.RunAsync(key, async () =>
        {
            var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
            if (offer is null)
                return Results.NotFound();

            var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
            if (negotiation is null)
                return Results.NotFound();

            if (offer.ToParticipantId != sub)
                return Results.NotFound();

            if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
                return replay;

            if (await ExpiryOnRead.ApplyAsync(negotiation, db, cancellationToken))
            {
                return Results.Conflict(new { error = "Negotiation has expired" });
            }

            if (StatusRefusal(negotiation.Status) is { } statusRefusal)
                return Results.Conflict(new { error = statusRefusal });

            if (negotiation.Status != NegotiationStatus.Open)
                return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot accept offer" });

            if (offer.Status != OfferStatus.Open)
                return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot accept" });

            // T20 (question 2 (a), PRD CON-5, task document 2.7): under the verified-email rule, an
            // accept that would otherwise pass is refused while either party has no verified mark,
            // before anything is stored (T16 stores no refusal). A mark is never removed, so what
            // is read here holds to the commit.
            if (verifiedEmailRule)
            {
                if (!await participantRepository.HasVerifiedContactEmailAsync(sub, cancellationToken))
                    return Results.Json(new { error = VerifiedEmailNeededToAccept }, statusCode: StatusCodes.Status403Forbidden);
                if (!await participantRepository.HasVerifiedContactEmailAsync(offer.FromParticipantId, cancellationToken))
                    return Results.Conflict(new { error = CannotBeAcceptedNow });
            }

            var negotiationId = negotiation.Id;
            var negotiationVersion = negotiation.Version;
            var offerId = offer.Id;
            var offerVersion = offer.Version;
            var artifactId = negotiation.ArtifactId;
            var partyA = negotiation.PartyAParticipantId;
            var partyB = negotiation.PartyBParticipantId;
            var offeror = offer.FromParticipantId;
            var amount = offer.Amount;
            var currency = offer.Currency;
            var terms = offer.Terms;
            string? refusal = null;
            object? answer = null;

            bool agreed;
            try
            {
                agreed = await unitOfWork.ExecuteAsync(
                    async ct =>
                    {
                        // T16 (E3.4): a key's claim first, so a twin of this request waits on it.
                        await DealIdempotency.ClaimAsync(key, ct);
                        var now = DateTimeOffset.UtcNow;

                        // 1 and 2: the listing row, claimed in any status while not removed, then
                        // its status, kind and owner, from the claimed row.
                        if (await artifactRepository.ClaimForAcceptAsync(artifactId, ct) != 1)
                            return false;
                        var listing = await artifactRepository.GetClaimedForAcceptAsync(artifactId, ct);
                        if (listing is null)
                            return false;

                        // 3: the negotiation to Agreed, at the version read, Open, not lapsed.
                        if (await negotiationRepository.AgreeAsync(negotiationId, negotiationVersion, now, ct) != 1)
                            return false;

                        // 4: single by its kind; a repeatable one only when the after-deal rule says so.
                        var single = listing.Kind == ListingKind.Single;
                        var reason = ReservationReason.ListingKind;
                        if (!single)
                        {
                            single = await afterDealRule.TreatAsSingleAsync(
                                new AfterDealQuestion(artifactId, listing.OwnerParticipantId, negotiationId, offerId), ct);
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
                                refusal = CannotReserve;
                                return false;
                            }

                            await reservationRepository.HoldAsync(
                                ListingReservation.Hold(artifactId, negotiationId, offerId, reason, now), ct);
                            // T17 (E7.1): the events in the order of the moves. The acceptor
                            // reserved the listing and paused the others; the end time expired
                            // the lapsed ones, and their offers end with them.
                            eventLog.StageListing(EngineEvent.ListingReserved, artifactId, now, sub);
                            var paused = await negotiationRepository.PauseOthersOnListingAsync(artifactId, negotiationId, now, ct);
                            foreach (var other in paused)
                                eventLog.Stage(EngineEvent.Record(EngineEvent.NegotiationPaused, now, sub, negotiationId: other));
                            var expired = await negotiationRepository.ExpireLapsedOthersOnListingAsync(artifactId, negotiationId, now, ct);
                            eventLog.StageMoved(new NegotiationsMoved(expired, [], []), now, sub, EngineEvent.ReasonNegotiationEnded);
                            await offerRepository.CancelOpenOffersOfNegotiationsAsync(
                                expired, null, now, OfferHistoryEntry.EngineActor, EngineEvent.ReasonNegotiationEnded, ct);
                        }

                        // 6 and 7: the offer to Accepted; the negotiation's other open offers cancelled.
                        // T16 (E3.7): an accepted entry by the acceptor, a cancelled one by the engine for each other.
                        if (await offerRepository.MoveOpenOfferAsync(offerId, offerVersion, OfferStatus.Accepted, now, sub, ct) != 1)
                            return false;
                        eventLog.Stage(EngineEvent.Record(
                            EngineEvent.OfferAccepted, now, sub, negotiationId: negotiationId, offerId: offerId,
                            amount: amount, currency: currency));
                        await offerRepository.CancelOpenOffersOfNegotiationsAsync(
                            [negotiationId], offerId, now, OfferHistoryEntry.EngineActor, EngineEvent.ReasonOtherOfferAccepted, ct);

                        // 8: the two contact grants, saved by the unit of work before it commits.
                        var (acceptorToOfferor, offerorToAcceptor) = AcceptGrant.CreatePair(offerId, negotiationId, sub, offeror);
                        await acceptGrantRepository.AddRangeAsync(new[] { acceptorToOfferor, offerorToAcceptor }, ct);

                        // T17 (E4.4): the signed deal and its event, with the emails the grants
                        // just made release.
                        await SignedDeal.StageAsync(
                            db, eventLog, signer, artifactRepository, participantRepository, fieldPolicy, verifiedEmailRule,
                            new SignedDeal.Accepted(
                                negotiationId, offerId, artifactId, now, amount, currency, terms,
                                partyA, partyB, listing.OwnerParticipantId, sub),
                            [acceptorToOfferor, offerorToAcceptor],
                            ct);

                        // The answer, built before the commit so a key's receipt holds it; the stored
                        // copy without the other party's contact email.
                        answer = await AcceptAnswerAsync(offer, participantRepository, fieldPolicy, verifiedEmailRule, ct);
                        DealIdempotency.Fill(key, StatusCodes.Status200OK, answer, null, negotiationId, offerId, WithoutContactEmail);
                        return true;
                    },
                    cancellationToken);
            }
            catch (Exception ex) when (DatabaseErrors.IsUniqueViolationOfIndex(ex, ListingReservation.HoldingIndexName, HoldingIndexColumns))
            {
                // Another accept reserved the item first (spec §4.3, "The unique violation").
                return Results.Conflict(new { error = AgreedElsewhere });
            }

            if (!agreed)
                return Results.Conflict(new { error = refusal ?? await LostRaceAnswerAsync(negotiationRepository, negotiationId, AgreedElsewhere, cancellationToken) });

            return answer is AcceptOfferResponse full ? Results.Ok(full) : Results.Ok((OfferResponse)answer!);
        }, cancellationToken);
    }

    /// <summary>
    /// The accept's answer, as built: the read copy shown Accepted (the copy itself is not changed,
    /// so nothing saves it again), with the other party's contact as the field policy allows. A
    /// deleted other party gives the offer's own answer, sealed.
    /// </summary>
    private static async Task<object> AcceptAnswerAsync(
        Offer offer,
        IParticipantRepository participantRepository,
        IFieldPolicy fieldPolicy,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        var counterparty = await participantRepository.GetBySubAsync(offer.FromParticipantId, cancellationToken);
        if (counterparty is null)
        {
            var fallback = NegotiationMapper.ToOfferResponse(offer);
            fallback.Status = nameof(OfferStatus.Accepted);
            return fallback;
        }

        var response = NegotiationMapper.ToAcceptOfferResponse(offer, counterparty, fieldPolicy, hasAcceptGrant: true);
        response.Status = nameof(OfferStatus.Accepted);
        // T20 (task document 2.7, 3.5): the email by T20's release rule, with its verified member.
        var released = ContactRelease.ForGrantor(fieldPolicy, offer.ToParticipantId, counterparty, verifiedEmailRule);
        if (response.IncludesContactEmail)
        {
            response.CounterpartyContactEmail = released.Allowed ? released.ContactEmail : null;
            response.CounterpartyContactEmailVerified = released.Allowed && released.Verified;
        }

        return response;
    }

    private static readonly string ContactEmailMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(AcceptOfferResponse.CounterpartyContactEmail));
    private static readonly string DisplayNameMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(AcceptOfferResponse.CounterpartyDisplayName));
    private static readonly string IncludesMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(AcceptOfferResponse.IncludesContactEmail));
    private static readonly string SealedMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(AcceptOfferResponse.IdentitySealed));
    private static readonly string FromMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(AcceptOfferResponse.FromParticipantId));
    private static readonly string VerifiedMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(AcceptOfferResponse.CounterpartyContactEmailVerified));

    /// <summary>T20 (question 2 (a), task document 3.4): under the rule, the accepting caller has no verified mark.</summary>
    public const string VerifiedEmailNeededToAccept = "A verified contact email is needed to accept an offer.";

    /// <summary>T20 (question 2 (a), task document 3.4, 4.5): under the rule, the offer's maker has no verified mark.</summary>
    public const string CannotBeAcceptedNow = "This offer cannot be accepted now.";

    /// <summary>
    /// T16 (decision 4 of 20 December 2026, and the review of pull request #127): a receipt never
    /// holds the other party's contact email or display name; a repeat reads both again.
    /// </summary>
    private static void WithoutContactEmail(JsonObject stored)
    {
        if (stored.ContainsKey(ContactEmailMember))
            stored[ContactEmailMember] = null;
        if (stored.ContainsKey(DisplayNameMember))
            stored[DisplayNameMember] = null;
    }

    /// <summary>
    /// A repeated accept's answer: the stored one, with the other party's contact and display name
    /// read again, the contact by T14's rule (<see cref="ContactRelease.ForAcceptedOfferAsync"/>),
    /// the display name by the field policy as the first answer read it. Contact not released (the
    /// grant gone, the policy, the other party deleted): sealed, as T14's read is. The other party
    /// deleted: no display name either.
    /// </summary>
    private static async Task<string> AcceptReplayBodyAsync(
        RequestReceipt prior,
        string callerSub,
        IAcceptGrantRepository grants,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        bool verifiedEmailRule,
        JsonSerializerOptions json,
        CancellationToken cancellationToken)
    {
        if (JsonNode.Parse(prior.Body) is not JsonObject body
            || !body.ContainsKey(DisplayNameMember)
            || prior.OfferId is not { } offerId)
        {
            return prior.Body;
        }

        var released = await ContactRelease.ForAcceptedOfferAsync(grants, participants, fieldPolicy, offerId, callerSub, verifiedEmailRule, cancellationToken);
        body[SealedMember] = !released.Allowed;
        body[IncludesMember] = released.Allowed;
        body[ContactEmailMember] = released.Allowed ? released.ContactEmail : null;
        // T20: the verified member goes with the email, read again as the email is.
        if (released.Allowed)
            body[VerifiedMember] = released.Verified;
        else
            body.Remove(VerifiedMember);

        var from = body[FromMember]?.GetValue<string>();
        var counterparty = from is null ? null : await participants.GetBySubAsync(from, cancellationToken);
        string? displayName = null;
        if (counterparty is not null)
        {
            var resource = released.Allowed
                ? FieldResourceContext.ForAcceptedNegotiation(counterparty.Sub, callerSub)
                : FieldResourceContext.ForNegotiation(counterparty.Sub, callerSub);
            if (fieldPolicy.Evaluate(FieldPrincipal.User(callerSub), FieldClass.DisplayName, FieldAction.Read, resource))
                displayName = counterparty.DisplayName;
        }

        body[DisplayNameMember] = displayName;
        return body.ToJsonString(json);
    }

    /// <summary>
    /// T13 (spec §4.2, §6.2): the refusals of a Paused or an Agreed negotiation, placed after the
    /// expiry check: row 3 or row 4. Null for any other status.
    /// </summary>
    internal static string? StatusRefusal(NegotiationStatus status) => status switch
    {
        NegotiationStatus.Paused => PausedRefusal,
        NegotiationStatus.Agreed => AgreedRefusal,
        _ => null
    };

    /// <summary>
    /// T13 (spec §4.5, §6.2): after a write that matched nothing and rolled back, the
    /// negotiation is read again. Paused → <paramref name="pausedAnswer"/> (row 5 for the
    /// accept, row 3 for the other moves; null for a close, which gets the engine's 409 and
    /// closes it on a retry); Agreed → row 4; anything else → the engine's 409, thrown for
    /// <see cref="EngineWriteConflictMiddleware"/> to answer.
    /// </summary>
    internal static async Task<string> LostRaceAnswerAsync(
        INegotiationRepository negotiations,
        Guid negotiationId,
        string? pausedAnswer,
        CancellationToken cancellationToken)
    {
        var status = await negotiations.GetStatusAsync(negotiationId, cancellationToken);
        if (status == NegotiationStatus.Paused && pausedAnswer is not null)
            return pausedAnswer;
        if (status == NegotiationStatus.Agreed)
            return AgreedRefusal;
        throw new DbUpdateConcurrencyException("The negotiation changed during the request.");
    }

    /// <summary>
    /// T13 (spec §6.1): one transaction, negotiation then offer, the listing not claimed: the
    /// negotiation claimed while Open, not soft-deleted and not lapsed; the offer to Declined at
    /// the version read. A claim or write that matches nothing rolls back and is answered by
    /// reading the negotiation again (§6.2). T16: a key's claim first; a declined entry.
    /// </summary>
    private static async Task<IResult> DeclineOffer(
        HttpContext context,
        Guid id,
        IOfferRepository offerRepository,
        INegotiationRepository negotiationRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, null, receipts, out var key) is { } badKey)
            return badKey;

        return await DealIdempotency.RunAsync(key, async () =>
        {
            var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
            if (offer is null)
                return Results.NotFound();

            var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
            if (negotiation is null)
                return Results.NotFound();

            if (offer.ToParticipantId != sub)
                return Results.NotFound();

            if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
                return replay;

            if (await ExpiryOnRead.ApplyAsync(negotiation, db, cancellationToken))
            {
                return Results.Conflict(new { error = "Negotiation has expired" });
            }

            if (StatusRefusal(negotiation.Status) is { } statusRefusal)
                return Results.Conflict(new { error = statusRefusal });

            if (negotiation.Status != NegotiationStatus.Open)
                return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot decline offer" });

            if (offer.Status != OfferStatus.Open)
                return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot decline" });

            // The answer, as built: the read copy shown declined. The copy itself is not changed.
            var response = NegotiationMapper.ToOfferResponse(offer);
            response.Status = nameof(OfferStatus.Declined);

            var negotiationId = negotiation.Id;
            var offerVersion = offer.Version;
            var offerAmount = offer.Amount;
            var offerCurrency = offer.Currency;
            var declined = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await DealIdempotency.ClaimAsync(key, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await negotiationRepository.ClaimOpenAsync(negotiationId, now, ct) != 1
                        || await offerRepository.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Declined, now, sub, ct) != 1)
                    {
                        return false;
                    }

                    eventLog.Stage(EngineEvent.Record(
                        EngineEvent.OfferDeclined, now, sub, negotiationId: negotiationId, offerId: id,
                        amount: offerAmount, currency: offerCurrency));

                    DealIdempotency.Fill(key, StatusCodes.Status200OK, response, null, negotiationId, id);
                    return true;
                },
                cancellationToken);
            if (!declined)
                return Results.Conflict(new { error = await LostRaceAnswerAsync(negotiationRepository, negotiationId, PausedRefusal, cancellationToken) });

            return Results.Ok(response);
        }, cancellationToken);
    }

    private static async Task<IResult> CounterOffer(
        HttpContext context,
        Guid id,
        CounterOfferRequest request,
        IOfferRepository offerRepository,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, request, receipts, out var key) is { } badKey)
            return badKey;

        return await DealIdempotency.RunAsync(key, async () =>
        {
            var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
            if (offer is null)
                return Results.NotFound();

            var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
            if (negotiation is null)
                return Results.NotFound();

            if (offer.ToParticipantId != sub)
                return Results.NotFound();

            if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
                return replay;

            if (await ExpiryOnRead.ApplyAsync(negotiation, db, cancellationToken))
            {
                return Results.Conflict(new { error = "Negotiation has expired" });
            }

            if (StatusRefusal(negotiation.Status) is { } statusRefusal)
                return Results.Conflict(new { error = statusRefusal });

            if (negotiation.Status != NegotiationStatus.Open)
                return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot counter offer" });

            if (offer.Status != OfferStatus.Open)
                return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot counter" });

            var existingOpenOffer = (await offerRepository.GetOpenByNegotiationAsync(negotiation.Id, cancellationToken))
                .FirstOrDefault(o => o.FromParticipantId == sub && o.Id != id);
            if (existingOpenOffer is not null)
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", new[] { "You already have an open offer. Cancel or have it declined/countered first." } }
                    });

            // T10 (spec §5.8, §11.3): the counter records the listing's content version it is made
            // against, and that version is what its transaction claims on the listing row.
            var contentVersion = await artifactRepository.GetContentVersionAsync(negotiation.ArtifactId, cancellationToken);

            var (counterOffer, errors) = Offer.Create(
                negotiation.Id,
                sub,
                offer.FromParticipantId,
                request.Amount,
                request.Currency,
                request.Terms,
                contentVersion);

            if (errors.Count > 0)
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", errors.ToArray() }
                    });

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
            // countered entry for the counter, both by the counterer.
            var negotiationId = negotiation.Id;
            var originalVersion = offer.Version;
            var response = NegotiationMapper.ToOfferResponse(counterOffer!);
            var location = $"/offers/{counterOffer!.Id}";
            bool countered;
            try
            {
                countered = await unitOfWork.ExecuteAsync(
                    async ct =>
                    {
                        await DealIdempotency.ClaimAsync(key, ct);
                        await ListingClaims.ForOfferAsync(artifactRepository, negotiation.ArtifactId, contentVersion, ct);
                        var now = DateTimeOffset.UtcNow;
                        if (await negotiationRepository.ClaimOpenAsync(negotiationId, now, ct) != 1
                            || await offerRepository.MoveOpenOfferAsync(id, originalVersion, OfferStatus.Superseded, now, sub, ct) != 1)
                        {
                            return false;
                        }

                        await offerRepository.AddAsync(counterOffer!, ct);
                        await offerRepository.ReleaseStaleOpenSlotAsync(counterOffer!.NegotiationId, counterOffer.FromParticipantId, now, ct);
                        offerRepository.HoldOpenSlot(OfferOpenSlot.Hold(
                            counterOffer.NegotiationId, counterOffer.FromParticipantId, counterOffer.Id, now));
                        offerRepository.RecordHistory(counterOffer, OfferHistoryEntry.Countered, sub, now);
                        // T17 (E7.1): one event for the counter: the new offer, and the one it replaces.
                        eventLog.Stage(EngineEvent.Record(
                            EngineEvent.OfferCountered, now, sub, negotiationId: negotiationId, offerId: counterOffer.Id,
                            replacesOfferId: id, amount: counterOffer.Amount, currency: counterOffer.Currency));
                        DealIdempotency.Fill(key, StatusCodes.Status201Created, response, location, negotiationId, counterOffer.Id);
                        return true;
                    },
                    cancellationToken);
            }
            catch (Exception ex) when (IsOpenSlotTaken(ex))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", new[] { "You already have an open offer. Cancel or have it declined/countered first." } }
                    });
            }

            if (!countered)
                return Results.Conflict(new { error = await LostRaceAnswerAsync(negotiationRepository, negotiationId, PausedRefusal, cancellationToken) });

            return Results.Created(location, response);
        }, cancellationToken);
    }

    /// <summary>
    /// T15 (E3.3): the maker withdraws their own open offer, only while it is Open. A receiver,
    /// like a stranger, gets 404. The checks of decline, in its order; then one transaction: the
    /// negotiation claimed while Open and not lapsed, and the offer moved from Open to Withdrawn
    /// at the version read, which releases its open-offer slot (E3.8). A write that matches
    /// nothing rolls back and is answered by reading the negotiation again (T13 spec §6.2).
    /// T16: a key's claim first; a withdrawn entry by the maker.
    /// </summary>
    private static async Task<IResult> WithdrawOffer(
        HttpContext context,
        Guid id,
        IOfferRepository offerRepository,
        INegotiationRepository negotiationRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, null, receipts, out var key) is { } badKey)
            return badKey;

        return await DealIdempotency.RunAsync(key, async () =>
        {
            var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
            if (offer is null || offer.FromParticipantId != sub)
                return Results.NotFound();

            var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
            if (negotiation is null)
                return Results.NotFound();

            if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
                return replay;

            if (await ExpiryOnRead.ApplyAsync(negotiation, db, cancellationToken))
            {
                return Results.Conflict(new { error = "Negotiation has expired" });
            }

            if (StatusRefusal(negotiation.Status) is { } statusRefusal)
                return Results.Conflict(new { error = statusRefusal });

            if (negotiation.Status != NegotiationStatus.Open)
                return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot withdraw offer" });

            if (offer.Status != OfferStatus.Open)
                return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot withdraw" });

            // The answer, as built: the read copy shown withdrawn. The copy itself is not changed.
            var response = NegotiationMapper.ToOfferResponse(offer);
            response.Status = nameof(OfferStatus.Withdrawn);

            var negotiationId = negotiation.Id;
            var offerVersion = offer.Version;
            var offerAmount = offer.Amount;
            var offerCurrency = offer.Currency;
            var withdrawn = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await DealIdempotency.ClaimAsync(key, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await negotiationRepository.ClaimOpenAsync(negotiationId, now, ct) != 1
                        || await offerRepository.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Withdrawn, now, sub, ct) != 1)
                    {
                        return false;
                    }

                    eventLog.Stage(EngineEvent.Record(
                        EngineEvent.OfferWithdrawn, now, sub, negotiationId: negotiationId, offerId: id,
                        amount: offerAmount, currency: offerCurrency));

                    DealIdempotency.Fill(key, StatusCodes.Status200OK, response, null, negotiationId, id);
                    return true;
                },
                cancellationToken);
            if (!withdrawn)
                return Results.Conflict(new { error = await LostRaceAnswerAsync(negotiationRepository, negotiationId, PausedRefusal, cancellationToken) });

            return Results.Ok(response);
        }, cancellationToken);
    }

    /// <summary>T15 (E3.8): a second open offer by one party, refused by the slot's unique index.</summary>
    internal static bool IsOpenSlotTaken(Exception exception)
        => DatabaseErrors.IsUniqueViolationOfIndex(exception, OfferOpenSlot.HoldingIndexName, OfferOpenSlot.SqliteColumns);
}
