namespace Dealoware.Domain.Doorway;

/// <summary>T22 (task document 3.6): the sides the doorway's own rows name.</summary>
public static class DoorwaySide
{
    /// <summary>Party A's side of a negotiation.</summary>
    public const string A = "a";

    /// <summary>Party B's side of a negotiation.</summary>
    public const string B = "b";

    /// <summary>Both sides: a repeat stop stops both assistants.</summary>
    public const string Both = "both";
}

/// <summary>
/// T22 (E5.7, task document 2.5, 2.8, 3.6): a stop row. Recorded once per negotiation and side
/// (the key), at the first place or counter refused by the platform's round limit (that side,
/// <see cref="RoundLimit"/>) or at the repeat stop (<see cref="DoorwaySide.Both"/>,
/// <see cref="Repeat"/>). Read and add only: never changed or removed. No foreign key: the row
/// stands whatever later happens to the negotiation. T22a adds the table and this entity only;
/// the stops are recorded from T22e1.
/// </summary>
public sealed class DoorwayStop
{
    public const string TableName = "DoorwayStops";

    /// <summary>The longest side stored (<see cref="DoorwaySide.Both"/>).</summary>
    public const int SideMax = 4;

    /// <summary>A side stopped by the platform's limit on its assistant's rounds.</summary>
    public const string RoundLimit = "round-limit";

    /// <summary>Both sides stopped because the same two amounts kept repeating.</summary>
    public const string Repeat = "repeat";

    /// <summary>The longest reason stored.</summary>
    public const int ReasonMax = 20;

    public Guid NegotiationId { get; private set; }

    /// <summary><see cref="DoorwaySide.A"/> or <see cref="DoorwaySide.B"/> for the round limit; <see cref="DoorwaySide.Both"/> for the repeat.</summary>
    public string Side { get; private set; } = string.Empty;

    /// <summary><see cref="RoundLimit"/> or <see cref="Repeat"/>.</summary>
    public string Reason { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    private DoorwayStop() { }

    /// <summary>T22e1 (task document 2.5, 2.8, 2.12): a new stop row, written by the refusal's record.</summary>
    public static DoorwayStop Record(Guid negotiationId, string side, string reason, DateTimeOffset now)
    {
        if (side is not (DoorwaySide.A or DoorwaySide.B or DoorwaySide.Both))
            throw new ArgumentOutOfRangeException(nameof(side), side, "A stop names side a, b or both.");
        if (reason is not (RoundLimit or Repeat))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "A stop is by the round limit or the repeat.");
        if ((reason == Repeat) != (side == DoorwaySide.Both))
            throw new ArgumentException("A repeat stop names both sides; a round-limit stop names one.", nameof(side));
        return new DoorwayStop { NegotiationId = negotiationId, Side = side, Reason = reason, CreatedAt = now.ToUniversalTime() };
    }
}
