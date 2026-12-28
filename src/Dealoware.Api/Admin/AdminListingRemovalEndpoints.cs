using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T23 (A2, task document 3.10): the operator removes a listing from its own page, on hold or not, with
/// a reason its owner reads: <c>POST /admin/api/artifacts/{id}/removal-intent</c>, then
/// <c>POST /admin/api/artifacts/{id}/remove</c>. The pair is T24's on a report, with the same answers
/// (<see cref="AdminListingRemoval"/>); here the <c>If-Match</c> is the listing's own <c>ETag</c>.
/// Behind the signed-in session and, as every POST under /admin, behind the Origin gate and the
/// anti-forgery token of <see cref="AdminSessionMiddleware"/>.
/// </summary>
public static class AdminListingRemovalEndpoints
{
    /// <summary>What a listing's address is under; the page's script adds its ID and the step.</summary>
    public const string BasePath = "/admin/api/artifacts";

    /// <summary>The field classes a removal writes: the listing's, and those of what ends with it.</summary>
    internal static readonly FieldClass[] Writes =
        [FieldClass.ReportStatus, FieldClass.ListingRemovalReason, FieldClass.NegotiationStatus, FieldClass.OfferStatus];

    public static void MapAdminListingRemoval(this WebApplication app)
    {
        var group = app.MapGroup(BasePath)
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        group.MapPost("/{id:guid}/removal-intent", IntentAsync).WithName("AdminListingRemovalIntent");
        group.MapPost("/{id:guid}/remove", RemoveAsync).WithName("AdminRemoveListing");
    }

    private static AdminListingRemoval.Origin OriginOf(Guid id) => new(AdminListingRemoval.FromListing, id);

    private static async Task<IResult> IntentAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        AdminListingRemoval removal,
        CancellationToken cancellationToken)
    {
        var (act, refusal) = AdminReportEndpoints.Begin(context, fieldPolicy, Writes);
        if (act is null)
            return refusal!;
        var (listing, notNow) = await CheckAsync(db, id, act.IfMatch, cancellationToken);
        return listing is null ? notNow! : await removal.IntentAsync(context, act, OriginOf(id), listing, cancellationToken);
    }

    private static async Task<IResult> RemoveAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IFieldPolicy fieldPolicy,
        AdminListingRemoval removal,
        CancellationToken cancellationToken)
    {
        var (act, refusal) = AdminReportEndpoints.Begin(context, fieldPolicy, Writes);
        if (act is null)
            return refusal!;
        var (confirmed, fault) = await AdminListingRemoval.ReadAsync(context.Request, cancellationToken);
        if (confirmed is null)
            return fault!;
        var (listing, notNow) = await CheckAsync(db, id, act.IfMatch, cancellationToken);
        if (listing is null)
            return notNow!;

        var failed = await removal.RemoveAsync(
            context, act, OriginOf(id), id, confirmed,
            async ct =>
            {
                await db.Artifacts.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), ct);
                return (await CheckAsync(db, id, act.IfMatch, ct)).Listing ?? throw new AdminReportEndpoints.StaleReportException();
            },
            requireSettled: null,
            cancellationToken);
        return failed ?? AdminReadEndpoints.DetailResult(
            context, await AdminReadEndpoints.ReadArtifactAsync(db, fieldPolicy, act.Principal, id, includeDeleted: true, cancellationToken));
    }

    /// <summary>The listing, not removed and as the operator read it: 404, or 409 when it changed since.</summary>
    private static async Task<(AdminListingRemoval.Target? Listing, IResult? Refusal)> CheckAsync(
        DealowareDbContext db, Guid id, string ifMatch, CancellationToken cancellationToken)
    {
        var listing = await db.Artifacts.AsNoTracking()
            .Include(a => a.Entities)
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);
        if (listing is null)
            return (null, AdminDeny.NotFoundResult());
        return AdminEditToken.Matches(ifMatch, AdminEditToken.For(listing))
            ? (new AdminListingRemoval.Target(listing.Id, listing.OwnerParticipantId, listing.Version, listing.DeletedAt), null)
            : (null, AdminDeny.ConflictResult());
    }
}
