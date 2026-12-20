namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E4.4): the fixed copy of an agreed deal. It does not contain anyone's
/// callback address. <see cref="Signature"/> is the engine's HMAC of <see cref="Body"/>.
/// </summary>
public sealed class DealRecord
{
    public const string TableName = "DealRecords";

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public Guid OfferId { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public string Signature { get; private set; } = string.Empty;

    public string KeyId { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    private DealRecord() { }

    public static DealRecord Create(Guid negotiationId, Guid offerId, string body, string signature, string keyId, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            OfferId = offerId,
            Body = body,
            Signature = signature,
            KeyId = keyId,
            CreatedAt = now.ToUniversalTime()
        };
}
