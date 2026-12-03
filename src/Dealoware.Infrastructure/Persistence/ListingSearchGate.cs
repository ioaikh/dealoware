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
    /// At most 4 searches read PostgreSQL at once, per engine task. Each step of a search
    /// statement that holds rows in memory (a sort, a bitmap, a stored step of the two-step
    /// statement, a hash) may use up to <see cref="ListingSearchStore.SearchWorkMemMegabytes"/>
    /// (64 MB), hash steps included (<see cref="ListingSearchStore.SearchHashMemMultiplier"/>,
    /// 1), and the statement runs no parallel workers. The most such steps in one plan of the
    /// 1,440 measured was 7 (2 sorts, 1 bitmap, 2 stored steps, 2 hashes); the two-step
    /// statement can take a hash for each of the value and time filters in each step, 9 in
    /// all. So one search may take up to 9 × 64 MB = 576 MB, and 4 at once up to 2.25 GB
    /// (spec §10.2). The cap is the engine task's: with several tasks the database sees 4
    /// searches per task, up to 2.25 GB each. The server has 2 cores, so a fifth search at
    /// once would not be answered sooner. The pool allows 100 connections and search has no
    /// speed limit until T18; without the gate, 100 searches at once could ask for many times
    /// the server's memory.
    /// </summary>
    public const int MostAtOnce = 4;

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
