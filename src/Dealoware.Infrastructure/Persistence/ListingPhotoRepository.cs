using System.Linq.Expressions;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// The rows of listings' photos in the engine's database (T23; <see cref="IListingPhotoRepository"/>).
/// Every update here sets <c>UpdatedAt</c> and moves <c>Version</c>, as the entity's own methods do.
/// </summary>
public sealed class ListingPhotoRepository(DealowareDbContext db) : IListingPhotoRepository
{
    private static Expression<Func<Artifact, bool>> OwnedBy(string sub)
        => a => a.OwnerParticipantId == sub && a.DeletedAt == null;

    /// <summary>Artifact.EditableStatuses, written out so that each database gets plain conditions.</summary>
    private static readonly Expression<Func<Artifact, bool>> OpenToEdits =
        a => a.StoredStatus == ListingStatus.Active || a.StoredStatus == ListingStatus.Paused || a.StoredStatus == ListingStatus.Held;

    public async Task<ListingStatus?> GetStatusForOwnerAsync(Guid artifactId, string ownerSub, CancellationToken cancellationToken = default)
        => await db.Artifacts
            .Where(OwnedBy(ownerSub))
            .Where(a => a.Id == artifactId)
            .Select(a => (ListingStatus?)a.StoredStatus)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> IsShownInSearchToAsync(Guid artifactId, string callerSub, CancellationToken cancellationToken = default)
        => db.Artifacts
            .Where(ListingSearchStore.WhoIsShown(db, callerSub))
            .AnyAsync(a => a.Id == artifactId, cancellationToken);

    public Task<int> ClaimListingAsync(Guid artifactId, string ownerSub, CancellationToken cancellationToken = default)
        => db.Artifacts
            .Where(OwnedBy(ownerSub))
            .Where(OpenToEdits)
            .Where(a => a.Id == artifactId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> CountForListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var countsSince = now.ToUniversalTime() - ListingPhoto.SlotCounts;
        return db.ListingPhotos.CountAsync(
            p => p.ArtifactId == artifactId && p.DeletedAt == null && (p.ShownAt != null || p.CreatedAt > countsSince),
            cancellationToken);
    }

    public Task<int> CountSlotsSinceAsync(string requestedBySub, DateTimeOffset since, CancellationToken cancellationToken = default)
        => db.ListingPhotos.CountAsync(p => p.RequestedBySub == requestedBySub && p.CreatedAt > since, cancellationToken);

    public async Task<DateTimeOffset?> SlotTimeSinceAsync(string requestedBySub, DateTimeOffset since, int skip, CancellationToken cancellationToken = default)
        => await db.ListingPhotos
            .Where(p => p.RequestedBySub == requestedBySub && p.CreatedAt > since)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Skip(skip)
            .Select(p => (DateTimeOffset?)p.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(ListingPhoto photo, CancellationToken cancellationToken = default)
        => await db.ListingPhotos.AddAsync(photo, cancellationToken);

    public Task<ListingPhoto?> GetAsync(Guid artifactId, Guid photoId, CancellationToken cancellationToken = default)
        => db.ListingPhotos.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == photoId && p.ArtifactId == artifactId, cancellationToken);

    public async Task<IReadOnlyList<ListingPhoto>> GetShownAsync(IReadOnlyCollection<Guid> artifactIds, CancellationToken cancellationToken = default)
        => artifactIds.Count == 0
            ? []
            : await db.ListingPhotos.AsNoTracking()
                .Where(p => artifactIds.Contains(p.ArtifactId) && p.ShownAt != null && p.DeletedAt == null)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                .ToListAsync(cancellationToken);

    public async Task<bool> ShowAsync(
        Guid artifactId, Guid photoId, string ownerSub, int width, int height, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var listing = db.Artifacts.Where(OwnedBy(ownerSub)).Where(OpenToEdits).Where(a => a.Id == artifactId);
        return await db.ListingPhotos
            .Where(p => p.Id == photoId && p.ArtifactId == artifactId && p.ShownAt == null && p.DeletedAt == null && listing.Any())
            .ExecuteUpdateAsync(
                s => s.SetProperty(p => p.ShownAt, at)
                    .SetProperty(p => p.Width, width)
                    .SetProperty(p => p.Height, height)
                    .SetProperty(p => p.UpdatedAt, at)
                    .SetProperty(p => p.Version, p => p.Version + 1),
                cancellationToken) == 1;
    }

    public Task<bool> RefuseAsync(Guid photoId, DateTimeOffset now, CancellationToken cancellationToken = default)
        => DeleteAsync(p => p.Id == photoId && p.ShownAt == null, now, cancellationToken);

    public Task<bool> DeleteForOwnerAsync(Guid artifactId, Guid photoId, string ownerSub, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var listing = db.Artifacts.Where(OwnedBy(ownerSub)).Where(a => a.Id == artifactId);
        return DeleteAsync(p => p.Id == photoId && p.ArtifactId == artifactId && listing.Any(), now, cancellationToken);
    }

    private async Task<bool> DeleteAsync(Expression<Func<ListingPhoto, bool>> which, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var at = now.ToUniversalTime();
        return await db.ListingPhotos
            .Where(which)
            .Where(p => p.DeletedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(p => p.DeletedAt, at)
                    .SetProperty(p => p.UpdatedAt, at)
                    .SetProperty(p => p.Version, p => p.Version + 1),
                cancellationToken) == 1;
    }

    public async Task<IReadOnlyList<Guid>> GetDueForSweepAsync(DateTimeOffset now, int most, CancellationToken cancellationToken = default)
    {
        var deletedBy = now.ToUniversalTime() - ListingPhoto.SweepAfterDelete;
        var givenBy = now.ToUniversalTime() - ListingPhoto.SweepAfterSlot;
        return await db.ListingPhotos
            .Where(p => p.SweptAt == null
                        && ((p.DeletedAt != null && p.DeletedAt <= deletedBy)
                            || (p.ShownAt == null && p.CreatedAt <= givenBy)
                            || db.Artifacts.Any(a => a.Id == p.ArtifactId && a.DeletedAt != null && a.DeletedAt <= deletedBy)))
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => p.Id)
            .Take(most)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> SweepAsync(Guid photoId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        DateTimeOffset? at = now.ToUniversalTime();
        return await db.ListingPhotos
            .Where(p => p.Id == photoId && p.SweptAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(p => p.SweptAt, at)
                    .SetProperty(p => p.DeletedAt, p => p.DeletedAt ?? at)
                    .SetProperty(p => p.UpdatedAt, at!.Value)
                    .SetProperty(p => p.Version, p => p.Version + 1),
                cancellationToken) == 1;
    }
}
