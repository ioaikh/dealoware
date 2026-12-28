namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T61 (E1.6, task document 2.6, 3.1): why a listing waits for the operator. A listing has at most
/// one open hold (a filtered unique index); a new doubt changes the open one, and only the
/// operator's release or the listing's removal ends it. An open hold stands on a Held listing, or on
/// a Paused one, which becomes Held at its owner's resume (the release before T61, which knows no
/// holds, can leave one on a listing in another status); while it is open no offer on the listing
/// can be accepted. T23 adds its own sources on the same rows.
/// <para>
/// Every write that opens, changes or ends a hold holds the listing's row first and moves the
/// listing's version, so whoever read the listing at a version read its hold with it.
/// </para>
/// </summary>
public sealed class ListingHold
{
    public const string TableName = "ListingHolds";

    /// <summary>The unique index on the listing for open holds.</summary>
    public const string OpenIndexName = "IX_ListingHolds_Open";

    /// <summary>The source of a hold made by the field check; also the reason of its event.</summary>
    public const string SourceFieldCheck = "field-check";

    /// <summary>What the owner is told of the field check's doubt, whatever the stored code: the check was not sure.</summary>
    public const string OwnerReasonNotSure = "not-sure";

    public const string EndedByOperator = "operator";

    /// <summary>The listing was removed, by its owner or by the operator.</summary>
    public const string EndedByRemoval = "removal";

    /// <summary>T23 (task document 3.2): the index on a listing's holds by their start, the ended ones too.</summary>
    public const string HistoryIndexName = "IX_ListingHolds_ArtifactId_HeldAt";

    /// <summary>T23 (E1.6, task document 3.2): the source of a doubt from the prohibited list.</summary>
    public const string SourceProhibitedList = "prohibited-list";

    /// <summary>T23 (E1.6, task document 3.2): the source of a doubt from a photo's check.</summary>
    public const string SourcePhotoCheck = "photo-check";

    /// <summary>T23 (task document 3.2): the length of <see cref="ReleasedTextHash"/>, a SHA-256 in hexadecimal.</summary>
    public const int ReleasedTextHashLength = 64;

    public const int MaxSourceLength = 20;
    public const int MaxFieldLength = 20;
    public const int MaxReasonLength = 40;
    public const int MaxEndedByLength = 20;

    public Guid Id { get; private set; }

    public Guid ArtifactId { get; private set; }

    /// <summary>Which check was in doubt last. T23: this, the field and the reason repeat the newest of <see cref="Findings"/>.</summary>
    public string Source { get; private set; } = string.Empty;

    /// <summary>The kind of field in doubt.</summary>
    public string Field { get; private set; } = string.Empty;

    /// <summary>The check's reason code (<see cref="FieldChecks.FieldCheckReasons"/>), for the operator.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Since when the listing waits.</summary>
    public DateTimeOffset HeldAt { get; private set; }

    /// <summary>The newest doubt, or the end.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary><see cref="EndedByOperator"/> or <see cref="EndedByRemoval"/>; null while open.</summary>
    public string? EndedBy { get; private set; }

    /// <summary>
    /// T23 (task document 3.2): every doubt of the hold, as JSON. Null on a row made before T23 or by
    /// the release before it: it is then read as the one doubt of <see cref="Source"/>,
    /// <see cref="Field"/> and <see cref="Reason"/> (<see cref="ReadFindings"/>).
    /// </summary>
    public string? Findings { get; private set; }

    /// <summary>
    /// T23 (task document 3.2, 3.7): the hash of the listing's checked text at the operator's
    /// release, so that an edit which leaves that text as it was is not held for the same words
    /// again (<see cref="ListingTextHash"/>).
    /// </summary>
    public string? ReleasedTextHash { get; private set; }

    private ListingHold() { }

    public static ListingHold Open(Guid artifactId, ListingHoldFindings findings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(findings);
        if (findings.Entries.Count == 0)
            throw new ArgumentException("A hold opens with a doubt.", nameof(findings));
        var hold = new ListingHold { Id = Guid.NewGuid(), ArtifactId = artifactId, HeldAt = now.ToUniversalTime() };
        hold.SetFindings(findings, told: true, now);
        return hold;
    }

    /// <summary>T23 (task document 3.2): every doubt of the hold, the newest first.</summary>
    public ListingHoldFindings ReadFindings() => Read().Findings;

    /// <summary>
    /// T23 (task document 3.9): whether the owner was sent this hold's <c>listing-held</c>, for a listing
    /// now in this status. Since T23 the opening sends it, whatever the status. A hold opened before T23
    /// on a Paused listing was not told until the listing became Held.
    /// </summary>
    public bool IsTold(ListingStatus status) => status == ListingStatus.Held || !Read().NotTold;

    /// <summary>
    /// T23 (task document 3.2): the doubts as they are now. The hold keeps its start.
    /// <see cref="Source"/>, <see cref="Field"/> and <see cref="Reason"/> become the newest one's, and
    /// stay as they were when none is left. <paramref name="told"/>: whether its owner knows of the hold.
    /// </summary>
    public void SetFindings(ListingHoldFindings findings, bool told, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(findings);
        if (findings.Entries.Count > 0)
        {
            var newest = findings.Entries[0];
            Source = newest.Source;
            Field = newest.Field;
            Reason = newest.Reason;
        }

        Findings = findings.Write(new ListingDoubt(Source, Field, Reason), notTold: !told);
        UpdatedAt = now.ToUniversalTime();
    }

    private (ListingHoldFindings Findings, bool NotTold) Read()
        => ListingHoldFindings.Read(Findings, new ListingDoubt(Source, Field, Reason));

    /// <summary>
    /// Ends the hold: true once, while it is open. T23: <paramref name="releasedText"/> is the hash of
    /// the listing's text that the operator released (<see cref="ReleasedTextHash"/>).
    /// </summary>
    public bool End(string endedBy, DateTimeOffset now, string? releasedText = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endedBy);
        if (EndedAt is not null)
            return false;
        EndedAt = UpdatedAt = now.ToUniversalTime();
        EndedBy = endedBy;
        ReleasedTextHash = releasedText;
        return true;
    }
}
