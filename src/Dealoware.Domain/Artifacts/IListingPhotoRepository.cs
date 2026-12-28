namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T23 (E1.5, task document 3.3 to 3.5): the rows of listings' photos. Every change is one conditional
/// statement that names what it needs the row to be, moves its version and sets its time, so a photo
/// shown, deleted and swept at the same moment is always one of the three. "The owner's" means the
/// listing's present owner, and never a removed listing.
/// </summary>
public interface IListingPhotoRepository
{
    /// <summary>The status of the owner's listing, or null: another person's, removed, or none.</summary>
    Task<ListingStatus?> GetStatusForOwnerAsync(Guid artifactId, string ownerSub, CancellationToken cancellationToken = default);

    /// <summary>Whether a search would show the listing to the caller: the search's own rule, never the caller's own.</summary>
    Task<bool> IsShownInSearchToAsync(Guid artifactId, string callerSub, CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds the owner's listing to the end of the transaction while it is open to edits: 1, or 0 and
    /// nothing held. It changes no value, so neither of the listing's versions moves.
    /// </summary>
    Task<int> ClaimListingAsync(Guid artifactId, string ownerSub, CancellationToken cancellationToken = default);

    /// <summary>The photos of a listing that count for its limit (<see cref="ListingPhoto.Counts"/>).</summary>
    Task<int> CountForListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>The slots a person asked for after <paramref name="since"/>, deleted photos included.</summary>
    Task<int> CountSlotsSinceAsync(string requestedBySub, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>When the slot after the <paramref name="skip"/> oldest of those was given; null when there is none.</summary>
    Task<DateTimeOffset?> SlotTimeSinceAsync(string requestedBySub, DateTimeOffset since, int skip, CancellationToken cancellationToken = default);

    Task AddAsync(ListingPhoto photo, CancellationToken cancellationToken = default);

    /// <summary>The photo as it is stored now, deleted or not; null when the listing has none with this ID.</summary>
    Task<ListingPhoto?> GetAsync(Guid artifactId, Guid photoId, CancellationToken cancellationToken = default);

    /// <summary>The shown photos of these listings, each listing's in the order of their slots.</summary>
    Task<IReadOnlyList<ListingPhoto>> GetShownAsync(IReadOnlyCollection<Guid> artifactIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows the photo with its large picture's size: only while it is neither shown nor deleted, and
    /// its listing is the owner's and open to edits. False when it changed nothing.
    /// </summary>
    Task<bool> ShowAsync(Guid artifactId, Guid photoId, string ownerSub, int width, int height, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Marks a photo whose file was refused deleted: never one that is shown.</summary>
    Task<bool> RefuseAsync(Guid photoId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Marks a photo of the owner's listing deleted, in every status the listing can have.</summary>
    Task<bool> DeleteForOwnerAsync(Guid artifactId, Guid photoId, string ownerSub, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// The oldest photos whose files are to be removed: deleted, or their listing removed, longer than
    /// <see cref="ListingPhoto.SweepAfterDelete"/> ago, or a slot older than
    /// <see cref="ListingPhoto.SweepAfterSlot"/> that was never shown.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetDueForSweepAsync(DateTimeOffset now, int most, CancellationToken cancellationToken = default);

    /// <summary>Records that a photo's files are gone, and marks it deleted if it was not.</summary>
    Task<bool> SweepAsync(Guid photoId, DateTimeOffset now, CancellationToken cancellationToken = default);
}
