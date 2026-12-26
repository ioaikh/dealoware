namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Offer aggregate representing a proposal in a 1:1 Negotiation.
/// 
/// Invariants:
/// - Belongs to exactly one Negotiation
/// - FromParticipantId must be a party to the negotiation
/// - ToParticipantId must be the other party
/// - Only Open offers can be accepted, declined, countered, or withdrawn
/// - Accept/Decline/Counter can only be done by ToParticipantId
/// - Withdraw can only be done by FromParticipantId (maker)
/// - One-open-per-side: each party can have at most one open offer
/// </summary>
public sealed class Offer
{
    public Guid Id { get; private set; }

    /// <summary>
    /// The negotiation this offer belongs to.
    /// </summary>
    public Guid NegotiationId { get; private set; }

    /// <summary>
    /// The participant who made this offer.
    /// </summary>
    public string FromParticipantId { get; private set; } = string.Empty;

    /// <summary>
    /// The participant who receives this offer.
    /// Must be the other party in the negotiation.
    /// </summary>
    public string ToParticipantId { get; private set; } = string.Empty;

    /// <summary>
    /// Current status of the offer.
    /// </summary>
    public OfferStatus Status { get; private set; }

    /// <summary>
    /// Optional monetary amount.
    /// </summary>
    public decimal? Amount { get; private set; }

    /// <summary>
    /// Optional currency code (3-letter ISO).
    /// </summary>
    public string? Currency { get; private set; }

    /// <summary>
    /// Optional terms string. NO contact/PII.
    /// </summary>
    public string? Terms { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Last mutation time (UTC). Null until a later write sets it.
    /// Sort by updated falls back to CreatedAt when this is null.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>
    /// Soft-delete marker. When non-null, indicates the entity is soft-deleted.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>
    /// Concurrency token for optimistic concurrency control. T10 (spec
    /// §11.2, R4): a cancel by the owner's edit moves it, so a party action
    /// that read the offer before then fails its save.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>
    /// T10 (spec §5.8): the listing's content version this offer was made
    /// against, as its write claimed it on the listing row. Null for offers
    /// made before T10, and for those the previous release makes during a
    /// rollback. Not in the offer's answers in T10.
    /// </summary>
    public uint? ArtifactVersion { get; private set; }

    private Offer() { }

    /// <summary>
    /// Creates a new offer. <paramref name="artifactVersion"/> is the
    /// listing's content version the offer is made against (T10 spec §5.8).
    /// </summary>
    public static (Offer? Offer, List<string> Errors) Create(
        Guid negotiationId,
        string fromParticipantId,
        string toParticipantId,
        decimal? amount,
        string? currency,
        string? terms,
        bool checkContact,
        uint? artifactVersion = null)
    {
        var errors = new List<string>();

        if (negotiationId == Guid.Empty)
            errors.Add("NegotiationId is required");

        if (string.IsNullOrWhiteSpace(fromParticipantId))
            errors.Add("FromParticipantId is required");

        if (string.IsNullOrWhiteSpace(toParticipantId))
            errors.Add("ToParticipantId is required");

        if (fromParticipantId == toParticipantId)
            errors.Add("FromParticipantId and ToParticipantId must be different");

        if (!amount.HasValue && string.IsNullOrWhiteSpace(terms))
            errors.Add("At least one of Amount or Terms must be provided");

        if (amount.HasValue && amount.Value < 0)
            errors.Add("Amount cannot be negative");

        if (amount.HasValue && string.IsNullOrWhiteSpace(currency))
            errors.Add("Currency is required when Amount is specified");

        if (!string.IsNullOrWhiteSpace(currency) && currency.Trim().Length != 3)
            errors.Add("Currency must be a 3-letter ISO code");

        if (StoredText.HasNul(currency))
            errors.Add(StoredText.NulFault("Currency"));

        if (OfferTerms.Refusal(terms, checkContact) is { } termsRefusal)
            errors.Add(termsRefusal);
        else if (StoredText.HasNul(terms))
            errors.Add(OfferTerms.HasNul);

        if (errors.Count > 0)
            return (null, errors);

        var offer = new Offer
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            FromParticipantId = fromParticipantId,
            ToParticipantId = toParticipantId,
            Status = OfferStatus.Open,
            Amount = amount,
            Currency = currency?.Trim().ToUpperInvariant(),
            Terms = terms?.Trim(),
            CreatedAt = DateTimeOffset.UtcNow,
            ArtifactVersion = artifactVersion
        };

        return (offer, errors);
    }

    /// <summary>
    /// Accepts this offer. Can only be done by ToParticipantId when Open.
    /// </summary>
    /// <returns>True if successfully accepted</returns>
    public bool Accept(string callerParticipantId)
    {
        if (Status != OfferStatus.Open)
            return false;

        if (callerParticipantId != ToParticipantId)
            return false;

        Status = OfferStatus.Accepted;
        return true;
    }

    /// <summary>
    /// Declines this offer. Can only be done by ToParticipantId when Open.
    /// </summary>
    /// <returns>True if successfully declined</returns>
    public bool Decline(string callerParticipantId)
    {
        if (Status != OfferStatus.Open)
            return false;

        if (callerParticipantId != ToParticipantId)
            return false;

        Status = OfferStatus.Declined;
        return true;
    }

    /// <summary>
    /// Marks this offer as superseded by a counter-offer.
    /// </summary>
    /// <returns>True if successfully superseded</returns>
    public bool Supersede()
    {
        if (Status != OfferStatus.Open)
            return false;

        Status = OfferStatus.Superseded;
        return true;
    }

    /// <summary>
    /// Cancels this offer (negotiation closed/expired or another offer accepted).
    /// </summary>
    /// <returns>True if successfully cancelled</returns>
    public bool Cancel()
    {
        if (Status != OfferStatus.Open)
            return false;

        Status = OfferStatus.Cancelled;
        return true;
    }

    /// <summary>
    /// Records an admin edit: the next <see cref="Version"/> and the time of
    /// the edit (UTC). The admin's one offer change is <see cref="Cancel"/>;
    /// amount, currency and terms stay as the party sent them, so there is no
    /// mutator for them.
    /// </summary>
    public void MarkEdited(DateTimeOffset? now = null)
    {
        Version++;
        UpdatedAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
    }

    /// <summary>
    /// Admin soft delete (Spec §11.1): sets <see cref="DeletedAt"/>, the next
    /// <see cref="Version"/> and the time of the change, and nothing else.
    /// Status, amount, currency and terms stay exactly as they were. False,
    /// with nothing changed, when the offer is already soft-deleted.
    /// </summary>
    public bool SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
            return false;

        var at = now.ToUniversalTime();
        DeletedAt = at;
        Version++;
        UpdatedAt = at;
        return true;
    }

    /// <summary>
    /// Withdraws this open offer. Maker-only (FromParticipantId). This is the only
    /// way to set <see cref="OfferStatus.Withdrawn"/>; admin edits cannot set it.
    /// </summary>
    /// <returns>True if successfully withdrawn</returns>
    public bool Withdraw(string callerParticipantId)
    {
        if (Status != OfferStatus.Open)
            return false;

        if (callerParticipantId != FromParticipantId)
            return false;

        Status = OfferStatus.Withdrawn;
        UpdatedAt = DateTimeOffset.UtcNow;
        return true;
    }
}
