namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T16 (E3.7): one decision in the offer history. Rows are added and never
/// changed. Amount, currency and terms are a copy of what was sent.
/// </summary>
public sealed class OfferHistoryEntry
{
    public const string TableName = "OfferHistory";

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public Guid OfferId { get; private set; }

    public string Action { get; private set; } = string.Empty;

    /// <summary>The participant sub, <c>operator</c>, or <c>engine</c>.</summary>
    public string Actor { get; private set; } = string.Empty;

    public decimal? Amount { get; private set; }

    public string? Currency { get; private set; }

    public string? Terms { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private OfferHistoryEntry() { }

    public static OfferHistoryEntry Record(
        Guid negotiationId,
        Guid offerId,
        string action,
        string actor,
        decimal? amount,
        string? currency,
        string? terms,
        DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            OfferId = offerId,
            Action = action,
            Actor = actor,
            Amount = amount,
            Currency = currency,
            Terms = terms,
            CreatedAt = now.ToUniversalTime()
        };

    public static string ActionFor(OfferStatus status) => status switch
    {
        OfferStatus.Accepted => "accepted",
        OfferStatus.Declined => "declined",
        OfferStatus.Superseded => "superseded",
        OfferStatus.Cancelled => "cancelled",
        OfferStatus.Withdrawn => "withdrawn",
        _ => "recorded"
    };
}
