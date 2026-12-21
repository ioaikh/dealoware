namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E4.2): a participant's challenges in the current one-hour window, across all of its
/// callback addresses, removed ones included, so adding and removing addresses gives no more
/// calls; and (re-check S2) its add attempts that reach the name lookup, in a one-hour window of
/// their own, refused ones included, so failed adds give no more lookups. One row per
/// participant, inserted by its first challenge or add; counted by a conditional update before
/// each call or lookup.
/// </summary>
public sealed class CallbackChallengeWindow
{
    public const string TableName = "CallbackChallengeWindows";

    public string OwnerSub { get; private set; } = string.Empty;

    public int Challenges { get; private set; }

    public DateTimeOffset WindowStart { get; private set; }

    /// <summary>Re-check S2: add attempts that reached the lookup in the add window.</summary>
    public int Adds { get; private set; }

    public DateTimeOffset AddWindowStart { get; private set; }

    private CallbackChallengeWindow() { }

    /// <summary>Empty windows; the conditional update that follows counts the first challenge or add.</summary>
    public static CallbackChallengeWindow Open(string ownerSub, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSub);
        var start = now.ToUniversalTime();
        return new CallbackChallengeWindow { OwnerSub = ownerSub, Challenges = 0, WindowStart = start, Adds = 0, AddWindowStart = start };
    }
}
