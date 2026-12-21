namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E4.4): the signed deal, one per negotiation, written in the accept's transaction. A fixed
/// copy of what was agreed; never a callback address, a login email or a display name.
/// <see cref="Body"/> is the exact text signed; <see cref="Signature"/> is its ES256 signature
/// (base64url of r||s) with the key named by <see cref="KeyId"/>. Never changed: the API's login
/// may only read and add rows.
/// </summary>
public sealed class DealRecord
{
    public const string TableName = "DealRecords";

    /// <summary>The <c>kind</c> of a signed deal's body.</summary>
    public const string Kind = "dealoware.deal";

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public Guid OfferId { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public string Signature { get; private set; } = string.Empty;

    public string KeyId { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    private DealRecord() { }

    public static DealRecord Create(Guid negotiationId, Guid offerId, string body, string signature, string keyId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        return new DealRecord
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
}
