namespace Dealoware.Domain.Doorway;

/// <summary>
/// T22 (E5.7 as changed by question 6, task document 2.4, 2.5, 2.12, 3.6): the one final move a
/// stopped side's assistant made in a negotiation after a stop, by the round limit or by the
/// repeat: a decline or a close that took effect, or an accept that waits. One row per
/// negotiation and side (the key), added in the move's own transaction, so a second final move,
/// also two at once, is refused. Read and add only: never changed or removed. No foreign key: the
/// row stands whatever later happens to the offer or the negotiation. T22a adds the table and
/// this entity only; the final moves are recorded from T22e1 (decline, close) and T22f (accept).
/// </summary>
public sealed class DoorwayFinalMove
{
    public const string TableName = "DoorwayFinalMoves";

    /// <summary>The longest side stored (<see cref="DoorwaySide.A"/> or <see cref="DoorwaySide.B"/>).</summary>
    public const int SideMax = 1;

    public const string Accept = "accept";

    public const string Decline = "decline";

    public const string Close = "close";

    /// <summary>The longest move stored.</summary>
    public const int MoveMax = 8;

    public Guid NegotiationId { get; private set; }

    /// <summary><see cref="DoorwaySide.A"/> or <see cref="DoorwaySide.B"/>.</summary>
    public string Side { get; private set; } = string.Empty;

    /// <summary><see cref="Accept"/>, <see cref="Decline"/> or <see cref="Close"/>.</summary>
    public string Move { get; private set; } = string.Empty;

    /// <summary>The offer accepted or declined; null for a close.</summary>
    public Guid? OfferId { get; private set; }

    /// <summary>The assistant bot whose key made the move.</summary>
    public Guid BotId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private DoorwayFinalMove() { }

    /// <summary>
    /// T22e1 (task document 2.5, 2.12): the stopped side's final move, added in the move's own
    /// transaction after its writes.
    /// </summary>
    public static DoorwayFinalMove Record(Guid negotiationId, string side, string move, Guid? offerId, Guid botId, DateTimeOffset now)
    {
        if (side is not (DoorwaySide.A or DoorwaySide.B))
            throw new ArgumentOutOfRangeException(nameof(side), side, "A final move is one side's.");
        if (move is not (Accept or Decline or Close))
            throw new ArgumentOutOfRangeException(nameof(move), move, "A final move is an accept, a decline or a close.");
        if (botId == Guid.Empty)
            throw new ArgumentException("A final move names its assistant bot.", nameof(botId));
        return new DoorwayFinalMove
        {
            NegotiationId = negotiationId,
            Side = side,
            Move = move,
            OfferId = offerId,
            BotId = botId,
            CreatedAt = now.ToUniversalTime()
        };
    }
}
