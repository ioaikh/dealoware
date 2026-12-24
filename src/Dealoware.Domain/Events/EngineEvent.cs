namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.1): one fact, written in the same transaction as the change that caused it. Rows are
/// added by the change and claimed once by the delivery task's expansion
/// (<see cref="ExpandedAt"/>); nothing else about them changes.
/// <para>
/// <see cref="Sequence"/> is the order: the database assigns it on insert, and every writer of a
/// negotiation's (or a listing's) events takes that row first, so for one negotiation, and for one
/// listing, the numbers follow the commit order (task document 2.1).
/// </para>
/// <para>
/// The row keeps who moved (<see cref="ActorKind"/>, and the sub of a participant who did). A
/// message never sends it: each recipient is told <c>you</c>, <c>other-party</c>, <c>engine</c>
/// or <c>operator</c> (E7.3, task document 2.3).
/// </para>
/// </summary>
public sealed class EngineEvent
{
    public const string TableName = "EngineEvents";

    /// <summary>The format version of every message built from an event.</summary>
    public const int CurrentFormatVersion = 1;

    public const int MaxTypeLength = 40;
    public const int MaxReasonLength = 40;
    public const int MaxActorKindLength = 20;
    public const int MaxActorSubLength = 200;
    public const int MaxDedupeKeyLength = 200;

    public const string DedupeIndexName = "IX_EngineEvents_DedupeKey";

    /// <summary>The partial indexes' condition: an event not yet expanded.</summary>
    public const string UnexpandedFilter = "\"ExpandedAt\" IS NULL";

    /// <summary>The dedupe index's column, as SQLite names it in a unique violation.</summary>
    public const string DedupeSqliteColumns = TableName + "." + nameof(DedupeKey);

    // ---- Types (task document 2.2) ----

    public const string NegotiationStarted = "negotiation-started";
    public const string OfferPlaced = "offer-placed";
    public const string OfferCountered = "offer-countered";
    public const string OfferAccepted = "offer-accepted";
    public const string OfferDeclined = "offer-declined";
    public const string OfferWithdrawn = "offer-withdrawn";
    public const string OfferCancelled = "offer-cancelled";
    public const string NegotiationClosed = "negotiation-closed";
    public const string NegotiationExpired = "negotiation-expired";
    public const string NegotiationExpiring = "negotiation-expiring";
    public const string NegotiationPaused = "negotiation-paused";
    public const string NegotiationResumed = "negotiation-resumed";
    public const string ListingReserved = "listing-reserved";
    public const string ListingCompleted = "listing-completed";
    public const string ListingReopened = "listing-reopened";
    public const string ListingRemoved = "listing-removed";
    public const string Deal = "deal";

    /// <summary>
    /// T22e1 (E5.7, T22 task document 2.10): a side's assistant was stopped at the doorway in a
    /// negotiation: by the platform's round limit (<see cref="ReasonRoundLimit"/>, its actor the
    /// stopped side's sub, to both parties) or by the repeat stop (<see cref="ReasonRepeat"/>, the
    /// engine's, to both parties). Once per side and negotiation, by its dedupe key.
    /// </summary>
    public const string DoorwayStopped = "doorway-stopped";

    /// <summary>Every type the engine writes: T17's seventeen, and T22's.</summary>
    public static readonly IReadOnlyList<string> Types =
    [
        NegotiationStarted, OfferPlaced, OfferCountered, OfferAccepted, OfferDeclined, OfferWithdrawn,
        OfferCancelled, NegotiationClosed, NegotiationExpired, NegotiationExpiring, NegotiationPaused,
        NegotiationResumed, ListingReserved, ListingCompleted, ListingReopened, ListingRemoved, Deal,
        DoorwayStopped
    ];

    // ---- Reasons ----

    /// <summary><c>offer-cancelled</c>: a material edit of the listing.</summary>
    public const string ReasonListingChanged = "listing-changed";

    /// <summary><c>offer-cancelled</c> and <c>negotiation-closed</c>: the owner removed the listing.</summary>
    public const string ReasonListingRemoved = "listing-removed";

    /// <summary><c>offer-cancelled</c>: its negotiation ended (a close, an expiry, the pause limit, a complete).</summary>
    public const string ReasonNegotiationEnded = "negotiation-ended";

    /// <summary><c>offer-cancelled</c>: another offer of the negotiation was accepted.</summary>
    public const string ReasonOtherOfferAccepted = "other-offer-accepted";

    /// <summary><c>offer-cancelled</c> and <c>negotiation-closed</c>: the operator's move.</summary>
    public const string ReasonOperator = "operator";

    /// <summary><c>negotiation-closed</c>: a party closed it.</summary>
    public const string ReasonParty = "party";

    /// <summary><c>negotiation-closed</c>: the owner completed the listing.</summary>
    public const string ReasonListingCompleted = "listing-completed";

    /// <summary><c>negotiation-closed</c>: paused past the limit (the task, or the reopen).</summary>
    public const string ReasonPauseLimit = "pause-limit";

    /// <summary><c>doorway-stopped</c>: the platform's limit on a side's assistant rounds (T22 2.5).</summary>
    public const string ReasonRoundLimit = "round-limit";

    /// <summary><c>doorway-stopped</c>: the same two amounts kept repeating (T22 2.8).</summary>
    public const string ReasonRepeat = "repeat";

    // ---- Who moved ----

    public const string ActorParticipant = "participant";
    public const string ActorEngine = "engine";
    public const string ActorOperator = "operator";

    /// <summary>The database's number, in commit order per negotiation and per listing.</summary>
    public long Sequence { get; private set; }

    public Guid Id { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public int FormatVersion { get; private set; } = CurrentFormatVersion;

    /// <summary>When the change happened (UTC).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? NegotiationId { get; private set; }

    public Guid? OfferId { get; private set; }

    /// <summary><c>offer-countered</c>: the offer the counter replaces.</summary>
    public Guid? ReplacesOfferId { get; private set; }

    /// <summary>The listing, on listing events; null on a negotiation's events.</summary>
    public Guid? ArtifactId { get; private set; }

    public string? Reason { get; private set; }

    /// <summary><c>negotiation-expiring</c>: the end time warned of.</summary>
    public DateTimeOffset? EndsAt { get; private set; }

    public decimal? Amount { get; private set; }

    public string? Currency { get; private set; }

    /// <summary><see cref="ActorParticipant"/>, <see cref="ActorEngine"/> or <see cref="ActorOperator"/>.</summary>
    public string ActorKind { get; private set; } = ActorEngine;

    /// <summary>The sub of the participant who moved; null for the engine and the operator.</summary>
    public string? ActorSub { get; private set; }

    /// <summary>Set only where one event per fact must be enforced by the unique index (the 24-hour warning).</summary>
    public string? DedupeKey { get; private set; }

    /// <summary>When the delivery task wrote this event's deliveries; null until then.</summary>
    public DateTimeOffset? ExpandedAt { get; private set; }

    /// <summary>
    /// The order group of the event's deliveries: <c>n:{negotiation}</c>, or, for a listing
    /// event, <c>l:{listing}</c> (task document 2.5). Stored, so the delivery task can hold back a
    /// delivery while an earlier event of its group is not yet expanded.
    /// </summary>
    public string OrderGroup { get; private set; } = string.Empty;

    private EngineEvent() { }

    /// <summary>
    /// A new event. <paramref name="actor"/> follows the offer history's convention: a
    /// participant's sub, <c>engine</c> or <c>operator</c>.
    /// </summary>
    public static EngineEvent Record(
        string type,
        DateTimeOffset now,
        string actor,
        Guid? negotiationId = null,
        Guid? offerId = null,
        Guid? artifactId = null,
        string? reason = null,
        Guid? replacesOfferId = null,
        decimal? amount = null,
        string? currency = null,
        DateTimeOffset? endsAt = null,
        string? dedupeKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        if (negotiationId is null && artifactId is null)
            throw new ArgumentException("An event names its negotiation or its listing.", nameof(negotiationId));

        var (kind, sub) = actor switch
        {
            ActorEngine => (ActorEngine, (string?)null),
            ActorOperator => (ActorOperator, (string?)null),
            _ => (ActorParticipant, actor)
        };

        // An offer with no amount sends neither field (task document 2.3).
        var hasAmount = amount is not null && !string.IsNullOrWhiteSpace(currency);
        return new EngineEvent
        {
            Id = Guid.NewGuid(),
            Type = type,
            FormatVersion = CurrentFormatVersion,
            CreatedAt = now.ToUniversalTime(),
            NegotiationId = negotiationId,
            OfferId = offerId,
            ReplacesOfferId = replacesOfferId,
            ArtifactId = artifactId,
            Reason = reason,
            EndsAt = endsAt?.ToUniversalTime(),
            Amount = hasAmount ? amount : null,
            Currency = hasAmount ? currency : null,
            ActorKind = kind,
            ActorSub = sub,
            DedupeKey = dedupeKey,
            OrderGroup = GroupOf(negotiationId, artifactId)
        };
    }

    /// <summary>The dedupe key of the 24-hour warning: one per negotiation and end time.</summary>
    public static string ExpiringKey(Guid negotiationId, DateTimeOffset endsAt)
        => $"expiring:{negotiationId:D}:{endsAt.ToUniversalTime().UtcTicks}";

    /// <summary>
    /// T22e1 (task document 2.10, "Once each"): the dedupe key of a side's stop by the round limit,
    /// one per negotiation and side (<c>a</c> or <c>b</c>).
    /// </summary>
    public static string RoundLimitKey(Guid negotiationId, string side)
        => $"{ReasonRoundLimit}:{negotiationId:N}:{side}";

    /// <summary>T22e1 (2.10): the dedupe key of a negotiation's repeat stop, one per negotiation.</summary>
    public static string RepeatKey(Guid negotiationId) => $"{ReasonRepeat}:{negotiationId:N}";

    private static string GroupOf(Guid? negotiationId, Guid? artifactId)
        => negotiationId is { } n ? $"n:{n:D}" : $"l:{artifactId:D}";

    /// <summary>A listing event goes to the owner only; the others to both parties.</summary>
    public bool IsListingEvent => NegotiationId is null;
}
