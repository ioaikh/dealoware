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
    /// A listing's text was just written and checked: its doubts take the place of the open hold's
    /// doubts about the text, also when there are none now, and the photos' stay. Without an open hold,
    /// a doubt opens one. The write itself has moved the listing's version.
    /// </summary>
    public static async Task TextCheckedAsync(
        this IListingHoldRepository holds,
        Artifact listing,
        ListingTextDoubts text,
        IEngineEventLog eventLog,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(text);
        var open = await holds.GetOpenAsync(listing.Id, cancellationToken);
        var before = open?.ReadFindings() ?? ListingHoldFindings.None;
        if (text.IsEmpty && !before.HasText)
            return;
        Set(holds, listing, open, before.WithText(text), added: !text.IsEmpty, eventLog, now);
    }

    /// <summary>
    /// T23 (task document 3.5, step 7): a photo's check is in doubt: the doubt joins the open hold, in
    /// place of an earlier one about this photo, or opens one. The listing's version moves, so that an
    /// operator never releases what was not on the page. The caller decides first whether the listing
    /// can be held: a Reserved or a Completed one takes no hold.
    /// </summary>
    public static async Task PhotoInDoubtAsync(
        this IListingHoldRepository holds,
        Artifact listing,
        Guid photoId,
        string reason,
        IEngineEventLog eventLog,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (!listing.CanBeEdited)
            throw new InvalidOperationException($"A listing that is {listing.Status} takes no hold.");
        var open = await holds.GetOpenAsync(listing.Id, cancellationToken);
        var version = listing.Version;
        Set(
            holds, listing, open, (open?.ReadFindings() ?? ListingHoldFindings.None).WithPhoto(photoId, reason),
            added: true, eventLog, now);
        if (listing.Version == version)
            listing.MarkEdited(now);
    }

    /// <summary>
    /// T23 (task document 3.2, 3.8): a photo was decided or deleted: its doubt leaves the open hold,
    /// which stays open also when none is left. True when there was one, and the listing's version has
    /// moved; otherwise nothing is changed.
    /// </summary>
    public static async Task<bool> PhotoSettledAsync(
        this IListingHoldRepository holds,
        Artifact listing,
        Guid photoId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(listing);
        if (await holds.GetOpenAsync(listing.Id, cancellationToken) is not { } open)
            return false;
        var before = open.ReadFindings();
        var after = before.WithoutPhoto(photoId);
        if (after.Entries.Count == before.Entries.Count)
            return false;
        open.SetFindings(after, open.IsTold(listing.Status), now);
        listing.MarkEdited(now);
        return true;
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

    private static void Set(
        IListingHoldRepository holds,
        Artifact listing,
        ListingHold? open,
        ListingHoldFindings findings,
        bool added,
        IEngineEventLog eventLog,
        DateTimeOffset now)
    {
        var told = open?.IsTold(listing.Status) ?? false;
        if (open is null)
            holds.Add(open = ListingHold.Open(listing.Id, findings, now));
        else
            open.SetFindings(findings, told || added, now);
        if (!added)
            return;
        listing.Hold(now);
        if (!told)
            Tell(listing, open, eventLog, now);
    }

    private static void Tell(Artifact listing, ListingHold hold, IEngineEventLog eventLog, DateTimeOffset now)
        => eventLog.StageListing(EngineEvent.ListingHeld, listing.Id, now, EngineEvent.ActorEngine, hold.Source);
}
