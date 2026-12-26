using Dealoware.Api.Auth;
using Dealoware.Api.Doorway;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Ratings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T49 (E10.2, task document 2.5, 2.6): feedback after a deal. Each side of an agreed negotiation
/// says once whether the deal went through and gives a thumb about the other party.
/// <list type="bullet">
/// <item><c>POST /negotiations/{id}/feedback</c>: 201 the first time; 200 with the stored answer when
/// the same is sent again, so the call is safe to repeat and takes no <c>Idempotency-Key</c>; 409
/// when a different one is sent later, or before an accept.</item>
/// <item><c>GET /negotiations/{id}/feedback</c>: the caller's own side only, in any status.</item>
/// </list>
/// Neither ever says whether the other side has given feedback, and nothing else of the engine
/// changes with it: not the negotiation, not the listing, no rating. The event
/// (<c>deal-feedback</c>) goes to the giver and to the Platform for the giver.
/// <para>
/// A participant credential (a key, its token, a <c>full</c> bot, a pass); neither route is marked
/// for the assistant doorway, so T20's gate refuses an assistant key (403). 404 with no body for a
/// caller that is not a party, a removed negotiation and an unknown ID alike. Nothing is logged.
/// </para>
/// </summary>
public static class DealFeedbackEndpoints
{
    /// <summary>Task document 2.8: the two members' faults.</summary>
    public const string WentThroughFault = "wentThrough must be true or false.";

    public static readonly string ThumbFault = $"thumb must be one of: {string.Join(", ", DealFeedback.Thumbs)}.";

    /// <summary>Task document 2.8: feedback on a negotiation that is not agreed.</summary>
    public const string OnlyAfterAnAccept = "Feedback can be given only after an accept.";

    /// <summary>Task document 2.8: a second feedback that differs from the first.</summary>
    public const string AlreadyGiven = "Feedback was already given.";

    public static void MapDealFeedbackEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/negotiations");

        group.MapPost("/{id:guid}/feedback", GiveAsync)
            .WithName("GiveDealFeedback")
            .Produces<DealFeedbackResponse>(StatusCodes.Status201Created)
            .Produces<DealFeedbackResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/feedback", GetAsync)
            .WithName("GetDealFeedback")
            .Produces<DealFeedbackResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// The checks, in this order: sign-in (401); the policy's Write and Read on DealFeedback (404);
    /// the caller's own negotiation (404); the body (400 in the validation shape, one entry per
    /// member; a value of the wrong JSON type is the framework's bare 400). Then one transaction:
    /// the negotiation's row held, whatever its status (none: removed meanwhile, 404); agreed or
    /// not (409); the side's row (the same answer 200, a different one 409); else the row and its
    /// event. Two calls at once for one side wait on the row and run in turn, so the second reads
    /// the first's row.
    /// <para>
    /// No expiry is applied here: an Open negotiation past its end is refused as any that is not
    /// agreed, and is left as it is. If the row's key or the event's dedupe key is refused all the
    /// same, nothing of this call is kept, and it answers from the stored row.
    /// </para>
    /// </summary>
    private static async Task<IResult> GiveAsync(
        HttpContext context,
        Guid id,
        DealFeedbackRequest request,
        INegotiationRepository negotiations,
        IDealFeedbackRepository feedbacks,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldAction.Write) || !May(fieldPolicy, sub, FieldAction.Read))
            return Results.NotFound();

        var negotiation = await negotiations.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null || SideOf(negotiation, sub) is not { } side)
            return Results.NotFound();

        if (FaultsOf(request) is { Count: > 0 } faults)
            return Results.ValidationProblem(faults);
        var wentThrough = request.WentThrough!.Value;
        var thumb = request.Thumb!;

        IResult? answer = null;
        try
        {
            await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await negotiations.HoldAnyStatusAsync(id, ct) != 1)
                    {
                        answer = Results.NotFound();
                        return false;
                    }

                    if (await negotiations.GetStatusAsync(id, ct) != NegotiationStatus.Agreed)
                    {
                        answer = Results.Conflict(new { error = OnlyAfterAnAccept });
                        return false;
                    }

                    if (await feedbacks.GetAsync(id, side, ct) is { } stored)
                    {
                        answer = AgainAnswer(stored, wentThrough, thumb);
                        return false;
                    }

                    var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
                    var given = DealFeedback.Create(id, side, wentThrough, thumb, now);
                    await feedbacks.AddAsync(given, ct);
                    eventLog.Stage(EngineEvent.Record(
                        EngineEvent.DealFeedback, now, sub, negotiationId: id, artifactId: negotiation.ArtifactId,
                        dedupeKey: EngineEvent.DealFeedbackKey(id, side)));
                    answer = Results.Created($"/negotiations/{id}/feedback", ResponseOf(given));
                    return true;
                },
                cancellationToken);
        }
        catch (Exception exception) when (IsGivenMeanwhile(exception))
        {
            if (await feedbacks.GetAsync(id, side, cancellationToken) is not { } stored)
                throw;
            answer = AgainAnswer(stored, wentThrough, thumb);
        }

        return answer!;
    }

    /// <summary>
    /// Sign-in (401); the policy's Read on DealFeedback (404); the caller's own negotiation, in any
    /// status (404); then the row of the caller's own side. A read only, with no lock; no expiry is
    /// applied and nothing is written.
    /// </summary>
    private static async Task<IResult> GetAsync(
        HttpContext context,
        Guid id,
        INegotiationRepository negotiations,
        IDealFeedbackRepository feedbacks,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldAction.Read))
            return Results.NotFound();

        var negotiation = await negotiations.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null || SideOf(negotiation, sub) is not { } side)
            return Results.NotFound();

        return Results.Ok(ResponseOf(await feedbacks.GetAsync(id, side, cancellationToken)));
    }

    private static string? SideOf(Negotiation negotiation, string sub)
        => DealFeedback.SideOf(sub, negotiation.PartyAParticipantId, negotiation.PartyBParticipantId);

    /// <summary>The faults of the body, one entry per member.</summary>
    private static Dictionary<string, string[]> FaultsOf(DealFeedbackRequest request)
    {
        var faults = new Dictionary<string, string[]>();
        if (request.WentThrough is null)
            faults["wentThrough"] = [WentThroughFault];
        if (!DealFeedback.IsThumb(request.Thumb))
            faults["thumb"] = [ThumbFault];
        return faults;
    }

    /// <summary>The answer when the side's feedback is already stored: 200 with it when this one is the same, else 409.</summary>
    private static IResult AgainAnswer(DealFeedback stored, bool wentThrough, string thumb)
        => stored.Is(wentThrough, thumb)
            ? Results.Ok(ResponseOf(stored))
            : Results.Conflict(new { error = AlreadyGiven });

    private static DealFeedbackResponse ResponseOf(DealFeedback? feedback)
        => feedback is null
            ? new DealFeedbackResponse { Given = false }
            : new DealFeedbackResponse
            {
                Given = true,
                WentThrough = feedback.WentThrough,
                Thumb = feedback.Thumb,
                GivenAt = feedback.CreatedAt
            };

    /// <summary>
    /// The refusal of a side's second row, by the table's primary key, or of its event, by the dedupe
    /// key: another call stored this side's feedback first. A primary key is matched as T22's are,
    /// since SQLite refuses it with a code of its own.
    /// </summary>
    private static bool IsGivenMeanwhile(Exception exception)
        => DoorwayMoveRunner.IsKeyClash(exception, DealFeedback.KeyName, DealFeedback.KeySqliteColumns)
           || DatabaseErrors.IsUniqueViolationOfIndex(exception, EngineEvent.DedupeIndexName, EngineEvent.DedupeSqliteColumns);

    private static bool May(IFieldPolicy fieldPolicy, string sub, FieldAction action)
        => fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.DealFeedback, action, FieldResourceContext.ForSelfProfile(sub));

    private static async Task<string?> SubAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}
