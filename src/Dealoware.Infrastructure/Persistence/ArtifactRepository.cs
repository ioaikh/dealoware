using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <remarks>
/// The engine's party lookups. A soft-deleted artifact (admin delete,
/// Spec §11) is not found, exactly like an id that does not exist, and is
/// left out of the owner's list and of search. Search also leaves out every
/// listing that is not Active (T10 spec §4.3).
/// </remarks>
public class ArtifactRepository : IArtifactRepository
{
    private readonly DealowareDbContext _context;

    public ArtifactRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<Artifact?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Artifacts
            .Include(a => a.Entities)
                .ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);
    }

    public async Task<Artifact?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        return await _context.Artifacts
            .Include(a => a.Entities)
                .ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .FirstOrDefaultAsync(
                a => a.Id == id && a.DeletedAt == null && a.OwnerParticipantId == ownerParticipantId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<Artifact>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        var artifacts = await _context.Artifacts
            .Include(a => a.Entities)
                .ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .Where(a => a.OwnerParticipantId == ownerParticipantId && a.DeletedAt == null)
            .ToListAsync(cancellationToken);
        
        return artifacts.OrderByDescending(a => a.CreatedAt).ToList();
    }

    public async Task AddAsync(Artifact artifact, CancellationToken cancellationToken = default)
    {
        await _context.Artifacts.AddAsync(artifact, cancellationToken);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<int> ClaimForNewNegotiationAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id && a.DeletedAt == null && a.StoredStatus == ListingStatus.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> CountTowardListingLimitAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
        => _context.Artifacts.CountAsync(
            a => a.OwnerParticipantId == ownerParticipantId && a.DeletedAt == null && a.StoredStatus != ListingStatus.Completed,
            cancellationToken);

    // The claims below set a column to itself, as the admin code's claims do: they change no
    // value, so another claim on the row still matches after them (spec §11.3).

    public Task<int> ClaimForOwnerEditAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id
                        && a.OwnerParticipantId == ownerParticipantId
                        && a.DeletedAt == null
                        && a.Version == version
                        // Artifact.EditableStatuses, written out so that each database gets plain conditions.
                        && (a.StoredStatus == ListingStatus.Active
                            || a.StoredStatus == ListingStatus.Paused
                            || a.StoredStatus == ListingStatus.Held))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> ClaimForOwnerRemovalAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id
                        && a.OwnerParticipantId == ownerParticipantId
                        && a.DeletedAt == null
                        && a.Version == version)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<uint?> GetContentVersionAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .AsNoTracking()
            .Where(a => a.Id == id && a.DeletedAt == null)
            .Select(a => (uint?)a.ContentVersion)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<int> ClaimForOfferAsync(Guid id, uint contentVersion, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id && a.DeletedAt == null && a.ContentVersion == contentVersion)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    /// <remarks>
    /// The old rows go by explicit deletes on their tables, so that the
    /// database check's scan of the source finds them (spec §10.1); an
    /// entity's properties go with it by the cascade of their foreign key.
    /// The copies of those rows that the listing was loaded with are then
    /// let go of, so that the save neither writes them nor sets their key to
    /// null. The new rows are tracked as new: their keys are made in code, and
    /// a row found only through the listing would be taken for one that exists.
    /// The three searchable texts and the mark are written with the content, and
    /// the old texts are not read (T11 spec §9.3).
    /// </remarks>
    public async Task<ListingChange> ReplaceContentAsync(
        Artifact artifact,
        ListingContent content,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(content);

        var change = artifact.CompareContent(content);
        if (change == ListingChange.None)
            return change;

        // The deletes run at once and the new rows wait for the save: without a transaction
        // around both, a failed save would leave the listing with no content rows.
        if (_context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The content of a listing is replaced only inside the edit's transaction.");

        var id = artifact.Id;
        await _context.SubjectEntities
            .Where(e => EF.Property<Guid?>(e, ListingKey) == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.ArtifactValues
            .Where(v => EF.Property<Guid?>(v, ListingKey) == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.TimePeriods
            .Where(t => EF.Property<Guid?>(t, ListingKey) == id)
            .ExecuteDeleteAsync(cancellationToken);

        foreach (var entity in artifact.Entities)
        {
            foreach (var property in entity.Properties)
                Forget(property);
            Forget(entity);
        }

        foreach (var value in artifact.Values)
            Forget(value);
        foreach (var period in artifact.TimePeriods)
            Forget(period);

        // T11 (spec §9.3): the three searchable texts go with the content, in this
        // transaction. The listing was read without them, so their row is attached as the
        // listing's own, unread; the edit sets all three on it and the save updates them.
        if (artifact.SearchText is null)
            _context.Attach(ArtifactSearchText.ForListing(id));

        artifact.ReplaceContent(content, now);

        foreach (var entity in artifact.Entities)
            AddUnder(entity, id);
        foreach (var value in artifact.Values)
            AddUnder(value, id);
        foreach (var period in artifact.TimePeriods)
            AddUnder(period, id);

        return change;
    }

    /// <summary>The shadow key of a content row to its listing.</summary>
    private const string ListingKey = "ArtifactId";

    private void Forget(object row) => _context.Entry(row).State = EntityState.Detached;

    /// <summary>A new content row of the listing; an entity brings its properties with it.</summary>
    private void AddUnder(object row, Guid artifactId)
        => _context.Add(row).Property(ListingKey).CurrentValue = artifactId;

    public async Task<IReadOnlyList<Artifact>> SearchDiscoverableAsync(
        string query, 
        string callerParticipantId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<Artifact>();
        }

        var normalizedQuery = query.Trim().ToLowerInvariant();

        // T10 (spec §4.3): search shows only listings that are Active and not removed.
        var matchingArtifactIds = await _context.Artifacts
            .Where(a => a.DeletedAt == null && a.StoredStatus == ListingStatus.Active && (
                EF.Functions.Like(a.Intent.ToLower(), $"%{normalizedQuery}%") ||
                a.Entities.Any(e => 
                    EF.Functions.Like(e.Name.ToLower(), $"%{normalizedQuery}%") ||
                    EF.Functions.Like(e.Description.ToLower(), $"%{normalizedQuery}%")
                ) ||
                a.Entities.Any(e =>
                    e.Properties.Any(p =>
                        EF.Functions.Like(p.Name.ToLower(), $"%{normalizedQuery}%") ||
                        EF.Functions.Like(p.Value.ToLower(), $"%{normalizedQuery}%")
                    )
                ))
            )
            .OrderByDescending(a => a.Id)
            .Take(limit)
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);

        if (matchingArtifactIds.Count == 0)
        {
            return Array.Empty<Artifact>();
        }

        var artifacts = await _context.Artifacts
            .Include(a => a.Entities)
                .ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .Where(a => matchingArtifactIds.Contains(a.Id))
            .ToListAsync(cancellationToken);

        return artifacts.OrderByDescending(a => a.CreatedAt).ToList();
    }
}
