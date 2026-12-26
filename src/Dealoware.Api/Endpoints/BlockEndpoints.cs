using System.Globalization;
using Dealoware.Api.Auth;
using Dealoware.Domain;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T24 (E6.8, task document 3.9): whom the caller has blocked. A blocked person cannot start a
/// negotiation about the caller's listings (<c>NegotiationEndpoints.CheckStartAsync</c>); nothing
/// else changes: the negotiations that exist go on, the listings stay in search, and the caller can
/// still start with them.
/// <para>
/// Only the caller's own blocks; no route and no answer tells anyone else that a block exists.
/// FieldClass BlockedParticipant: <c>User</c> reads, writes and lists their own; every other caller
/// type of these routes is denied (404 with no body when the policy denies). The routes are not
/// marked for the assistant doorway, so T20's gate refuses an assistant key (403).
/// </para>
/// </summary>
public static class BlockEndpoints
{
    public const string ParticipantIdRequired = "participantId is required.";
    public const string Yourself = "You cannot block yourself.";

    /// <summary>The 409 at the limit of live blocks (settled point 11).</summary>
    public static readonly string TooMany =
        $"You have blocked {ParticipantBlock.MostPerParticipant.ToString("N0", CultureInfo.InvariantCulture)} people. Unblock one first.";

    /// <summary>The log category of the one line a block, or its lifting, leaves.</summary>
    public const string LogCategory = "Dealoware.Api.Blocks";

    public sealed record BlockRequest(string? ParticipantId);

    public sealed record BlockResponse(string ParticipantId, DateTimeOffset CreatedAt);

    public static void MapBlockEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/blocks").WithTags("Blocks");

        group.MapPost("", CreateAsync)
            .WithName("CreateBlock")
            .Produces<BlockResponse>(StatusCodes.Status201Created)
            .Produces<BlockResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("", ListAsync)
            .WithName("ListBlocks")
            .Produces<List<BlockResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapDelete("/{participantId}", RemoveAsync)
            .WithName("RemoveBlock")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized);
    }

    /// <summary>
    /// The checks, in this order: sign-in (401); the policy (404); the body (400), yourself
    /// included. Then one transaction: the caller's participant row held while active (401), so two
    /// blocks by one person come one after the other; the person, there and not removed (404); the
    /// live block already there, answered again (200); the limit (409); the block stored (201).
    /// </summary>
    private static async Task<IResult> CreateAsync(
        HttpContext context,
        BlockRequest request,
        IParticipantBlockRepository blocks,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();
        if (!May(fieldPolicy, sub, FieldAction.Write))
            return Results.NotFound();

        var fault = string.IsNullOrWhiteSpace(request.ParticipantId) ? ParticipantIdRequired
            : StoredText.HasNul(request.ParticipantId) ? StoredText.NulFault("participantId")
            : string.Equals(request.ParticipantId, sub, StringComparison.Ordinal) ? Yourself
            : null;
        if (fault is not null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { { "errors", [fault] } });

        IResult? refusal = null;
        ParticipantBlock? live = null;
        ParticipantBlock? made = null;
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participants.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Suspended or removed since its credential was checked.
                    refusal = Results.Unauthorized();
                    return false;
                }

                if (await participants.GetBySubAsync(request.ParticipantId!, ct) is not { } blocked)
                {
                    refusal = Results.NotFound();
                    return false;
                }

                live = await blocks.FindLiveAsync(sub, blocked.Sub, ct);
                if (live is not null)
                    return false;

                if (await blocks.CountLiveAsync(sub, ct) >= ParticipantBlock.MostPerParticipant)
                {
                    refusal = Results.Conflict(new { error = TooMany });
                    return false;
                }

                // Cut to what the database keeps, so a repeat's answer is this one, byte for byte.
                made = ParticipantBlock.Create(sub, blocked.Sub, StrategyRules.ToStoredInstant(clock.GetUtcNow()));
                await blocks.AddAsync(made, ct);
                return true;
            },
            cancellationToken);

        if (refusal is not null)
            return refusal;
        if (live is not null)
            return Results.Ok(ResponseOf(live));

        // Never who blocked whom (task document 3.10).
        loggers.CreateLogger(LogCategory).LogInformation("Block {BlockId} made", made!.Id);
        return Results.Json(ResponseOf(made), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>The caller's own live blocks, newest first: at most <see cref="ParticipantBlock.MostPerParticipant"/>.</summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        IParticipantBlockRepository blocks,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();
        if (!May(fieldPolicy, sub, FieldAction.List))
            return Results.NotFound();

        return Results.Ok((await blocks.ListLiveAsync(sub, cancellationToken)).Select(ResponseOf).ToList());
    }

    /// <summary>
    /// Lifts the caller's block of the person named: 204, also when there was none, so the answer
    /// says nothing of whether that person exists. The block's row is marked, never deleted.
    /// </summary>
    private static async Task<IResult> RemoveAsync(
        HttpContext context,
        string participantId,
        IParticipantBlockRepository blocks,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();
        if (!May(fieldPolicy, sub, FieldAction.Write))
            return Results.NotFound();

        var signedOut = false;
        Guid? lifted = null;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participants.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    signedOut = true;
                    return false;
                }

                if (await blocks.FindLiveAsync(sub, participantId, ct) is not { } block
                    || !block.Remove(StrategyRules.ToStoredInstant(clock.GetUtcNow())))
                {
                    return false;
                }

                lifted = block.Id;
                return true;
            },
            cancellationToken);

        if (signedOut)
            return Results.Unauthorized();
        if (stored)
            loggers.CreateLogger(LogCategory).LogInformation("Block {BlockId} lifted", lifted);
        return Results.NoContent();
    }

    private static BlockResponse ResponseOf(ParticipantBlock block) => new(block.BlockedSub, block.CreatedAt);

    private static bool May(IFieldPolicy fieldPolicy, string sub, FieldAction action)
        => fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.BlockedParticipant, action, FieldResourceContext.ForSelfProfile(sub));

    private static async Task<string?> SubAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}
