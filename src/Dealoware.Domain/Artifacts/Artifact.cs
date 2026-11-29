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
    /// Concurrency token for optimistic concurrency control.
    /// </summary>
    public uint Version { get; private set; }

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
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a listing kind.");
        if (category is not null && !ListingCategories.All.Contains(category))
            throw new ArgumentException("Not a listing category key.", nameof(category));
        if (locationState is not null && !UsStates.Codes.Contains(locationState))
            throw new ArgumentException("Not a state code.", nameof(locationState));
        if (locationState is null && (locationCity is not null || locationZip is not null))
            throw new ArgumentException("A city or a ZIP needs a state.", nameof(locationState));

        var artifact = new Artifact
        {
            Id = Guid.NewGuid(),
            OwnerParticipantId = ownerParticipantId,
            Intent = intent,
            CreatedAt = DateTimeOffset.UtcNow,
            StoredStatus = ListingStatus.Active,
            Kind = kind,
            Category = category ?? ListingCategories.Default,
            LocationState = locationState,
            LocationCity = locationCity,
            LocationZip = locationZip
        };

        artifact._entities.AddRange(entities);
        
        if (values is not null)
            artifact._values.AddRange(values);
        
        if (locations is not null)
            artifact._locations.AddRange(locations);
        
        if (timePeriods is not null)
            artifact._timePeriods.AddRange(timePeriods);

        return artifact;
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
    public void MarkEdited(DateTimeOffset? now = null)
    {
        Version++;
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
        Version++;
        UpdatedAt = at;
        return true;
    }

    /// <summary>
    /// T10 (spec §4.2): the one way a listing's status changes; the owner's
    /// pause and resume (T10c), and later T13's and T23's moves, go through
    /// it. False, with nothing changed, when <see cref="ListingMoves"/> does
    /// not allow the move. Otherwise the listing takes the new status, the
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
        Version++;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}
