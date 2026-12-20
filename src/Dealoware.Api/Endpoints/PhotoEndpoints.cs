using System.Security.Cryptography;
using System.Text;
using Dealoware.Api.Admin;
using Dealoware.Api.Auth;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>T23: photos, the prohibited list, and the held queue.</summary>
public static class PhotoEndpoints
{
    public static void MapPhotoEndpoints(this WebApplication app)
    {
        var photos = app.MapGroup("/artifacts/{id:guid}/photos");
        photos.MapPost("/", Grant);
        photos.MapPut("/{photoId:guid}", Upload);
        photos.MapGet("/", List);
        photos.MapGet("/{photoId:guid}", Read);
        photos.MapDelete("/{photoId:guid}", Remove);

        var admin = app.MapGroup("/admin/api").RequireAuthorization(AdminSessionMiddleware.PolicyName);
        admin.MapGet("/prohibited", Prohibited);
        admin.MapPost("/prohibited", AddProhibited);
        admin.MapDelete("/prohibited/{entryId:guid}", DeleteProhibited);
        admin.MapGet("/listings/held", Held);
        admin.MapPost("/listings/{id:guid}/release", Release);
        admin.MapPost("/listings/{id:guid}/remove-held", RemoveHeld);
    }

    internal static async Task<string> JudgeAsync(DealowareDbContext db, string? text, CancellationToken cancellationToken)
    {
        await EnsureListAsync(db, cancellationToken);
        var entries = await db.ProhibitedEntries.AsNoTracking().ToListAsync(cancellationToken);
        return ProhibitedList.Judge(text, entries);
    }

    internal static string ListingText(CreateArtifactRequest request)
    {
        var parts = new List<string?> { request.Intent, request.Category, request.Location?.City, request.Location?.State };
        if (request.Locations is not null)
            parts.AddRange(request.Locations);
        if (request.Entities is not null)
        {
            foreach (var entity in request.Entities)
            {
                parts.Add(entity.Name);
                parts.Add(entity.Description);
                if (entity.Facts is not null)
                    parts.AddRange(entity.Facts);
                if (entity.Properties is null)
                    continue;
                foreach (var property in entity.Properties)
                {
                    parts.Add(property.Name);
                    parts.Add(property.Value);
                }
            }
        }
        return string.Join('\n', parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static async Task<IResult> Grant(
        HttpContext context, Guid id, DealowareDbContext db, IArtifactRepository artifacts,
        IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, denied) = await Own(context, id, artifacts, participants, keys, jwt, cancellationToken);
        if (denied is not null)
            return denied;
        var live = await db.ListingPhotos.CountAsync(p => p.ArtifactId == id && p.Status != "removed", cancellationToken);
        if (live >= ListingPhoto.MaxPerListing)
            return Results.Conflict(new { error = "A listing has at most 10 photos." });
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var photo = ListingPhoto.Grant(id, sub!, Hash(token), DateTimeOffset.UtcNow);
        db.ListingPhotos.Add(photo);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Created($"/artifacts/{id}/photos/{photo.Id}", new { photo.Id, uploadToken = token, photo.ExpiresAt });
    }

    private static async Task<IResult> Upload(
        HttpContext context, Guid id, Guid photoId, DealowareDbContext db,
        IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        if (!context.Request.Headers.TryGetValue("X-Dealoware-Upload", out var token))
            return Results.BadRequest(new { error = "The upload token is required." });
        var photo = await db.ListingPhotos.FirstOrDefaultAsync(p => p.Id == photoId && p.ArtifactId == id && p.OwnerSub == sub, cancellationToken);
        if (photo is null)
            return Results.NotFound();
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, cancellationToken);
        var examined = ImageCheck.Examine(buffer.ToArray());
        if (examined.Outcome == "block")
            return Results.BadRequest(new { error = examined.Reason });
        if (!photo.Accept(Hash(token.ToString()), examined.Content!, examined.ContentType!, examined.Outcome, DateTimeOffset.UtcNow))
            return Results.Conflict(new { error = "The upload grant has ended." });
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { photo.Id, photo.Status });
    }

    private static async Task<IResult> List(
        HttpContext context, Guid id, DealowareDbContext db, IArtifactRepository artifacts,
        IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, denied) = await Own(context, id, artifacts, participants, keys, jwt, cancellationToken);
        if (denied is not null)
            return denied;
        var rows = await db.ListingPhotos.AsNoTracking()
            .Where(p => p.ArtifactId == id && p.OwnerSub == sub && p.Status != "removed")
            .Select(p => new { p.Id, p.Status })
            .ToListAsync(cancellationToken);
        return Results.Ok(new { items = rows });
    }

    private static async Task<IResult> Read(
        HttpContext context, Guid id, Guid photoId, DealowareDbContext db,
        IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();
        var photo = await db.ListingPhotos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == photoId && p.ArtifactId == id, cancellationToken);
        if (photo is null || photo.Status != "passed" || photo.Content is null)
            return Results.NotFound();
        return Results.File(photo.Content, photo.ContentType ?? "application/octet-stream");
    }

    private static async Task<IResult> Remove(
        HttpContext context, Guid id, Guid photoId, DealowareDbContext db, IArtifactRepository artifacts,
        IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, denied) = await Own(context, id, artifacts, participants, keys, jwt, cancellationToken);
        if (denied is not null)
            return denied;
        var photo = await db.ListingPhotos.FirstOrDefaultAsync(p => p.Id == photoId && p.ArtifactId == id && p.OwnerSub == sub, cancellationToken);
        if (photo is null)
            return Results.NotFound();
        photo.Remove();
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> Prohibited(DealowareDbContext db, CancellationToken cancellationToken)
    {
        await EnsureListAsync(db, cancellationToken);
        var rows = await db.ProhibitedEntries.AsNoTracking().OrderBy(e => e.Kind).ThenBy(e => e.Text).ToListAsync(cancellationToken);
        return Results.Ok(rows.Select(e => new { e.Id, e.Kind, e.Text, e.Outcome }));
    }

    private static async Task<IResult> AddProhibited(ProhibitedBody body, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (body.Kind is not ("category" or "term") || body.Outcome is not ("block" or "hold") || string.IsNullOrWhiteSpace(body.Text))
            return Results.BadRequest(new { error = "kind, text and outcome are required." });
        var entry = ProhibitedEntry.Create(body.Kind, body.Text, body.Outcome, DateTimeOffset.UtcNow);
        db.ProhibitedEntries.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { entry.Id });
    }

    private static async Task<IResult> DeleteProhibited(Guid entryId, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var entry = await db.ProhibitedEntries.FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);
        if (entry is null)
            return Results.NotFound();
        db.ProhibitedEntries.Remove(entry);
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> Held(DealowareDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.Artifacts.AsNoTracking()
            .Where(a => a.DeletedAt == null && a.StoredStatus == ListingStatus.Held)
            .Select(a => new { a.Id, a.OwnerParticipantId, a.OperatorReason })
            .ToListAsync(cancellationToken);
        return Results.Ok(new { items = rows });
    }

    private static async Task<IResult> Release(Guid id, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var listing = await db.Artifacts.FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);
        if (listing is null || !listing.ReleaseHold(DateTimeOffset.UtcNow))
            return Results.NotFound();
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "Active" });
    }

    private static async Task<IResult> RemoveHeld(Guid id, ReasonBody body, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Reason))
            return Results.BadRequest(new { error = "A reason is required." });
        var listing = await db.Artifacts.FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null && a.StoredStatus == ListingStatus.Held, cancellationToken);
        if (listing is null)
            return Results.NotFound();
        listing.Note(body.Reason);
        listing.MarkRemoved(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "Removed", reason = body.Reason });
    }

    private static async Task EnsureListAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (await db.ProhibitedEntries.AnyAsync(cancellationToken))
            return;
        var now = DateTimeOffset.UtcNow;
        db.ProhibitedEntries.AddRange(
            ProhibitedEntry.Create("category", "Stolen property", "block", now),
            ProhibitedEntry.Create("category", "Weapons", "block", now),
            ProhibitedEntry.Create("category", "Another person's identity documents", "block", now),
            ProhibitedEntry.Create("category", "Controlled substances", "block", now),
            ProhibitedEntry.Create("term", "stolen", "hold", now),
            ProhibitedEntry.Create("term", "counterfeit", "hold", now));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<(string? Sub, IResult? Denied)> Own(
        HttpContext context, Guid id, IArtifactRepository artifacts,
        IParticipantRepository participants, IApiKeyRepository keys, JwtService jwt, CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, cancellationToken);
        if (string.IsNullOrWhiteSpace(sub))
            return (null, Results.Unauthorized());
        var listing = await artifacts.GetByIdForOwnerAsync(id, sub, cancellationToken);
        return listing is null ? (null, Results.NotFound()) : (sub, null);
    }

    private static string Hash(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public sealed class ProhibitedBody
    {
        public string? Kind { get; set; }
        public string? Text { get; set; }
        public string? Outcome { get; set; }
    }

    public sealed class ReasonBody
    {
        public string? Reason { get; set; }
    }
}
