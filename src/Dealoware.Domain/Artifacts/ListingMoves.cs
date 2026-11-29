namespace Dealoware.Domain.Artifacts;

/// <summary>
/// The one table of the moves a listing's status may make (T10 spec §4.2,
/// HLS E1.4): 12 of the 36 pairs. No move from a status to itself, and none
/// out of Removed. In T10 only the owner's pause, resume and removal are
/// made; the others are here for T13 and T23.
/// </summary>
public static class ListingMoves
{
    private static readonly HashSet<(ListingStatus From, ListingStatus To)> Allowed =
    [
        // The owner's pause and resume (T10).
        (ListingStatus.Active, ListingStatus.Paused),
        (ListingStatus.Paused, ListingStatus.Active),

        // The listing checks hold a listing; the operator releases or removes it (T23).
        (ListingStatus.Active, ListingStatus.Held),
        (ListingStatus.Held, ListingStatus.Active),
        (ListingStatus.Held, ListingStatus.Removed),

        // A single-item accept reserves it; the owner completes or reopens it (T13).
        (ListingStatus.Active, ListingStatus.Reserved),
        (ListingStatus.Reserved, ListingStatus.Completed),
        (ListingStatus.Reserved, ListingStatus.Active),

        // The owner's removal, from every status (T10); later also the operator's.
        (ListingStatus.Active, ListingStatus.Removed),
        (ListingStatus.Paused, ListingStatus.Removed),
        (ListingStatus.Reserved, ListingStatus.Removed),
        (ListingStatus.Completed, ListingStatus.Removed),
    ];

    /// <summary>Every allowed move.</summary>
    public static IReadOnlyCollection<(ListingStatus From, ListingStatus To)> All => Allowed;

    /// <summary>True when a listing in <paramref name="from"/> may move to <paramref name="to"/>.</summary>
    public static bool IsAllowed(ListingStatus from, ListingStatus to) => Allowed.Contains((from, to));
}
