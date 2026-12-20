namespace Dealoware.Domain.Participants;

/// <summary>T20 (E6.1): one use of a Platform power. Append-only.</summary>
public sealed class PlatformAction
{
    public const string TableName = "PlatformActions";

    public Guid Id { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public string Subject { get; private set; } = string.Empty;

    public DateTimeOffset At { get; private set; }

    private PlatformAction() { }

    public static PlatformAction Record(string action, string subject, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            Action = action,
            Subject = subject,
            At = now.ToUniversalTime()
        };
}
