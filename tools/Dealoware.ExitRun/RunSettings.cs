namespace Dealoware.ExitRun;

/// <summary>
/// The tool's waits and limits (task document 2.1, 2.4, 2.6). The defaults are the live run's;
/// the offline test (T19-01) makes the waits and polling intervals short.
/// </summary>
internal sealed record RunSettings
{
    /// <summary>The time limit of one request (2.1).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The longest <c>Retry-After</c> the tool waits for; a longer one fails the step (2.6).</summary>
    public TimeSpan MaxRetryWait { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>The wait after a 429 or 503 without <c>Retry-After</c> (2.6).</summary>
    public TimeSpan DefaultRetryWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many times one request is sent again at most (2.6).</summary>
    public int MostResends { get; init; } = 3;

    /// <summary>Step 6: the search is repeated this often ...</summary>
    public TimeSpan SearchEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>... for at most this long.</summary>
    public TimeSpan SearchFor { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>... and at most this many times per participant (2.6: within T18's 30 a minute).</summary>
    public int MostSearches { get; init; } = 15;

    /// <summary>How often the receiver is read while the tool waits for messages.</summary>
    public TimeSpan ReceiverEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Step 3: how long the tool waits for a challenge code at the receiver.</summary>
    public TimeSpan ChallengeWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Steps 10, 13 and 15: how long the tool waits for messages, from the last change (2.4).</summary>
    public TimeSpan MessageWait { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Step 17: the wait between the revokes and the last reads with each key (C21, E6.6).</summary>
    public TimeSpan RevokeWait { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>The tool's clock and its waits, replaced in the tests.</summary>
internal interface IRunClock
{
    DateTimeOffset UtcNow { get; }

    Task DelayAsync(TimeSpan wait, CancellationToken cancellationToken);
}

internal sealed class SystemRunClock : IRunClock
{
    public static readonly SystemRunClock Instance = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan wait, CancellationToken cancellationToken)
        => wait <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(wait, cancellationToken);
}
