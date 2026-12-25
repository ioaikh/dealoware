using Dealoware.Api.Auth;
using Dealoware.Api.Doorway;
using Dealoware.Application.Budget.Dtos;
using Dealoware.Application.Budget.Mapping;
using Dealoware.Domain.Budget;
using Dealoware.Infrastructure.Speed;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Budget status endpoints for per-Participant meters.
/// MVP Stage C #68: A8-minimum meters + hard budgets (cutoff).
/// T22e2 (task document 2.7, 3.5): the route answers the safety limit (E6.4) for the current UTC
/// day, which replaced the lifetime usage counter at the doorway.
/// 
/// Security SD checklist points enforced:
/// 1. Per-Participant meters — returns only authenticated principal's own budget
/// 2. Hard cutoff — status shows exhausted state for cutoff enforcement
/// 3. Cross-tenant cannot access — wrong principal → 404 (uniform deny)
/// 4. Metered path wall-bound (#67) — budget status not leak/escalation channel
/// 5. Authn fail-closed — unauth → 401; no budget burn; no private leak
/// 
/// OUT: Mature metering/analytics (V3); billing/escrow; owner admin UI.
/// </summary>
public static class BudgetEndpoints
{
    public static void MapBudgetEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/budget");

        group.MapGet("/status", GetBudgetStatus)
            .WithName("GetBudgetStatus")
            .Produces<BudgetStatusResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// The authenticated participant's own safety limit for the current UTC day (T22e2; task
    /// document 2.7, 3.1, 3.5), in the route's built members: <c>limitUnits</c> the setting,
    /// <c>usedUnits</c> the day's count of its doorway calls (read by <c>PeekAsync</c>, which adds
    /// nothing), <c>remainingUnits</c>, <c>isExhausted</c> (true once the next doorway call would be
    /// refused) and <c>usagePercentage</c>. 200 for every participant: the 404 for a participant
    /// with no <c>ParticipantBudgets</c> row is gone, since every participant has a safety limit,
    /// and the route reads no <c>ParticipantBudgets</c> row. Only the caller's own: the subject is
    /// the credential's participant. A counter that cannot be read is T18's 503.
    /// </summary>
    private static async Task<IResult> GetBudgetStatus(
        HttpContext context,
        DoorwayLimits limits,
        CancellationToken cancellationToken)
    {
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        if (caller is null || string.IsNullOrWhiteSpace(caller.Sub))
            return Results.Unauthorized();

        DoorwayLimits.Allowance allowance;
        try
        {
            allowance = await limits.AllowanceAsync(caller.ParticipantId, cancellationToken);
        }
        catch (SpeedCounterUnavailableException)
        {
            return new RetryAfterResult(
                Results.Json(new { error = Speed.SpeedLimitMiddleware.Unavailable }, statusCode: StatusCodes.Status503ServiceUnavailable),
                Speed.SpeedLimitMiddleware.UnavailableRetryAfterSeconds);
        }

        return Results.Ok(BudgetMapper.ToResponse(BudgetStatus.Of(allowance.Limit, allowance.Used)));
    }

    private sealed class RetryAfterResult(IResult inner, int seconds) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return inner.ExecuteAsync(httpContext);
        }
    }
}
