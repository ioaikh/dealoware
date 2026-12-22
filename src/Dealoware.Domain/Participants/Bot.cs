namespace Dealoware.Domain.Participants;

/// <summary>
/// T20 (E6.3, S6, task document 2.5): a bot, a named record under a participant with a permanent
/// ID and one replaceable key. Only the Platform makes, re-keys and cancels bots (power 1). Its
/// scope is fixed for its life: <see cref="ScopeFull"/> acts as its owner everywhere except key
/// management and <c>/platform</c>; <see cref="ScopeAssistant"/> works only at the assistant
/// doorway. A cancelled bot cannot be re-keyed or revived.
/// FieldClass: BotName, BotScope - Platform writes; CoreOwner reads; every other caller denied.
/// </summary>
public sealed class Bot
{
    public const string TableName = "Bots";

    public const string ScopeFull = "full";

    public const string ScopeAssistant = "assistant";

    public const int NameMax = 100;

    public const int ScopeMax = 16;

    /// <summary>Question 8 (a): the most bots a participant holds that are not cancelled.</summary>
    public const int MostPerParticipant = 50;

    public Guid Id { get; private set; }

    public Guid ParticipantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Scope { get; private set; } = ScopeFull;

    /// <summary>The Platform's own reference for the bot, unique, so a retried create makes no second bot.</summary>
    public string PlatformRef { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Set by a key replace and by the cancel, with <see cref="Version"/>.</summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>Moved by every hold of the row (replace, cancel).</summary>
    public uint Version { get; private set; }

    public bool IsCancelled => CancelledAt is not null;

    private Bot() { }

    /// <summary>Whether a text is one of the two scopes.</summary>
    public static bool IsScope(string? scope) => scope is ScopeFull or ScopeAssistant;

    public static Bot Create(Guid participantId, string platformRef, string name, string scope, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platformRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsScope(scope))
            throw new ArgumentException("A bot's scope is full or assistant.", nameof(scope));
        return new Bot
        {
            Id = Guid.NewGuid(),
            ParticipantId = participantId,
            PlatformRef = platformRef,
            Name = name,
            Scope = scope,
            CreatedAt = now.ToUniversalTime()
        };
    }
}
