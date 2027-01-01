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
/// <para>
/// T64 (E7.1): the event of a move made at the assistant doorway also keeps the assistant bot
/// that made it (<see cref="DoorwayBotId"/>, the mark). A message shows it to the mover alone.
/// T30: so does <c>approval-needed</c>, with the assistant that asked to accept; and what a
/// participant did through a full bot keeps that bot (<see cref="FullBotId"/>), shown the same way.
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
    /// T22e2 (2.7, 2.10): by a side's daily call limit (<see cref="ReasonDailyLimit"/>, its actor
    /// that side's sub, to that side's owner only, once a UTC day), and by a participant's safety
    /// limit (<see cref="ReasonSafetyLimit"/>, naming no negotiation and no listing, its actor the
    /// participant, to that participant only, once a UTC day).
    /// </summary>
    public const string DoorwayStopped = "doorway-stopped";

    /// <summary>
    /// T22f (E5.5, E7.1, T22 task document 2.6, 2.10): an assistant's doorway accept waits for its
    /// owner. Its actor the owner, to the owner only; it names the negotiation, the offer and the
    /// offer's amount and currency, and, from T30, the assistant that asked (<see cref="DoorwayBotId"/>).
    /// </summary>
    public const string ApprovalNeeded = "approval-needed";

    /// <summary>
    /// T22f (E5.5, E7.1, T22 task document 2.6, 2.10): the owner approved (<see cref="ReasonApproved"/>)
    /// or rejected (<see cref="ReasonRejected"/>) a waiting accept. Its actor the owner, to the owner
    /// only; it names the negotiation and the offer. An approval's accept sends its own events too.
    /// </summary>
    public const string ApprovalAnswered = "approval-answered";

    /// <summary>
    /// T63f (E5.8, E7.1, T63 task document 2.10): a default copy was made for a side with a
    /// parameter not set (its end time, its lowest or its highest value), at the start, a detach
    /// or the fill, so the side's owner is asked for it. Its reason says which default
    /// (<see cref="ReasonPlatformDefault"/> or <see cref="ReasonOwnDefault"/>); its actor the
    /// side's owner, to that owner only; it names the negotiation and nothing else: no value, no
    /// parameter name, no type. Once per copy, by its dedupe key (<see cref="ParametersNeededKey"/>).
    /// </summary>
    public const string ParametersNeeded = "parameters-needed";

    /// <summary>
    /// T49 (E10.2, E7.1, T49 task document 2.6): a side of an agreed negotiation gave its feedback on
    /// the deal. Its actor the giver, to the giver only, so the other party is not told that feedback
    /// was given; it names the negotiation and its listing. The answers are not on the event: the
    /// message's are read from the giver's own row when the event is expanded. Once per negotiation
    /// and side, by its dedupe key (<see cref="DealFeedbackKey"/>).
    /// </summary>
    public const string DealFeedback = "deal-feedback";

    /// <summary>
    /// T24 (E6.7, E7.1, T24 task document 3.6): the operator suspended a participant. Its actor the
    /// operator, to that participant only; it names no negotiation, no listing and no reason: the
    /// reason is in the refused pass and the refused sign-in. It is one of the two events a
    /// suspended recipient still gets (<see cref="IsToldWhileSuspended"/>).
    /// </summary>
    public const string ParticipantSuspended = "participant-suspended";

    /// <summary>
    /// T61 (E1.6, E7.1, T61 task document 2.6, 3.2): a listing became Held: a check was in doubt
    /// about it, and it waits for the operator. Its actor the engine, to the listing's owner only;
    /// its reason names the check (<see cref="ReasonFieldCheck"/>); no field and no text.
    /// </summary>
    public const string ListingHeld = "listing-held";

    /// <summary>
    /// T61 (E1.6, E7.1, T61 task document 2.6, 3.2): the operator released a Held listing, which is
    /// Active again. Its actor the operator, to the listing's owner only.
    /// </summary>
    public const string ListingReleased = "listing-released";

    /// <summary>
    /// T47 (E9.4, E7.1, T47 task document 2.10): what an assistant suggests for its owner's knowledge
    /// waits for the owner. Its actor the owner, to the owner only; it names no negotiation, no file
    /// and no text. Once per owner and UTC day, by its dedupe key (<see cref="KnowledgeWaitingKey"/>).
    /// </summary>
    public const string KnowledgeWaiting = "knowledge-waiting";

    /// <summary>Every type the engine writes: T17's seventeen, T22's, T63's, T49's, T24's, T61's and T47's.</summary>
    public static readonly IReadOnlyList<string> Types =
    [
        NegotiationStarted, OfferPlaced, OfferCountered, OfferAccepted, OfferDeclined, OfferWithdrawn,
        OfferCancelled, NegotiationClosed, NegotiationExpired, NegotiationExpiring, NegotiationPaused,
        NegotiationResumed, ListingReserved, ListingCompleted, ListingReopened, ListingRemoved, Deal,
        DoorwayStopped, ApprovalNeeded, ApprovalAnswered, ParametersNeeded, DealFeedback, ParticipantSuspended,
        ListingHeld, ListingReleased, KnowledgeWaiting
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

    /// <summary>T22e2: <c>doorway-stopped</c>: a side's daily call limit in a negotiation (T22 2.7).</summary>
    public const string ReasonDailyLimit = "daily-limit";

    /// <summary>T22e2: <c>doorway-stopped</c>: a participant's safety limit (T22 2.7; question 16 (a)).</summary>
    public const string ReasonSafetyLimit = "safety-limit";

    /// <summary>T22f: <c>approval-answered</c>: the owner approved the waiting accept (T22 2.6).</summary>
    public const string ReasonApproved = "approved";

    /// <summary>T22f: <c>approval-answered</c>: the owner rejected the waiting accept (T22 2.6).</summary>
    public const string ReasonRejected = "rejected";

    /// <summary>T63f: <c>parameters-needed</c>: the copy came from a platform default (T63 2.10).</summary>
    public const string ReasonPlatformDefault = "platform-default";

    /// <summary>T63f: <c>parameters-needed</c>: the copy came from the side's own default (T63 2.10).</summary>
    public const string ReasonOwnDefault = "own-default";

    /// <summary>T61: <c>listing-held</c>: the field check was not sure of a text.</summary>
    public const string ReasonFieldCheck = Artifacts.ListingHold.SourceFieldCheck;

    /// <summary>The text <see cref="Record"/> refuses an event with, when it names neither a negotiation nor a listing.</summary>
    public const string NamesNoTargetText = "An event names its negotiation or its listing.";

    /// <summary>T64: the start of the text <see cref="Record"/> refuses a mark with, on an event that cannot carry one.</summary>
    public const string TakesNoMarkText = "Only a participant's own move at the assistant doorway, or an accept that waits there, names its assistant bot.";

    /// <summary>T22e2 (2.10): the start of a participant's order group, <c>p:{participantId:D}</c>.</summary>
    public const string ParticipantGroupPrefix = "p:";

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

    /// <summary>The listing, on listing events; null on a negotiation's events, but for <see cref="DealFeedback"/> (T49), which names both.</summary>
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

    /// <summary>
    /// T24 (3.6): <c>participant-suspended</c>: the sub of the participant it is about, its one
    /// recipient; null on every other event.
    /// </summary>
    public string? ParticipantSub { get; private set; }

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

    /// <summary>
    /// T64 (E7.1, task document 2.2), the mark: the assistant bot whose key made this move at the
    /// doorway. Null for a move by hand (a <c>full</c> bot's, a pass's and an approved waiting
    /// accept included), for every event that is not a participant's own move, and for one recorded
    /// before T64. No foreign key: a cancelled bot's past moves keep its ID. The mover's own copy of
    /// the message shows it (<c>botId</c>); the other party's never does. T30: on
    /// <see cref="ApprovalNeeded"/>, the assistant bot that asked to accept.
    /// </summary>
    public Guid? DoorwayBotId { get; private set; }

    /// <summary>
    /// T30 (E7.1): the full bot through which the participant did this, with its key or a token made
    /// from one. Null when no full bot asked, on every event <see cref="TakesFullBot"/> does not name,
    /// and on one recorded before T30. No foreign key, as <see cref="DoorwayBotId"/>, and never beside
    /// it. The participant's own copy of the message shows it (<c>fullBotId</c>); no other does.
    /// </summary>
    public Guid? FullBotId { get; private set; }

    private EngineEvent() { }

    /// <summary>
    /// A new event. <paramref name="actor"/> follows the offer history's convention: a
    /// participant's sub, <c>engine</c> or <c>operator</c>. T64: <paramref name="doorwayBotId"/> is
    /// the assistant bot of a move made at the doorway, taken only for a participant's event that
    /// <see cref="TakesDoorwayBot"/> names; anything else with one is a fault in the code.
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
        string? dedupeKey = null,
        Guid? participantId = null,
        string? participantSub = null,
        Guid? doorwayBotId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        var (kind, sub) = actor switch
        {
            ActorEngine => (ActorEngine, (string?)null),
            ActorOperator => (ActorOperator, (string?)null),
            _ => (ActorParticipant, actor)
        };

        // T22e2 (2.10): an event that names neither a negotiation nor a listing is taken only for
        // the safety-limit stop, its actor a participant's sub and that participant's ID given for
        // its order group; T24 (3.6): and for the operator's participant-suspended, with the
        // participant's ID and sub; T47 (2.10): and for knowledge-waiting, as the safety-limit stop
        // is, with no reason. Every other one is refused with the built text. A participant's ID is
        // given for nothing else, and their sub for participant-suspended alone.
        var hasParticipant = participantId is { } p && p != Guid.Empty;
        var isSafetyStop = type == DoorwayStopped && reason == ReasonSafetyLimit && kind == ActorParticipant
            && hasParticipant && participantSub is null;
        var isSuspension = type == ParticipantSuspended && kind == ActorOperator && reason is null
            && hasParticipant && !string.IsNullOrWhiteSpace(participantSub);
        var isKnowledgeWaiting = type == KnowledgeWaiting && kind == ActorParticipant && reason is null
            && hasParticipant && participantSub is null;
        var namesOnlyItsParticipant = negotiationId is null && artifactId is null;
        if (namesOnlyItsParticipant
            ? !(isSafetyStop || isSuspension || isKnowledgeWaiting)
            : participantId is not null || participantSub is not null || type is ParticipantSuspended or KnowledgeWaiting)
        {
            throw new ArgumentException(NamesNoTargetText, nameof(negotiationId));
        }

        // T64 (2.2): the mark is a participant's own move's, so it cannot reach another event by
        // mistake; T30: and that of an accept that waits.
        if (doorwayBotId is { } bot && (bot == Guid.Empty || kind != ActorParticipant || !TakesDoorwayBot(type, reason)))
        {
            throw new ArgumentException(TakesNoMarkText, nameof(doorwayBotId));
        }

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
            ParticipantSub = participantSub,
            DedupeKey = dedupeKey,
            OrderGroup = GroupOf(negotiationId, artifactId, participantId),
            DoorwayBotId = doorwayBotId
        };
    }

    /// <summary>
    /// T64 (task document 2.2): whether an event of this type and reason is one of the six moves a
    /// party makes in a negotiation: a place, a counter, an accept, a decline, a withdraw and a
    /// party's close. The events that follow from a move (a cancelled offer, a pause, a
    /// reservation, the deal) are not moves.
    /// </summary>
    public static bool IsMove(string type, string? reason)
        => type is OfferPlaced or OfferCountered or OfferAccepted or OfferDeclined or OfferWithdrawn
           || (type == NegotiationClosed && reason == ReasonParty);

    /// <summary>
    /// T64, T30, T67: whether an event of this type and reason may name the assistant bot that made it
    /// (<see cref="DoorwayBotId"/>): the start of a negotiation, the six moves, and
    /// <c>approval-needed</c>.
    /// </summary>
    public static bool TakesDoorwayBot(string type, string? reason)
        => IsMove(type, reason) || type is NegotiationStarted or ApprovalNeeded;

    /// <summary>
    /// T30 (E7.1): whether an event of this type and reason may name the full bot through which it
    /// was made (<see cref="FullBotId"/>): the start of a negotiation, the six moves, a listing
    /// completed, reopened or removed, the answer to a waiting accept, and the feedback on a deal.
    /// The events that follow from one of these do not repeat it.
    /// </summary>
    public static bool TakesFullBot(string type, string? reason)
        => IsMove(type, reason)
           || type is NegotiationStarted or ListingCompleted or ListingReopened or ListingRemoved or ApprovalAnswered or DealFeedback;

    /// <summary>
    /// T30 (E7.1): keeps the full bot that is asking, when this event is what that bot's participant
    /// did and its type takes one; changes nothing otherwise. Called where a request's events are
    /// staged, for every one of them.
    /// </summary>
    public void NoteFullBot(AskingFullBot? asking)
    {
        if (asking is null || asking.BotId == Guid.Empty || DoorwayBotId is not null
            || ActorKind != ActorParticipant || !string.Equals(ActorSub, asking.ParticipantSub, StringComparison.Ordinal)
            || !TakesFullBot(Type, Reason))
            return;
        FullBotId = asking.BotId;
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

    /// <summary>
    /// T22e2 (2.7, 2.10): the dedupe key of a side's stop by its daily call limit, one per
    /// negotiation, side (<c>a</c> or <c>b</c>) and UTC date.
    /// </summary>
    public static string DailyLimitKey(Guid negotiationId, string side, DateOnly utcDate)
        => $"{ReasonDailyLimit}:{negotiationId:N}:{side}:{DateText(utcDate)}";

    /// <summary>T22e2 (2.7, 2.10): the dedupe key of a participant's safety-limit stop, one per participant and UTC date.</summary>
    public static string SafetyLimitKey(Guid participantId, DateOnly utcDate)
        => $"{ReasonSafetyLimit}:{participantId:N}:{DateText(utcDate)}";

    /// <summary>T63f (T63 2.10, "Once per copy"): the dedupe key of <c>parameters-needed</c>, one per default copy.</summary>
    public static string ParametersNeededKey(Guid copyId) => $"{ParametersNeeded}:{copyId:N}";

    /// <summary>T49 (T49 2.6): the dedupe key of <c>deal-feedback</c>, one per negotiation and side (<c>a</c> or <c>b</c>).</summary>
    public static string DealFeedbackKey(Guid negotiationId, string side) => $"{DealFeedback}:{negotiationId:N}:{side}";

    /// <summary>T47 (T47 2.10): the dedupe key of <c>knowledge-waiting</c>, one per owner and UTC date.</summary>
    public static string KnowledgeWaitingKey(Guid participantId, DateOnly utcDate)
        => $"{KnowledgeWaiting}:{participantId:N}:{DateText(utcDate)}";

    private static string DateText(DateOnly utcDate) => utcDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string GroupOf(Guid? negotiationId, Guid? artifactId, Guid? participantId)
        => negotiationId is { } n ? $"n:{n:D}"
            : artifactId is { } l ? $"l:{l:D}"
            : $"{ParticipantGroupPrefix}{participantId:D}";

    /// <summary>
    /// A listing event goes to the owner only; the others to both parties. T22e2: an event that
    /// names only its participant (<see cref="NamesOnlyItsParticipant"/>) is not a listing event.
    /// </summary>
    public bool IsListingEvent => NegotiationId is null && ArtifactId is not null;

    /// <summary>T22e2 (2.10): the safety-limit stop, T24's participant-suspended and T47's knowledge-waiting, which name neither a negotiation nor a listing.</summary>
    public bool NamesOnlyItsParticipant => NegotiationId is null && ArtifactId is null;

    /// <summary>
    /// T22e2 (2.10, "One owner only, failing closed"): an event told to its actor alone, and to
    /// the Platform for that actor: <c>doorway-stopped</c> for a side's daily limit or a
    /// participant's safety limit; T22f: <c>approval-needed</c> and <c>approval-answered</c>, to the
    /// waiting accept's owner; T63f: <c>parameters-needed</c>, to the side's owner (T63 2.10); T49:
    /// <c>deal-feedback</c>, to its giver (T49 2.6); T47: <c>knowledge-waiting</c>, to the owner whose
    /// assistant suggested (T47 2.10).
    /// Every other event goes to both parties of its negotiation, or to its listing's owner, as
    /// built. By type and reason, in this one place.
    /// </summary>
    public bool IsToItsActorOnly
        => Type is ApprovalNeeded or ApprovalAnswered or ParametersNeeded or DealFeedback or KnowledgeWaiting
           || (Type == DoorwayStopped && Reason is ReasonDailyLimit or ReasonSafetyLimit);

    /// <summary>
    /// T24 (3.6): the two events a suspended recipient still gets, at the making of the deliveries
    /// and again before each send: that they were suspended, and that the operator removed their
    /// listing. Neither holds a reason's text. Everything else to a suspended participant is
    /// dropped, as built. A deleted one gets nothing.
    /// </summary>
    public bool IsToldWhileSuspended
        => Type == ParticipantSuspended || (Type == ListingRemoved && ActorKind == ActorOperator);
}
