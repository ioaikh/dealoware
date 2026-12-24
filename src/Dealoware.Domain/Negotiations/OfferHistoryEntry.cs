namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T16 (E3.7): one entry of the offer history. Rows are added and never changed or removed; on
/// PostgreSQL a trigger refuses an update, a delete and an emptying of the table for every login,
/// as for the admin audit log. Amount, currency and terms are a copy of the offer's values at
/// the time of the entry, so an entry stands alone whatever later happens to the offer row.
/// </summary>
public sealed class OfferHistoryEntry
{
    public const string TableName = "OfferHistory";

    /// <summary>The trigger's message, on PostgreSQL, for an update, a delete or an emptying.</summary>
    public const string AppendOnlyMessage = "OfferHistory is append-only";

    public const string Placed = "placed";
    public const string Countered = "countered";
    public const string Superseded = "superseded";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Withdrawn = "withdrawn";
    public const string Cancelled = "cancelled";

    /// <summary>The operator's cancel of one offer in the admin console.</summary>
    public const string OperatorCorrection = "operator-correction";

    /// <summary>The operator's removal (soft delete) of an offer, alone or with what it belongs to.</summary>
    public const string Removed = "removed";

    /// <summary>The actor of a move the engine makes by itself: an end time passed, an accept elsewhere.</summary>
    public const string EngineActor = "engine";

    /// <summary>The actor of the operator's moves in the admin console.</summary>
    public const string OperatorActor = "operator";

    public const int MaxActionLength = 40;

    public const int MaxActorLength = 200;

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public Guid OfferId { get; private set; }

    public string Action { get; private set; } = string.Empty;

    /// <summary>A participant's sub, <see cref="EngineActor"/> or <see cref="OperatorActor"/>.</summary>
    public string Actor { get; private set; } = string.Empty;

    public decimal? Amount { get; private set; }

    public string? Currency { get; private set; }

    public string? Terms { get; private set; }

    /// <summary>The time of the move (UTC).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// T22 (E5.7, task document 2.5, 3.6): the assistant bot whose key made a doorway move; null
    /// for every move not made at the doorway, and for every row written before T22. Set at the
    /// insert and never changed. No foreign key. Written from T22b.
    /// </summary>
    public Guid? DoorwayBotId { get; private set; }

    private OfferHistoryEntry() { }

    public static OfferHistoryEntry Record(
        Guid negotiationId,
        Guid offerId,
        string action,
        string actor,
        decimal? amount,
        string? currency,
        string? terms,
        DateTimeOffset now,
        Guid? doorwayBotId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return new OfferHistoryEntry
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            OfferId = offerId,
            Action = action,
            Actor = actor,
            Amount = amount,
            Currency = currency,
            Terms = terms,
            CreatedAt = now.ToUniversalTime(),
            DoorwayBotId = doorwayBotId
        };
    }

    /// <summary>
    /// An entry with the offer's own values. T22b: <paramref name="doorwayBotId"/> is the assistant
    /// bot of a doorway move (task document 2.5), null for every other move.
    /// </summary>
    public static OfferHistoryEntry Of(Offer offer, string action, string actor, DateTimeOffset now, Guid? doorwayBotId = null)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return Record(offer.NegotiationId, offer.Id, action, actor, offer.Amount, offer.Currency, offer.Terms, now, doorwayBotId);
    }

    /// <summary>The action of a move of an open offer to <paramref name="status"/>.</summary>
    public static string ActionFor(OfferStatus status) => status switch
    {
        OfferStatus.Accepted => Accepted,
        OfferStatus.Declined => Declined,
        OfferStatus.Superseded => Superseded,
        OfferStatus.Cancelled => Cancelled,
        OfferStatus.Withdrawn => Withdrawn,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "An open offer moves only to Accepted, Declined, Superseded, Cancelled or Withdrawn.")
    };

    /// <summary>
    /// The order of entries of one move, which share its time: the offer placed or moved first,
    /// the counter after the offer it supersedes, the offers cancelled after the accept, a
    /// removal last. Entries are read by time, then by this, then by ID.
    /// </summary>
    public static int RankOf(string action) => action switch
    {
        Placed => 0,
        Superseded => 1,
        Countered => 2,
        Accepted or Declined or Withdrawn => 3,
        Cancelled or OperatorCorrection => 4,
        Removed => 5,
        _ => 6
    };
}

/// <summary>T16 (E3.7): an entry as read, with whether the operator has since removed its offer.</summary>
public sealed record OfferHistoryRead(OfferHistoryEntry Entry, bool OfferRemoved);
