namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T11g (spec §10.2): how many searches may read PostgreSQL at once, so that the memory the
/// search's own settings allow stays bounded when many searches come together. A search waits
/// for a place within its time limit; one that does not get a place in time is refused as any
/// search that reaches the limit is (422). On SQLite no search waits.
/// <para>
/// One gate for the engine: registered once (a singleton) and shared by every search store of
/// it. A store made without one uses <see cref="Default"/>.
/// </para>
/// </summary>
public sealed class ListingSearchGate
{
    /// <summary>
    /// At most 8 searches read PostgreSQL at once. Each statement of a search may hold a bitmap
    /// and a sort of up to <see cref="ListingSearchStore.SearchWorkMemMegabytes"/> (64 MB) each,
    /// or a hash step of up to twice that (PostgreSQL's <c>hash_mem_multiplier</c>, 2), and
    /// runs no parallel workers: about 128 MB a search at most, so 8 of them stay near 1 GB
    /// on a 4 GB database server, beside its 1 GB of shared buffers. The pool allows 100
    /// connections and search has no speed limit until T18; without the gate, 100 searches
    /// at once could ask for over 12 GB.
    /// </summary>
    public const int MostAtOnce = 8;

    /// <summary>The gate of a store made without one.</summary>
    public static ListingSearchGate Default { get; } = new();

    private readonly SemaphoreSlim _places;

    public ListingSearchGate()
        : this(MostAtOnce)
    {
    }

    public ListingSearchGate(int places)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(places, 1);
        Places = places;
        _places = new SemaphoreSlim(places, places);
    }

    /// <summary>How many searches may read at once.</summary>
    public int Places { get; }

    /// <summary>How many places are free now.</summary>
    public int Free => _places.CurrentCount;

    /// <summary>Waits for a place, or until <paramref name="cancellationToken"/> fires (the time limit or the caller).</summary>
    public Task EnterAsync(CancellationToken cancellationToken) => _places.WaitAsync(cancellationToken);

    /// <summary>Gives the place back.</summary>
    public void Leave() => _places.Release();
}
