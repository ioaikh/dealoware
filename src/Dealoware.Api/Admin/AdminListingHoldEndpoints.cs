using System.Security.Claims;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T61 (E1.6, task document 2.6, 3.3): the operator's release of a listing on hold,
/// <c>POST /admin/api/artifacts/{id}/release</c>, with no body. Behind the signed-in session and, as
/// every POST under /admin, behind the Origin gate and the anti-forgery token of
/// <see cref="AdminSessionMiddleware"/>. It carries the listing's <c>ETag</c> in <c>If-Match</c>.
/// <para>
/// A Held listing becomes Active, with or without an open hold row, and its owner gets
/// <c>listing-released</c>. A listing in another status with an open hold (a Paused one) keeps its
/// status and loses the hold; since T23 (task document 3.9) its owner got <c>listing-held</c> when the
/// hold opened, and so gets <c>listing-released</c> too. Only of a hold opened before T23, which was
/// not told, nothing is sent. The hold keeps the hash of the listing's text that was released
/// (<see cref="ListingTextHash"/>). A listing that is neither is a 409. Every release moves the listing's version and writes one
/// <c>entity_edit</c> audit row in the same transaction.
/// </para>
/// </summary>
public static class AdminListingHoldEndpoints
{
    /// <summary>The 409 of a listing that has nothing to release.</summary>
    public const string NotOnHold = "This listing is not on hold.";

    /// <summary>What the release's address adds to the listing's: the listing's page sends its Release there.</summary>
    public const string ReleaseSuffix = "/release";

    public static void MapAdminListingHoldEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/admin/api")
            .WithTags("Admin")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        api.MapPost("/artifacts/{id:guid}" + ReleaseSuffix, ReleaseAsync).WithName("AdminReleaseArtifact");
    }

    private static async Task<IResult> ReleaseAsync(
        HttpContext context,
        Guid id,
        DealowareDbContext db,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        IAdminAuditUnitOfWork unitOfWork,
        IAdminAuditRecorder recorder,
        IAdminClock clock,
        CancellationToken cancellationToken)
    {
        var email = context.User.FindFirstValue(ClaimTypes.Email)
                    ?? context.User.FindFirstValue(ClaimTypes.Name)
                    ?? string.Empty;
        if (string.IsNullOrEmpty(email) || !context.User.IsInRole(AdminSessionMiddleware.CoreOwnerRole))
            return AdminDeny.UnauthorizedResult();
        if (context.Request.QueryString.HasValue)
            return AdminDeny.BadRequestResult();

        switch (AdminEditToken.Read(context.Request, out var ifMatch))
        {
            case AdminEditToken.Presented.Missing:
                return AdminDeny.PreconditionRequiredResult();
            case AdminEditToken.Presented.Malformed:
                return AdminDeny.BadRequestResult();
        }

        var principal = AdminReadProjection.CoreOwnerFrom(context);
        if (!fieldPolicy.Evaluate(principal, FieldClass.ListingHold, FieldAction.Write, FieldResourceContext.ForSelfProfile(string.Empty)))
            return AdminDeny.BadRequestResult();

        var listing = await db.Artifacts
            .Include(a => a.Entities)
            .ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);
        if (listing is null)
            return AdminDeny.NotFoundResult();
        if (!AdminEditToken.Matches(ifMatch, AdminEditToken.For(listing)))
            return AdminDeny.ConflictResult();

        // Read after the listing. Every write of a hold moves the listing's version, so the claim
        // below fails when the hold is no longer the one read here.
        var hold = await holds.GetOpenAsync(id, cancellationToken);
        if (listing.Status != ListingStatus.Held && hold is null)
        {
            db.ChangeTracker.Clear();
            return Results.Json(
                new { error = AdminDeny.GenericConflict, message = NotOnHold },
                statusCode: StatusCodes.Status409Conflict);
        }

        var version = listing.Version;
        var hadStatus = listing.StoredStatus;
        var hadUpdatedAt = listing.UpdatedAt;
        var before = Snapshot(listing, hold);

        var now = AdminEditEndpoints.EditTime(clock);
        var told = hold?.IsTold(listing.Status) ?? false;
        var active = listing.Release(now);
        // The text as it was read here: an edit since then has moved the version, and the claim fails.
        hold?.End(ListingHold.EndedByOperator, now, ListingTextHash.Of(ListingContent.Of(listing)));

        var request = new AdminEditEndpoints.EditRequest(
            principal, email, ifMatch, new Dictionary<string, System.Text.Json.JsonElement>(), null);
        var audit = AdminEditEndpoints.Audit(
            context, request, recorder, fieldPolicy, "Artifact", id,
            before, version, Snapshot(listing, null), listing.Version, correlationId: null, now);

        return await AdminEditEndpoints.SaveAsync(
            context,
            db,
            unitOfWork,
            [audit],
            async ct =>
            {
                await AdminEditEndpoints.ClaimAsync(
                    db.Artifacts
                        .Where(a => a.Id == id
                                    && a.DeletedAt == null
                                    && a.Version == version
                                    && a.StoredStatus == hadStatus
                                    && a.UpdatedAt == hadUpdatedAt)
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), ct));

                // E7.1: staged after the claim, so it is not numbered before the row is held.
                if (active || told)
                    db.EngineEvents.Add(EngineEvent.Record(EngineEvent.ListingReleased, now, EngineEvent.ActorOperator, artifactId: id));
            },
            () => AdminReadEndpoints.ReadArtifactAsync(db, fieldPolicy, principal, id, includeDeleted: false, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// The audit row's one field: the listing's status, its open hold's source, field and reason code,
    /// and since T23e (task document 3.10) every finding with its kind of field: a listed word as the ID
    /// of the list's row, never the word; any other as its reason code. A row holds little
    /// (<see cref="AdminAuditSnapshots.MaxSnapshotChars"/>), so each is one short text.
    /// </summary>
    private static Dictionary<FieldClass, object?> Snapshot(Artifact listing, ListingHold? hold)
        => new()
        {
            [FieldClass.ListingHold] = new Dictionary<string, object?>
            {
                ["status"] = listing.Status.ToString(),
                ["source"] = hold?.Source,
                ["field"] = hold?.Field,
                ["reason"] = hold?.Reason,
                ["findings"] = hold?.ReadFindings().Entries.Select(e => $"{e.Field}:{e.EntryId?.ToString("D") ?? e.Reason}").ToList(),
                ["leftOut"] = hold?.ReadFindings().LeftOut
            }
        };
}
