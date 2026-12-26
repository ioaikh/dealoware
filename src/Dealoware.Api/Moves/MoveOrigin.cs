using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Moves;

/// <summary>T22b (task document 2.2): the six moves of <see cref="DealMoves"/>.</summary>
public enum DealMove
{
    Place,
    Counter,
    Accept,
    Decline,
    Withdraw,
    Close
}

/// <summary>
/// T22b (task document 2.2): what a hook of <see cref="MoveOrigin"/> is told of the move at its
/// point: the move, the caller's sub, the negotiation as read before the transaction, the offer the
/// move acts on (null for a place and a close), and the offer a place or a counter makes (null for
/// the others). The copies are the move's own reads; a hook changes none of them.
/// </summary>
public sealed record MovePoint(
    DealMove Move,
    string CallerSub,
    Negotiation Negotiation,
    Offer? Offer,
    Offer? NewOffer);

/// <summary>
/// T22b (task document 2.2): a move's answer, as its route builds it, given to the origin's
/// answer builder before T16's <c>Fill</c> stores it: the status, the route's answer object, the
/// created offer's address, and what the answer names (the negotiation, the offer) for T16's check
/// that a repeat's answer is still the caller's to see.
/// </summary>
public sealed record MoveAnswer(
    MovePoint Point,
    int StatusCode,
    object Answer,
    string? Location,
    Guid NegotiationId,
    Guid? OfferId);

/// <summary>
/// T22b (task document 2.2, "The same code as the public API"; 2.4, "Where it runs"; 2.12): who
/// makes a move of <see cref="DealMoves"/>, and the hooks that move runs at its fixed points.
/// <list type="bullet">
/// <item><b>By hand</b> (<see cref="ByHand"/>, every public route): T16's key as the route's
/// <c>Begin</c> read it; the route's answer object stored by T16's <c>Fill</c> as built, the
/// accept's contact taken out of the stored copy and its <c>rewrite</c> kept in the key; every hook
/// a no-op; the history's <c>DoorwayBotId</c> null.</item>
/// <item><b>The doorway</b> (<see cref="Doorway"/>, from T22e1): the assistant bot whose key made
/// the move, written to the history's new column (2.5); the doorway close takes the negotiation's
/// hold first in its transaction (<c>HoldAnyStatusAsync</c>; point L); and the hooks the doorway
/// sets: the after-replay hook (the daily counter, 2.7), the guard (2.4), the final-move write
/// (2.5), and the answer builder, which <see cref="Doorway"/> requires (the doorway's field list,
/// which is what its receipt stores, never the route's answer object and never a
/// <c>rewrite</c>).</item>
/// </list>
/// The accept also runs its first read before any transaction (T22f), the decision hook right
/// after <c>AgreeAsync</c> (2.6) and, for the
/// owner's approval, the approval's final write (the waiting row's conditional update) after the
/// accept's writes, in its transaction (T22f). Every hook but the doorway's answer builder defaults
/// to a no-op, so a move by hand whose origin sets none runs exactly as its route ran before T22b
/// (T22-27). A caller sets hooks with a
/// <c>with</c> expression on <see cref="ByHand"/> or <see cref="Doorway"/>.
/// <para>
/// A hook that answers a <see cref="MoveResult"/> refuses the move there: inside the move's
/// transaction (the guard, the final-move write, the decision hook, the approval's final write),
/// the transaction rolls back and nothing of the move is kept; before it (the after-replay hook),
/// nothing is written. The move then answers what the hook answered.
/// </para>
/// </summary>
public sealed record MoveOrigin
{
    private static readonly Func<MovePoint, CancellationToken, Task<MoveResult?>> None =
        static (_, _) => Task.FromResult<MoveResult?>(null);

    private MoveOrigin(DealKey? key, Guid? doorwayBotId, Func<MoveAnswer, MoveAnswer> answerBuilder)
    {
        Key = key;
        DoorwayBotId = doorwayBotId;
        AnswerBuilder = answerBuilder;
    }

    private static readonly Func<MoveAnswer, MoveAnswer> TheRoutesAnswer = static answer => answer;

    /// <summary>A move by hand on a public route, with the key its route's <c>Begin</c> read (null for none).</summary>
    public static MoveOrigin ByHand(DealKey? key) => new(key, null, TheRoutesAnswer);

    /// <summary>
    /// A move at the doorway, made with the key of the assistant bot <paramref name="doorwayBotId"/>
    /// (task document 2.5; only an assistant key reaches the doorway, question 1 (c)), answering
    /// what <paramref name="answerBuilder"/> makes of the route's answer: the doorway's field list,
    /// never the route's answer object (2.2). The builder is required, so a doorway origin cannot
    /// fall back to the route's answer and store it in T16's receipt (with the other party's sub,
    /// and for an accept its contact). Not used before T22e1.
    /// </summary>
    public static MoveOrigin Doorway(DealKey? key, Guid doorwayBotId, Func<MoveAnswer, MoveAnswer> answerBuilder)
    {
        if (doorwayBotId == Guid.Empty)
            throw new ArgumentException("A doorway move names its assistant bot.", nameof(doorwayBotId));
        ArgumentNullException.ThrowIfNull(answerBuilder);
        return new MoveOrigin(key, doorwayBotId, answerBuilder);
    }

    /// <summary>T16's request key of the move, or null when the request has none.</summary>
    public DealKey? Key { get; }

    /// <summary>
    /// The assistant bot of a doorway move, written to the history's <c>DoorwayBotId</c> and, from
    /// T64, to the move's event, whose message shows it to the mover alone; null by hand.
    /// </summary>
    public Guid? DoorwayBotId { get; }

    /// <summary>True for a move made at the doorway.</summary>
    public bool IsDoorway => DoorwayBotId is not null;

    /// <summary>
    /// Run between T16's replay and the route's own checks (from <c>ExpiryOnRead</c> on), before any
    /// transaction: the doorway's daily counter (task document 2.7). No-op by default.
    /// </summary>
    public Func<MovePoint, CancellationToken, Task<MoveResult?>> AfterReplay { get; init; } = None;

    /// <summary>
    /// The guard's point: inside the move's transaction, after the negotiation's hold and before
    /// the move's own writes (task document 2.4, "Where it runs"). Place, counter, decline and
    /// withdraw: after <c>ClaimOpenAsync</c>. Close: after the doorway's <c>HoldAnyStatusAsync</c>
    /// and before <c>CloseAsync</c>. The accept's guard is its decision hook. No-op by default.
    /// </summary>
    public Func<MovePoint, CancellationToken, Task<MoveResult?>> Guard { get; init; } = None;

    /// <summary>
    /// The final-move write: inside the move's transaction, after the move's own writes, for a move
    /// that may be a stopped side's final move (a decline, a close; task document 2.5). The hook
    /// decides whether one applies and adds its row. No-op by default.
    /// </summary>
    public Func<MovePoint, CancellationToken, Task<MoveResult?>> FinalMoveWrite { get; init; } = None;

    /// <summary>
    /// T22f: the accept's first read, before any transaction: after the route's checks (the offer
    /// made to the caller and Open, the negotiation Open) and before the verified-email rule (task
    /// document 2.6, 3.4). The doorway chooses its path there: a refusal, the wait path, or the
    /// accept that takes effect (null). No-op by default.
    /// </summary>
    public Func<MovePoint, CancellationToken, Task<MoveResult?>> AcceptFirstRead { get; init; } = None;

    /// <summary>
    /// The accept's decision hook: inside T13's accept transaction, right after <c>AgreeAsync</c>
    /// holds the negotiation (task document 2.6, 2.12). No-op by default.
    /// </summary>
    public Func<MovePoint, CancellationToken, Task<MoveResult?>> AcceptDecision { get; init; } = None;

    /// <summary>
    /// The approval's final write: inside the accept's transaction, after its writes and before its
    /// answer (the waiting row's conditional update from <c>waiting</c> to <c>approved</c>; task
    /// document 2.6, 2.12). No-op by default.
    /// </summary>
    public Func<MovePoint, CancellationToken, Task<MoveResult?>> ApprovalWrite { get; init; } = None;

    /// <summary>
    /// The answer builder: what the move answers and T16's receipt stores, from the route's answer.
    /// By hand, the route's answer itself; the doorway's, required by <see cref="Doorway"/>, gives
    /// its field list and status (task document 2.2).
    /// </summary>
    public Func<MoveAnswer, MoveAnswer> AnswerBuilder { get; init; }

    /// <summary>
    /// The answer the move gives and stores, by <see cref="AnswerBuilder"/>. Fails closed: a
    /// doorway answer that is still the route's answer object is refused (task document 2.2; T16's
    /// decision 4), and the throw rolls the move's transaction back.
    /// </summary>
    internal MoveAnswer BuildAnswer(MoveAnswer routeAnswer)
    {
        var answer = (AnswerBuilder ?? throw new InvalidOperationException("The move has no answer builder."))(routeAnswer)
            ?? throw new InvalidOperationException("The answer builder gave no answer.");
        if (IsDoorway && ReferenceEquals(answer.Answer, routeAnswer.Answer))
            throw new InvalidOperationException("A doorway move answers its own field list, never the route's answer object.");
        return answer;
    }
}
