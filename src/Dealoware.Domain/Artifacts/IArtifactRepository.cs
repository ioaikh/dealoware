namespace Dealoware.Domain.Artifacts;

/// <summary>
/// Repository interface for Artifact persistence.
/// </summary>
public interface IArtifactRepository
{
    Task<Artifact?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Gets an artifact by ID only if the caller is the owner.
    /// Returns null if the artifact doesn't exist OR if the caller is not the owner.
    /// This enforces owner-scope authorization at the query plane (not fetch-then-filter).
    /// </summary>
    Task<Artifact?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default);
    
    Task<IReadOnlyList<Artifact>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default);
    
    Task AddAsync(Artifact artifact, CancellationToken cancellationToken = default);
    
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §6.4, §11.3): the start's claim on the listing row, the first
    /// statement of the start's transaction. An update that changes nothing
    /// and matches only while the listing is not removed and is Active.
    /// Matching, it holds the row until the transaction ends, so a pause or a
    /// removal waits for the start, or the start waits for it and then sees
    /// it. Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForNewNegotiationAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §7.1): how many of the owner's listings count toward the
    /// listing limit: those that are not Completed and not removed (Active,
    /// Paused, Held and Reserved).
    /// </summary>
    Task<int> CountTowardListingLimitAsync(string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches discoverable artifacts by query string across D1-D5 fields.
    /// 
    /// SECURITY: This is a DISCOVERY surface, SEPARATE from owner inventory (GetByOwnerAsync).
    /// Returns artifacts matching the query regardless of ownership - for authenticated
    /// Participants to discover others' artifacts on the Platform.
    /// 
    /// Query-plane filter: applies search predicate at DB level, not fetch-all-then-filter.
    /// Caller must authenticate (#5 principal required); this method does NOT filter by owner.
    /// </summary>
    /// <param name="query">Search query to match against artifact fields (Subject/Intent/Location).</param>
    /// <param name="callerParticipantId">The authenticated caller's participant ID (for audit, not filtering).</param>
    /// <param name="limit">Maximum results to return (default 50).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Discoverable artifacts matching the query, ordered by relevance/recency.</returns>
    Task<IReadOnlyList<Artifact>> SearchDiscoverableAsync(
        string query, 
        string callerParticipantId,
        int limit = 50,
        CancellationToken cancellationToken = default);
}
