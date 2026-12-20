using System.Security.Cryptography;
using System.Text;
using Dealoware.Api.Auth;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Ratings;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T20 (E6.1): the Platform's powers. Create a participant, set the verified mark,
/// create and cancel bots and their keys, obtain a short pass while the user is
/// signed in, and read events. Nothing else. Every use is logged.
/// </summary>
public static class PlatformEndpoints
{
    public const string Scheme = "Platform ";

    public const string UserHeader = "X-Dealoware-User";

    public static void MapPlatformEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/platform");
        group.MapPost("/participants", CreateParticipant);
        group.MapPost("/participants/{sub}/verify", VerifyContact);
        group.MapPost("/participants/{sub}/bots", CreateBot);
        group.MapPost("/bots/{id:guid}/key", ReplaceKey);
        group.MapPost("/bots/{id:guid}/cancel", CancelBot);
        group.MapPost("/passes", IssuePass);
        group.MapGet("/events", ListEvents);
        group.MapPut("/standings", SetStanding);
    }

    private static async Task<IResult> CreateParticipant(
        HttpContext context, ParticipantBody? body, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "create-participant", ct);
        var now = DateTimeOffset.UtcNow;
        var participant = Participant.Create(body?.DisplayName);
        if (!string.IsNullOrWhiteSpace(body?.ContactEmail))
            participant.UpdateContactEmail(body.ContactEmail.Trim());
        var (credential, raw) = ApiKeyCredential.Create(participant.Id);
        db.Participants.Add(participant);
        db.ApiKeyCredentials.Add(credential);
        await Log(db, "create-participant", participant.Sub, now, ct);
        return Results.Created($"/platform/participants/{participant.Sub}", new
        {
            participant.Sub,
            participant.DisplayName,
            participant.ContactEmail,
            apiKey = raw,
            apiKeyPrefix = credential.KeyPrefix
        });
    }

    private static async Task<IResult> VerifyContact(
        HttpContext context, string sub, EmailBody? body, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "verify-contact", ct);
        if (string.IsNullOrWhiteSpace(body?.ContactEmail))
            return Results.BadRequest(new { error = "contactEmail is required." });
        var participant = await db.Participants.FirstOrDefaultAsync(p => p.Sub == sub && p.DeletedAt == null, ct);
        if (participant is null)
            return Results.NotFound();
        participant.MarkContactVerified(body.ContactEmail, DateTimeOffset.UtcNow);
        await Log(db, "verify-contact", sub, DateTimeOffset.UtcNow, ct);
        return Results.Ok(new { participant.Sub, participant.ContactEmail, verified = participant.ContactEmailVerified });
    }

    private static async Task<IResult> CreateBot(
        HttpContext context, string sub, BotBody? body, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "create-bot", ct);
        if (body is null || string.IsNullOrWhiteSpace(body.Name) || body.Scope is not (ApiKeyCredential.FullScope or ApiKeyCredential.AssistantScope))
            return Results.BadRequest(new { error = "A bot needs a name and a scope of full or assistant." });
        var owner = await db.Participants.AsNoTracking().FirstOrDefaultAsync(p => p.Sub == sub && p.DeletedAt == null && p.IsActive, ct);
        if (owner is null)
            return Results.NotFound();
        var now = DateTimeOffset.UtcNow;
        var bot = Bot.Create(sub, body.Name, body.Scope, now);
        var (credential, raw) = ApiKeyCredential.Create(owner.Id, bot.Id, bot.Scope);
        db.Bots.Add(bot);
        db.ApiKeyCredentials.Add(credential);
        await Log(db, "create-bot", bot.Id.ToString(), now, ct);
        return Results.Created($"/platform/bots/{bot.Id}", new { bot.Id, bot.Name, bot.Scope, apiKey = raw, apiKeyPrefix = credential.KeyPrefix });
    }

    private static async Task<IResult> ReplaceKey(
        HttpContext context, Guid id, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "replace-key", ct);
        var bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bot is null || bot.IsCancelled)
            return Results.NotFound();
        var owner = await db.Participants.AsNoTracking().FirstOrDefaultAsync(p => p.Sub == bot.OwnerSub, ct);
        if (owner is null)
            return Results.NotFound();
        var now = DateTimeOffset.UtcNow;
        var keys = await db.ApiKeyCredentials.Where(k => k.BotId == bot.Id && k.RevokedAt == null).ToListAsync(ct);
        foreach (var key in keys)
            key.Revoke();
        var (credential, raw) = ApiKeyCredential.Create(owner.Id, bot.Id, bot.Scope);
        db.ApiKeyCredentials.Add(credential);
        await Log(db, "replace-key", bot.Id.ToString(), now, ct);
        return Results.Ok(new { bot.Id, apiKey = raw, apiKeyPrefix = credential.KeyPrefix });
    }

    private static async Task<IResult> CancelBot(
        HttpContext context, Guid id, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "cancel-bot", ct);
        var bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bot is null)
            return Results.NotFound();
        var now = DateTimeOffset.UtcNow;
        bot.Cancel(now);
        var keys = await db.ApiKeyCredentials.Where(k => k.BotId == bot.Id && k.RevokedAt == null).ToListAsync(ct);
        foreach (var key in keys)
            key.Revoke();
        await Log(db, "cancel-bot", bot.Id.ToString(), now, ct);
        return Results.Ok(new { bot.Id, cancelled = true });
    }

    private static async Task<IResult> IssuePass(
        HttpContext context, DealowareDbContext db, IConfiguration config, IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "issue-pass", ct);
        if (!context.Request.Headers.TryGetValue(UserHeader, out var userHeader) || string.IsNullOrWhiteSpace(userHeader))
            return Results.BadRequest(new { error = "A pass can be issued only while the user is signed in." });

        var platformAuth = context.Request.Headers.Authorization.ToString();
        context.Request.Headers.Authorization = userHeader.ToString();
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, ct);
        context.Request.Headers.Authorization = platformAuth;
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var (pass, token) = UserPass.Issue(sub, DateTimeOffset.UtcNow);
        db.UserPasses.Add(pass);
        await Log(db, "issue-pass", sub, pass.CreatedAt, ct);
        return Results.Ok(new { token, pass.ExpiresAt, sub });
    }

    private static async Task<IResult> ListEvents(
        HttpContext context, int? limit, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "list-events", ct);
        var take = Math.Clamp(limit ?? 50, 1, 100);
        var rows = await db.EngineEvents.AsNoTracking()
            .OrderByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Id)
            .Take(take)
            .Select(e => new { e.Id, e.Type, e.CreatedAt, e.NegotiationId, e.OfferId, e.ArtifactId, e.Version })
            .ToListAsync(ct);
        await Log(db, "list-events", take.ToString(), DateTimeOffset.UtcNow, ct);
        return Results.Ok(new { items = rows });
    }

    private static async Task<IResult> SetStanding(
        HttpContext context, StandingBody? body, DealowareDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (!Authorize(context, config))
            return await Refuse(db, "set-standing", ct);
        if (body is null || body.SubjectKind is not ("participant" or "bot" or "listing")
            || string.IsNullOrWhiteSpace(body.SubjectId) || !Standing.Levels.Contains(body.Level))
            return Results.BadRequest(new { error = "subjectKind, subjectId and a level of New, Known or Trusted are required." });
        if (body.SubjectKind == "bot")
        {
            if (!Guid.TryParse(body.SubjectId, out var botId))
                return Results.NotFound();
            var bot = await db.Bots.AsNoTracking().FirstOrDefaultAsync(b => b.Id == botId && b.CancelledAt == null, ct);
            if (bot is null)
                return Results.NotFound();
            var owner = await db.Standings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.SubjectKind == "participant" && s.SubjectId == bot.OwnerSub, ct);
            if (Standing.Rank(body.Level) > Standing.Rank(owner?.Level))
                return Results.Conflict(new { error = "A bot cannot stand higher than its participant." });
        }
        var now = DateTimeOffset.UtcNow;
        var standing = await db.Standings.FirstOrDefaultAsync(s => s.SubjectKind == body.SubjectKind && s.SubjectId == body.SubjectId, ct);
        if (standing is null)
        {
            standing = Standing.Open(body.SubjectKind, body.SubjectId, body.Score, body.Level!, body.Reasons, now);
            db.Standings.Add(standing);
        }
        else
            standing.Replace(body.Score, body.Level!, body.Reasons, now);
        db.StandingChanges.Add(StandingChange.Of(standing, now));
        await Log(db, "set-standing", body.SubjectKind + ":" + body.SubjectId, now, ct);
        return Results.Ok(new { standing.Level });
    }

    private static bool Authorize(HttpContext context, IConfiguration config)
    {
        var expected = config["Platform:Key"] ?? Environment.GetEnvironmentVariable("DEALOWARE_PLATFORM_KEY");
        if (string.IsNullOrEmpty(expected))
            return false;
        if (!context.Request.Headers.TryGetValue("Authorization", out var header))
            return false;
        var value = header.ToString();
        if (!value.StartsWith(Scheme, StringComparison.Ordinal))
            return false;
        var given = value[Scheme.Length..].Trim();
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(given));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task Log(DealowareDbContext db, string action, string subject, DateTimeOffset now, CancellationToken ct)
    {
        db.PlatformActions.Add(PlatformAction.Record(action, subject, now));
        await db.SaveChangesAsync(ct);
    }

    private static async Task<IResult> Refuse(DealowareDbContext db, string action, CancellationToken ct)
    {
        db.PlatformActions.Add(PlatformAction.Record(action + "-refused", "", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct);
        return Results.Unauthorized();
    }

    private sealed record ParticipantBody(string? DisplayName, string? ContactEmail);
    private sealed record StandingBody(string? SubjectKind, string? SubjectId, decimal? Score, string? Level, string? Reasons);
    private sealed record EmailBody(string? ContactEmail);
    private sealed record BotBody(string? Name, string? Scope);
}
