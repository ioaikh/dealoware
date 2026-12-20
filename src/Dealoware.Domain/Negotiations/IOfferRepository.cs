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
    /// </summary>
    Task<int> CancelOpenOffersOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, step 6; §6.1): moves one offer from Open to <paramref name="to"/>
    /// (Accepted, Declined, Superseded or Cancelled), one conditional statement: its ID, Open,
    /// at <paramref name="version"/>, not soft-deleted. Sets the next version and
    /// <paramref name="now"/> as its time of change. Returns the rows changed, 1 or 0.
    /// </summary>
    /// <summary>
    /// T15: moves one open offer, including to Withdrawn. When the move matches,
    /// the party's open-offer slot for that offer is released in the same call.
    /// </summary>
    Task<int> MoveOpenOfferAsync(
        Guid id, uint version, OfferStatus to, DateTimeOffset now, CancellationToken cancellationToken = default, string actor = "engine");

    /// <summary>T16: adds one history row for an offer that was just created. Saved with the offer.</summary>
    void StageHistory(Offer offer, string action, string actor, DateTimeOffset now);

    /// <summary>T16: the history of one negotiation, oldest first. Party-scoped by the caller.</summary>
    Task<IReadOnlyList<OfferHistoryEntry>> ListHistoryForPartyAsync(
        Guid negotiationId, string participantId, CancellationToken cancellationToken = default);

    /// <summary>T16: the history of one negotiation for the operator.</summary>
    Task<IReadOnlyList<OfferHistoryEntry>> ListHistoryAsync(Guid negotiationId, CancellationToken cancellationToken = default);

    /// <summary>T15: records the party's open-offer slot. Saved with the offer.</summary>
    void HoldOpenSlot(OfferOpenSlot slot);

    /// <summary>T15: releases the open-offer slots of these offers.</summary>
    Task ReleaseOpenSlotsOfOffersAsync(IReadOnlyCollection<Guid> offerIds, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>T15 (E3.10): one page of the party's offers, newest first, optional status.</summary>
    Task<(IReadOnlyList<Offer> Items, string? NextCursor)> PageForPartyAsync(
        string participantId,
        OfferStatus? status,
        int limit,
        PartyListCursor.Place? after,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, steps 5.5 and 7; §6.1): cancels the open, not soft-deleted offers of the
    /// negotiations named, but <paramref name="exceptOfferId"/>, in one conditional statement:
    /// Cancelled, the next version, the time of change. Returns how many it cancelled.
    /// </summary>
    Task<int> CancelOpenOffersOfNegotiationsAsync(
        IReadOnlyCollection<Guid> negotiationIds,
        Guid? exceptOfferId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        string actor = "engine");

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
}
