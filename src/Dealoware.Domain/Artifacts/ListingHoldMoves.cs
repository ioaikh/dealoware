using Dealoware.Domain.Events;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T61 (E1.6, task document 2.6): the two ways into Held, for every check that can be in doubt (T23
/// uses them too). Both run inside the write's transaction, after its claim on the listing's row.
/// </summary>
public static class ListingHoldMoves
{
    /// <summary>
    /// A doubt about a listing just written: the open hold names it, or a hold is opened; an Active
    /// listing becomes Held, with the event to its owner. A Paused listing stays Paused with the open
    /// hold, and a Held one stays Held.
    /// </summary>
    public static async Task DoubtAsync(
        this IListingHoldRepository holds,
        Artifact listing,
        ListingDoubt doubt,
        IEngineEventLog eventLog,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(listing);
        if (await holds.GetOpenAsync(listing.Id, cancellationToken) is { } open)
            open.Renew(doubt, now);
        else
            holds.Add(ListingHold.Open(listing.Id, doubt, now));
        MoveToHeld(listing, doubt.Source, eventLog, now);
    }

    /// <summary>
    /// The owner's resume or reopen has just made the listing Active: with an open hold it becomes
    /// Held at once, with the event. Returns the open hold, or null when the listing stays Active.
    /// </summary>
    public static async Task<ListingHold?> HoldIfOpenAsync(
        this IListingHoldRepository holds,
        Artifact listing,
        IEngineEventLog eventLog,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(listing);
        var open = await holds.GetOpenAsync(listing.Id, cancellationToken);
        if (open is not null)
            MoveToHeld(listing, open.Source, eventLog, now);
        return open;
    }

    private static void MoveToHeld(Artifact listing, string source, IEngineEventLog eventLog, DateTimeOffset now)
    {
        if (listing.Hold(now))
            eventLog.StageListing(EngineEvent.ListingHeld, listing.Id, now, EngineEvent.ActorEngine, source);
    }
}
