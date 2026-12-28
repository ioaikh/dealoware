using Dealoware.Domain.Events;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T61 (E1.6, task document 2.6), T23 (task document 3.2, 3.8, 3.9): what a check's doubts do to a
/// listing's hold. Each runs inside the write's transaction, after its claim on the listing's row.
/// <para>
/// A doubt opens a hold, or joins the open one, and an Active listing becomes Held; a Paused listing
/// stays Paused with the open hold. Its owner is sent <c>listing-held</c> once for each hold, at the
/// opening, in every status. A hold opened before T23 on a Paused listing was not told: its event goes
/// with the first doubt added here, or at the resume.
/// </para>
/// </summary>
public static class ListingHoldMoves
{
    /// <summary>
    /// A listing's text was just written and checked: its doubts take the place of the open hold's,
    /// also when there are none now. Without an open hold, a doubt opens one. The write itself has moved
    /// the listing's version.
    /// </summary>
    public static async Task TextCheckedAsync(
        this IListingHoldRepository holds,
        Artifact listing,
        ListingHoldFindings findings,
        IEngineEventLog eventLog,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(findings);
        var open = await holds.GetOpenAsync(listing.Id, cancellationToken);
        if (findings.IsEmpty && (open is null || open.ReadFindings().IsEmpty))
            return;

        var told = open?.IsTold(listing.Status) ?? false;
        if (open is null)
            holds.Add(open = ListingHold.Open(listing.Id, findings, now));
        else
            open.SetFindings(findings, told || !findings.IsEmpty, now);
        if (findings.IsEmpty)
            return;
        listing.Hold(now);
        if (!told)
            Tell(listing, open, eventLog, now);
    }

    /// <summary>
    /// The owner's resume or reopen has just made the listing Active: with an open hold it becomes
    /// Held at once. The event goes only when the owner was not told of the hold at its opening.
    /// Returns the open hold, or null when the listing stays Active.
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
        if (await holds.GetOpenAsync(listing.Id, cancellationToken) is not { } open)
            return null;
        var told = open.IsTold(listing.Status);
        listing.Hold(now);
        if (!told)
            Tell(listing, open, eventLog, now);
        return open;
    }

    private static void Tell(Artifact listing, ListingHold hold, IEngineEventLog eventLog, DateTimeOffset now)
        => eventLog.StageListing(EngineEvent.ListingHeld, listing.Id, now, EngineEvent.ActorEngine, hold.Source);
}
