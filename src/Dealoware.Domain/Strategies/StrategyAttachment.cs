namespace Dealoware.Domain.Strategies;

/// <summary>
/// T21 (E5.2): a live link from a strategy to one listing or one negotiation.
/// A listing link applies to the owner's side of every negotiation on it.
/// A negotiation link applies to the attaching party's side only.
/// </summary>
public sealed class StrategyAttachment
{
    public const string TableName = "StrategyAttachments";

    public const string ListingIndex = "IX_StrategyAttachments_Owner_Listing";

    public const string NegotiationIndex = "IX_StrategyAttachments_Owner_Negotiation";

    public const string ListingSqliteColumns = "StrategyAttachments.OwnerSub, StrategyAttachments.ArtifactId";

    public const string NegotiationSqliteColumns = "StrategyAttachments.OwnerSub, StrategyAttachments.NegotiationId";

    public Guid Id { get; private set; }

    public Guid StrategyId { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public Guid? ArtifactId { get; private set; }

    public Guid? NegotiationId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DetachedAt { get; private set; }

    private StrategyAttachment() { }

    public static StrategyAttachment ToListing(Guid strategyId, string ownerSub, Guid artifactId, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            StrategyId = strategyId,
            OwnerSub = ownerSub,
            ArtifactId = artifactId,
            CreatedAt = now.ToUniversalTime()
        };

    public static StrategyAttachment ToNegotiation(Guid strategyId, string ownerSub, Guid negotiationId, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            StrategyId = strategyId,
            OwnerSub = ownerSub,
            NegotiationId = negotiationId,
            CreatedAt = now.ToUniversalTime()
        };

    public void Detach(DateTimeOffset now) => DetachedAt = now.ToUniversalTime();
}
