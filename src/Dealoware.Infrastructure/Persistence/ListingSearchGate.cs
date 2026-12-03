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
    // How many places: ListingSearchOptions.Places, an engine setting checked at start-up
    // (1 to 16, default 2). Each search may take up to ListingSearchOptions.MostStepsOfASearch
    // (9) allowances of the search's work_mem, hash steps included (hash_mem_multiplier 1),
    // and runs no parallel workers, so the searches of one engine task take at most
    // places × 9 × work_mem: 288 MB at the defaults, 1,152 MB at the proof's 4 places and
    // 32 MB. The cap is the engine task's: with several tasks the database sees the places
    // of each. The rule (spec §10.2): engine tasks x places × 9 × work_mem at most a quarter
    // of the database server's memory. The pool allows 100 connections and search has no
    // speed limit until T18; without the gate, 100 searches at once could ask for many times
    // the server's memory.

    /// <summary>The gate of a store made without one: <see cref="ListingSearchOptions.DefaultPlaces"/> places.</summary>
    public static ListingSearchGate Default { get; } = new();

    private readonly SemaphoreSlim _places;

    public ListingSearchGate()
        : this(ListingSearchOptions.DefaultPlaces)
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
