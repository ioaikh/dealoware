using Dealoware.Api.Auth;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Negotiation API endpoints with fail-closed authentication.
/// 
/// All endpoints require valid Authorization header (Bearer JWT or ApiKey).
/// Party-only access: non-party requests return 404 (no information leak).
/// 
/// D7-D10 Implementation:
/// - D7: 1:1 Negotiation creation with complementary intents
/// - D8: Place offers (via /negotiations/{id}/offers)
/// - D9: Close negotiation (cancels all open offers)
/// - D10: Expiration check on mutating operations
/// 
/// T10 (spec §6.4): a negotiation starts only on an Active listing.
/// T10 (spec §5.8, §11.3): placing an offer claims the listing at the content
/// version the offer records; 409 when the listing changed during the request.
/// </summary>
public static class NegotiationEndpoints
{
    /// <summary>
    /// T10 (spec §9.4): the start's refusal on a listing that is not Active.
    /// The caller is often not the owner, so it does not name the status.
    /// </summary>
    public const string ListingNotTakingNegotiations = "This listing is not taking new negotiations.";

    public static void MapNegotiationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/negotiations");

        group.MapGet("/", ListNegotiations)
            .WithName("ListNegotiations")
            .Produces<List<NegotiationResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/", CreateNegotiation)
            .WithName("CreateNegotiation")
            .Produces<NegotiationResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}", GetNegotiation)
            .WithName("GetNegotiation")
            .Produces<NegotiationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/offers", PlaceOffer)
            .WithName("PlaceOffer")
            .Produces<OfferResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/close", CloseNegotiation)
            .WithName("CloseNegotiation")
            .Produces<NegotiationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListNegotiations(
        HttpContext context,
        INegotiationRepository negotiationRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var negotiations = await negotiationRepository.GetByParticipantAsync(sub, cancellationToken);
        
        foreach (var negotiation in negotiations)
        {
            negotiation.CheckAndApplyExpiration();
        }
        await negotiationRepository.SaveChangesAsync(cancellationToken);

        var response = negotiations.Select(n => NegotiationMapper.ToResponse(n, includeOffers: false)).ToList();
        return Results.Ok(response);
    }

    private static async Task<IResult> CreateNegotiation(
        HttpContext context,
        CreateNegotiationRequest request,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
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

        // Only whether the listing is there: its status is the claim's below.
        if (!await artifactRepository.ExistsAsync(request.ArtifactId, cancellationToken))
            return Results.NotFound(new { error = "Artifact not found" });

        if (request.CounterpartyParticipantId == sub)
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "CounterpartyParticipantId", new[] { "Cannot negotiate with yourself" } }
                });

        var counterparty = await participantRepository.GetBySubAsync(request.CounterpartyParticipantId, cancellationToken);
        if (counterparty is null || !counterparty.IsActive)
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "CounterpartyParticipantId", new[] { "Counterparty participant not found or inactive" } }
                });

        var (negotiation, errors) = Negotiation.Create(
            request.ArtifactId,
            sub,
            request.CounterpartyParticipantId,
            request.CallerIntent,
            request.CounterpartyIntent,
            request.StartsAt,
            request.EndsAt);

        if (errors.Count > 0)
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", errors.ToArray() }
                });

        // T10 (spec §6.4, §11.3): the negotiation is stored in one transaction
        // whose first statement claims the listing while it is Active and not
        // removed. The claim holds the row: a pause or a removal that comes
        // after waits for this commit; one that came first is seen here.
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await artifactRepository.ClaimForNewNegotiationAsync(request.ArtifactId, ct) != 1)
                    return false;

                await negotiationRepository.AddAsync(negotiation!, ct);
                return true;
            },
            cancellationToken);

        if (!stored)
        {
            // Rolled back, nothing stored. Read again: gone is the 404 above; still
            // there is 409, with no word about its status.
            return await artifactRepository.ExistsAsync(request.ArtifactId, cancellationToken)
                ? Results.Conflict(new { error = ListingNotTakingNegotiations })
                : Results.NotFound(new { error = "Artifact not found" });
        }

        var response = NegotiationMapper.ToResponse(negotiation!, includeOffers: false);
        return Results.Created($"/negotiations/{negotiation!.Id}", response);
    }

    private static async Task<IResult> GetNegotiation(
        HttpContext context,
        Guid id,
        INegotiationRepository negotiationRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        negotiation.CheckAndApplyExpiration();
        await negotiationRepository.SaveChangesAsync(cancellationToken);

        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        return Results.Ok(response);
    }

    private static async Task<IResult> PlaceOffer(
        HttpContext context,
        Guid id,
        CreateOfferRequest request,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IArtifactRepository artifactRepository,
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

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "Negotiation has expired" });
        }

        if (negotiation.Status != NegotiationStatus.Open)
            return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot place offer" });

        if (negotiation.HasOpenOfferFrom(sub))
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", new[] { "You already have an open offer in this negotiation" } }
                });

        var toParticipantId = negotiation.GetOtherParty(sub)!;

        // T10 (spec §5.8, §11.3): the offer records the listing's content version it is made
        // against, and that version is what its transaction claims on the listing row.
        var contentVersion = await artifactRepository.GetContentVersionAsync(negotiation.ArtifactId, cancellationToken);

        var (offer, errors) = Offer.Create(
            negotiation.Id,
            sub,
            toParticipantId,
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
        // material edit that got in first makes the claim match nothing: the transaction rolls
        // back and the engine answers 409 (ListingClaims). One that comes after waits for this
        // commit, and its cancel then sees this offer.
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await ListingClaims.ForOfferAsync(artifactRepository, negotiation.ArtifactId, contentVersion, ct);
                await offerRepository.AddAsync(offer!, ct);
                return true;
            },
            cancellationToken);

        var response = NegotiationMapper.ToOfferResponse(offer!);
        return Results.Created($"/offers/{offer!.Id}", response);
    }

    private static async Task<IResult> CloseNegotiation(
        HttpContext context,
        Guid id,
        INegotiationRepository negotiationRepository,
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

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "Negotiation has expired" });
        }

        if (!negotiation.Close())
            return Results.Conflict(new { error = $"Cannot close negotiation in status {negotiation.Status}" });

        var openOffers = await offerRepository.GetOpenByNegotiationAsync(negotiation.Id, cancellationToken);
        foreach (var offer in openOffers)
        {
            offer.Cancel();
        }
        offerRepository.UpdateRange(openOffers);

        await negotiationRepository.SaveChangesAsync(cancellationToken);

        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        return Results.Ok(response);
    }
}
