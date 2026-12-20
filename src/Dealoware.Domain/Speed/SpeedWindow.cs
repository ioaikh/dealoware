namespace Dealoware.Domain.Speed;

/// <summary>
/// T18 (E6.5, NFR-8): one counter that every copy of the engine shares.
/// One row per subject and kind. The window resets in place.
/// </summary>
public sealed class SpeedWindow
{
    public const string TableName = "SpeedWindows";

    public const string KeyKind = "key";

    public const string AddressKind = "address";

    public const string StartsKind = "starts";

    public const int SubjectMax = 64;

    public const int KindMax = 16;

    public Guid Id { get; private set; }

    public string Subject { get; private set; } = string.Empty;

    public string Kind { get; private set; } = string.Empty;

    public DateTimeOffset WindowStartedAt { get; private set; }

    public int Count { get; private set; }

    private SpeedWindow() { }

    public static SpeedWindow Open(string subject, string kind, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            Subject = subject,
            Kind = kind,
            WindowStartedAt = now.ToUniversalTime(),
            Count = 1
        };
}

/// <summary>Whether this call is inside the limit, and, when it is not, the seconds until it is.</summary>
public readonly record struct SpeedDecision(bool Allowed, int RetryAfterSeconds)
{
    public static SpeedDecision Allow() => new(true, 0);

    public static SpeedDecision Deny(DateTimeOffset now, DateTimeOffset windowStartedAt, TimeSpan window)
    {
        var seconds = (int)Math.Ceiling((windowStartedAt + window - now).TotalSeconds);
        return new(false, Math.Max(1, seconds));
    }
}
