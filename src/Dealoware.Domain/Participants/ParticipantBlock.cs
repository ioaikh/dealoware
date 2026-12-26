namespace Dealoware.Domain.Participants;

/// <summary>
/// T24 (E6.8, ADM-5, task document 3.9, 3.10): one participant has blocked another, who can then not
/// start a negotiation with them. In one direction only. At most one row per pair is live (a unique
/// index filtered on <see cref="RemovedAt"/>); an unblock marks the row and never deletes it. No
/// foreign key.
/// FieldClass: BlockedParticipant - the person who blocked R/W/List; CoreOwner reads; every other
/// caller Deny, the blocked person included.
/// </summary>
public sealed class ParticipantBlock
{
    public const string TableName = "ParticipantBlocks";

    /// <summary>The longest sub stored, as <c>Participants.Sub</c>.</summary>
    public const int SubMax = 256;

    /// <summary>
    /// T24 (task document 3.9, settled point 11): the most live blocks one person may have; a
    /// constant, not a setting.
    /// </summary>
    public const int MostPerParticipant = 1000;

    public Guid Id { get; private set; }

    /// <summary>The sub of the person who blocked.</summary>
    public string OwnerSub { get; private set; } = string.Empty;

    /// <summary>The sub of the person they blocked.</summary>
    public string BlockedSub { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the block was lifted; null while it holds.</summary>
    public DateTimeOffset? RemovedAt { get; private set; }

    private ParticipantBlock() { }

    /// <summary>A new block of <paramref name="blockedSub"/> by <paramref name="ownerSub"/>. Nobody blocks themselves.</summary>
    public static ParticipantBlock Create(string ownerSub, string blockedSub, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSub);
        ArgumentException.ThrowIfNullOrWhiteSpace(blockedSub);
        if (string.Equals(ownerSub, blockedSub, StringComparison.Ordinal))
            throw new ArgumentException("A participant cannot block themselves.", nameof(blockedSub));
        return new ParticipantBlock
        {
            Id = Guid.NewGuid(),
            OwnerSub = ownerSub,
            BlockedSub = blockedSub,
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>Lifts the block. False, with nothing changed, when it is lifted already.</summary>
    public bool Remove(DateTimeOffset now)
    {
        if (RemovedAt is not null)
            return false;
        RemovedAt = now.ToUniversalTime();
        return true;
    }
}
