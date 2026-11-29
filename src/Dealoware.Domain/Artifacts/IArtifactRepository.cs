namespace Dealoware.Domain.Artifacts;

/// <summary>
/// Repository interface for Artifact persistence.
/// </summary>
public interface IArtifactRepository
{
    Task<Artifact?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a listing with this id is there and not removed, the test
    /// <see cref="GetByIdAsync"/> makes, without loading the listing.
    /// </summary>
    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default);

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
    /// T10 (spec §11.3): the owner's edit's claim on the listing row, the
    /// first statement of the edit's transaction. Matches only while the
    /// listing is the owner's, not removed, at the version the edit's
    /// <c>If-Match</c> named, and in a status the owner may edit
    /// (<see cref="Artifact.EditableStatuses"/>). Returns the rows matched,
    /// 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForOwnerEditAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §6.3, §11.3): the owner's removal's claim on the listing
    /// row, the first statement of the removal's transaction, before its
    /// negotiations and offers (R6). Matches only while the listing is the
    /// owner's, not removed, and at the version the removal read, in any
    /// status. Matching, it holds the row, so a start, an offer or a counter
    /// that comes after waits for the removal and then sees it, and one that
    /// held the row first is committed before the removal ends what it made.
    /// Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForOwnerRemovalAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §5.8, §11.3): the listing's content version as it stands,
    /// for an offer write to claim; null when the listing is removed or gone.
    /// </summary>
    Task<uint?> GetContentVersionAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §11.3): the claim of placing an offer or countering, the
    /// first statement of that write's transaction. Matches only while the
    /// listing is not removed and still at the content version read before.
    /// Matching, it holds the row, so a material edit waits for the offer, or
    /// the offer waits for the edit and then matches nothing. Returns the rows
    /// matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForOfferAsync(Guid id, uint contentVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §5.1, §10.1): the owner's edit of a listing loaded for its
    /// owner, inside the edit's transaction, after its claim. When the content
    /// changes, the old content rows are deleted in the database, the copies
    /// loaded with the listing are let go of, the listing takes the new content
    /// (<see cref="Artifact.ReplaceContent"/>), and the new rows are written by
    /// the next save. Returns what changed; for <see cref="ListingChange.None"/>
    /// nothing is touched. Outside a transaction it throws
    /// <see cref="InvalidOperationException"/> before it deletes anything: the
    /// deletes and the save must be stored together or not at all.
    /// </summary>
    Task<ListingChange> ReplaceContentAsync(
        Artifact artifact,
        ListingContent content,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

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
