namespace Dealoware.Domain.Artifacts;

/// <summary>
/// Artifact aggregate root representing a negotiable item with D1-D5 properties.
/// Owner-scoped: only the owning participant can access their artifacts.
/// </summary>
public sealed class Artifact
{
    public Guid Id { get; private set; }
    
    /// <summary>
    /// The participant who owns this artifact.
    /// Mapped from the authenticated principal's OIDC sub claim.
    /// Format: "participant:{guid}" for self-registered participants.
    /// See: Dealoware.Domain.Participants.Participant.Sub
    /// </summary>
    public string OwnerParticipantId { get; private set; } = string.Empty;

    /// <summary>
    /// D1: Subject entities (1..n required)
    /// </summary>
    public IReadOnlyList<SubjectEntity> Entities => _entities;
    private List<SubjectEntity> _entities = new();

    /// <summary>
    /// D2: Intent (e.g., buy, sell, rent, exchange, provide, consume)
    /// </summary>
    public string Intent { get; private set; } = string.Empty;

    /// <summary>
    /// D3: Values (0..n, at most one per currency, case-insensitive)
    /// </summary>
    public IReadOnlyList<ArtifactValue> Values => _values;
    private List<ArtifactValue> _values = new();

    /// <summary>
    /// D4: Locations (0..n)
    /// </summary>
    public IReadOnlyList<string> Locations => _locations;
    private List<string> _locations = new();

    /// <summary>
    /// D5: Time periods (0..n)
    /// </summary>
    public IReadOnlyList<TimePeriod> TimePeriods => _timePeriods;
    private List<TimePeriod> _timePeriods = new();

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Last mutation time (UTC). Null until a later write sets it.
    /// Sort by updated falls back to CreatedAt when this is null.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>
    /// Soft-delete marker. When non-null, indicates the entity is soft-deleted.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>
    /// T24 (ADM-2, task document 3.8): why the operator removed this listing from a report, shown to
    /// its owner. Null on every listing that was not removed that way.
    /// FieldClass: ListingRemovalReason - CoreOwner R/W; the owner reads; every other caller Deny.
    /// </summary>
    public string? RemovalReason { get; private set; }

    /// <summary>T24: the longest <see cref="RemovalReason"/> (the column's length).</summary>
    public const int RemovalReasonMax = 500;

    /// <summary>
    /// Concurrency token for optimistic concurrency control. T10 (spec
    /// §11.2, R1): every write that changes the listing row moves it.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>
    /// T10 (spec §5.8): counts the owner's material edits (spec §5.4), and
    /// nothing else. Each new offer records the value it was made against.
    /// A pause, a resume, an edit of fields that are not material and the
    /// operator's correction in the admin console leave it as it is.
    /// </summary>
    public uint ContentVersion { get; private set; }

    /// <summary>
    /// T11 (spec §9.3): the mark, the listing version at which the three
    /// searchable texts (<see cref="SearchText"/>) were last made. The listing
    /// is in step when it equals <see cref="Version"/>; null or different, it
    /// is stale, and the refill pass makes the texts again (spec §9.4). A
    /// write that moves the version without making the texts moves the mark
    /// with it only when it was in step, so a stale listing never looks
    /// current.
    /// </summary>
    public uint? SearchTextVersion { get; private set; }

    /// <summary>
    /// T11 (spec §9.1): the three searchable texts, on the listing's own row.
    /// Not loaded by a read: null on a listing loaded without them. The create
    /// makes them; the owner's edit writes them through the row its repository
    /// attaches.
    /// </summary>
    public ArtifactSearchText? SearchText { get; private set; }

    /// <summary>
    /// T18 (task document §2.11): the UTF-8 bytes of the listing's text, as
    /// <see cref="ListingStoredSize"/> counts them; null until first written.
    /// </summary>
    public long? StoredBytes { get; private set; }

    /// <summary>T18 (task document §2.11): the listing's stored parts, as <see cref="ListingStoredSize"/> counts them.</summary>
    public int? StoredParts { get; private set; }

    /// <summary>
    /// T18 (task document §2.11): the listing version the two sizes were made for. Equal to
    /// <see cref="Version"/>, the sizes are current; null or different, they are stale, and the
    /// refill pass writes them again. A write that moves the version without changing the content
    /// moves this mark with it only when it was in step, as the search text's mark does.
    /// </summary>
    public uint? StoredSizeVersion { get; private set; }

    /// <summary>Whether the two sizes are those of the listing's current version.</summary>
    public bool SizesInStep => StoredSizeVersion == Version && StoredBytes is not null && StoredParts is not null;

    /// <summary>
    /// T10 (spec §4.1): the status kept in the Status column. Never
    /// <see cref="ListingStatus.Removed"/>: a removed listing keeps here the
    /// status it had. Read <see cref="Status"/> for the listing's status.
    /// </summary>
    public ListingStatus StoredStatus { get; private set; }

    /// <summary>
    /// T10 (spec §4.1): the listing's status. Removed while
    /// <see cref="DeletedAt"/> is set, otherwise the stored status.
    /// </summary>
    public ListingStatus Status => DeletedAt is null ? StoredStatus : ListingStatus.Removed;

    /// <summary>T10 (spec §3.2): single (the default) or repeatable.</summary>
    public ListingKind Kind { get; private set; }

    /// <summary>T10 (spec §3.3): one of <see cref="ListingCategories.All"/>.</summary>
    public string Category { get; private set; } = ListingCategories.Default;

    /// <summary>
    /// T10 (spec §3.4): the structured US location, apart from the free-text
    /// <see cref="Locations"/>. The state is one of <see cref="UsStates.Codes"/>,
    /// and is set whenever the city or the ZIP is; all three null is no location.
    /// </summary>
    public string? LocationState { get; private set; }

    /// <inheritdoc cref="LocationState"/>
    public string? LocationCity { get; private set; }

    /// <inheritdoc cref="LocationState"/>
    public string? LocationZip { get; private set; }

    /// <summary>T10 (spec §5.3): the statuses in which the owner may edit a listing.</summary>
    public static readonly IReadOnlyList<ListingStatus> EditableStatuses =
        [ListingStatus.Active, ListingStatus.Paused, ListingStatus.Held];

    /// <summary>
    /// T10 (spec §5.3): Active, Paused or Held. Reserved and Completed are
    /// not, and a removed listing is not found at all.
    /// </summary>
    public bool CanBeEdited => EditableStatuses.Contains(Status);

    public const int LocationStateLength = 2;
    public const int LocationCityMaxLength = 100;
    public const int LocationZipLength = 5;

    private Artifact() { }

    /// <summary>
    /// A new listing: Active (T10 spec §3.1). The kind, the category and the
    /// structured location are as the caller normalized and checked them
    /// (the create validator); left out, single, "other" and no location.
    /// </summary>
    public static Artifact Create(
        string ownerParticipantId,
        IEnumerable<SubjectEntity> entities,
        string intent,
        IEnumerable<ArtifactValue>? values = null,
        IEnumerable<string>? locations = null,
        IEnumerable<TimePeriod>? timePeriods = null,
        ListingKind kind = ListingKind.Single,
        string? category = null,
        string? locationState = null,
        string? locationCity = null,
        string? locationZip = null)
        => Create(
            ownerParticipantId,
            new ListingContent(entities, intent, values, locations, timePeriods, kind, category, locationState, locationCity, locationZip));

    /// <summary>
    /// A new listing with the content given: Active, version 0, content
    /// version 0 (T10 spec §3.1, §10 rule 6). The create and the owner's edit
    /// build their content the same way (spec §5.11).
    /// </summary>
    public static Artifact Create(string ownerParticipantId, ListingContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var artifact = new Artifact
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = ownerParticipantId,
            CreatedAt = DateTimeOffset.UtcNow,
            StoredStatus = ListingStatus.Active
        };

        artifact.SetContent(content);
        return artifact;
    }

    /// <summary>What replacing this listing's content with <paramref name="content"/> would change (spec §5.5).</summary>
    public ListingChange CompareContent(ListingContent content) => ListingContent.Compare(ListingContent.Of(this), content);

    /// <summary>
    /// T10 (spec §5.1, §5.6, §5.7): the owner's edit, a full replace of the
    /// content. The owner and the status are kept: a Held listing stays Held.
    /// The same content writes nothing (<see cref="ListingChange.None"/>).
    /// Any other change takes the new content rows, the next
    /// <see cref="Version"/> and the time of the change (spec §11.2, R1); a
    /// material change also the next <see cref="ContentVersion"/>. The caller
    /// checks <see cref="CanBeEdited"/> first, so that its refusal can name
    /// the status; a listing that cannot be edited is never changed here.
    /// </summary>
    public ListingChange ReplaceContent(ListingContent content, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!CanBeEdited)
            throw new InvalidOperationException($"A listing that is {Status} cannot be edited.");

        var change = CompareContent(content);
        if (change == ListingChange.None)
            return change;

        NextVersion();
        SetContent(content);
        UpdatedAt = now.ToUniversalTime();
        if (change == ListingChange.Material)
            ContentVersion++;
        return change;
    }

    private void SetContent(ListingContent content)
    {
        Intent = content.Intent;
        Kind = content.Kind;
        Category = content.Category;
        LocationState = content.LocationState;
        LocationCity = content.LocationCity;
        LocationZip = content.LocationZip;

        _entities.Clear();
        _entities.AddRange(content.Entities);
        _values.Clear();
        _values.AddRange(content.Values);
        _locations.Clear();
        _locations.AddRange(content.Locations);
        _timePeriods.Clear();
        _timePeriods.AddRange(content.TimePeriods);

        // T11 (spec §9.3): the three texts, made again, and the mark set to the version.
        SearchText ??= ArtifactSearchText.ForListing(Id);
        SearchText.Set(ListingSearchText.Build(content.Entities));
        SearchTextVersion = Version;

        // T18 (task document §2.11): the two sizes, with the version they were made for.
        var size = ListingStoredSize.Of(Intent, LocationCity, _entities, _values, _locations, _timePeriods);
        StoredBytes = size.Bytes;
        StoredParts = size.Parts;
        StoredSizeVersion = Version;
    }

    /// <summary>
    /// The next <see cref="Version"/>, the one step every write of the listing row
    /// takes (T10 spec §11.2, R1). The mark moves with it only when it was in step
    /// (T11 spec §9.3, rule 4): a write that does not make the three texts again
    /// may not turn a stale listing into one that looks current.
    /// </summary>
    private void NextVersion(bool contentChanged = false)
    {
        var inStep = SearchTextVersion == Version;
        // T18 (task document §2.11): the sizes' mark likewise, but never across a change of the
        // content that does not make the sizes again (the operator's edit of a name).
        var sizesInStep = StoredSizeVersion == Version && !contentChanged;
        Version++;
        if (inStep)
            SearchTextVersion = Version;
        if (sizesInStep)
            StoredSizeVersion = Version;
    }

    /// <summary>
    /// Admin edit path E5: hands the artifact to another participant, by Sub.
    /// The caller checks that the participant exists and is not soft-deleted.
    /// </summary>
    public void ReassignOwner(string ownerParticipantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerParticipantId);
        OwnerParticipantId = ownerParticipantId;
    }

    /// <summary>
    /// Records an admin edit: the next <see cref="Version"/> and the time of the edit (UTC).
    /// </summary>
    /// <param name="now">The time of the edit; now when left out.</param>
    /// <param name="contentChanged">
    /// T18: the edit changed an entity's name or description, so the stored sizes no longer hold
    /// and are left stale for the refill pass.
    /// </param>
    public void MarkEdited(DateTimeOffset? now = null, bool contentChanged = false)
    {
        NextVersion(contentChanged);
        UpdatedAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
    }

    /// <summary>
    /// Admin soft delete (Spec §11.1): sets <see cref="DeletedAt"/>, the next
    /// <see cref="Version"/> and the time of the change, and nothing else. Its
    /// subject entities, values and properties are kept as they are. False,
    /// with nothing changed, when the artifact is already soft-deleted.
    /// </summary>
    public bool SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
            return false;

        var at = now.ToUniversalTime();
        DeletedAt = at;
        NextVersion();
        UpdatedAt = at;
        return true;
    }

    /// <summary>
    /// T10 (spec §6.1): the owner's pause, only from Active. True when the
    /// listing is now Paused, with the next <see cref="Version"/> and the
    /// time of the change; false, with nothing changed, from any other
    /// status. The content version stays as it is (spec §6.6).
    /// </summary>
    public bool Pause(DateTimeOffset now)
        => Status == ListingStatus.Active && MoveTo(ListingStatus.Paused, now);

    /// <summary>
    /// T10 (spec §6.2): the owner's resume, only from Paused, and always back
    /// to Active. The move table also lets Held and Reserved go back to
    /// Active, but those are the operator's release (T61) and the owner's
    /// reopen (T13), not a resume. False, with nothing changed, from any
    /// status but Paused.
    /// </summary>
    public bool Resume(DateTimeOffset now)
        => Status == ListingStatus.Paused && MoveTo(ListingStatus.Active, now);

    /// <summary>
    /// T10 (spec §6.3): the owner's removal, from any status: the move to
    /// Removed, which is the soft delete (<see cref="SoftDelete"/>). The
    /// Status column keeps the status the listing had. False, with nothing
    /// changed, when it is already removed. Its negotiations and offers are
    /// the caller's: the removal ends them in the same transaction.
    /// </summary>
    public bool MarkRemoved(DateTimeOffset now) => MoveTo(ListingStatus.Removed, now);

    /// <summary>
    /// T24 (ADM-2, task document 3.8): the operator removes the listing from a report, with the
    /// reason its owner reads (<see cref="RemovalReason"/>): as <see cref="MarkRemoved"/>, and the
    /// reason with it. False, with nothing changed, when it is removed already.
    /// </summary>
    public bool MarkRemovedByOperator(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > RemovalReasonMax || StoredText.HasNul(reason) || reason.Trim().Length != reason.Length)
            throw new ArgumentException($"A removal's reason is trimmed text of at most {RemovalReasonMax} characters without U+0000.", nameof(reason));
        if (!MarkRemoved(now))
            return false;
        RemovalReason = reason;
        return true;
    }

    /// <summary>
    /// T13 (spec §4.3, step 5.2): a single-item accept reserves the listing, from Active or
    /// from Paused (decision 92). False, with nothing changed, from any other status.
    /// </summary>
    public bool Reserve(DateTimeOffset now)
        => Status is (ListingStatus.Active or ListingStatus.Paused) && MoveTo(ListingStatus.Reserved, now);

    /// <summary>T13 (spec §7.2): the owner completes a Reserved listing (<c>POST /artifacts/{id}/complete</c>).</summary>
    public bool Complete(DateTimeOffset now)
        => Status == ListingStatus.Reserved && MoveTo(ListingStatus.Completed, now);

    /// <summary>
    /// T13 (spec §7.3): the owner reopens a Reserved listing, back to Active
    /// (<c>POST /artifacts/{id}/reopen</c>). Not the operator's release of a Held listing (T61), which is the same move
    /// from another status.
    /// </summary>
    public bool Reopen(DateTimeOffset now)
        => Status == ListingStatus.Reserved && MoveTo(ListingStatus.Active, now);

    /// <summary>
    /// T61 (E1.6, task document 2.6): a check is in doubt about an Active listing: it becomes Held.
    /// False, with nothing changed, from any other status: a Paused listing keeps its owner's
    /// pause, with an open <see cref="ListingHold"/> beside it.
    /// </summary>
    public bool Hold(DateTimeOffset now)
        => Status == ListingStatus.Active && MoveTo(ListingStatus.Held, now);

    /// <summary>
    /// T61 (E1.6, task document 2.6): the operator's release. A Held listing becomes Active, and the
    /// answer is true. A listing in another status, whose open hold the caller ends, keeps its
    /// status, and the answer is false. Both take the next <see cref="Version"/> and the time, so
    /// that a write prepared before the release does not go through after it.
    /// </summary>
    public bool Release(DateTimeOffset now)
    {
        if (Status == ListingStatus.Removed)
            throw new InvalidOperationException("A removed listing has no hold to release.");
        if (Status == ListingStatus.Held)
            return MoveTo(ListingStatus.Active, now);

        NextVersion();
        UpdatedAt = now.ToUniversalTime();
        return false;
    }

    /// <summary>
    /// T10 (spec §4.2): the one way a listing's status changes; the owner's
    /// pause, resume and removal (T10c), and later T13's and T23's moves, go
    /// through it. False, with nothing changed, when <see cref="ListingMoves"/>
    /// does not allow the move. Otherwise the listing takes the new status, the
    /// next <see cref="Version"/> and the time of the change (spec §11.2, R1).
    /// A move to Removed is the soft delete: the Status column keeps the
    /// status the listing had.
    /// </summary>
    internal bool MoveTo(ListingStatus to, DateTimeOffset now)
    {
        if (!ListingMoves.IsAllowed(Status, to))
            return false;

        if (to == ListingStatus.Removed)
            return SoftDelete(now);

        StoredStatus = to;
        NextVersion();
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}
