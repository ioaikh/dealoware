namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E4.2): a participant's challenges in the current one-hour window, across all of its
/// callback addresses, removed ones included, so adding and removing addresses gives no more
/// calls. One row per participant, inserted by its first challenge; counted by a conditional
/// update before each call.
/// </summary>
public sealed class CallbackChallengeWindow
{
    public const string TableName = "CallbackChallengeWindows";

    public string OwnerSub { get; private set; } = string.Empty;

    public int Challenges { get; private set; }

    public DateTimeOffset WindowStart { get; private set; }

    private CallbackChallengeWindow() { }

    /// <summary>An empty window; the conditional update that follows counts the first challenge.</summary>
    public static CallbackChallengeWindow Open(string ownerSub, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSub);
        return new CallbackChallengeWindow { OwnerSub = ownerSub, Challenges = 0, WindowStart = now.ToUniversalTime() };
    }
}
