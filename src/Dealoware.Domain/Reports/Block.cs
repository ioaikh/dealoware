namespace Dealoware.Domain.Reports;

/// <summary>T24 (E6.8): one participant blocks another. The blocked participant cannot start a negotiation with them.</summary>
public sealed class Block
{
    public const string TableName = "Blocks";

    public Guid Id { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string BlockedSub { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    private Block() { }

    public static Block Create(string ownerSub, string blockedSub, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            OwnerSub = ownerSub,
            BlockedSub = blockedSub,
            CreatedAt = now.ToUniversalTime()
        };
}
