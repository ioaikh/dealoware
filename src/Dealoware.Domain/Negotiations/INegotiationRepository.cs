namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Repository interface for Negotiation persistence.
/// </summary>
public interface INegotiationRepository
{
    /// <summary>
    /// Gets a negotiation by ID with its offers loaded.
    /// </summary>
    Task<Negotiation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a negotiation by ID with its offers loaded for a specific party.
    /// Returns null if the participant is not a party to the negotiation.
    /// This supports the "non-party → 404" security requirement.
    /// </summary>
    Task<Negotiation?> GetByIdForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all negotiations for a participant (as either party).
    /// </summary>
    Task<IReadOnlyList<Negotiation>> GetByParticipantAsync(string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §6.3, §11.2, R3 and R4): ends the open negotiations of a
    /// listing, for the owner's removal, inside its transaction and after its
    /// claim on the listing. Conditional updates in the database: they change
    /// only negotiations still Open and not deleted, and never write a copy
    /// loaded earlier, so one a party closed or a read expired meanwhile stays
    /// as that left it. One whose end time is at or before
    /// <paramref name="now"/> becomes Expired, as reading it would make it;
    /// the others become Closed. Each one changed takes the next version and
    /// <paramref name="now"/> as its time of last change; nothing else on it
    /// changes. Their open offers are the caller's to cancel, in the same
    /// transaction. Returns how many it changed.
    /// </summary>
    Task<int> EndOpenNegotiationsOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T12 (spec §7.1, §7.2): the live negotiation of <paramref name="participantId"/> on the
    /// listing, for the start's live check, inside its transaction. Live: on the listing, not
    /// removed (<c>DeletedAt</c> null), Open, with no end time or one later than
    /// <paramref name="now"/>, and the participant party A or party B, whichever side started
    /// it. <c>StartsAt</c> plays no part. One query; when several are live, the one created
    /// first (by <c>CreatedAt</c>, then by ID). Null when none is live.
    /// </summary>
    Task<Guid?> FindLiveNegotiationAsync(Guid artifactId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new negotiation.
    /// </summary>
    Task AddAsync(Negotiation negotiation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing negotiation.
    /// </summary>
    void Update(Negotiation negotiation);

    /// <summary>
    /// Saves all changes to the database.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
