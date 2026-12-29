using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Api.Auth;
using Dealoware.Api.Moves;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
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
/// No contact or PII of an account in any response, except the accept's answer and a later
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

    /// <summary>
    /// T61 (task document 2.6, 3.2; shared with T23): an accept while the listing waits for the
    /// operator. The offer stays open.
    /// </summary>
    public const string ListingOnHold = "This listing is on hold, so the offer cannot be accepted now.";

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
        INegotiationRepository negotiationRepository,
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
                acceptGrantRepository, negotiationRepository, participantRepository, fieldPolicy, offer.Id, sub, platform.VerifiedEmailRuleApplies, cancellationToken);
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
    /// <para>
    /// T22b (task document 2.2): the checks after T16's <c>Begin</c> and the statements are
    /// <see cref="DealMoves.AcceptAsync"/>, unchanged; the route keeps the sign-in, the key with
    /// its <c>rewrite</c>, and the mapping of the result to its answer.
    /// </para>
    /// </summary>
    private static async Task<IResult> AcceptOffer(
        HttpContext context,
        Guid id,
        DealMoves moves,
        IAcceptGrantRepository acceptGrantRepository,
        INegotiationRepository negotiationRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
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
                (prior, ct) => AcceptReplayBodyAsync(prior, sub, acceptGrantRepository, negotiationRepository, participantRepository, fieldPolicy, verifiedEmailRule, json, ct)) is { } badKey)
        {
            return badKey;
        }

        // T22b (task document 2.2): the accept's checks and statements, moved unchanged into DealMoves.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.AcceptAsync(MoveOrigin.ByHand(key), sub, id, cancellationToken)).ToHttpResult(),
            cancellationToken);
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
    internal static void WithoutContactEmail(JsonObject stored)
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
    internal static async Task<string> AcceptReplayBodyAsync(
        RequestReceipt prior,
        string callerSub,
        IAcceptGrantRepository grants,
        INegotiationRepository negotiations,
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

        var released = await ContactRelease.ForAcceptedOfferAsync(grants, negotiations, participants, fieldPolicy, offerId, callerSub, verifiedEmailRule, cancellationToken);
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
    /// Since T22b the decline's checks and statements are <see cref="DealMoves.DeclineAsync"/>, unchanged.
    /// </summary>
    private static async Task<IResult> DeclineOffer(
        HttpContext context,
        Guid id,
        DealMoves moves,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, null, receipts, out var key) is { } badKey)
            return badKey;

        // T22b (task document 2.2): the decline's checks and statements, moved unchanged into DealMoves.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.DeclineAsync(MoveOrigin.ByHand(key), sub, id, cancellationToken)).ToHttpResult(),
            cancellationToken);
    }

    /// <summary>
    /// T10 (spec §5.8, §11.3), T13 (spec §6.1), T15 (E3.8), T16, T17: a counter. Since T22b the
    /// counter's checks and statements are <see cref="DealMoves.CounterAsync"/>, unchanged.
    /// </summary>
    private static async Task<IResult> CounterOffer(
        HttpContext context,
        Guid id,
        CounterOfferRequest request,
        DealMoves moves,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, request, receipts, out var key) is { } badKey)
            return badKey;

        // T22b (task document 2.2): the counter's checks and statements, moved unchanged into DealMoves.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.CounterAsync(
                MoveOrigin.ByHand(key), sub, id, request.Amount, request.Currency, request.Terms, cancellationToken)).ToHttpResult(),
            cancellationToken);
    }

    /// <summary>
    /// T15 (E3.3): the maker withdraws their own open offer, only while it is Open. A receiver,
    /// like a stranger, gets 404. The checks of decline, in its order; then one transaction: the
    /// negotiation claimed while Open and not lapsed, and the offer moved from Open to Withdrawn
    /// at the version read, which releases its open-offer slot (E3.8). A write that matches
    /// nothing rolls back and is answered by reading the negotiation again (T13 spec §6.2).
    /// T16: a key's claim first; a withdrawn entry by the maker. Since T22b the withdraw's checks
    /// and statements are <see cref="DealMoves.WithdrawAsync"/>, unchanged.
    /// </summary>
    private static async Task<IResult> WithdrawOffer(
        HttpContext context,
        Guid id,
        DealMoves moves,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, null, receipts, out var key) is { } badKey)
            return badKey;

        // T22b (task document 2.2): the withdraw's checks and statements, moved unchanged into DealMoves.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.WithdrawAsync(MoveOrigin.ByHand(key), sub, id, cancellationToken)).ToHttpResult(),
            cancellationToken);
    }

    /// <summary>T15 (E3.8): a second open offer by one party, refused by the slot's unique index.</summary>
    internal static bool IsOpenSlotTaken(Exception exception)
        => DatabaseErrors.IsUniqueViolationOfIndex(exception, OfferOpenSlot.HoldingIndexName, OfferOpenSlot.SqliteColumns);
}
