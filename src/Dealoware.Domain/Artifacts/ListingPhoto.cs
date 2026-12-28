namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T23 (E1.5, task document 3.2, 3.3): one photo of a listing, from the slot on. The files are in
/// the photo store and never in the database; the row says what became of the photo. It belongs to
/// the listing: who may read, add or delete it is decided by the listing's present owner, never by
/// <see cref="RequestedBySub"/>. A delete marks the row (<see cref="DeletedAt"/>), and the sweep
/// removes the files and sets <see cref="SweptAt"/>. T23a adds the table, the slot, "uploaded" and
/// the delete; the routes, the worker and the sweep are T23d's.
/// <para>
/// <b>Every write of a row sets <see cref="UpdatedAt"/></b> and moves <see cref="Version"/>, a
/// conditional update in the database too: the restore test compares the rows that have not changed
/// since its cutoff, and knows them by that time alone.
/// </para>
/// </summary>
public sealed class ListingPhoto
{
    public const string TableName = "ListingPhotos";

    /// <summary>The database's check that the state is one of <see cref="ListingPhotoState.All"/>.</summary>
    public const string StateCheck = "CK_ListingPhotos_State";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string StateCheckSql = "\"State\" IN ('uploading', 'checking', 'shown', 'held', 'refused')";

    /// <summary>The most photos of a listing that count (<see cref="Counts"/>).</summary>
    public const int MaxPerListing = 10;

    /// <summary>How long a slot's upload address is good for.</summary>
    public static readonly TimeSpan SlotLifetime = TimeSpan.FromMinutes(10);

    public const int MaxRequestedByLength = 256;

    /// <summary>Random and fixed at the slot; the files' names hold it.</summary>
    public Guid Id { get; private set; }

    public Guid ArtifactId { get; private set; }

    /// <summary>Who asked for the slot: for the daily limit and for taking turns, and nothing else.</summary>
    public string RequestedBySub { get; private set; } = string.Empty;

    /// <summary>One of <see cref="ListingPhotoState.All"/>.</summary>
    public string State { get; private set; } = string.Empty;

    /// <summary>One of <see cref="ListingPhotoRefusals.All"/> on a refused photo; null otherwise.</summary>
    public string? RefusedReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The newest write of the row, whichever it was.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset UploadExpiresAt { get; private set; }

    /// <summary>When the client said that the file is there.</summary>
    public DateTimeOffset? UploadedAt { get; private set; }

    /// <summary>How often a worker took the photo; each attempt writes files of its own names.</summary>
    public int Attempts { get; private set; }

    /// <summary>The leases that ran out with nothing recorded.</summary>
    public int Lapses { get; private set; }

    /// <summary>When the photo may be taken next; null when nothing waits for the worker.</summary>
    public DateTimeOffset? NextTryAt { get; private set; }

    public DateTimeOffset? LeaseUntil { get; private set; }

    public DateTimeOffset? LastTakenAt { get; private set; }

    /// <summary>When the newest answer about the picture was recorded, by the worker or the operator.</summary>
    public DateTimeOffset? CheckedAt { get; private set; }

    /// <summary>The attempt whose files count: the ones people and the operator see.</summary>
    public int? FilesAttempt { get; private set; }

    /// <summary>The large picture's width in pixels.</summary>
    public int? Width { get; private set; }

    /// <summary>The large picture's height in pixels.</summary>
    public int? Height { get; private set; }

    /// <summary>The names and scores the image check gave, as JSON, for the operator alone.</summary>
    public string? Labels { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>When the files that no longer count were removed; null while some may be there.</summary>
    public DateTimeOffset? SweptAt { get; private set; }

    /// <summary>The engine's concurrency version.</summary>
    public uint Version { get; private set; }

    private ListingPhoto() { }

    /// <summary>A new slot: a random ID, in <see cref="ListingPhotoState.Uploading"/> for <see cref="SlotLifetime"/>.</summary>
    public static ListingPhoto Slot(Guid artifactId, string requestedBySub, DateTimeOffset now)
    {
        if (artifactId == Guid.Empty)
            throw new ArgumentException("A photo belongs to a listing.", nameof(artifactId));
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBySub);
        var at = now.ToUniversalTime();
        return new ListingPhoto
        {
            Id = Guid.NewGuid(),
            ArtifactId = artifactId,
            RequestedBySub = requestedBySub,
            State = ListingPhotoState.Uploading,
            CreatedAt = at,
            UpdatedAt = at,
            UploadExpiresAt = at + SlotLifetime
        };
    }

    /// <summary>
    /// The client says that the file is there: the photo waits for the worker from now on. False, and
    /// nothing changes, when the photo is not uploading, its slot is past its end or it is deleted.
    /// </summary>
    public bool Uploaded(DateTimeOffset now)
    {
        var at = now.ToUniversalTime();
        if (DeletedAt is not null || State != ListingPhotoState.Uploading || at >= UploadExpiresAt)
            return false;
        State = ListingPhotoState.Checking;
        UploadedAt = NextTryAt = at;
        Touch(at);
        return true;
    }

    /// <summary>
    /// Marks the photo deleted, from any state: true once. Nothing waits for the worker any more, and
    /// the sweep has to look at its files again.
    /// </summary>
    public bool Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
            return false;
        var at = now.ToUniversalTime();
        DeletedAt = at;
        NextTryAt = null;
        SweptAt = null;
        Touch(at);
        return true;
    }

    private void Touch(DateTimeOffset at)
    {
        Version++;
        UpdatedAt = at;
    }

    /// <summary>
    /// Whether the photo counts for <see cref="MaxPerListing"/>: not deleted, and checking, shown,
    /// held, or uploading and not past its slot's end.
    /// </summary>
    public bool Counts(DateTimeOffset now)
        => DeletedAt is null && State switch
        {
            ListingPhotoState.Uploading => now < UploadExpiresAt,
            ListingPhotoState.Refused => false,
            _ => true
        };
}

/// <summary>T23 (E1.5, task document 3.3): the states of a photo and the moves between them. A delete is no state: it marks the row, from any of them.</summary>
public static class ListingPhotoState
{
    /// <summary>The slot is given; the file is not there yet.</summary>
    public const string Uploading = "uploading";

    /// <summary>Waits for the worker's answer.</summary>
    public const string Checking = "checking";

    public const string Shown = "shown";

    /// <summary>Waits for the operator.</summary>
    public const string Held = "held";

    public const string Refused = "refused";

    public const int MaxLength = 12;

    public static readonly IReadOnlyList<string> All = [Uploading, Checking, Shown, Held, Refused];

    /// <summary>Whether a photo may go from one state to the other; refused is final.</summary>
    public static bool MayMove(string from, string to)
        => (from, to) switch
        {
            // "uploaded", while the slot is not past its end.
            (Uploading, Checking) => true,
            // The worker's answer.
            (Checking, Shown or Held or Refused) => true,
            // The worker's answer when an edit had a shown photo checked again.
            (Shown, Held or Refused) => true,
            // The operator's choice; and the sweep, when no hold is open on the listing any more.
            (Held, Shown or Refused or Checking) => true,
            _ => false
        };
}

/// <summary>T23 (E1.6, task document 3.6): why a photo was refused. The sentence for each comes with the photo routes (T23d).</summary>
public static class ListingPhotoRefusals
{
    public const int MaxLength = 40;

    public const string ContactDetails = "contact-details";
    public const string ProhibitedText = "prohibited-text";
    public const string TooMuchText = "too-much-text";
    public const string NotAllowed = "not-allowed";
    public const string NotAnImage = "not-an-image";
    public const string TooLarge = "too-large";
    public const string TooSmall = "too-small";
    public const string NotReceived = "not-received";
    public const string NotChecked = "not-checked";
    public const string ListingReserved = "listing-reserved";
    public const string RefusedByOperator = "refused-by-operator";

    public static readonly IReadOnlyList<string> All =
    [
        ContactDetails, ProhibitedText, TooMuchText, NotAllowed, NotAnImage, TooLarge, TooSmall,
        NotReceived, NotChecked, ListingReserved, RefusedByOperator
    ];
}
