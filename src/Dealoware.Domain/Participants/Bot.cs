namespace Dealoware.Domain.Participants;

/// <summary>
/// T20 (E6.3, S6): a named bot under a participant. Its id never changes.
/// Cancelling it does not cancel the participant's other bots.
/// </summary>
public sealed class Bot
{
    public const string TableName = "Bots";

    public const int NameMax = 100;

    public Guid Id { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string Scope { get; private set; } = ApiKeyCredential.FullScope;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public bool IsCancelled => CancelledAt is not null;

    private Bot() { }

    public static Bot Create(string ownerSub, string name, string scope, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSub);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (scope is not (ApiKeyCredential.FullScope or ApiKeyCredential.AssistantScope))
            throw new ArgumentException("A bot's scope is full or assistant.", nameof(scope));
        return new Bot
        {
            Id = Guid.NewGuid(),
            OwnerSub = ownerSub,
            Name = name.Trim(),
            Scope = scope,
            CreatedAt = now.ToUniversalTime()
        };
    }

    public void Cancel(DateTimeOffset now)
    {
        if (CancelledAt is null)
            CancelledAt = now.ToUniversalTime();
    }
}
