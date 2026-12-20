using Dealoware.Api.Auth;
using Dealoware.Api.RateLimiting;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T47 (E9.3 to E9.6): the owner reads and rewrites a knowledge file.
/// A stale rewrite is refused. Public text with contact details is refused.
/// Platform knowledge has no call here.
/// </summary>
public static class KnowledgeEndpoints
{
    public const string PrivateAdditionsWaitKey = "private-additions-wait";

    public static void MapKnowledgeEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/knowledge");
        group.MapGet("/", Read);
        group.MapPut("/", Rewrite);
        group.MapGet("/public", ReadPublic);
        group.MapPost("/suggestions/{id:guid}/approve", Approve);
        group.MapPost("/suggestions/{id:guid}/reject", Reject);
    }

    private static async Task<IResult> Read(
        HttpContext context,
        string? subjectKind,
        string? subjectId,
        string? audience,
        DealowareDbContext db,
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, denied) = await OwnerAsync(context, subjectKind, subjectId, audience, db, artifacts, participants, keys, jwt, cancellationToken);
        if (denied is not null)
            return denied;
        var file = await FindAsync(db, subjectKind!, subjectId!, audience!, cancellationToken);
        return Results.Ok(new { audience, body = file?.Body ?? "", version = file?.Version ?? 0u });
    }

    private static async Task<IResult> Rewrite(
        HttpContext context,
        KnowledgeRewrite body,
        DealowareDbContext db,
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        CancellationToken cancellationToken)
    {
        if (IsAssistantKey(context))
            return Results.Json(new { error = "The owner rewrites a file with their own key." }, statusCode: StatusCodes.Status403Forbidden);
        var (sub, denied) = await OwnerAsync(
            context, body.SubjectKind, body.SubjectId, body.Audience, db, artifacts, participants, keys, jwt, cancellationToken);
        if (denied is not null)
            return denied;
        if (KnowledgeText.OwnerRefusal(body.Audience, body.Body) is { } refusal)
            return Results.BadRequest(new { error = refusal });
        if (body.Audience == KnowledgeFile.Public)
        {
            var knowledge = await fieldCheck.JudgeAsync(Dealoware.Domain.FieldChecks.FieldCheck.Knowledge, body.Body, cancellationToken);
            if (!knowledge.IsAllowed)
                return Results.BadRequest(new { error = knowledge.Reason });
        }
        var error = await ReplaceAsync(db, body.SubjectKind!, body.SubjectId!, body.Audience!, body.Body!, body.Version, cancellationToken);
        return error is null ? Results.Ok(new { version = body.Version + 1 }) : Results.Conflict(new { error });
    }

    private static async Task<IResult> ReadPublic(
        HttpContext context,
        string? subjectKind,
        string? subjectId,
        DealowareDbContext db,
        IArtifactRepository artifacts,
        INegotiationRepository negotiations,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        if (!KnowledgeFile.KnownKind(subjectKind) || string.IsNullOrWhiteSpace(subjectId))
            return Results.BadRequest(new { error = "subjectKind and subjectId are required." });
        if (!await MayReadPublicAsync(db, artifacts, negotiations, sub, subjectKind, subjectId, cancellationToken))
            return Results.NotFound();
        var file = await FindAsync(db, subjectKind, subjectId, KnowledgeFile.Public, cancellationToken);
        return Results.Ok(new { body = file?.Body ?? "" });
    }

    private static async Task<IResult> Approve(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        if (IsAssistantKey(context))
            return Results.Json(new { error = "The owner approves with their own key." }, statusCode: StatusCodes.Status403Forbidden);
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        var suggestion = await db.KnowledgeSuggestions.FirstOrDefaultAsync(s => s.Id == id && s.OwnerSub == sub, cancellationToken);
        if (suggestion is null || suggestion.Status != "pending")
            return Results.NotFound();
        var error = await AppendAsync(db, suggestion.SubjectKind, suggestion.SubjectId, suggestion.Audience, suggestion.Body, cancellationToken);
        if (error is not null)
            return Results.Conflict(new { error });
        suggestion.Approve(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "approved" });
    }

    private static async Task<IResult> Reject(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        if (IsAssistantKey(context))
            return Results.Json(new { error = "The owner approves with their own key." }, statusCode: StatusCodes.Status403Forbidden);
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        var suggestion = await db.KnowledgeSuggestions.FirstOrDefaultAsync(s => s.Id == id && s.OwnerSub == sub, cancellationToken);
        if (suggestion is null || suggestion.Status != "pending")
            return Results.NotFound();
        suggestion.Reject(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "rejected" });
    }

    internal static async Task<string?> AppendAsync(
        DealowareDbContext db, string kind, string subjectId, string audience, string addition, CancellationToken cancellationToken)
    {
        var file = await FindAsync(db, kind, subjectId, audience, cancellationToken);
        var next = file is null || file.Body.Length == 0 ? addition : file.Body + "\n" + addition;
        if (next.Length > KnowledgeFile.MaxLength)
            return "The file is longer than " + KnowledgeFile.MaxLength + " characters.";
        var now = DateTimeOffset.UtcNow;
        if (file is null)
            db.KnowledgeFiles.Add(KnowledgeFile.Open(kind, subjectId, audience, next, now));
        else
        {
            db.KnowledgeRevisions.Add(KnowledgeRevision.Of(file, now));
            if (file.Replace(next, file.Version, now) is { } error)
                return error;
        }
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    internal static async Task<bool> PrivateAdditionsWaitAsync(IEngineSettingRepository settings, CancellationToken cancellationToken = default)
    {
        var stored = await settings.GetValueAsync(PrivateAdditionsWaitKey, cancellationToken);
        return stored is null || !OpenSignUp.IsOff(stored);
    }

    private static async Task<string?> ReplaceAsync(
        DealowareDbContext db, string kind, string subjectId, string audience, string body, uint version, CancellationToken cancellationToken)
    {
        var file = await FindAsync(db, kind, subjectId, audience, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        if (file is null)
        {
            if (version != 0)
                return "The file has changed. Read it again.";
            db.KnowledgeFiles.Add(KnowledgeFile.Open(kind, subjectId, audience, body, now));
        }
        else
        {
            db.KnowledgeRevisions.Add(KnowledgeRevision.Of(file, now));
            if (file.Replace(body, version, now) is { } error)
                return error;
        }
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    internal static async Task<string?> PublicBodyAsync(
        DealowareDbContext db, string kind, string subjectId, CancellationToken cancellationToken = default)
    {
        var file = await FindAsync(db, kind, subjectId, KnowledgeFile.Public, cancellationToken);
        return string.IsNullOrEmpty(file?.Body) ? null : file.Body;
    }

    internal static async Task<string?> PrivateBodyAsync(
        DealowareDbContext db, string kind, string subjectId, CancellationToken cancellationToken = default)
    {
        var file = await FindAsync(db, kind, subjectId, KnowledgeFile.Private, cancellationToken);
        return string.IsNullOrEmpty(file?.Body) ? null : file.Body;
    }

    private static Task<KnowledgeFile?> FindAsync(
        DealowareDbContext db, string kind, string subjectId, string audience, CancellationToken cancellationToken)
        => db.KnowledgeFiles.FirstOrDefaultAsync(
            f => f.SubjectKind == kind && f.SubjectId == subjectId && f.Audience == audience, cancellationToken);

    private static async Task<bool> MayReadPublicAsync(
        DealowareDbContext db,
        IArtifactRepository artifacts,
        INegotiationRepository negotiations,
        string sub,
        string kind,
        string subjectId,
        CancellationToken cancellationToken)
    {
        if (kind == KnowledgeFile.Listing && Guid.TryParse(subjectId, out var listingId))
        {
            var listing = await artifacts.GetByIdAsync(listingId, cancellationToken);
            return listing is not null && listing.DeletedAt is null
                && (listing.OwnerParticipantId == sub || listing.Status == ListingStatus.Active);
        }
        if (kind == KnowledgeFile.Participant && subjectId != sub)
        {
            var talks = await negotiations.GetByParticipantAsync(sub, cancellationToken);
            return talks.Any(n => n.PartyAParticipantId == subjectId || n.PartyBParticipantId == subjectId);
        }
        return kind == KnowledgeFile.Participant && subjectId == sub;
    }

    private static async Task<(string? Sub, IResult? Denied)> OwnerAsync(
        HttpContext context,
        string? kind,
        string? subjectId,
        string? audience,
        DealowareDbContext db,
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return (null, Results.Unauthorized());
        if (!KnowledgeFile.KnownKind(kind) || !KnowledgeFile.KnownAudience(audience) || string.IsNullOrWhiteSpace(subjectId))
            return (null, Results.BadRequest(new { error = "subjectKind, subjectId and audience are required." }));
        if (!await OwnsAsync(db, artifacts, sub, kind, subjectId, cancellationToken))
            return (null, Results.NotFound());
        return (sub, null);
    }

    internal static async Task<bool> OwnsAsync(
        DealowareDbContext db, IArtifactRepository artifacts, string sub, string kind, string subjectId, CancellationToken cancellationToken)
    {
        if (kind == KnowledgeFile.Participant)
            return subjectId == sub;
        if (kind == KnowledgeFile.Listing && Guid.TryParse(subjectId, out var listingId))
        {
            var listing = await artifacts.GetByIdForOwnerAsync(listingId, sub, cancellationToken);
            return listing is not null;
        }
        if (kind == KnowledgeFile.Bot && Guid.TryParse(subjectId, out var botId))
        {
            var bot = await db.Bots.AsNoTracking().FirstOrDefaultAsync(b => b.Id == botId, cancellationToken);
            return bot is not null && bot.OwnerSub == sub && !bot.IsCancelled;
        }
        return false;
    }

    private static bool IsAssistantKey(HttpContext context)
    {
        var credential = SpeedLimitMiddleware.ReadCredential(context);
        return credential is not null
            && CallerCheck.TryGetCaller(credential, out var hit)
            && hit.Scope == ApiKeyCredential.AssistantScope;
    }
}

public sealed class KnowledgeRewrite
{
    public string? SubjectKind { get; set; }
    public string? SubjectId { get; set; }
    public string? Audience { get; set; }
    public string? Body { get; set; }
    public uint Version { get; set; }
}
