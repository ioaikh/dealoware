using Dealoware.Api.Auth;
using Dealoware.Api.Moves;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>T22f (task document 3.2): a waiting accept, as its owner reads it.</summary>
public sealed class WaitingAcceptResponse
{
    public Guid Id { get; set; }

    public Guid NegotiationId { get; set; }

    public Guid OfferId { get; set; }

    public decimal? Amount { get; set; }

    public string? Currency { get; set; }

    public string? Terms { get; set; }

    /// <summary>The reasons' words, in 3.2's order.</summary>
    public IReadOnlyList<string> Reasons { get; set; } = [];

    /// <summary>The owner's own assistant bot that asked.</summary>
    public Guid BotId { get; set; }

    /// <summary><c>waiting</c>, <c>approved</c>, <c>rejected</c> or <c>ended</c>.</summary>
    public string Status { get; set; } = WaitingAccept.Waiting;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary><c>pass</c>, <c>participant</c> or <c>full</c> once decided.</summary>
    public string? DecidedVia { get; set; }
}

/// <summary>T22f (task document 3.2): <c>GET /waiting-accepts</c>'s answer.</summary>
public sealed class WaitingAcceptListResponse
{
    public IReadOnlyList<WaitingAcceptResponse> Items { get; set; } = [];
}

/// <summary>
/// T22f (E5.5, PRD AST-8; task document 2.6, 2.11, 2.12, 3.1, 3.4): the owner's waiting accepts.
/// Four routes, none marked for the doorway, so T20's gate refuses an assistant key and its token
/// (403) before they run; every other credential acts as its owner (a participant key or its
/// token, a full bot key or its token, the Platform's pass). Only rows whose owner is the caller
/// are answered (404, no body, otherwise, as an unknown ID), by the query; the policy is not asked
/// (2.11: no assistant reaches them).
/// <list type="bullet">
/// <item><c>GET /waiting-accepts</c>: the caller's waiting accepts still waiting, newest first, at
/// most 100.</item>
/// <item><c>GET /waiting-accepts/{id}</c>: one of the caller's, in any status.</item>
/// <item><c>POST /waiting-accepts/{id}/approve</c>, in this order: sign-in; T20's gate; T16's key
/// (<c>Begin</c>: its length); the waiting row (404 unless the caller's); T16's replay; not waiting
/// (409); then T13's single path by hand (<see cref="DealMoves.AcceptAsync"/>, every check of the
/// public accept), with, after the accept's writes in its transaction, the row moved from
/// <c>waiting</c> to <c>approved</c> by a conditional update (none matched: the accept rolls back,
/// 409) and <c>approval-answered</c> (<c>approved</c>) to the owner. It answers as the public
/// accept.</item>
/// <item><c>POST /waiting-accepts/{id}/reject</c>: the waiting row (404 unless the caller's); then
/// one transaction: the negotiation's row, whatever its status (<c>HoldAnyStatusAsync</c>), then the
/// row moved from <c>waiting</c> to <c>rejected</c> by the same conditional update and
/// <c>approval-answered</c> (<c>rejected</c>) to the owner. Again on a rejected one, 200 and
/// nothing changes; on an approved or ended one, 409.</item>
/// </list>
/// A waiting accept ends with its offer (point K): a row still <c>waiting</c> whose offer is no
/// longer Open, or whose negotiation is Agreed, Closed or Expired (or gone), reads <c>ended</c>. A
/// Paused negotiation leaves it <c>waiting</c>. The end is read, never written.
/// </summary>
public static class WaitingAcceptEndpoints
{
    /// <summary>3.4: an approval or a rejection of a waiting accept that no longer waits.</summary>
    public const string NoLongerWaiting = "This accept is no longer waiting.";

    /// <summary>3.2, 5.5 item 13: the list's most rows.</summary>
    public const int ListMost = 100;

    public static void MapWaitingAcceptEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/waiting-accepts");

        group.MapGet("/", ListAsync)
            .WithName("ListWaitingAccepts")
            .Produces<WaitingAcceptListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetWaitingAccept")
            .Produces<WaitingAcceptResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/approve", ApproveAsync)
            .WithName("ApproveWaitingAccept")
            .Produces<AcceptOfferResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/reject", RejectAsync)
            .WithName("RejectWaitingAccept")
            .Produces<WaitingAcceptResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    /// <summary>
    /// The rows still waiting: stored <c>waiting</c>, the offer Open, and the negotiation Open or
    /// Paused and not deleted (2.6, point K).
    /// </summary>
    public static IQueryable<WaitingAccept> StillWaiting(DealowareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.WaitingAccepts.AsNoTracking()
            .Where(w => w.Status == WaitingAccept.Waiting
                        && db.Offers.Any(o => o.Id == w.OfferId && o.Status == OfferStatus.Open)
                        && db.Negotiations.Any(n => n.Id == w.NegotiationId
                                                    && n.DeletedAt == null
                                                    && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)));
    }

    private static async Task<CheckedCaller?> CallerAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        return caller is null || string.IsNullOrWhiteSpace(caller.Sub) ? null : caller;
    }

    private static async Task<IResult> ListAsync(HttpContext context, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();

        var rows = await StillWaiting(db)
            .Where(w => w.ParticipantId == caller.ParticipantId)
            .OrderByDescending(w => w.CreatedAt)
            .ThenByDescending(w => w.Id)
            .Take(ListMost)
            .ToListAsync(cancellationToken);
        var items = new List<WaitingAcceptResponse>(rows.Count);
        foreach (var row in rows)
            items.Add(await AnswerAsync(db, row, WaitingAccept.Waiting, cancellationToken));
        return Results.Ok(new WaitingAcceptListResponse { Items = items });
    }

    private static async Task<IResult> GetAsync(HttpContext context, Guid id, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();

        var row = await OwnRowAsync(db, id, caller, cancellationToken);
        if (row is null)
            return Results.NotFound();
        return Results.Ok(await AnswerAsync(db, row, await StatusOfAsync(db, row, cancellationToken), cancellationToken));
    }

    private static async Task<IResult> ApproveAsync(
        HttpContext context,
        Guid id,
        DealMoves moves,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        IAcceptGrantRepository grants,
        INegotiationRepository negotiations,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        IRequestReceiptRepository receipts,
        Platform.PlatformSettings platform,
        CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();
        var sub = caller.Sub;

        // T16 (E3.4): the key's length first; a repeat's answer gets the contact read again, as
        // the public accept's (decision 4 of 20 December 2026).
        var verifiedEmailRule = platform.VerifiedEmailRuleApplies;
        var json = DealIdempotency.JsonOf(context);
        if (DealIdempotency.Begin(
                context, sub, null, receipts, out var key,
                (prior, ct) => OfferEndpoints.AcceptReplayBodyAsync(prior, sub, grants, negotiations, participants, fieldPolicy, verifiedEmailRule, json, ct)) is { } badKey)
        {
            return badKey;
        }

        var row = await OwnRowAsync(db, id, caller, cancellationToken);
        if (row is null)
            return Results.NotFound();

        if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
            return replay;

        if (await StatusOfAsync(db, row, cancellationToken) != WaitingAccept.Waiting)
            return Results.Conflict(new { error = NoLongerWaiting });

        var (via, byBot) = DecidedBy(caller);
        var origin = MoveOrigin.ByHand(key) with
        {
            // 2.6, 2.12: after the accept's writes, in its transaction: the row from waiting to
            // approved; none matched (rejected meanwhile) rolls the accept back.
            ApprovalWrite = async (point, ct) =>
            {
                var now = DateTimeOffset.UtcNow;
                if (await DecideAsync(db, row.Id, WaitingAccept.Approved, via, byBot, now, ct) != 1)
                    return MoveResult.Conflict(NoLongerWaiting);
                eventLog.Stage(EngineEvent.Record(
                    EngineEvent.ApprovalAnswered, now, sub, negotiationId: row.NegotiationId, offerId: row.OfferId,
                    reason: EngineEvent.ReasonApproved));
                return null;
            }
        };

        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.AcceptAsync(origin, sub, row.OfferId, cancellationToken)).ToHttpResult(),
            cancellationToken);
    }

    private static async Task<IResult> RejectAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        INegotiationRepository negotiations,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
    {
        if (await CallerAsync(context, cancellationToken) is not { } caller)
            return Results.Unauthorized();

        var row = await OwnRowAsync(db, id, caller, cancellationToken);
        if (row is null)
            return Results.NotFound();

        var (via, byBot) = DecidedBy(caller);
        string? refusal = null;
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                // 2.6, 2.12: the negotiation's row first, whatever its status, so a rejection
                // queues with every doorway accept of the negotiation.
                await negotiations.HoldAnyStatusAsync(row.NegotiationId, ct);
                var held = await db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == row.Id, ct);
                var status = await StatusOfAsync(db, held, ct);
                if (status == WaitingAccept.Rejected)
                    return false;
                if (status != WaitingAccept.Waiting)
                {
                    refusal = NoLongerWaiting;
                    return false;
                }

                var now = DateTimeOffset.UtcNow;
                if (await DecideAsync(db, row.Id, WaitingAccept.Rejected, via, byBot, now, ct) != 1)
                {
                    refusal = NoLongerWaiting;
                    return false;
                }

                eventLog.Stage(EngineEvent.Record(
                    EngineEvent.ApprovalAnswered, now, caller.Sub, negotiationId: row.NegotiationId, offerId: row.OfferId,
                    reason: EngineEvent.ReasonRejected));
                return true;
            },
            cancellationToken);

        if (refusal is not null)
            return Results.Conflict(new { error = refusal });

        var after = await db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == row.Id, cancellationToken);
        return Results.Ok(await AnswerAsync(db, after, await StatusOfAsync(db, after, cancellationToken), cancellationToken));
    }

    /// <summary>The conditional update of a decision: from <c>waiting</c> only.</summary>
    private static Task<int> DecideAsync(
        DealowareDbContext db, Guid id, string status, string via, Guid? byBot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var at = now.ToUniversalTime();
        return db.WaitingAccepts
            .Where(w => w.Id == id && w.Status == WaitingAccept.Waiting)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(w => w.Status, status)
                    .SetProperty(w => w.DecidedAt, at)
                    .SetProperty(w => w.DecidedVia, via)
                    .SetProperty(w => w.DecidedByBotId, byBot)
                    .SetProperty(w => w.Version, w => w.Version + 1),
                cancellationToken);
    }

    /// <summary>
    /// 2.6, 3.6: the credential that decided, and the full bot when one did. T47 records an owner's
    /// rewrite of a knowledge file the same way.
    /// </summary>
    internal static (string Via, Guid? BotId) DecidedBy(CheckedCaller caller)
    {
        if (caller.IsPass)
            return (WaitingAccept.ViaPass, null);
        if (caller.BotId is { } bot)
            return (WaitingAccept.ViaFull, bot);
        return (WaitingAccept.ViaParticipant, null);
    }

    private static Task<WaitingAccept?> OwnRowAsync(DealowareDbContext db, Guid id, CheckedCaller caller, CancellationToken cancellationToken)
        => db.WaitingAccepts.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id && w.ParticipantId == caller.ParticipantId, cancellationToken);

    /// <summary>The status read (point K): a stored <c>waiting</c> that no longer waits reads <c>ended</c>.</summary>
    public static async Task<string> StatusOfAsync(DealowareDbContext db, WaitingAccept row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(row);
        if (row.Status != WaitingAccept.Waiting)
            return row.Status;
        return await StillWaiting(db).AnyAsync(w => w.Id == row.Id, cancellationToken)
            ? WaitingAccept.Waiting
            : WaitingAccept.Ended;
    }

    private static async Task<WaitingAcceptResponse> AnswerAsync(
        DealowareDbContext db, WaitingAccept row, string status, CancellationToken cancellationToken)
    {
        var offer = await db.Offers.AsNoTracking()
            .Where(o => o.Id == row.OfferId)
            .Select(o => new { o.Amount, o.Currency, o.Terms })
            .SingleOrDefaultAsync(cancellationToken);
        return new WaitingAcceptResponse
        {
            Id = row.Id,
            NegotiationId = row.NegotiationId,
            OfferId = row.OfferId,
            Amount = offer?.Amount,
            Currency = offer?.Currency,
            Terms = offer?.Terms,
            Reasons = WaitingAccept.WordsOf(row.Reasons),
            BotId = row.BotId,
            Status = status,
            CreatedAt = row.CreatedAt,
            DecidedAt = row.DecidedAt,
            DecidedVia = row.DecidedVia
        };
    }
}
