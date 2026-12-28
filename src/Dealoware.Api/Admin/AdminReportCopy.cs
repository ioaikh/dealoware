namespace Dealoware.Api.Admin;

/// <summary>
/// T24 (A3, task document 3.8, 4.3): the sentences the reports queue's API answers with, and the words
/// of its page (<see cref="AdminReportsPage"/>). No sentence of the API repeats a value that was sent
/// or that is stored. The reason's rules are the participant edit's
/// (<see cref="AdminEditCopy.ReasonRequired"/> and the two beside it), and so is what a suspension
/// does (<see cref="AdminConsoleCopy.SuspendEffects"/>) and the note beside a reason the person reads
/// (<see cref="AdminConsoleCopy.SuspensionReasonHint"/>).
/// </summary>
public static class AdminReportCopy
{
    /// <summary>The 409: the report, or what it is about, is not as it was when the operator read it.</summary>
    public const string Changed =
        "This report, or what it is about, changed after you opened it. Nothing was changed. Reload it and try again.";

    /// <summary>The 409: the operator, or an action on another report, decided it first.</summary>
    public const string Decided = "This report is already decided. Nothing was changed.";

    /// <summary>The 409s of a target an action has nothing left to do to: the operator dismisses the report.</summary>
    public const string ListingRemoved = "This listing is already removed. Nothing was changed. You can dismiss the report.";

    public const string ParticipantRemoved = "This participant is already removed. Nothing was changed. You can dismiss the report.";

    public const string ParticipantSuspended = "This participant is already suspended. Nothing was changed. You can dismiss the report.";

    /// <summary>
    /// The removal's confirm token is unknown, used, run out, made in another session or for another
    /// report. One sentence for all of them; the <c>error</c> is <see cref="AdminDeleteCopy.TokenInvalidError"/>.
    /// </summary>
    public const string TokenInvalid =
        "This removal confirmation is no longer valid. Nothing was removed. Open the removal again.";

    /// <summary>The listing, or a negotiation or offer its removal would end, changed after the intent.</summary>
    public const string RemovalChanged =
        "This listing, or a negotiation or offer about it, changed after you opened the removal. Nothing was removed. Open the removal again.";

    // ---- The page (task document 4.3) ----

    public const string Lede =
        "What people reported, the oldest first. The person reported is never told who reported them.";

    /// <summary>After "We couldn't load", and on the empty queue.</summary>
    public const string ReportsType = "reports";
    public const string NoOpenReports = "No open reports.";

    /// <summary>The page asked for one report (from the audit log): it says so, with the way to the queue.</summary>
    public const string ShowingOne = "One report.";
    public const string NoSuchReport = "There is no such report.";
    public const string ShowQueue = "Show the open reports";

    /// <summary>A report's status and what it is about, as words.</summary>
    public static string StatusLabel(string status) => status switch
    {
        Domain.Reports.Report.Open => "Open",
        Domain.Reports.Report.Dismissed => "Dismissed",
        Domain.Reports.Report.Removed => "Listing removed",
        Domain.Reports.Report.Suspended => "Participant suspended",
        _ => status
    };

    public const string Listing = "Listing";
    public const string Participant = "Participant";

    public static string Heading(bool listing, string name) => (listing ? Listing : Participant) + ": " + name;

    public const string ReportedAt = "Reported";
    public const string DecidedAt = "Decided";
    public const string Owner = "Owner";
    public const string OwnerAtReport = "Owner when it was reported";
    public const string Why = "What the report says";
    public const string Reporter = "Reported by";
    public const string OpenAboutListing = "Open reports about this listing";
    public const string OpenAboutParticipant = "Open reports about this participant";

    public const string Dismiss = "Dismiss";
    public const string RemoveListing = "Remove listing";

    public const string DismissTitle = "Dismiss this report?";
    public const string DismissBody = "Only this report is closed. Nothing changes for anyone, and nobody is told.";
    public const string DismissReport = "Dismiss report";
    public const string Dismissing = "Dismissing…";

    public const string SuspendTitle = "Suspend this participant?";
    public const string SuspendListingToo = "Every open report about this listing is settled too.";

    public const string RemoveTitle = "Remove this listing?";
    public const string RemoveBody =
        "It is removed for good, as when its owner removes it. Every open report about it is settled.";
    public const string RemoveEnds = "Negotiations that end:";
    public const string RemoveCancels = "Open offers that are cancelled:";
    public const string RemoveKeeps = "Deals that stay as they are:";
    public const string RemovalReasonLabel = "Reason for the removal";
    public const string Removing = "Removing…";

    /// <summary>T23 (A2): one photo of a listing, on the listing's own page.</summary>
    public const string RemovePhoto = "Remove photo";
    public const string RemovePhotoTitle = "Remove this photo?";
    public const string RemovePhotoBody =
        "It disappears from the listing at once, for good. The listing stays as it is, and its owner is not told.";

    public const string Cancel = "Cancel";

    /// <summary>What the page says once an action has loaded it anew.</summary>
    public const string Dismissed = "Report dismissed.";
    public const string Suspended = "Participant suspended.";
    public const string Removed = "Listing removed.";
    public const string PhotoRemoved = "Photo removed.";

    /// <summary>The removal's numbers were asked for again: the first ones no longer held.</summary>
    public const string ReviewAgain =
        "Something about this listing changed, or this took more than five minutes. Nothing was removed. Check the numbers again, then remove it.";

    /// <summary>The gate did not take the page's request: the page is too old to act from.</summary>
    public const string PageTooOld = "That didn't go through, and nothing was changed. Reload the page and try again.";

    /// <summary>No clear answer came back.</summary>
    public const string Unclear = "We couldn't confirm this. Reload the page to see whether it went through.";
}
