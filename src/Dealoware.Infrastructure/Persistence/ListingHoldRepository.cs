using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T61 (E1.6, task document 2.6): the holds of listings, in the engine's context.</summary>
public sealed class ListingHoldRepository : IListingHoldRepository
{
    private readonly DealowareDbContext _context;

    public ListingHoldRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public Task<ListingHold?> GetOpenAsync(Guid artifactId, CancellationToken cancellationToken = default)
        => _context.ListingHolds
            .FirstOrDefaultAsync(h => h.ArtifactId == artifactId && h.EndedAt == null, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, ListingHold>> GetOpenOfAsync(
        IReadOnlyList<Guid> artifactIds,
        CancellationToken cancellationToken = default)
        => artifactIds.Count == 0
            ? new Dictionary<Guid, ListingHold>()
            : await _context.ListingHolds
                .AsNoTracking()
                .Where(h => h.EndedAt == null && artifactIds.Contains(h.ArtifactId))
                .ToDictionaryAsync(h => h.ArtifactId, cancellationToken);

    public Task<ListingHold?> GetNewestReleasedAsync(Guid artifactId, CancellationToken cancellationToken = default)
        => _context.ListingHolds
            .AsNoTracking()
            .Where(h => h.ArtifactId == artifactId && h.EndedBy == ListingHold.EndedByOperator)
            // One hold is open at a time, so the last to open is the last released.
            .OrderByDescending(h => h.HeldAt)
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(ListingHold hold) => _context.ListingHolds.Add(hold);

    public Task<int> EndAtRemovalAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.ListingHolds
            .Where(h => h.ArtifactId == artifactId && h.EndedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(h => h.EndedAt, at)
                    .SetProperty(h => h.UpdatedAt, at)
                    .SetProperty(h => h.EndedBy, ListingHold.EndedByRemoval),
                cancellationToken);
    }
}
