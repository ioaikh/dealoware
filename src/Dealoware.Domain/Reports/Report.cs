namespace Dealoware.Domain.Reports;

/// <summary>
/// T24 (E8.1, A3, ADM-4, task document 3.7, 3.8, 3.10): one report of a listing or of a participant,
/// which waits in the operator's queue until the operator decides it. The reported person is never
/// told who reported, nor that a report exists. At most one row per reporter and target is
/// <see cref="Open"/> (a unique index filtered on the status). No foreign key: the row stays as the
/// operator's record whatever later happens to the listing or to either person.
/// FieldClasses: ReportReason - the reporter writes, CoreOwner reads; ReportReporter - CoreOwner
/// reads; ReportStatus - CoreOwner R/W. Every other caller Deny.
/// </summary>
public sealed class Report
{
    public const string TableName = "Reports";

    // ---- What is reported ----

    public const string KindListing = "listing";
    public const string KindParticipant = "participant";

    /// <summary>The longest <see cref="SubjectKind"/> stored.</summary>
    public const int SubjectKindMax = 16;

    public const string SubjectKindCheck = "CK_Reports_SubjectKind";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string SubjectKindCheckSql = "\"SubjectKind\" IN ('listing', 'participant')";

    // ---- What became of it ----

    /// <summary>It waits for the operator.</summary>
    public const string Open = "open";

    /// <summary>The operator dismissed it.</summary>
    public const string Dismissed = "dismissed";

    /// <summary>The operator removed the reported listing.</summary>
    public const string Removed = "removed";

    /// <summary>The operator suspended the reported participant, or the reported listing's owner.</summary>
    public const string Suspended = "suspended";

    /// <summary>The longest <see cref="Status"/> stored.</summary>
    public const int StatusMax = 16;

    public const string StatusCheck = "CK_Reports_Status";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string StatusCheckSql = "\"Status\" IN ('open', 'dismissed', 'removed', 'suspended')";

    /// <summary>The longest <see cref="Reason"/> (the column's length).</summary>
    public const int ReasonMax = 1000;

    /// <summary>The longest sub, and the longest <see cref="SubjectId"/>, as <c>Participants.Sub</c>.</summary>
    public const int SubMax = 256;

    /// <summary>
    /// T24 (task document 3.7, settled point 11): the most open reports one person may have. It
    /// protects the queue; a constant, not a setting.
    /// </summary>
    public const int MostOpenPerReporter = 100;

    public Guid Id { get; private set; }

    /// <summary>The sub of the person who reported.</summary>
    public string ReporterSub { get; private set; } = string.Empty;

    /// <summary><see cref="KindListing"/> or <see cref="KindParticipant"/>.</summary>
    public string SubjectKind { get; private set; } = string.Empty;

    /// <summary>The listing's ID (<c>D</c> form), or the participant's sub.</summary>
    public string SubjectId { get; private set; } = string.Empty;

    /// <summary>The sub of the listing's owner when it was reported; null on a participant's report.</summary>
    public string? SubjectOwnerSub { get; private set; }

    /// <summary>
    /// The reporter's words. Always filled by a report; null only after an erasure (T52), so the
    /// text can go while the row stays.
    /// </summary>
    public string? Reason { get; private set; }

    /// <summary><see cref="Open"/>, <see cref="Dismissed"/>, <see cref="Removed"/> or <see cref="Suspended"/>.</summary>
    public string Status { get; private set; } = Open;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the operator decided it; null while open.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>The engine's concurrency version, as on <c>WaitingAccepts</c>.</summary>
    public uint Version { get; private set; }

    private Report() { }

    /// <summary>A report of a listing, with its owner now.</summary>
    public static Report OfListing(string reporterSub, Guid listingId, string ownerSub, string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSub);
        if (listingId == Guid.Empty)
            throw new ArgumentException("A listing's report names the listing.", nameof(listingId));
        return Create(reporterSub, KindListing, listingId.ToString("D"), ownerSub, reason, now);
    }

    /// <summary>A report of a participant.</summary>
    public static Report OfParticipant(string reporterSub, string participantSub, string reason, DateTimeOffset now)
        => Create(reporterSub, KindParticipant, participantSub, null, reason, now);

    private static Report Create(string reporterSub, string kind, string subjectId, string? ownerSub, string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reporterSub);
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > ReasonMax || StoredText.HasNul(reason) || reason.Trim().Length != reason.Length)
            throw new ArgumentException($"A report's reason is trimmed text of at most {ReasonMax} characters without U+0000.", nameof(reason));
        if (string.Equals(reporterSub, ownerSub ?? subjectId, StringComparison.Ordinal))
            throw new ArgumentException("A participant cannot report themselves or their own listing.", nameof(reporterSub));
        return new Report
        {
            Id = Guid.NewGuid(),
            ReporterSub = reporterSub,
            SubjectKind = kind,
            SubjectId = subjectId,
            SubjectOwnerSub = ownerSub,
            Reason = reason,
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>
    /// The operator's decision, once: <paramref name="outcome"/> is <see cref="Dismissed"/>,
    /// <see cref="Removed"/> or <see cref="Suspended"/>. False, with nothing changed, when the
    /// report is decided already.
    /// </summary>
    public bool Decide(string outcome, DateTimeOffset now)
    {
        if (outcome is not (Dismissed or Removed or Suspended))
            throw new ArgumentException("A report is dismissed, or settled by a removal or a suspension.", nameof(outcome));
        if (Status != Open)
            return false;
        Status = outcome;
        DecidedAt = now.ToUniversalTime();
        Version++;
        return true;
    }
}
