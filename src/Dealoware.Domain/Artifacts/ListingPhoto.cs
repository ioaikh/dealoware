namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T23 (E1.5, task document 3.2, 3.3): one photo of a listing, from the slot on. The files are in
/// the photo store and never in the database. A photo is uploading (<see cref="ShownAt"/> is empty),
/// shown, or deleted (<see cref="DeletedAt"/>); nothing looks at what it shows. It belongs to the
/// listing: who may read, add or delete it is decided by the listing's present owner, never by
/// <see cref="RequestedBySub"/>. A delete marks the row, and the clean-up removes the files and sets
/// <see cref="SweptAt"/>. T23a adds the table and the row's own rules; the routes and the clean-up
/// are T23d's.
/// <para>
/// <b>Every write of a row sets <see cref="UpdatedAt"/></b> and moves <see cref="Version"/>, a
/// conditional update in the database too: the restore test compares the rows that have not changed
/// since its cutoff, and knows them by that time alone.
/// </para>
/// </summary>
public sealed class ListingPhoto
{
    public const string TableName = "ListingPhotos";

    /// <summary>The most photos of a listing that count (<see cref="Counts"/>).</summary>
    public const int MaxPerListing = 10;

    /// <summary>How long a slot's upload address is good for.</summary>
    public static readonly TimeSpan UploadAddressLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long a slot keeps its place and takes "uploaded": longer than its address, so that a client can ask again.</summary>
    public static readonly TimeSpan SlotLifetime = TimeSpan.FromMinutes(20);

    /// <summary>
    /// How long a slot that was never shown counts for <see cref="MaxPerListing"/>: a minute longer
    /// than it takes "uploaded", since one that is started in its last second is written after it.
    /// </summary>
    public static readonly TimeSpan SlotCounts = SlotLifetime + TimeSpan.FromMinutes(1);

    /// <summary>A photo that was deleted, or whose listing was removed, this long ago has its files removed.</summary>
    public static readonly TimeSpan SweepAfterDelete = TimeSpan.FromMinutes(10);

    /// <summary>A slot this old that was never shown has its files removed.</summary>
    public static readonly TimeSpan SweepAfterSlot = TimeSpan.FromHours(1);

    public const int MaxRequestedByLength = 256;

    /// <summary>Random and fixed at the slot; the files' names hold it.</summary>
    public Guid Id { get; private set; }

    public Guid ArtifactId { get; private set; }

    /// <summary>Who asked for the slot: for the daily limit, and nothing else.</summary>
    public string RequestedBySub { get; private set; } = string.Empty;

    /// <summary>When the slot was given; a listing's photos stand in this order.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the pictures were stored and the photo shown; null while it is uploading.</summary>
    public DateTimeOffset? ShownAt { get; private set; }

    /// <summary>The large picture's width in pixels, from <see cref="ShownAt"/> on.</summary>
    public int? Width { get; private set; }

    /// <summary>The large picture's height in pixels, from <see cref="ShownAt"/> on.</summary>
    public int? Height { get; private set; }

    /// <summary>The newest write of the row, whichever it was.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>When the photo's files were removed; null while some may be there.</summary>
    public DateTimeOffset? SweptAt { get; private set; }

    /// <summary>The engine's concurrency version.</summary>
    public uint Version { get; private set; }

    private ListingPhoto() { }

    /// <summary>A new slot: a random ID, uploading for <see cref="SlotLifetime"/>.</summary>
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
            CreatedAt = at,
            UpdatedAt = at
        };
    }

    /// <summary>Whether the slot still waits for its file: not deleted, not shown, and younger than <see cref="SlotLifetime"/>.</summary>
    public bool IsOpen(DateTimeOffset now) => DeletedAt is null && ShownAt is null && now < CreatedAt + SlotLifetime;

    /// <summary>Whether the photo counts for <see cref="MaxPerListing"/>: not deleted, and shown or a slot younger than <see cref="SlotCounts"/>.</summary>
    public bool Counts(DateTimeOffset now) => DeletedAt is null && (ShownAt is not null || now < CreatedAt + SlotCounts);

    /// <summary>
    /// The two pictures are stored: the photo is shown from now on, with the large one's size. True
    /// once; false, and nothing changes, when it is shown already or deleted. The slot's age is asked
    /// before the picture is written (<see cref="IsOpen"/>), not here.
    /// </summary>
    public bool Show(int width, int height, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (DeletedAt is not null || ShownAt is not null)
            return false;
        ShownAt = now.ToUniversalTime();
        Width = width;
        Height = height;
        Touch(now);
        return true;
    }

    /// <summary>Marks the photo deleted, uploading or shown: true once.</summary>
    public bool Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
            return false;
        DeletedAt = now.ToUniversalTime();
        Touch(now);
        return true;
    }

    /// <summary>The photo's files are gone: never shown again, so deleted too if it was not. True once.</summary>
    public bool Sweep(DateTimeOffset now)
    {
        if (SweptAt is not null)
            return false;
        SweptAt = now.ToUniversalTime();
        DeletedAt ??= SweptAt;
        Touch(now);
        return true;
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }
}
