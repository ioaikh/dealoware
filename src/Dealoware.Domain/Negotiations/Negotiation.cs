using Dealoware.Domain.Participants;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Negotiation aggregate root representing a 1:1 negotiation between two parties around an Artifact.
/// 
/// Invariants:
/// - Exactly one Artifact (artifactId is immutable after creation)
/// - Exactly two distinct parties (partyA ≠ partyB)
/// - Parties must have complementary intents at creation when the listing's intent is in
///   the table (<see cref="IntentComplement"/>); when it is not, the caller's own intent is
///   taken as given (T12 spec §5.4)
/// - Status transitions: only the moves of <see cref="NegotiationMoves"/> (T13 spec §3.2):
///   Open → Agreed | Paused | Closed | Expired; Paused → Open | Closed | Expired.
///   Agreed, Closed and Expired are final.
/// - When Closed or Expired, all open offers are cancelled
/// - If endsAt is set and now ≥ endsAt, an Open or Paused negotiation becomes Expired on any
///   mutating operation; an Agreed one never lapses
/// </summary>
public sealed class Negotiation
{
    public Guid Id { get; private set; }

    /// <summary>
    /// The Artifact being negotiated. Immutable after creation.
    /// Must reference an existing Artifact.
    /// </summary>
    public Guid ArtifactId { get; private set; }

    /// <summary>
    /// The initiating party's participant ID (from principal sub claim).
    /// </summary>
    public string PartyAParticipantId { get; private set; } = string.Empty;

    /// <summary>
    /// The counterparty's participant ID. Must be distinct from PartyA.
    /// </summary>
    public string PartyBParticipantId { get; private set; } = string.Empty;

    /// <summary>
    /// Intent of Party A (from their Artifact or stated at creation).
    /// Used for complementary intent validation.
    /// </summary>
    public string PartyAIntent { get; private set; } = string.Empty;

    /// <summary>
    /// Intent of Party B (from their Artifact or stated at creation).
    /// Must be complementary to PartyAIntent.
    /// </summary>
    public string PartyBIntent { get; private set; } = string.Empty;

    /// <summary>
    /// Current status of the negotiation.
    /// </summary>
    public NegotiationStatus Status { get; private set; }

    /// <summary>
    /// Optional: When the negotiation becomes active.
    /// If null, immediately active upon creation.
    /// </summary>
    public DateTimeOffset? StartsAt { get; private set; }

    /// <summary>
    /// Optional: When the negotiation expires (D10).
    /// If set and now ≥ endsAt, status becomes Expired.
    /// </summary>
    public DateTimeOffset? EndsAt { get; private set; }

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
    /// Concurrency token for optimistic concurrency control.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>
    /// T13 (spec §3.5): when the negotiation paused, because another negotiation of the same
    /// single item was agreed. Cleared when it resumes, kept when it ends, null on every other
    /// row. Not in any answer: a party reads the status only.
    /// </summary>
    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>
    /// T62 (task document 2.2, 2.3, 2.9): the marker. True when the start ran the copy step of
    /// T62 (with or without a listing copy to copy), or when the fill has filled the negotiation;
    /// false on a negotiation started by a release before T62, or by the previous release during
    /// a release or after a rollback, until the fill reaches it. For such a negotiation the
    /// seller's listing copy still applies (T21's rule 3); for a marked one only the side's own
    /// copy on the negotiation does. Database default false. Never shown.
    /// </summary>
    public bool StrategyCopiedAtStart { get; private set; }

    /// <summary>
    /// T63 (task document 2.13, 3.6): the new marker. True once every side of the negotiation has
    /// been given its default copy where it had none: by a start from T63 (set by
    /// <see cref="StartFromListing"/>) or by the fill. False on every row the previous release
    /// writes (the database default), so the fill finds a negotiation it started during a release
    /// or after a rollback.
    /// T62's marker cannot serve: every open negotiation holds it already. Never shown.
    /// </summary>
    public bool StrategyDefaultsGiven { get; private set; }

    /// <summary>
    /// T28 (E4.1, E4.3): the contact email party A gives after a deal here, and when the Platform
    /// verified it: both set or both null. Null: the participant's own contact email counts. Set at
    /// the start, by the Platform's route and by the accept, under the verified-email rule only.
    /// </summary>
    public string? PartyAContactEmail { get; private set; }

    public DateTimeOffset? PartyAContactEmailVerifiedAt { get; private set; }

    /// <summary>Party B's, as <see cref="PartyAContactEmail"/>.</summary>
    public string? PartyBContactEmail { get; private set; }

    public DateTimeOffset? PartyBContactEmailVerifiedAt { get; private set; }

    /// <summary>
    /// Navigation property for Offers in this negotiation.
    /// </summary>
    private readonly List<Offer> _offers = new();
    public IReadOnlyList<Offer> Offers => _offers;

    private Negotiation() { }

    /// <summary>
    /// Creates a new 1:1 negotiation with complementary intent validation.
    /// </summary>
    /// <param name="artifactId">The artifact being negotiated (must exist)</param>
    /// <param name="partyAParticipantId">Initiating party's participant ID</param>
    /// <param name="partyBParticipantId">Counterparty's participant ID (must be distinct)</param>
    /// <param name="partyAIntent">Intent of party A</param>
    /// <param name="partyBIntent">Intent of party B (must be complementary)</param>
    /// <param name="startsAt">Optional start time</param>
    /// <param name="endsAt">Optional expiration time (D10)</param>
    /// <returns>Result with the negotiation or validation errors</returns>
    public static (Negotiation? Negotiation, List<string> Errors) Create(
        Guid artifactId,
        string partyAParticipantId,
        string partyBParticipantId,
        string partyAIntent,
        string partyBIntent,
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null)
    {
        var errors = new List<string>();

        if (artifactId == Guid.Empty)
            errors.Add("ArtifactId is required");

        if (string.IsNullOrWhiteSpace(partyAParticipantId))
            errors.Add("PartyAParticipantId is required");

        if (string.IsNullOrWhiteSpace(partyBParticipantId))
            errors.Add("PartyBParticipantId is required");

        if (!string.IsNullOrWhiteSpace(partyAParticipantId) && 
            !string.IsNullOrWhiteSpace(partyBParticipantId) &&
            partyAParticipantId == partyBParticipantId)
            errors.Add("PartyA and PartyB must be distinct participants");

        if (string.IsNullOrWhiteSpace(partyAIntent))
            errors.Add("PartyAIntent is required");

        if (string.IsNullOrWhiteSpace(partyBIntent))
            errors.Add("PartyBIntent is required");

        if (!string.IsNullOrWhiteSpace(partyAIntent) && 
            !string.IsNullOrWhiteSpace(partyBIntent) &&
            !IntentComplement.AreComplementary(partyAIntent, partyBIntent))
            errors.Add($"Intents are not complementary: '{partyAIntent}' and '{partyBIntent}'. See Complementary Intent Pairs in product documentation.");

        if (startsAt.HasValue && endsAt.HasValue && startsAt.Value >= endsAt.Value)
            errors.Add("EndsAt must be after StartsAt");

        if (errors.Count > 0)
            return (null, errors);

        var negotiation = new Negotiation
        {
            Id = Guid.NewGuid(),
            ArtifactId = artifactId,
            PartyAParticipantId = partyAParticipantId,
            PartyBParticipantId = partyBParticipantId,
            PartyAIntent = IntentComplement.Normalize(partyAIntent),
            PartyBIntent = IntentComplement.Normalize(partyBIntent),
            Status = NegotiationStatus.Open,
            // Persist as UTC: PostgreSQL timestamptz (Npgsql) only accepts offset zero.
            StartsAt = startsAt?.ToUniversalTime(),
            EndsAt = endsAt?.ToUniversalTime(),
            CreatedAt = DateTimeOffset.UtcNow
        };

        return (negotiation, errors);
    }

    /// <summary>
    /// T12 (spec §6.3): the start from a listing. The caller is party A and the listing's
    /// owner party B, always; party B's intent is the listing's. Applies, in this order: the
    /// own-listing rule (row 9), the intent rule (row 11: when the listing's intent is in the
    /// table, the caller's must be one of its partners; when it is not, the caller's intent is
    /// taken as given, decision 80), and the times (row 6, which the endpoint has already
    /// checked, so that this never builds a bad negotiation). Both intents are stored in
    /// normal form, the listing's whole.
    /// <para>
    /// A refusal is returned as a value, never thrown. The body checks of the caller's intent
    /// (rows 3 to 5) are the endpoint's; a blank caller, owner or caller's intent is a misuse,
    /// and throws <see cref="ArgumentException"/>.
    /// </para>
    /// </summary>
    /// <param name="artifactId">The listing</param>
    /// <param name="callerParticipantId">The signed-in caller: party A</param>
    /// <param name="callerIntent">The caller's own intent, as sent</param>
    /// <param name="ownerParticipantId">The listing's owner, read from the claimed row: party B</param>
    /// <param name="listingIntent">The listing's intent, as stored: party B's intent</param>
    /// <param name="startsAt">Optional start time</param>
    /// <param name="endsAt">Optional end time</param>
    public static (Negotiation? Negotiation, StartRefusal? Refusal) StartFromListing(
        Guid artifactId,
        string callerParticipantId,
        string callerIntent,
        string ownerParticipantId,
        string listingIntent,
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null)
    {
        if (artifactId == Guid.Empty)
            throw new ArgumentException("The listing is required.", nameof(artifactId));
        ArgumentException.ThrowIfNullOrWhiteSpace(callerParticipantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(callerIntent);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerParticipantId);
        ArgumentNullException.ThrowIfNull(listingIntent);

        if (string.Equals(callerParticipantId, ownerParticipantId, StringComparison.Ordinal))
            return (null, StartRefusal.OwnListing);

        var callerNormal = IntentComplement.Normalize(callerIntent);
        var listingNormal = IntentComplement.Normalize(listingIntent);

        var partners = IntentComplement.PartnersOf(listingNormal);
        if (partners.Count > 0 && !partners.Contains(callerNormal, StringComparer.Ordinal))
            return (null, StartRefusal.IntentsNotComplementary(listingNormal, partners));

        if (startsAt.HasValue && endsAt.HasValue && startsAt.Value >= endsAt.Value)
            return (null, StartRefusal.EndsNotAfterStarts);

        var negotiation = new Negotiation
        {
            Id = Guid.NewGuid(),
            ArtifactId = artifactId,
            PartyAParticipantId = callerParticipantId,
            PartyBParticipantId = ownerParticipantId,
            PartyAIntent = callerNormal,
            PartyBIntent = listingNormal,
            Status = NegotiationStatus.Open,
            // Persist as UTC: PostgreSQL timestamptz (Npgsql) only accepts offset zero.
            StartsAt = startsAt?.ToUniversalTime(),
            EndsAt = endsAt?.ToUniversalTime(),
            CreatedAt = DateTimeOffset.UtcNow,
            // T62 (task document 2.2): every start from T62 runs the copy step, in the start's
            // own transaction, with or without a listing copy to copy.
            StrategyCopiedAtStart = true,
            // T63f (task document 2.2, 2.13): every start from T63 gives each side without a copy
            // its default copy, in the start's own transaction.
            StrategyDefaultsGiven = true
        };

        return (negotiation, null);
    }

    /// <summary>
    /// Checks if the given participant is a party to this negotiation.
    /// </summary>
    public bool IsParty(string participantId)
    {
        return PartyAParticipantId == participantId || PartyBParticipantId == participantId;
    }

    /// <summary>
    /// Gets the other party's participant ID given one party.
    /// </summary>
    public string? GetOtherParty(string participantId)
    {
        if (participantId == PartyAParticipantId)
            return PartyBParticipantId;
        if (participantId == PartyBParticipantId)
            return PartyAParticipantId;
        return null;
    }

    /// <summary>T28: sets the contact email of one party's side, the address and its mark together.</summary>
    public void SetContact(string participantId, VerifiedContact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        if (participantId == PartyAParticipantId)
            (PartyAContactEmail, PartyAContactEmailVerifiedAt) = (contact.Email, contact.VerifiedAt.ToUniversalTime());
        else if (participantId == PartyBParticipantId)
            (PartyBContactEmail, PartyBContactEmailVerifiedAt) = (contact.Email, contact.VerifiedAt.ToUniversalTime());
        else
            throw new ArgumentException("Not a party.", nameof(participantId));
    }

    /// <summary>T28: the contact email of each side, as stored.</summary>
    public NegotiationContacts Contacts() => new(
        PartyAParticipantId,
        PartyBParticipantId,
        PartyAContactEmail is { } a && PartyAContactEmailVerifiedAt is { } atA ? new VerifiedContact(a, atA) : null,
        PartyBContactEmail is { } b && PartyBContactEmailVerifiedAt is { } atB ? new VerifiedContact(b, atB) : null);

    /// <summary>
    /// Checks if the negotiation has expired based on endsAt.
    /// If expired, updates status to Expired.
    /// </summary>
    /// <returns>True if negotiation is or has become expired</returns>
    /// <remarks>
    /// T13 (spec §3.2, §3.4): it covers Open and Paused; the end time keeps running while
    /// paused. An Agreed negotiation never lapses. <see cref="PausedAt"/> is kept. Compared
    /// with <paramref name="now"/> when given, else the present time.
    /// </remarks>
    public bool CheckAndApplyExpiration(DateTimeOffset? now = null)
    {
        if (Status is not (NegotiationStatus.Open or NegotiationStatus.Paused))
            return Status == NegotiationStatus.Expired;

        if (EndsAt.HasValue && (now ?? DateTimeOffset.UtcNow) >= EndsAt.Value)
        {
            Status = NegotiationStatus.Expired;
            CancelAllOpenOffers();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Closes the negotiation. Cancels all open offers, the frozen offers of a Paused one
    /// included. <see cref="PausedAt"/> is kept.
    /// </summary>
    /// <param name="now">The time it lapses against: the engine's write passes its own, so the
    /// copy it answers with agrees with the row it wrote. The present time when not given.</param>
    /// <returns>True if successfully closed; false if it lapsed (it is expired instead) or is Agreed, Closed or Expired</returns>
    public bool Close(DateTimeOffset? now = null)
    {
        CheckAndApplyExpiration(now);

        if (!NegotiationMoves.IsAllowed(Status, NegotiationStatus.Closed))
            return false;

        Status = NegotiationStatus.Closed;
        CancelAllOpenOffers();
        return true;
    }

    /// <summary>
    /// T13 (spec §3.2, §4.3): the accept's move, Open → Agreed. Moves <see cref="Version"/> and
    /// <see cref="UpdatedAt"/>. The engine writes it by a conditional statement; this is the
    /// same move on a copy, for the answer and for the domain's rules.
    /// </summary>
    /// <returns>False, with nothing changed, when not Open</returns>
    public bool Agree(DateTimeOffset now)
        => MoveTo(NegotiationStatus.Agreed, now);

    /// <summary>
    /// T13 (spec §3.2, §3.5): Open → Paused, when another negotiation of the same single item is
    /// agreed. Sets <see cref="PausedAt"/>; moves <see cref="Version"/> and <see cref="UpdatedAt"/>.
    /// Its open offers are kept, frozen.
    /// </summary>
    /// <returns>False, with nothing changed, when not Open</returns>
    public bool Pause(DateTimeOffset now)
    {
        if (!MoveTo(NegotiationStatus.Paused, now))
            return false;

        PausedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>
    /// T13 (spec §3.2, §7.3): Paused → Open, by the owner's reopen. Clears
    /// <see cref="PausedAt"/>; moves <see cref="Version"/> and <see cref="UpdatedAt"/>.
    /// </summary>
    /// <returns>False, with nothing changed, when not Paused</returns>
    public bool Resume(DateTimeOffset now)
    {
        if (!MoveTo(NegotiationStatus.Open, now))
            return false;

        PausedAt = null;
        return true;
    }

    /// <summary>One move of <see cref="NegotiationMoves"/>, with the next version and the time of change.</summary>
    private bool MoveTo(NegotiationStatus to, DateTimeOffset now)
    {
        if (!NegotiationMoves.IsAllowed(Status, to))
            return false;

        Status = to;
        Version++;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>
    /// Admin edit path E8: expires an open negotiation now, whatever its
    /// <see cref="EndsAt"/>. Cancels the loaded open offers. Closed and
    /// Expired are final: there is no way back to Open.
    /// </summary>
    /// <returns>True if expired by this call, false if it was not open</returns>
    public bool Expire()
    {
        if (Status != NegotiationStatus.Open)
            return false;

        Status = NegotiationStatus.Expired;
        CancelAllOpenOffers();
        return true;
    }

    /// <summary>
    /// True when the stored status is still Open or Paused but <see cref="EndsAt"/> has
    /// passed: the negotiation has expired, and the status says so the next
    /// time something applies it (<see cref="CheckAndApplyExpiration"/>). An Agreed
    /// negotiation never lapses (T13 spec §3.2).
    /// </summary>
    public bool HasLapsed(DateTimeOffset now)
        => Status is (NegotiationStatus.Open or NegotiationStatus.Paused) && EndsAt.HasValue && now >= EndsAt.Value;

    /// <summary>
    /// Admin edit path E6: sets or clears <see cref="EndsAt"/> while the
    /// negotiation is open. When both are set, it must be later than <see cref="StartsAt"/>.
    /// A negotiation whose end time has already passed is expired, whatever
    /// its stored status, and Expired is final: it is not given a new end time.
    /// </summary>
    /// <returns>False, with nothing changed, when not open, lapsed, or not after the start</returns>
    public bool UpdateEndsAt(DateTimeOffset? endsAt, DateTimeOffset? now = null)
    {
        if (Status != NegotiationStatus.Open)
            return false;

        if (HasLapsed(now ?? DateTimeOffset.UtcNow))
            return false;

        // Persist as UTC: PostgreSQL timestamptz (Npgsql) only accepts offset zero.
        var normalized = endsAt?.ToUniversalTime();
        if (StartsAt.HasValue && normalized.HasValue && normalized.Value <= StartsAt.Value)
            return false;

        EndsAt = normalized;
        return true;
    }

    /// <summary>
    /// Records an admin edit: the next <see cref="Version"/> and the time of the edit (UTC).
    /// </summary>
    public void MarkEdited(DateTimeOffset? now = null)
    {
        Version++;
        UpdatedAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
    }

    /// <summary>
    /// Admin soft delete (Spec §11.1, §11.3): sets <see cref="DeletedAt"/>, the
    /// next <see cref="Version"/> and the time of the change, and nothing else.
    /// The status stays as it was (an open negotiation is deleted as open);
    /// its offers are soft-deleted each on its own. False, with nothing
    /// changed, when the negotiation is already soft-deleted.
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
    /// Adds an offer to this negotiation (for EF navigation).
    /// </summary>
    internal void AddOffer(Offer offer)
    {
        _offers.Add(offer);
    }

    /// <summary>
    /// Cancels all open offers in this negotiation.
    /// Called when negotiation is closed or expired.
    /// </summary>
    private void CancelAllOpenOffers()
    {
        foreach (var offer in _offers.Where(o => o.Status == OfferStatus.Open))
        {
            offer.Cancel();
        }
    }

    /// <summary>
    /// Gets all open offers for cancellation when an offer is accepted.
    /// </summary>
    public IEnumerable<Offer> GetOpenOffersExcept(Guid acceptedOfferId)
    {
        return _offers.Where(o => o.Status == OfferStatus.Open && o.Id != acceptedOfferId);
    }

    /// <summary>
    /// Checks if a party already has an open offer.
    /// One-open-per-side rule: each party can have at most one open offer at a time.
    /// </summary>
    public bool HasOpenOfferFrom(string participantId)
    {
        return _offers.Any(o => o.Status == OfferStatus.Open && o.FromParticipantId == participantId);
    }
}
