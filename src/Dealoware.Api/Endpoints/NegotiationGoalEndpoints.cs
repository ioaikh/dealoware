using Dealoware.Api.Auth;
using Dealoware.Application.Strategies.Dtos;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T63b (answer Q3 and its follow-ups, task document 2.7, 3.1 to 3.4): the person's usual
/// negotiation goal, picked from a fixed list (<see cref="NegotiationGoals.All"/>).
/// <c>GET /profile/negotiation-goal</c> answers it, <c>fair-value</c> with <c>picked</c> false when
/// never picked or cleared; <c>PUT</c> sets it, or clears it with null. Kept in
/// <c>ParticipantDefaultChoices.Goal</c>, written by one insert-or-update that changes only that
/// column. It steers nothing in T63.
/// <para>
/// Only the caller's own row; no other route answers it. FieldClass StrategyDefaults: <c>User</c>
/// reads and writes; every other caller type is denied (404 with no body when the policy denies).
/// Neither route is marked for the assistant doorway, so T20's gate refuses an assistant key (403).
/// T18 counts the <c>PUT</c> as a change. No event; no goal is logged.
/// </para>
/// </summary>
public static class NegotiationGoalEndpoints
{
    /// <summary>Task document 3.3: a goal that is not one of the seven codes.</summary>
    public static readonly string GoalNotInList = $"goal must be one of: {string.Join(", ", NegotiationGoals.All)}.";

    public static void MapNegotiationGoalEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/profile/negotiation-goal");

        group.MapGet("", GetAsync)
            .WithName("GetNegotiationGoal")
            .Produces<NegotiationGoalResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPut("", PutAsync)
            .WithName("PutNegotiationGoal")
            .Produces<NegotiationGoalResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> GetAsync(
        HttpContext context,
        IDefaultChoicesRepository choices,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldAction.Read))
            return Results.NotFound();

        return Results.Ok(ResponseOf(await choices.GetAsync(sub, cancellationToken)));
    }

    /// <summary>
    /// The checks, in this order: sign-in (401); the policy's Write and Read on StrategyDefaults
    /// (404); the body (400 in the validation shape: a goal not one of the seven; a value that is
    /// not a string is the framework's bare 400). Then one transaction: the row's one
    /// insert-or-update (401 when the participant is no longer active), then the row read back
    /// and answered.
    /// </summary>
    private static async Task<IResult> PutAsync(
        HttpContext context,
        NegotiationGoalRequest request,
        IDefaultChoicesRepository choices,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sub = await SubAsync(context, cancellationToken);
        if (sub is null)
            return Results.Unauthorized();

        if (!May(fieldPolicy, sub, FieldAction.Write) || !May(fieldPolicy, sub, FieldAction.Read))
            return Results.NotFound();

        if (request.Goal is { } goal && !NegotiationGoals.All.Contains(goal, StringComparer.Ordinal))
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", [GoalNotInList] }
                });
        }

        ParticipantDefaultChoices? stored = null;
        var written = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await choices.SetGoalAsync(sub, request.Goal, StrategyRules.ToStoredInstant(clock.GetUtcNow()), ct) != 1)
                    return false;
                stored = await choices.GetAsync(sub, ct);
                return true;
            },
            cancellationToken);

        // Nothing changed: the participant no longer active.
        return written ? Results.Ok(ResponseOf(stored)) : Results.Unauthorized();
    }

    /// <summary>The usual goal as answered: the one picked, else <see cref="NegotiationGoals.Default"/>, not picked.</summary>
    private static NegotiationGoalResponse ResponseOf(ParticipantDefaultChoices? choices)
        => choices?.Goal is { } goal
            ? new NegotiationGoalResponse { Goal = goal, Picked = true }
            : new NegotiationGoalResponse { Goal = NegotiationGoals.Default, Picked = false };

    private static bool May(IFieldPolicy fieldPolicy, string sub, FieldAction action)
        => fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.StrategyDefaults, action, FieldResourceContext.ForSelfProfile(sub));

    private static async Task<string?> SubAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}
