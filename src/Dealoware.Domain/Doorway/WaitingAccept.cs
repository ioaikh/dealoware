namespace Dealoware.Domain.Doorway;

/// <summary>
/// T22 (E5.5, task document 2.6, 3.6): why an assistant's doorway accept waits for its owner.
/// Stored as the sum of the reasons that applied, in <see cref="WaitingAccept.Reasons"/>.
/// </summary>
[Flags]
public enum WaitingAcceptReasons
{
    None = 0,

    /// <summary><c>everyAcceptWaits</c>: the operator's setting "every accept waits" is on.</summary>
    EveryAcceptWaits = 1,

    /// <summary><c>strategyAsksOwner</c>: the copy's <c>acceptNeedsOwner</c> is true.</summary>
    StrategyAsksOwner = 2,

    /// <summary><c>termsNotListed</c>: the offer's terms are not empty and the copy's accepted terms do not list them.</summary>
    TermsNotListed = 4,

    /// <summary><c>noStrategy</c>: no copy applies to the caller's side.</summary>
    NoStrategy = 8,

    /// <summary><c>noAmount</c>: the offer names no amount and the copy sets a value or a currency.</summary>
    NoAmount = 16,

    /// <summary><c>afterStop</c>: a stop applies to the caller's side and this accept is its final move.</summary>
    AfterStop = 32,

    /// <summary>
    /// T63e (task document 2.8): <c>notSet</c>: the copy that applies to the caller's side has a
    /// parameter not set (its prices or its end time): with no bound set, no amount could be judged.
    /// </summary>
    NotSet = 64,

    /// <summary>
    /// T63e (task document 2.9): <c>platformDefault</c>: the copy that applies to the caller's side
    /// came from a platform default, whose accepts always wait, whatever the setting, the copy's
    /// <c>acceptNeedsOwner</c> and the person's edits say.
    /// </summary>
    PlatformDefault = 128
}

/// <summary>
/// T22 (E5.5, PRD AST-8, task document 2.6, 3.6): an assistant's doorway accept that waits for
/// its owner, one row per wait. The owner's own record, kept out of the shared offer history
/// (point D): only its owner reads it. At most one row per offer is <see cref="Waiting"/> (a
/// unique index filtered on the status); the approval and the rejection move it, by a conditional
/// update, to <see cref="Approved"/> or <see cref="Rejected"/>. No foreign key: the row stands
/// whatever later happens to the offer. T22a adds the table and this entity only; the waiting
/// accepts are written from T22f.
/// </summary>
public sealed class WaitingAccept
{
    public const string TableName = "WaitingAccepts";

    public const string Waiting = "waiting";

    public const string Approved = "approved";

    public const string Rejected = "rejected";

    /// <summary>
    /// T22f (task document 2.6, point K): the status read, never stored, of a row still
    /// <see cref="Waiting"/> whose offer is no longer Open or whose negotiation is Agreed, Closed or
    /// Expired. The end is read, not written.
    /// </summary>
    public const string Ended = "ended";

    /// <summary>T22f (task document 3.2): each reason's word, in the order the answers list them.</summary>
    public static readonly IReadOnlyList<(WaitingAcceptReasons Reason, string Word)> ReasonWords =
    [
        (WaitingAcceptReasons.EveryAcceptWaits, "everyAcceptWaits"),
        (WaitingAcceptReasons.StrategyAsksOwner, "strategyAsksOwner"),
        (WaitingAcceptReasons.TermsNotListed, "termsNotListed"),
        (WaitingAcceptReasons.NoStrategy, "noStrategy"),
        (WaitingAcceptReasons.NoAmount, "noAmount"),
        (WaitingAcceptReasons.AfterStop, "afterStop"),
        // T63e (task document 2.14): after T22's six, in this order.
        (WaitingAcceptReasons.NotSet, "notSet"),
        (WaitingAcceptReasons.PlatformDefault, "platformDefault")
    ];

    /// <summary>The words of <paramref name="reasons"/>, in the order of <see cref="ReasonWords"/>.</summary>
    public static IReadOnlyList<string> WordsOf(WaitingAcceptReasons reasons)
        => ReasonWords.Where(r => reasons.HasFlag(r.Reason)).Select(r => r.Word).ToList();

    /// <summary>The longest status stored.</summary>
    public const int StatusMax = 20;

    /// <summary>The database's check that the status is one of the three.</summary>
    public const string StatusCheck = "CK_WaitingAccepts_Status";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string StatusCheckSql = "\"Status\" IN ('waiting', 'approved', 'rejected')";

    /// <summary>Decided with the Platform's pass.</summary>
    public const string ViaPass = "pass";

    /// <summary>Decided with the owner's participant key.</summary>
    public const string ViaParticipant = "participant";

    /// <summary>Decided with a full bot key of the owner (<see cref="DecidedByBotId"/> names it).</summary>
    public const string ViaFull = "full";

    /// <summary>The longest <see cref="DecidedVia"/> stored.</summary>
    public const int DecidedViaMax = 12;

    public Guid Id { get; private set; }

    /// <summary>The offer the assistant asked to accept; no foreign key.</summary>
    public Guid OfferId { get; private set; }

    public Guid NegotiationId { get; private set; }

    /// <summary>The owner's participant ID, as <c>CheckedCaller</c> gives it.</summary>
    public Guid ParticipantId { get; private set; }

    /// <summary>The assistant bot whose key asked.</summary>
    public Guid BotId { get; private set; }

    public WaitingAcceptReasons Reasons { get; private set; }

    /// <summary><see cref="Waiting"/>, <see cref="Approved"/> or <see cref="Rejected"/>.</summary>
    public string Status { get; private set; } = Waiting;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The time of the approval or the rejection; null while waiting.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>How it was decided: <see cref="ViaPass"/>, <see cref="ViaParticipant"/> or <see cref="ViaFull"/>.</summary>
    public string? DecidedVia { get; private set; }

    /// <summary>The full bot whose key decided, when <see cref="DecidedVia"/> is <see cref="ViaFull"/>.</summary>
    public Guid? DecidedByBotId { get; private set; }

    /// <summary>The engine's concurrency version, as on <c>AttachedStrategies</c>.</summary>
    public uint Version { get; private set; }

    private WaitingAccept() { }

    /// <summary>
    /// T22f (task document 2.6, 2.12): a new waiting accept of <paramref name="offerId"/>, asked by
    /// the assistant bot <paramref name="botId"/> of the owner <paramref name="participantId"/>,
    /// for at least one reason.
    /// </summary>
    public static WaitingAccept Record(
        Guid offerId,
        Guid negotiationId,
        Guid participantId,
        Guid botId,
        WaitingAcceptReasons reasons,
        DateTimeOffset now)
    {
        if (reasons == WaitingAcceptReasons.None)
            throw new ArgumentException("A waiting accept waits for at least one reason.", nameof(reasons));
        if (botId == Guid.Empty)
            throw new ArgumentException("A waiting accept names the assistant bot that asked.", nameof(botId));
        return new WaitingAccept
        {
            Id = Guid.NewGuid(),
            OfferId = offerId,
            NegotiationId = negotiationId,
            ParticipantId = participantId,
            BotId = botId,
            Reasons = reasons,
            Status = Waiting,
            CreatedAt = now
        };
    }
}
