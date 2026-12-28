namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T61 (task document 2.6, 2.9): the holds of listings. A caller that decides by a hold inside a
/// transaction claims the listing's row first.
/// </summary>
public interface IListingHoldRepository
{
    /// <summary>The listing's open hold, tracked; null when it has none.</summary>
    Task<ListingHold?> GetOpenAsync(Guid artifactId, CancellationToken cancellationToken = default);

    /// <summary>The open holds of several listings, by listing, not tracked.</summary>
    Task<IReadOnlyDictionary<Guid, ListingHold>> GetOpenOfAsync(
        IReadOnlyList<Guid> artifactIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T23 (task document 3.7): the hold of this listing that the operator released last, not tracked;
    /// null when none was. A hold that ended with the listing's removal is not one.
    /// </summary>
    Task<ListingHold?> GetNewestReleasedAsync(Guid artifactId, CancellationToken cancellationToken = default);

    /// <summary>A new hold, written by the caller's save.</summary>
    void Add(ListingHold hold);

    /// <summary>
    /// The listing's removal ends its open hold, by one conditional update inside the removal's
    /// transaction. Returns the rows changed, 1 or 0.
    /// </summary>
    Task<int> EndAtRemovalAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default);
}
