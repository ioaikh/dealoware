namespace Dealoware.Domain.Assistant;

/// <summary>T22 (E5.7): one amount the doorway placed or countered, for the round limit and the repeat stop.</summary>
public sealed class DoorwayMove
{
    public const string TableName = "DoorwayMoves";

    public Guid Id { get; private set; }

    public Guid NegotiationId { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public decimal? Amount { get; private set; }

    public string? Currency { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private DoorwayMove() { }

    public static DoorwayMove Record(Guid negotiationId, string ownerSub, decimal? amount, string? currency, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            NegotiationId = negotiationId,
            OwnerSub = ownerSub,
            Amount = amount,
            Currency = currency,
            CreatedAt = now.ToUniversalTime()
        };
}
