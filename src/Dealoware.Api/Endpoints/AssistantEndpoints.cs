using Dealoware.Api.Auth;
using Dealoware.Api.RateLimiting;
using Dealoware.Application.Assistant.Dtos;
using Dealoware.Application.Assistant.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Assistant;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Thin OwnAgent-only Strategy-driven AI Assistant endpoints.
/// MVP Stage C #66: X1 thin assistant behind #67 gateway.
/// 
/// Security SD checklist points enforced:
/// 1. OwnAgent-only 1:1 — acts only for owning Participant
/// 2. StrategyBody via FieldPolicy — OwnAgent R/W for owner only
/// 3. Mandatory bind #67 — platform tools/gateway only
/// 4. No LoginEmail — never in context packs/tool outputs
/// 5. Authn/IDOR fail-closed — unauth 401; wrong principal 403/404
/// 
/// OUT: Fuller Assistant (V1); free-form engine (V1); A5 sandbox (V4);
///      Multi-party; LLM provision; #68 meters; #69 UI.
/// </summary>
public static class AssistantEndpoints
{
    public static void MapAssistantEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/assistant");

        group.MapPost("/invoke", InvokeAssistant)
            .WithName("InvokeAssistant")
            .Produces<AssistantInvokeResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/capabilities", GetCapabilities)
            .WithName("GetAssistantCapabilities")
            .Produces<AssistantCapabilitiesResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/waiting/{id:guid}/approve", ApproveWaiting)
            .WithName("ApproveWaitingAccept");

        group.MapPost("/waiting/{id:guid}/reject", RejectWaiting)
            .WithName("RejectWaitingAccept");
    }

    /// <summary>
    /// Invokes the thin OwnAgent assistant for the authenticated owner.
    /// All tool I/O goes through #67 gateway exclusively.
    /// 
    /// Security:
    /// - Requires valid #5 principal (unauth → 401)
    /// - OwnAgent-only 1:1 — acts only for authenticated owner
    /// - StrategyBody via FieldPolicy OwnAgent R/W
    /// - No LoginEmail in context packs or tool outputs
    /// - Wrong principal / cross-tenant → fail-closed (404 for strategy, tool errors)
    /// </summary>
    private static async Task<IResult> InvokeAssistant(
        HttpContext context,
        AssistantInvokeRequest request,
        IAssistantService assistantService,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var domainRequest = AssistantMapper.ToDomain(request);
        var result = await assistantService.InvokeAsync(sub, domainRequest);

        var response = AssistantMapper.ToResponse(result);

        if (!result.Success)
        {
            return result.ErrorCode switch
            {
                "STRATEGY_NOT_FOUND" => Results.NotFound(response),
                "TOOL_NOT_ALLOWED" => Results.BadRequest(response),
                "UNAUTHENTICATED" => Results.Unauthorized(),
                "NOT_AGENT" => Results.Forbid(),
                "ACCESS_DENIED" => Results.Forbid(),
                _ => Results.BadRequest(response)
            };
        }

        return Results.Ok(response);
    }

    /// <summary>
    /// Gets available assistant capabilities for the authenticated owner.
    /// Only returns tools available via #67 gateway.
    /// 
    /// Security:
    /// - Requires valid #5 principal (unauth → 401)
    /// - CRITICAL: No LoginEmail tool exposed
    /// </summary>
    private static async Task<IResult> GetCapabilities(
        HttpContext context,
        IAssistantService assistantService,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var capabilities = await assistantService.GetCapabilitiesAsync(sub);
        var response = AssistantMapper.ToResponse(capabilities);

        return Results.Ok(response);
    }

    /// <summary>
    /// T22 (E5.5): the owner approves a waiting accept. An assistant key cannot approve.
    /// The accept itself is the public accept's transaction. The answer carries no name and no email.
    /// </summary>
    private static async Task<IResult> ApproveWaiting(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IOfferRepository offerRepository,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IListingReservationRepository reservationRepository,
        IAcceptGrantRepository acceptGrantRepository,
        IAfterDealRule afterDealRule,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IEngineSettingRepository settings,
        IConfiguration configuration,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        if (IsAssistantKey(context))
            return Results.Json(new { error = "The owner approves with their own key." }, statusCode: StatusCodes.Status403Forbidden);

        var waiting = await db.WaitingAccepts.FirstOrDefaultAsync(w => w.Id == id && w.OwnerSub == sub, cancellationToken);
        if (waiting is null || waiting.Status != "pending")
            return Results.NotFound();

        var offer = await offerRepository.GetByIdForPartyAsync(waiting.OfferId, sub, cancellationToken);
        var negotiation = offer is null ? null : await negotiationRepository.GetByIdForPartyAsync(offer.NegotiationId, sub, cancellationToken);
        if (offer is null || negotiation is null || offer.Status != OfferStatus.Open || negotiation.Status != NegotiationStatus.Open)
        {
            waiting.Reject(DateTimeOffset.UtcNow);
            negotiationRepository.StageEvent("approval-answered", DateTimeOffset.UtcNow, sub, waiting.NegotiationId, waiting.OfferId);
            await db.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "The offer is no longer open." });
        }

        var requireVerified = !await OpenSignUp.IsOnAsync(
            configuration[OpenSignUp.ConfigKey], ct => settings.GetValueAsync(OpenSignUp.Key, ct), cancellationToken);
        var (agreed, refusal) = await OfferEndpoints.RunAcceptTransactionAsync(
            sub, negotiation.Id, negotiation.Version, offer.Id, offer.Version, negotiation.ArtifactId,
            negotiation.PartyAParticipantId, negotiation.PartyBParticipantId, offer.FromParticipantId,
            offer.Amount, offer.Currency, offer.Terms, requireVerified,
            artifactRepository, negotiationRepository, offerRepository, reservationRepository,
            acceptGrantRepository, participantRepository, afterDealRule, unitOfWork, cancellationToken);
        if (!agreed)
            return Results.Conflict(new { error = refusal ?? "The offer was not accepted." });

        waiting.Approve(DateTimeOffset.UtcNow);
        negotiationRepository.StageEvent("approval-answered", DateTimeOffset.UtcNow, sub, negotiation.Id, offer.Id, negotiation.ArtifactId);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "accepted" });
    }

    private static async Task<IResult> RejectWaiting(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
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
        if (IsAssistantKey(context))
            return Results.Json(new { error = "The owner approves with their own key." }, statusCode: StatusCodes.Status403Forbidden);

        var waiting = await db.WaitingAccepts.FirstOrDefaultAsync(w => w.Id == id && w.OwnerSub == sub, cancellationToken);
        if (waiting is null || waiting.Status != "pending")
            return Results.NotFound();

        waiting.Reject(DateTimeOffset.UtcNow);
        negotiationRepository.StageEvent("approval-answered", DateTimeOffset.UtcNow, sub, waiting.NegotiationId, waiting.OfferId);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "rejected" });
    }

    private static bool IsAssistantKey(HttpContext context)
    {
        var credential = SpeedLimitMiddleware.ReadCredential(context);
        return credential is not null
            && CallerCheck.TryGetCaller(credential, out var hit)
            && hit.Scope == ApiKeyCredential.AssistantScope;
    }
}
