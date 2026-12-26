using Dealoware.Api.Auth;
using Dealoware.Application.Profile.Dtos;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Ratings;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T49 (E10.3, task document 2.4): a person's own standing. <c>GET /profile/standing</c> answers
/// the level and the reasons of the caller's own rating, or <c>new</c> with no reasons when it has
/// none. It takes no other participant, and no other answer of the engine holds a level, a score
/// or a reason: nobody reads another person's level.
/// <para>
/// A read only, with no lock; nothing is written, nothing is logged. A participant credential (a
/// key, its token, a <c>full</c> bot, a pass); not marked for the assistant doorway, so T20's gate
/// refuses an assistant key (403).
/// </para>
/// </summary>
public static class StandingEndpoints
{
    public static void MapStandingEndpoints(this WebApplication app)
    {
        app.MapGet("/profile/standing", GetStandingAsync)
            .WithName("GetStanding")
            .Produces<StandingResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// Sign-in (401); the policy's Read on RatingLevel and RatingReasons, asked as <c>User</c> with
    /// the caller as the resource's owner (404 with no body when denied); then the caller's row.
    /// </summary>
    private static async Task<IResult> GetStandingAsync(
        HttpContext context,
        IRatingRepository ratings,
        IFieldPolicy fieldPolicy,
        CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var principal = FieldPrincipal.User(sub);
        var own = FieldResourceContext.ForSelfProfile(sub);
        if (!fieldPolicy.Evaluate(principal, FieldClass.RatingLevel, FieldAction.Read, own)
            || !fieldPolicy.Evaluate(principal, FieldClass.RatingReasons, FieldAction.Read, own))
            return Results.NotFound();

        var (level, reasons) = Rating.StandingOf(await ratings.GetOfParticipantAsync(sub, cancellationToken));
        return Results.Ok(new StandingResponse { Level = level, Reasons = reasons });
    }
}
