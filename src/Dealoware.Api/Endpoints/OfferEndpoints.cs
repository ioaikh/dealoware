using Dealoware.Api.Auth;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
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
/// NO contact/PII in any response.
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
            .Produces<List<OfferResponse>>(StatusCodes.Status200OK)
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

        if (!PartyList.TryRead(context.Request, out var limit, out var statusText, out var after, out var error))
            return Results.BadRequest(new { error });

        OfferStatus? status = null;
        if (statusText is not null)
        {
            if (!Enum.TryParse<OfferStatus>(statusText, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                return Results.BadRequest(new { error = "status is not an offer status." });
            status = parsed;
        }

        var page = await offerRepository.PageForPartyAsync(sub, status, limit, after, cancellationToken);
        return Results.Ok(new PartyListResponse<OfferResponse>
        {
            Items = page.Items.Select(NegotiationMapper.ToOfferResponse).ToList(),
            NextCursor = page.NextCursor
        });
    }

    private static async Task<IResult> GetOffer(
        HttpContext context,
        Guid id,
        IOfferRepository offerRepository,
        IAcceptGrantRepository acceptGrantRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        IEngineSettingRepository settings,
        IConfiguration configuration,
        JwtService jwtService,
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
            var requireVerified = !await OpenSignUp.IsOnAsync(
                configuration[OpenSignUp.ConfigKey], ct => settings.GetValueAsync(OpenSignUp.Key, ct), cancellationToken);
            var released = await ContactRelease.ForAcceptedOfferAsync(
                acceptGrantRepository, participantRepository, fieldPolicy, offer.Id, sub, requireVerified, cancellationToken);
            if (released.Allowed)
                NegotiationMapper.ReleaseContact(response, released.ContactEmail);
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
        IEngineSettingRepository settings,
        IConfiguration configuration,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var requireVerified = !await OpenSignUp.IsOnAsync(
            configuration[OpenSignUp.ConfigKey], ct => settings.GetValueAsync(OpenSignUp.Key, ct), cancellationToken);

        var (key, stop) = await DealIdempotency.BeginAsync(context, sub, receipts, cancellationToken);
        if (stop is not null)
            return stop;

        var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return Results.NotFound();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (offer.ToParticipantId != sub)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "Negotiation has expired" });
        }

        if (StatusRefusal(negotiation.Status) is { } statusRefusal)
            return Results.Conflict(new { error = statusRefusal });

        if (negotiation.Status != NegotiationStatus.Open)
            return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot accept offer" });

        if (offer.Status != OfferStatus.Open)
            return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot accept" });

        var negotiationId = negotiation.Id;
        var negotiationVersion = negotiation.Version;
        var offerId = offer.Id;
        var offerVersion = offer.Version;
        var artifactId = negotiation.ArtifactId;
        var partyA = negotiation.PartyAParticipantId;
        var partyB = negotiation.PartyBParticipantId;
        var offeror = offer.FromParticipantId;

        var (agreed, refusal) = await RunAcceptTransactionAsync(
            sub, negotiationId, negotiationVersion, offerId, offerVersion, artifactId, partyA, partyB, offeror,
            offer.Amount, offer.Currency, offer.Terms, requireVerified,
            artifactRepository, negotiationRepository, offerRepository, reservationRepository,
            acceptGrantRepository, participantRepository, afterDealRule, unitOfWork, cancellationToken);

        if (!agreed)
            return Results.Conflict(new { error = refusal ?? await LostRaceAnswerAsync(negotiationRepository, negotiationId, AgreedElsewhere, cancellationToken) });

        // The answer, as built: the read copy shows the offer accepted. Nothing saves it again.
        offer.Accept(sub);

        var counterparty = await participantRepository.GetBySubAsync(offer.FromParticipantId, cancellationToken);
        if (counterparty is null)
        {
            var fallbackResponse = NegotiationMapper.ToOfferResponse(offer);
            return await DealIdempotency.FinishAsync(
                receipts, sub, key, context.Request.Path, StatusCodes.Status200OK, fallbackResponse, null, DateTimeOffset.UtcNow, cancellationToken);
        }

        var response = NegotiationMapper.ToAcceptOfferResponse(
            offer,
            counterparty,
            fieldPolicy,
            hasAcceptGrant: true);
        if (requireVerified && counterparty.ContactEmailVerified != true)
        {
            response.CounterpartyContactEmail = null;
            response.IncludesContactEmail = false;
            response.IdentitySealed = true;
        }

        return await DealIdempotency.FinishAsync(
            receipts, sub, key, context.Request.Path, StatusCodes.Status200OK, response, null, DateTimeOffset.UtcNow, cancellationToken);
    }

    /// <summary>
    /// T22: the accept transaction, shared by the public accept and the owner's approval of a waiting accept.
    /// </summary>
    internal static async Task<(bool Agreed, string? Refusal)> RunAcceptTransactionAsync(
        string sub,
        Guid negotiationId,
        uint negotiationVersion,
        Guid offerId,
        uint offerVersion,
        Guid artifactId,
        string partyA,
        string partyB,
        string offeror,
        decimal? amount,
        string? currency,
        string? terms,
        bool requireVerified,
        IArtifactRepository artifactRepository,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IListingReservationRepository reservationRepository,
        IAcceptGrantRepository acceptGrantRepository,
        IParticipantRepository participantRepository,
        IAfterDealRule afterDealRule,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        string? refusal = null;
        try
        {
            var agreed = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    var now = DateTimeOffset.UtcNow;
                    if (await artifactRepository.ClaimForAcceptAsync(artifactId, ct) != 1)
                        return false;
                    var listing = await artifactRepository.GetClaimedForAcceptAsync(artifactId, ct);
                    if (listing is null)
                        return false;
                    if (await negotiationRepository.AgreeAsync(negotiationId, negotiationVersion, now, ct) != 1)
                        return false;

                    var single = listing.Kind == ListingKind.Single;
                    var reason = ReservationReason.ListingKind;
                    if (!single)
                    {
                        single = await afterDealRule.TreatAsSingleAsync(
                            new AfterDealQuestion(artifactId, listing.OwnerParticipantId, negotiationId, offerId), ct);
                        reason = ReservationReason.AfterDealRule;
                    }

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
                        await negotiationRepository.PauseOthersOnListingAsync(artifactId, negotiationId, now, ct);
                        var expired = await negotiationRepository.ExpireLapsedOthersOnListingAsync(artifactId, negotiationId, now, ct);
                        await offerRepository.CancelOpenOffersOfNegotiationsAsync(expired, null, now, ct);
                    }

                    if (await offerRepository.MoveOpenOfferAsync(offerId, offerVersion, OfferStatus.Accepted, now, ct, sub) != 1)
                        return false;
                    await offerRepository.CancelOpenOffersOfNegotiationsAsync([negotiationId], offerId, now, ct);

                    var (acceptorToOfferor, offerorToAcceptor) = AcceptGrant.CreatePair(offerId, negotiationId, sub, offeror);
                    await acceptGrantRepository.AddRangeAsync(new[] { acceptorToOfferor, offerorToAcceptor }, ct);
                    await StageDealAsync(
                        artifactRepository, participantRepository, negotiationRepository,
                        partyA, partyB, negotiationId, offerId, artifactId, amount, currency, terms, now, sub, requireVerified, ct);
                    if (single)
                        negotiationRepository.StageEvent("listing-reserved", now, sub, negotiationId, offerId, artifactId);
                    return true;
                },
                cancellationToken);
            return (agreed, refusal);
        }
        catch (Exception ex) when (DatabaseErrors.IsUniqueViolationOfIndex(ex, ListingReservation.HoldingIndexName, HoldingIndexColumns))
        {
            return (false, AgreedElsewhere);
        }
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
    /// reading the negotiation again (§6.2).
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
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return Results.NotFound();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (offer.ToParticipantId != sub)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "Negotiation has expired" });
        }

        if (StatusRefusal(negotiation.Status) is { } statusRefusal)
            return Results.Conflict(new { error = statusRefusal });

        if (negotiation.Status != NegotiationStatus.Open)
            return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot decline offer" });

        if (offer.Status != OfferStatus.Open)
            return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot decline" });

        var negotiationId = negotiation.Id;
        var offerVersion = offer.Version;
        var declined = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var now = DateTimeOffset.UtcNow;
                return await negotiationRepository.ClaimOpenAsync(negotiationId, now, ct) == 1
                       && await offerRepository.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Declined, now, ct, sub) == 1;
            },
            cancellationToken);
        if (!declined)
            return Results.Conflict(new { error = await LostRaceAnswerAsync(negotiationRepository, negotiationId, PausedRefusal, cancellationToken) });

        // The answer, as built: the read copy shows the offer declined. Nothing saves it again.
        offer.Decline(sub);

        var response = NegotiationMapper.ToOfferResponse(offer);
        return Results.Ok(response);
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
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null)
            return Results.NotFound();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (offer.ToParticipantId != sub)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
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

        var termsCheck = await fieldCheck.JudgeAsync(Dealoware.Domain.FieldChecks.FieldCheck.Terms, request.Terms, cancellationToken);
        if (!termsCheck.IsAllowed)
            return Results.BadRequest(new { error = termsCheck.Reason });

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
        // from the negotiation (§6.2).
        var negotiationId = negotiation.Id;
        var originalVersion = offer.Version;
        bool countered;
        try
        {
            countered = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await ListingClaims.ForOfferAsync(artifactRepository, negotiation.ArtifactId, contentVersion, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await negotiationRepository.ClaimOpenAsync(negotiationId, now, ct) != 1
                        || await offerRepository.MoveOpenOfferAsync(id, originalVersion, OfferStatus.Superseded, now, ct, sub) != 1)
                    {
                        return false;
                    }

                    await offerRepository.AddAsync(counterOffer!, ct);
                    offerRepository.HoldOpenSlot(OfferOpenSlot.Hold(
                        counterOffer!.NegotiationId, counterOffer.FromParticipantId, counterOffer.Id, now));
                    offerRepository.StageHistory(counterOffer, "countered", sub, now);
                    return true;
                },
                cancellationToken);
        }
        catch (Exception ex) when (IsOpenSlotTaken(ex))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                { "errors", new[] { "You already have an open offer. Cancel or have it declined/countered first." } }
            });
        }

        if (!countered)
            return Results.Conflict(new { error = await LostRaceAnswerAsync(negotiationRepository, negotiationId, PausedRefusal, cancellationToken) });

        var response = NegotiationMapper.ToOfferResponse(counterOffer!);
        return Results.Created($"/offers/{counterOffer!.Id}", response);
    }

    /// <summary>T15 (E3.3): the maker withdraws their own open offer.</summary>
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
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var (key, stop) = await DealIdempotency.BeginAsync(context, sub, receipts, cancellationToken);
        if (stop is not null)
            return stop;

        var offer = await offerRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (offer is null || offer.FromParticipantId != sub)
            return Results.NotFound();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "Negotiation has expired" });
        }

        if (StatusRefusal(negotiation.Status) is { } statusRefusal)
            return Results.Conflict(new { error = statusRefusal });

        if (negotiation.Status != NegotiationStatus.Open)
            return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot withdraw offer" });

        if (offer.Status != OfferStatus.Open)
            return Results.Conflict(new { error = $"Offer is {offer.Status}, cannot withdraw" });

        var negotiationId = negotiation.Id;
        var offerVersion = offer.Version;
        var withdrawn = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var now = DateTimeOffset.UtcNow;
                return await negotiationRepository.ClaimOpenAsync(negotiationId, now, ct) == 1
                       && await offerRepository.MoveOpenOfferAsync(id, offerVersion, OfferStatus.Withdrawn, now, ct, sub) == 1;
            },
            cancellationToken);
        if (!withdrawn)
            return Results.Conflict(new { error = await LostRaceAnswerAsync(negotiationRepository, negotiationId, PausedRefusal, cancellationToken) });

        offer.Withdraw(sub);
        return await DealIdempotency.FinishAsync(
            receipts, sub, key, context.Request.Path, StatusCodes.Status200OK,
            NegotiationMapper.ToOfferResponse(offer), null, DateTimeOffset.UtcNow, cancellationToken);
    }

    private static async Task StageDealAsync(
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        INegotiationRepository negotiations,
        string partyA,
        string partyB,
        Guid negotiationId,
        Guid offerId,
        Guid artifactId,
        decimal? amount,
        string? currency,
        string? terms,
        DateTimeOffset now,
        string actor,
        bool requireVerified,
        CancellationToken cancellationToken)
    {
        var a = await participants.GetBySubAsync(partyA, cancellationToken);
        var b = await participants.GetBySubAsync(partyB, cancellationToken);
        var listing = await artifacts.GetForDealCopyAsync(artifactId, cancellationToken);
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            negotiationId,
            offerId,
            artifactId,
            amount,
            currency,
            terms,
            partyA,
            partyB,
            partyAContactEmail = requireVerified && a?.ContactEmailVerified != true ? null : a?.ContactEmail,
            partyBContactEmail = requireVerified && b?.ContactEmailVerified != true ? null : b?.ContactEmail,
            agreedAt = now,
            listing = listing is null ? null : new
            {
                id = listing.Id,
                intent = listing.Intent,
                kind = listing.Kind.ToString(),
                category = listing.Category,
                locationState = listing.LocationState,
                locationCity = listing.LocationCity,
                locationZip = listing.LocationZip,
                locations = listing.Locations,
                entities = listing.Entities.Select(e => new
                {
                    name = e.Name,
                    description = e.Description,
                    facts = e.Facts,
                    properties = e.Properties.Select(p => new { name = p.Name, type = p.Type, value = p.Value })
                }),
                values = listing.Values.Select(v => new { amount = v.Amount, currency = v.Currency })
            }
        });
        negotiations.StageDeal(Dealoware.Domain.Events.DealRecord.Create(
            negotiationId, offerId, body, Dealoware.Infrastructure.Events.DealSignatures.Sign(body),
            Dealoware.Infrastructure.Events.DealSignatures.KeyId, now));
        negotiations.StageEvent("deal", now, actor, negotiationId, offerId, artifactId);
    }

    internal static bool IsOpenSlotTaken(Exception exception)
        => DatabaseErrors.IsUniqueViolationOfIndex(exception, OfferOpenSlot.HoldingIndexName, OfferOpenSlot.SqliteColumns);
}
