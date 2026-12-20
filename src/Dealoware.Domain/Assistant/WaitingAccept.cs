namespace Dealoware.Domain.Assistant;

/// <summary>
/// T22 (E5.5): an accept the doorway recorded, waiting for the owner.
/// Approving it performs the accept. Rejecting it leaves the offer open.
/// </summary>
public sealed class WaitingAccept
{
    public const string TableName = "WaitingAccepts";

    public const string PendingIndex = "IX_WaitingAccepts_Offer_Pending";

    public Guid Id { get; private set; }

    public Guid OfferId { get; private set; }

    public Guid NegotiationId { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string Status { get; private set; } = "pending";

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    private WaitingAccept() { }

    public static WaitingAccept Record(Guid offerId, Guid negotiationId, string ownerSub, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            OfferId = offerId,
            NegotiationId = negotiationId,
            OwnerSub = ownerSub,
            CreatedAt = now.ToUniversalTime()
        };

    public void Approve(DateTimeOffset now)
    {
        Status = "approved";
        DecidedAt = now.ToUniversalTime();
    }

    public void Reject(DateTimeOffset now)
    {
        Status = "rejected";
        DecidedAt = now.ToUniversalTime();
    }
}
