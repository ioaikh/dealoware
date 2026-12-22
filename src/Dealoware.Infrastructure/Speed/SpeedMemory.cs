namespace Dealoware.Infrastructure.Speed;

/// <summary>A counter a request asks for, with its limit.</summary>
public sealed record SpeedAsk(SpeedTake Take, int Limit, string LimitName);

/// <summary>
/// T18 (task document §2.4, review B1): what one copy remembers of its counters, so a flood stops
/// at the copy. For each subject and kind in the current window: the copy's own count of requests
/// it sent on to the database, and, once the database returned a count over the limit, that the
/// subject is over until that window's end. A request whose subject is over, or whose copy's own
/// count already passed the limit, is refused here, with no database statement. The database's
/// count is never lower than one copy's own, so this refuses nothing the database would pass
/// (except across a window's edge, where the copy's clock and the database's differ by their
/// skew). At most <see cref="Capacity"/> subjects. When it is full, the ended windows are
/// dropped first, then entries that are not over (review fix N1), so a flood of new subjects can
/// never push out the subjects already known to be over; past that a new subject is counted by the
/// database only. A window's entries are dropped once it ends, and an entry whose window has ended
/// by the database's clock refuses nothing (review fix N3).
/// </summary>
public sealed class SpeedMemory
{
    public const int DefaultCapacity = 100_000;

    private readonly object _gate = new();
    private readonly Dictionary<(string Kind, string Subject), Entry> _entries = new();
    private readonly TimeProvider _clock;
    private DateTimeOffset _nextSweep = DateTimeOffset.MinValue;

    public SpeedMemory(TimeProvider clock, int capacity = DefaultCapacity)
    {
        _clock = clock;
        Capacity = capacity;
    }

    public int Capacity { get; }

    /// <summary>Subjects held now (tests).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    private sealed class Entry
    {
        public long WindowNumber;
        public int WindowSeconds;
        public int SentOn;
        public DateTimeOffset? OverUntil;
        public DateTimeOffset? WindowEndsAt;
    }

    /// <summary>
    /// Whether any of the counters asked for is refused from memory; if so, the seconds to wait.
    /// Nothing is reserved.
    /// </summary>
    public int? Refuses(IReadOnlyList<SpeedAsk> asks)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
            return RefusesLocked(asks, now);
    }

    /// <summary>
    /// The same check; when nothing refuses, each counter's own count is raised by one, as the
    /// request goes on to the database.
    /// </summary>
    public int? RefusesOrSendsOn(IReadOnlyList<SpeedAsk> asks)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            if (RefusesLocked(asks, now) is { } wait)
                return wait;

            foreach (var ask in asks)
            {
                var entry = EntryFor(ask.Take, now, create: true);
                if (entry is not null)
                    entry.SentOn++;
            }

            return null;
        }
    }

    /// <summary>
    /// No counter connection was obtained (review fix; re-check: only then): the requests counted
    /// on by <see cref="RefusesOrSendsOn"/> never reached the database, so the copy's own counts are
    /// lowered again and cannot refuse a request the database would pass.
    /// </summary>
    public void Unsend(IReadOnlyList<SpeedAsk> asks)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            foreach (var ask in asks)
            {
                if (EntryFor(ask.Take, now, create: false) is { SentOn: > 0 } entry)
                    entry.SentOn--;
            }
        }
    }

    /// <summary>What the database returned: the window's end, and whether the subject is over.</summary>
    public void Record(IReadOnlyList<SpeedAsk> asks, IReadOnlyList<SpeedCount> counts)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            foreach (var count in counts)
            {
                var ask = asks.FirstOrDefault(a => a.Take.Kind == count.Kind && a.Take.Subject == count.Subject);
                if (ask is null)
                    continue;
                var entry = EntryFor(ask.Take, now, create: true);
                if (entry is null)
                    continue;
                // The window's end in the copy's clock: now plus what the database said is left,
                // never more than one window (as SpeedCount.SecondsLeft, review fix N2: the
                // statement's now() can be from before a lock wait).
                var left = count.WindowEndsAt - count.DatabaseNow;
                var window = TimeSpan.FromSeconds(Math.Max(1, count.WindowSeconds));
                var endsAt = now + (left > window ? window : left);
                entry.WindowEndsAt = endsAt;
                if (count.Count > ask.Limit)
                    entry.OverUntil = endsAt;
            }
        }
    }

    private int? RefusesLocked(IReadOnlyList<SpeedAsk> asks, DateTimeOffset now)
    {
        int? wait = null;
        foreach (var ask in asks)
        {
            var entry = EntryFor(ask.Take, now, create: false);
            if (entry is null)
                continue;
            DateTimeOffset? until = null;
            if (entry.OverUntil is { } over && over > now)
                until = over;
            // The limit plus one go on to the database: the one over it marks the subject over
            // there (and is the one logged); any more would be refused by the database too.
            else if (entry.SentOn > ask.Limit)
                until = entry.WindowEndsAt ?? WindowEnd(entry.WindowNumber, entry.WindowSeconds);

            if (until is { } u && u > now)
            {
                var seconds = Math.Max(1, (int)Math.Ceiling((u - now).TotalSeconds));
                wait = Math.Max(wait ?? 0, seconds);
            }
        }

        return wait;
    }

    private Entry? EntryFor(SpeedTake take, DateTimeOffset now, bool create)
    {
        var window = now.ToUnixTimeSeconds() / take.WindowSeconds;
        var key = (take.Kind, take.Subject);
        if (_entries.TryGetValue(key, out var entry))
        {
            // The window has ended by the database's clock (the copy's may be a little behind):
            // it is a new window, as below.
            var ended = entry.WindowEndsAt is { } endsAt && endsAt <= now;
            if (!ended && entry.WindowNumber == window && entry.WindowSeconds == take.WindowSeconds)
                return entry;
            // A later window (or the window's length changed): what was remembered no longer holds,
            // unless the database said the subject is over until a time still to come (the copy's
            // clock can turn the window a little before the database's).
            if (entry.OverUntil is { } over && over > now && entry.WindowSeconds == take.WindowSeconds)
                return entry;
            if (!create)
                return null;
            entry.WindowNumber = window;
            entry.WindowSeconds = take.WindowSeconds;
            entry.SentOn = 0;
            entry.OverUntil = null;
            entry.WindowEndsAt = null;
            return entry;
        }

        if (!create)
            return null;
        if (_entries.Count >= Capacity && !MakeRoom(now))
            return null;
        entry = new Entry { WindowNumber = window, WindowSeconds = take.WindowSeconds };
        _entries[key] = entry;
        return entry;
    }

    private static DateTimeOffset WindowEnd(long windowNumber, int windowSeconds)
        => DateTimeOffset.FromUnixTimeSeconds((windowNumber + 1) * windowSeconds);

    private void Sweep(DateTimeOffset now)
    {
        if (now < _nextSweep)
            return;
        _nextSweep = now.AddSeconds(10);
        RemoveEnded(now);
    }

    private static bool IsOver(Entry entry, DateTimeOffset now) => entry.OverUntil is { } over && over > now;

    private void RemoveEnded(DateTimeOffset now)
    {
        var ended = _entries
            .Where(kv => (WindowEnd(kv.Value.WindowNumber, kv.Value.WindowSeconds) <= now
                          || kv.Value.WindowEndsAt is { } endsAt && endsAt <= now)
                         && !IsOver(kv.Value, now))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in ended)
            _entries.Remove(key);
    }

    /// <summary>
    /// The memory is full (review fix N1): the ended windows go first; if that frees nothing, a
    /// tenth of the entries that are not over go, so the subjects known to be over stay. False
    /// when every entry is over.
    /// </summary>
    private bool MakeRoom(DateTimeOffset now)
    {
        RemoveEnded(now);
        if (_entries.Count < Capacity)
            return true;
        var notOver = _entries.Where(kv => !IsOver(kv.Value, now)).Select(kv => kv.Key)
            .Take(Math.Max(1, Capacity / 10)).ToList();
        foreach (var key in notOver)
            _entries.Remove(key);
        return _entries.Count < Capacity;
    }
}
