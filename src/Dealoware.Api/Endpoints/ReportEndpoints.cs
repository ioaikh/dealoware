using Dealoware.Api.Admin;
using Dealoware.Api.Auth;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T24 (E8.1, E6.8, A3, A4): reports, blocks, and the operator's queue.
/// The reported party is not told who reported them.
/// </summary>
public static class ReportEndpoints
{
    public static void MapReportEndpoints(this WebApplication app)
    {
        app.MapPost("/reports", FileReport);
        app.MapPost("/blocks", BlockParticipant);
        app.MapDelete("/blocks/{sub}", Unblock);
        app.MapGet("/blocks", ListBlocks);

        var admin = app.MapGroup("/admin/api/reports").RequireAuthorization(AdminSessionMiddleware.PolicyName);
        admin.MapGet("/", Queue);
        admin.MapPost("/{id:guid}/dismiss", Dismiss);
        admin.MapPost("/{id:guid}/suspend", SuspendReported);
        admin.MapPost("/{id:guid}/remove-listing", RemoveListing);
        app.MapPost("/admin/api/participants/{sub}/suspend", SuspendParticipant).RequireAuthorization(AdminSessionMiddleware.PolicyName);
        app.MapPost("/admin/api/participants/{sub}/reinstate", ReinstateParticipant).RequireAuthorization(AdminSessionMiddleware.PolicyName);
    }

    private static async Task<IResult> FileReport(
        HttpContext context,
        ReportBody body,
        DealowareDbContext db,
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        if (body.SubjectKind is not ("listing" or "participant") || string.IsNullOrWhiteSpace(body.SubjectId) || string.IsNullOrWhiteSpace(body.Reason))
            return Results.BadRequest(new { error = "subjectKind, subjectId and reason are required." });
        if (body.Reason.Trim().Length > Report.ReasonMax)
            return Results.BadRequest(new { error = "The reason is too long." });
        if (body.SubjectKind == "participant" && body.SubjectId == sub)
            return Results.BadRequest(new { error = "You cannot report yourself." });
        if (!await SubjectExists(db, artifacts, body.SubjectKind, body.SubjectId, cancellationToken))
            return Results.NotFound();
        var report = Report.File(sub, body.SubjectKind, body.SubjectId, body.Reason, DateTimeOffset.UtcNow);
        db.Reports.Add(report);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Created($"/reports/{report.Id}", new { id = report.Id, status = "open" });
    }

    private static async Task<IResult> BlockParticipant(
        HttpContext context,
        BlockBody body,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(body.ParticipantId) || body.ParticipantId == sub)
            return Results.BadRequest(new { error = "Name the other participant." });
        var other = await participants.GetBySubAsync(body.ParticipantId, cancellationToken);
        if (other is null)
            return Results.NotFound();
        if (await db.Blocks.AnyAsync(block => block.OwnerSub == sub && block.BlockedSub == body.ParticipantId, cancellationToken))
            return Results.Ok(new { status = "blocked" });
        db.Blocks.Add(Block.Create(sub, body.ParticipantId, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "blocked" });
    }

    private static async Task<IResult> Unblock(
        HttpContext context,
        string sub,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (caller, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(caller))
            return Results.Unauthorized();
        var block = await db.Blocks.FirstOrDefaultAsync(row => row.OwnerSub == caller && row.BlockedSub == sub, cancellationToken);
        if (block is null)
            return Results.NotFound();
        db.Blocks.Remove(block);
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListBlocks(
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
        var rows = await db.Blocks.AsNoTracking().Where(block => block.OwnerSub == sub).Select(block => block.BlockedSub).ToListAsync(cancellationToken);
        return Results.Ok(new { items = rows });
    }

    private static async Task<IResult> Queue(DealowareDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.Reports.AsNoTracking().Where(report => report.Status == "open").OrderBy(report => report.CreatedAt).ToListAsync(cancellationToken);
        return Results.Ok(rows.Select(report => new
        {
            report.Id,
            report.SubjectKind,
            report.SubjectId,
            report.Reason,
            report.CreatedAt
        }));
    }

    private static async Task<IResult> Dismiss(Guid id, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var report = await OpenReport(db, id, cancellationToken);
        if (report is null)
            return Results.NotFound();
        report.Decide("dismissed", DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "dismissed" });
    }

    private static async Task<IResult> SuspendReported(Guid id, ReasonBody body, DealowareDbContext db, INegotiationRepository negotiations, CancellationToken cancellationToken)
    {
        var report = await OpenReport(db, id, cancellationToken);
        if (report is null || report.SubjectKind != "participant")
            return Results.NotFound();
        if (string.IsNullOrWhiteSpace(body.Reason))
            return Results.BadRequest(new { error = "A reason is required." });
        var participant = await db.Participants.FirstOrDefaultAsync(p => p.Sub == report.SubjectId, cancellationToken);
        if (participant is null)
            return Results.NotFound();
        participant.Suspend(body.Reason, DateTimeOffset.UtcNow);
        report.Decide("suspended", DateTimeOffset.UtcNow);
        negotiations.StageEvent("participant-suspended", DateTimeOffset.UtcNow, "operator");
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "suspended" });
    }

    private static async Task<IResult> RemoveListing(Guid id, DealowareDbContext db, IArtifactRepository artifacts, INegotiationRepository negotiations, CancellationToken cancellationToken)
    {
        var report = await OpenReport(db, id, cancellationToken);
        if (report is null || report.SubjectKind != "listing" || !Guid.TryParse(report.SubjectId, out var listingId))
            return Results.NotFound();
        var listing = await artifacts.GetByIdAsync(listingId, cancellationToken);
        if (listing is null)
            return Results.NotFound();
        var now = DateTimeOffset.UtcNow;
        listing.MarkRemoved(now);
        negotiations.StageEvent("listing-removed", now, "operator", artifactId: listingId);
        report.Decide("removed", now);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "removed" });
    }

    private static async Task<IResult> SuspendParticipant(string sub, ReasonBody body, DealowareDbContext db, INegotiationRepository negotiations, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Reason))
            return Results.BadRequest(new { error = "A reason is required." });
        var participant = await db.Participants.FirstOrDefaultAsync(p => p.Sub == sub && p.DeletedAt == null, cancellationToken);
        if (participant is null)
            return Results.NotFound();
        participant.Suspend(body.Reason, DateTimeOffset.UtcNow);
        negotiations.StageEvent("participant-suspended", DateTimeOffset.UtcNow, "operator");
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "suspended" });
    }

    private static async Task<IResult> ReinstateParticipant(string sub, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var participant = await db.Participants.FirstOrDefaultAsync(p => p.Sub == sub && p.DeletedAt == null, cancellationToken);
        if (participant is null)
            return Results.NotFound();
        participant.Reinstate(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "active" });
    }

    internal static async Task<bool> EitherBlockedAsync(DealowareDbContext db, string a, string b, CancellationToken cancellationToken)
        => await db.Blocks.AnyAsync(
            block => (block.OwnerSub == a && block.BlockedSub == b) || (block.OwnerSub == b && block.BlockedSub == a),
            cancellationToken);

    private static Task<Report?> OpenReport(DealowareDbContext db, Guid id, CancellationToken cancellationToken)
        => db.Reports.FirstOrDefaultAsync(report => report.Id == id && report.Status == "open", cancellationToken);

    private static async Task<bool> SubjectExists(DealowareDbContext db, IArtifactRepository artifacts, string kind, string subjectId, CancellationToken cancellationToken)
    {
        if (kind == "listing" && Guid.TryParse(subjectId, out var id))
        {
            var listing = await artifacts.GetByIdAsync(id, cancellationToken);
            return listing is not null && listing.DeletedAt is null;
        }
        if (kind == "participant")
            return await db.Participants.AnyAsync(p => p.Sub == subjectId && p.DeletedAt == null, cancellationToken);
        return false;
    }

    public sealed class ReportBody
    {
        public string? SubjectKind { get; set; }
        public string? SubjectId { get; set; }
        public string? Reason { get; set; }
    }

    public sealed class BlockBody
    {
        public string? ParticipantId { get; set; }
    }

    public sealed class ReasonBody
    {
        public string? Reason { get; set; }
    }
}
