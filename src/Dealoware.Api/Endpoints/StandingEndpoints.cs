using Dealoware.Api.Auth;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T49 (E10.2, E10.3): a user reads their own standing, and each party files feedback once after an accept.
/// The numeric score is not returned. The other party's feedback is not returned.
/// </summary>
public static class StandingEndpoints
{
    public static void MapStandingEndpoints(this WebApplication app)
    {
        app.MapGet("/standings/me", Mine);
        app.MapPost("/negotiations/{id:guid}/feedback", File);
        app.MapGet("/negotiations/{id:guid}/feedback", ReadMine);
    }

    private static async Task<IResult> Mine(
        HttpContext context,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        var standing = await db.Standings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.SubjectKind == "participant" && s.SubjectId == sub, cancellationToken);
        return Results.Ok(new { level = standing?.Level ?? Standing.New, reasons = standing?.Reasons });
    }

    private static async Task<IResult> File(
        HttpContext context,
        Guid id,
        FeedbackBody body,
        DealowareDbContext db,
        INegotiationRepository negotiations,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        if (body.Thumb is not ("up" or "down"))
            return Results.BadRequest(new { error = "thumb is up or down." });
        var negotiation = await negotiations.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null || negotiation.Status != NegotiationStatus.Agreed)
            return Results.NotFound();
        var offer = negotiation.Offers.FirstOrDefault(o => o.Status == OfferStatus.Accepted);
        if (offer is null)
            return Results.NotFound();
        if (await db.DealFeedbacks.AnyAsync(f => f.NegotiationId == id && f.FromParticipantId == sub, cancellationToken))
            return Results.Conflict(new { error = "Feedback was already filed." });
        var now = DateTimeOffset.UtcNow;
        db.DealFeedbacks.Add(DealFeedback.File(id, offer.Id, sub, body.WentThrough, body.Thumb, now));
        negotiations.StageEvent("deal-feedback", now, sub, id, offer.Id, negotiation.ArtifactId);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "filed" });
    }

    private static async Task<IResult> ReadMine(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        var row = await db.DealFeedbacks.AsNoTracking()
            .FirstOrDefaultAsync(f => f.NegotiationId == id && f.FromParticipantId == sub, cancellationToken);
        if (row is null)
            return Results.NotFound();
        return Results.Ok(new { row.WentThrough, row.Thumb });
    }

    public sealed class FeedbackBody
    {
        public bool WentThrough { get; set; }
        public string? Thumb { get; set; }
    }
}
