namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.2): one party's feedback after an accept. Each party may file it once.
/// The other party never reads it.
/// </summary>
public sealed class DealFeedback
{
    public const string TableName = "DealFeedbacks";

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public Guid OfferId { get; private set; }

    public string FromParticipantId { get; private set; } = string.Empty;

    public bool WentThrough { get; private set; }

    public string Thumb { get; private set; } = "up";

    public DateTimeOffset CreatedAt { get; private set; }

    private DealFeedback() { }

    public static DealFeedback File(
        Guid negotiationId, Guid offerId, string fromParticipantId, bool wentThrough, string thumb, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            OfferId = offerId,
            FromParticipantId = fromParticipantId,
            WentThrough = wentThrough,
            Thumb = thumb,
            CreatedAt = now.ToUniversalTime()
        };
}
