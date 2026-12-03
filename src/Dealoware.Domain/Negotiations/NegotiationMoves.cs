namespace Dealoware.Domain.Negotiations;

/// <summary>
/// The one table of the moves a negotiation's status may make (T13 spec §3.2, HLS E3.11),
/// beside <see cref="Artifacts.ListingMoves"/>: 7 pairs. Agreed, Closed and Expired are final:
/// no move leads out of them, and none from a status to itself.
/// </summary>
public static class NegotiationMoves
{
    private static readonly HashSet<(NegotiationStatus From, NegotiationStatus To)> Allowed =
    [
        // The accept (spec §4).
        (NegotiationStatus.Open, NegotiationStatus.Agreed),

        // An accept in another negotiation of the same single item (spec §4.3), and the
        // owner's reopen (spec §7.3).
        (NegotiationStatus.Open, NegotiationStatus.Paused),
        (NegotiationStatus.Paused, NegotiationStatus.Open),

        // A party's close, the operator's close, the owner's complete (Paused only), the
        // pause-limit task (Paused only) and the owner's removal.
        (NegotiationStatus.Open, NegotiationStatus.Closed),
        (NegotiationStatus.Paused, NegotiationStatus.Closed),

        // The end time, applied by a touch, the accept, complete, reopen, the task or the
        // removal; the operator's expire (Open only).
        (NegotiationStatus.Open, NegotiationStatus.Expired),
        (NegotiationStatus.Paused, NegotiationStatus.Expired),
    ];

    /// <summary>Every allowed move.</summary>
    public static IReadOnlyCollection<(NegotiationStatus From, NegotiationStatus To)> All => Allowed;

    /// <summary>True when a negotiation in <paramref name="from"/> may move to <paramref name="to"/>.</summary>
    public static bool IsAllowed(NegotiationStatus from, NegotiationStatus to) => Allowed.Contains((from, to));
}
