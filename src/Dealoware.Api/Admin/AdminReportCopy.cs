namespace Dealoware.Api.Admin;

/// <summary>
/// T24 (A3, task document 3.8): the sentences the reports queue's API answers with. None repeats a
/// value that was sent or that is stored. The reason's rules are the participant edit's
/// (<see cref="AdminEditCopy.ReasonRequired"/> and the two beside it).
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
}
