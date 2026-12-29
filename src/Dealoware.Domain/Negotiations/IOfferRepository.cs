namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Repository interface for Offer persistence.
/// </summary>
public interface IOfferRepository
{
    /// <summary>
    /// Gets an offer by ID.
    /// </summary>
    Task<Offer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets an offer by ID only if the caller is a party to the parent negotiation.
    /// Returns null if offer doesn't exist OR if the caller is not a party.
    /// This enforces party-scope authorization at the query plane.
    /// </summary>
    Task<Offer?> GetByIdForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all offers where the caller is a party to the parent negotiation.
    /// Returns offers scoped to negotiations where participantId is party A or B.
    /// </summary>
    Task<IReadOnlyList<Offer>> GetByParticipantAsync(string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all offers for a negotiation.
    /// </summary>
    Task<IReadOnlyList<Offer>> GetByNegotiationAsync(Guid negotiationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all open offers for a negotiation.
    /// </summary>
    Task<IReadOnlyList<Offer>> GetOpenByNegotiationAsync(Guid negotiationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §5.6, §6.3, §11.2, R3 and R4): cancels the open offers of a
    /// listing, for a material edit and for the owner's removal (after it
    /// has ended the negotiations), inside that write's transaction and after
    /// its claim on the listing. One conditional update in the database: it
    /// changes only offers that are still Open and not deleted, in the
    /// listing's negotiations, and never writes a copy loaded earlier, so an
    /// offer accepted meanwhile stays Accepted. Each offer it changes becomes
    /// Cancelled with the next version and <paramref name="now"/> as its time
    /// of last change; nothing else on it changes. Returns how many it changed.
    /// T16 (E3.7): a <c>cancelled</c> history entry by <paramref name="actor"/> for each, saved
    /// by the caller's save before its commit.
    /// T17 (E7.1): and an <c>offer-cancelled</c> event for each, with <paramref name="reason"/>.
    /// </summary>
    Task<int> CancelOpenOffersOfListingAsync(Guid artifactId, DateTimeOffset now, string actor, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, step 6; §6.1): moves one offer from Open to <paramref name="to"/>
    /// (Accepted, Declined, Superseded, Cancelled or, since T15, Withdrawn), one conditional
    /// statement: its ID, Open, at <paramref name="version"/>, not soft-deleted. Sets the next
    /// version and <paramref name="now"/> as its time of change. Returns the rows changed, 1 or 0.
    /// T15 (E3.8): when it changed the row, the offer's open-offer slot is released in the same call.
    /// T16 (E3.7): and a history entry of the move by <paramref name="actor"/> is added, saved by
    /// the caller's save before its commit.
    /// T22b (task document 2.5): the entry's <c>DoorwayBotId</c> is <paramref name="doorwayBotId"/>,
    /// the assistant bot of a doorway move; null for every move not made at the doorway.
    /// </summary>
    Task<int> MoveOpenOfferAsync(Guid id, uint version, OfferStatus to, DateTimeOffset now, string actor, Guid? doorwayBotId, CancellationToken cancellationToken = default);

    /// <summary>T15 (E3.8): records the party's open-offer slot for a new offer. Saved with the offer.</summary>
    void HoldOpenSlot(OfferOpenSlot slot);

    /// <summary>
    /// T15 (E3.8): releases the party's holding slot in the negotiation when its offer is no
    /// longer Open, or is soft-deleted: a slot the previous release, which writes offers without
    /// their slots, left held. Called in the place and counter transactions just before
    /// <see cref="HoldOpenSlot"/>. A slot of an Open offer is never released here, so a second
    /// offer of the party still breaks the unique index.
    /// </summary>
    Task ReleaseStaleOpenSlotAsync(Guid negotiationId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>T15 (E3.8): releases the holding open-offer slots of these offers.</summary>
    Task ReleaseOpenSlotsOfOffersAsync(IReadOnlyCollection<Guid> offerIds, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T15 (E3.10): up to <paramref name="take"/> of the party's offers, sent or received, not
    /// soft-deleted, in negotiations not soft-deleted; newest first (creation time, then ID, both
    /// descending), only <paramref name="status"/> when given, strictly after <paramref name="after"/>
    /// when given.
    /// </summary>
    Task<IReadOnlyList<Offer>> PageForPartyAsync(
        string participantId,
        OfferStatus? status,
        int take,
        PartyListPlace? after,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, steps 5.5 and 7; §6.1): cancels the open, not soft-deleted offers of the
    /// negotiations named, but <paramref name="exceptOfferId"/>, in one conditional statement:
    /// Cancelled, the next version, the time of change. Returns how many it cancelled.
    /// T16 (E3.7): a <c>cancelled</c> history entry by <paramref name="actor"/> for each, saved
    /// by the caller's save before its commit. The offers are held first and then read by ID, so
    /// the entries name exactly the offers this call cancelled.
    /// T17 (E7.1): and an <c>offer-cancelled</c> event for each, with <paramref name="reason"/>.
    /// T22b (task document 2.5): each entry's <c>DoorwayBotId</c> is <paramref name="doorwayBotId"/>,
    /// the assistant bot of a doorway close; null for every other caller.
    /// </summary>
    Task<int> CancelOpenOffersOfNegotiationsAsync(
        IReadOnlyCollection<Guid> negotiationIds,
        Guid? exceptOfferId,
        DateTimeOffset now,
        string actor,
        string reason,
        Guid? doorwayBotId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T16 (E3.7): adds a history entry with the offer's own values, saved by the caller's next
    /// save: for a new offer (<c>placed</c>, <c>countered</c>) and for an offer the domain moved
    /// on a loaded copy (the expiry on read). T22b (task document 2.5): with the assistant bot of a
    /// doorway move as <paramref name="doorwayBotId"/>; null for every move not made at the doorway.
    /// </summary>
    void RecordHistory(Offer offer, string action, string actor, DateTimeOffset now, Guid? doorwayBotId);

    /// <summary>
    /// T16 (E3.7): every history entry of the negotiation, with whether its offer is now
    /// soft-deleted; by time, then by <see cref="OfferHistoryEntry.RankOf"/>, then by ID. Not tracked.
    /// </summary>
    Task<IReadOnlyList<OfferHistoryRead>> ListHistoryAsync(Guid negotiationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new offer.
    /// </summary>
    Task AddAsync(Offer offer, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing offer.
    /// </summary>
    void Update(Offer offer);

    /// <summary>
    /// Updates multiple offers.
    /// </summary>
    void UpdateRange(IEnumerable<Offer> offers);

    /// <summary>
    /// Saves all changes to the database.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// T28 (E3.10): the open and the accepted offers of these negotiations, by negotiation, by one
    /// read; no offer the operator removed.
    /// </summary>
    Task<ILookup<Guid, Offer>> GetStandingAsync(IReadOnlyCollection<Guid> negotiationIds, CancellationToken cancellationToken = default);
}
