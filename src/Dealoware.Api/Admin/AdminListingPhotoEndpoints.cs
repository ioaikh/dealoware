using System.Security.Claims;
using Dealoware.Api.Speed;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T23 (A2, task document 3.10): the photos of a listing, for the operator on the listing's own page,
/// in every status but removed. <c>GET /admin/api/photos/{id}</c> gives the small picture through
/// the engine: the console's pages load nothing from the store. <c>POST
/// /admin/api/photos/{id}/remove</c>, with no body, marks the photo deleted, as its owner's delete
/// does: gone from every answer at once, its files removed by the clean-up; the listing keeps its status
/// and its offers, nobody is told, and one <c>entity_delete</c> audit row is written in the same
/// transaction. Again: 204, and no second row. Behind the signed-in session and, the POST, behind the
/// Origin gate and the anti-forgery token of <see cref="AdminSessionMiddleware"/>.
/// </summary>
public static class AdminListingPhotoEndpoints
{
    public const string BasePath = "/admin/api/photos";

    /// <summary>The entity type of the audit row; its ID is the photo's, and its snapshots name the listing.</summary>
    public const string AuditEntityType = "ListingPhoto";

    private static readonly FieldResourceContext Console = FieldResourceContext.ForSelfProfile(string.Empty);

    public static void MapAdminListingPhotos(this WebApplication app)
    {
        var group = app.MapGroup(BasePath)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        group.MapGet("/{id:guid}", PictureAsync).WithName("AdminListingPhoto");
        group.MapPost("/{id:guid}/remove", RemoveAsync).WithName("AdminRemoveListingPhoto");
    }

    private static async Task<IResult> PictureAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IPhotoStore store,
        CancellationToken cancellationToken)
    {
        if (!AdminReadEndpoints.TryCoreOwner(context, out var deny))
            return deny!;
        if (!AdminReadProjection.Can(fieldPolicy, AdminReadProjection.CoreOwnerFrom(context), FieldClass.ListingPhoto, FieldAction.Read, Console))
            return AdminDeny.BadRequestResult();
        if (await FindAsync(db, id, cancellationToken) is not { Shown: true })
            return AdminDeny.NotFoundResult();

        try
        {
            return Results.Bytes(await store.GetAsync(PhotoFiles.Small(id), cancellationToken), PhotoHeader.Jpeg);
        }
        catch (PhotoStoreException ex) when (ex.Fault == PhotoStoreFault.NotThere)
        {
            return AdminDeny.NotFoundResult();
        }
        catch (PhotoStoreException)
        {
            // Photos are off here, or the store does not answer now.
            return SpeedLimited.Unavailable();
        }
    }

    private static async Task<IResult> RemoveAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        if (!AdminReadEndpoints.TryCoreOwner(context, out var deny))
            return deny!;
        if (context.Request.QueryString.HasValue)
            return AdminDeny.BadRequestResult();
        var principal = AdminReadProjection.CoreOwnerFrom(context);
        if (!AdminReadProjection.Can(fieldPolicy, principal, FieldClass.ListingPhoto, FieldAction.Write, Console))
            return AdminDeny.BadRequestResult();

        var photo = await FindAsync(db, id, cancellationToken);
        if (photo is { Deleted: true })
            return Results.NoContent();
        // A slot that was never shown is on no page: there is nothing to remove yet.
        if (photo is not { Shown: true })
            return AdminDeny.NotFoundResult();

        var now = AdminEditEndpoints.EditTime(clock);
        var email = context.User.FindFirstValue(ClaimTypes.Email) ?? context.User.FindFirstValue(ClaimTypes.Name)!;
        var audit = AdminEditEndpoints.Audit(
            context, principal, email, recorder, fieldPolicy, AuditEntityType, id,
            Snapshot(photo.Listing, null), photo.Version,
            Snapshot(photo.Listing, now), photo.Version + 1,
            correlationId: null, now, AdminAuditActions.EntityDelete);
        try
        {
            await unitOfWork.ExecutePairedAsync(
                async ct =>
                {
                    // A shown photo changes once more only: when it is deleted.
                    var removed = await db.ListingPhotos
                        .Where(p => p.Id == id && p.DeletedAt == null)
                        .ExecuteUpdateAsync(
                            s => s.SetProperty(p => p.DeletedAt, now)
                                .SetProperty(p => p.UpdatedAt, now)
                                .SetProperty(p => p.Version, p => p.Version + 1),
                            ct);
                    if (removed != 1)
                        throw new AlreadyDeletedException();
                },
                [audit],
                cancellationToken);
        }
        catch (AlreadyDeletedException)
        {
            db.ChangeTracker.Clear();
        }

        return Results.NoContent();
    }

    /// <summary>A photo's state, in one read: deleted, or shown, which it is while its listing is not removed.</summary>
    private sealed record State(Guid Listing, uint Version, bool Deleted, bool Shown);

    private static Task<State?> FindAsync(DealowareDbContext db, Guid photoId, CancellationToken cancellationToken)
        => db.ListingPhotos.AsNoTracking()
            .Where(p => p.Id == photoId)
            .Select(p => new State(
                p.ArtifactId, p.Version, p.DeletedAt != null,
                p.ShownAt != null && p.DeletedAt == null && db.Artifacts.Any(a => a.Id == p.ArtifactId && a.DeletedAt == null)))
            .FirstOrDefaultAsync(cancellationToken);

    private static Dictionary<FieldClass, object?> Snapshot(Guid listing, DateTimeOffset? deletedAt)
        => new()
        {
            [FieldClass.ListingPhoto] = new Dictionary<string, object?> { ["listing"] = listing, ["deletedAt"] = deletedAt }
        };

    /// <summary>Its owner, or the operator in another tab, deleted it first: the audit row goes with the transaction.</summary>
    private sealed class AlreadyDeletedException : Exception;
}
