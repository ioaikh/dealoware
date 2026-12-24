using Dealoware.Api.Auth;
using Dealoware.Application.Strategies.Dtos;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T62c (E5.2, E5.1, PRD decisions 114 and 118, points B and A, task document 2.5, 2.8, 3.1 to
/// 3.4): saving a copy as a template. <c>POST /artifacts/{id}/strategy/template</c> and
/// <c>POST /negotiations/{id}/strategy/template</c> make a new original, the caller's, from the
/// caller's own live copy on that target (on a negotiation, the caller's side only), under the
/// cap of 100 originals. Nothing else changes: no column of the copy, the listing or the
/// negotiation is written, and the new original has no link to the copy. Always a new original.
/// <para>
/// The target is found as <c>GET .../strategy</c> finds it: a listing that is the caller's and
/// not removed, in any other status; a negotiation the caller is a party to and not soft-deleted,
/// in any status (point B). On a negotiation the copy is the caller's own copy there only: where
/// the seller's copy was detached, or (an unmarked negotiation) only the listing's copy applies,
/// there is nothing to save (point A, 2.5).
/// </para>
/// <para>
/// Neither route is marked for the assistant doorway, so T20's gate refuses an assistant key
/// (403). The policy is asked for Read on StrategyAttachment (the copy) and Write on
/// StrategyGuardrails (the new original) for the caller's principal; either denied: 404, no body.
/// T18 counts each call as a change; no event; no request key (T16), so a save sent again makes a
/// second original (5.4, item 2).
/// </para>
/// </summary>
public static class StrategyTemplateEndpoints
{
    public static void MapStrategyTemplateEndpoints(this WebApplication app)
    {
        Map(app.MapGroup("/artifacts"), StrategyTargetKind.Listing, "Listing");
        Map(app.MapGroup("/negotiations"), StrategyTargetKind.Negotiation, "Negotiation");
    }

    private static void Map(RouteGroupBuilder group, StrategyTargetKind kind, string name)
    {
        group.MapPost("/{id:guid}/strategy/template", (HttpContext context, Guid id, SaveStrategyTemplateRequest? request, IStrategyCopyRepository copies, IStrategyRepository strategies, IParticipantRepository participants, IFieldPolicy fieldPolicy, IEngineUnitOfWork unitOfWork, TimeProvider clock, CancellationToken ct)
                => SaveAsync(context, kind, id, request, copies, strategies, participants, fieldPolicy, unitOfWork, clock, ct))
            // 403: an assistant key or its token (T20's gate); 429: T18's speed limits (T62d, T62c's review N3).
            .WithName($"Save{name}StrategyAsTemplate")
            .Produces<StrategyTemplateResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status429TooManyRequests);
    }

    /// <summary>
    /// The save (task document 3.4), its checks in this order: sign-in (401); the target the
    /// caller's and visible (404, no body); the policy (404, no body); the body (400: <c>name</c>
    /// sent and over 500 characters or holding U+0000); the caller's live copy there (404
    /// <c>No strategy is attached here.</c>). The body comes before the copy is read, so a wrong
    /// body costs no read of it (2.5). Then one transaction: the participant's row held (401 when
    /// it matches nothing), the count of its originals not deleted (409 at 100), the live copy read
    /// again (404 <c>No strategy is attached here.</c> when detached since), the new original
    /// added from that read (<see cref="Strategy.SavedFrom"/>). 201, <c>Location</c> the new
    /// original, answered with <c>savedFrom</c>. A refused save changes nothing.
    /// </summary>
    private static async Task<IResult> SaveAsync(
        HttpContext context,
        StrategyTargetKind kind,
        Guid id,
        SaveStrategyTemplateRequest? request,
        IStrategyCopyRepository copies,
        IStrategyRepository strategies,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (!await copies.IsVisibleTargetAsync(kind, id, sub, cancellationToken))
            return Results.NotFound();

        var principal = FieldPrincipal.User(sub);
        var owner = FieldResourceContext.ForSelfProfile(sub);
        if (!fieldPolicy.Evaluate(principal, FieldClass.StrategyAttachment, FieldAction.Read, owner)
            || !fieldPolicy.Evaluate(principal, FieldClass.StrategyGuardrails, FieldAction.Write, owner))
            return Results.NotFound();

        // Only the name is checked: the copy's body and guardrails are saved as stored (3.3).
        var name = request?.Name;
        var faults = StrategyRules.NameAndBodyFaults(name, null).ToList();
        if (faults.Count > 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { { "errors", faults.ToArray() } });

        if (await copies.GetLiveCopyAsync(sub, kind, id, cancellationToken) is null)
            return Results.NotFound(new { error = StrategyCopyEndpoints.NothingAttached });

        IResult? refused = null;
        Strategy? made = null;
        Guid copyId = default;
        var clamped = false;
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participants.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Suspended or deleted since sign-in.
                    refused = Results.Unauthorized();
                    return false;
                }

                if (await strategies.CountKeptAsync(sub, ct) >= StrategyRules.MaxPerParticipant)
                {
                    refused = Results.Conflict(new { error = StrategyEndpoints.TooMany });
                    return false;
                }

                // Read again inside the transaction (one statement, no lock): a copy detached
                // since the read above leaves nothing to save; an edit since is what is saved.
                var copy = await copies.GetLiveCopyAsync(sub, kind, id, ct);
                if (copy is null)
                {
                    refused = Results.NotFound(new { error = StrategyCopyEndpoints.NothingAttached });
                    return false;
                }

                (made, clamped) = Strategy.SavedFrom(copy, name, StrategyRules.ToStoredInstant(clock.GetUtcNow()));
                copyId = copy.Id;
                await strategies.AddAsync(made, ct);
                return true;
            },
            cancellationToken);

        if (refused is not null)
            return refused;

        return Results.Created(
            $"/strategies/{made!.Id}",
            StrategyMapper.ToTemplateResponse(made, principal, fieldPolicy, copyId, clamped));
    }
}
