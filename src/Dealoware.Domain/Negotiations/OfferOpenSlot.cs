namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T15 (E3.8): one open offer per party per negotiation, held by the database.
/// A new table, so its unique index narrows nothing the previous release writes.
/// A row with <see cref="ReleasedAt"/> null is the party's open offer. Releasing
/// it (the offer left Open, or was removed) frees the place for the next one.
/// </summary>
public sealed class OfferOpenSlot
{
    public const string TableName = "OfferOpenSlots";

    public const string HoldingIndexName = "IX_OfferOpenSlots_Negotiation_From_Open";

    /// <summary>SQLite's unique-violation text names the table and these columns.</summary>
    public const string SqliteColumns = "OfferOpenSlots.NegotiationId, OfferOpenSlots.FromParticipantId";

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public string FromParticipantId { get; private set; } = string.Empty;

    public Guid OfferId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReleasedAt { get; private set; }

    private OfferOpenSlot() { }

    public static OfferOpenSlot Hold(Guid negotiationId, string fromParticipantId, Guid offerId, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            FromParticipantId = fromParticipantId,
            OfferId = offerId,
            CreatedAt = now.ToUniversalTime()
        };
}
