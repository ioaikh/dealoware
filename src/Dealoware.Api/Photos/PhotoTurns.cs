using System.Collections.Concurrent;

namespace Dealoware.Api.Photos;

/// <summary>
/// T23 (E1.5, task document 3.5): this copy of the engine writes one photo at a time, since its memory
/// is small, and never has a second one of the same person at work or waiting, so nobody takes the turn
/// from everybody. Whoever waits holds nothing but a place.
/// </summary>
public sealed class PhotoTurns
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _people = new(StringComparer.Ordinal);

    /// <summary>The turn, until it is disposed of; null when the person has one already, or when it did not come within <paramref name="wait"/>.</summary>
    public async Task<IDisposable?> TakeAsync(string sub, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (!_people.TryAdd(sub, 0))
            return null;
        var taken = false;
        try
        {
            taken = await _turn.WaitAsync(wait, cancellationToken);
            return taken ? new Turn(this, sub) : null;
        }
        finally
        {
            if (!taken)
                _people.TryRemove(sub, out _);
        }
    }

    private sealed class Turn(PhotoTurns turns, string sub) : IDisposable
    {
        private int _over;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _over, 1) != 0)
                return;
            turns._people.TryRemove(sub, out _);
            turns._turn.Release();
        }
    }
}
