using Dealoware.Domain.Doorway;

namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.1, KNO-13, task document 2.2, 3.6): one change of a knowledge file: the body after it,
/// the file's version after it, what made it and who acted. The latest <see cref="Kept"/> of a file
/// are kept; the oldest goes in the transaction of the change that passes them. Never changed.
/// </summary>
public sealed class KnowledgeRevision
{
    public const string TableName = "KnowledgeRevisions";

    /// <summary>The revisions kept per file, the newest first.</summary>
    public const int Kept = 100;

    /// <summary>The owner wrote the body.</summary>
    public const string SourceOwner = "owner";

    /// <summary>The owner approved a waiting suggestion.</summary>
    public const string SourceSuggestion = "suggestion";

    /// <summary>An assistant's private addition made at once, while "private additions wait" is off.</summary>
    public const string SourceAssistant = "assistant";

    /// <summary>The longest <see cref="Source"/> stored.</summary>
    public const int SourceMax = 12;

    /// <summary>The longest <see cref="Via"/> stored.</summary>
    public const int ViaMax = WaitingAccept.DecidedViaMax;

    public Guid Id { get; private set; }

    /// <summary>The file; no foreign key.</summary>
    public Guid FileId { get; private set; }

    /// <summary>The file's version after the change; unique in its file.</summary>
    public uint Version { get; private set; }

    /// <summary>The body after the change.</summary>
    public string Body { get; private set; } = string.Empty;

    /// <summary><see cref="SourceOwner"/>, <see cref="SourceSuggestion"/> or <see cref="SourceAssistant"/>.</summary>
    public string Source { get; private set; } = string.Empty;

    /// <summary>
    /// How the owner acted: <see cref="WaitingAccept.ViaParticipant"/>, <see cref="WaitingAccept.ViaFull"/>
    /// or <see cref="WaitingAccept.ViaPass"/>; null for an assistant's addition made at once.
    /// </summary>
    public string? Via { get; private set; }

    /// <summary>The bot that suggested the lines, or the full bot whose key the owner wrote with; otherwise null.</summary>
    public Guid? BotId { get; private set; }

    /// <summary>The suggestion the change came from; null for the owner's own writing.</summary>
    public Guid? SuggestionId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private KnowledgeRevision() { }

    /// <summary>The owner's own writing, by <paramref name="via"/>; a full bot key names its bot.</summary>
    public static KnowledgeRevision ByOwner(Guid fileId, uint version, string body, string via, Guid? fullBotId, DateTimeOffset now)
    {
        CheckVia(via);
        if ((via == WaitingAccept.ViaFull) != fullBotId.HasValue)
            throw new ArgumentException("A write with a full bot key names its bot, and no other write does.", nameof(fullBotId));
        return Make(fileId, version, body, SourceOwner, via, fullBotId, suggestionId: null, now);
    }

    /// <summary>A suggestion of <paramref name="botId"/> that the owner approved, by <paramref name="via"/>.</summary>
    public static KnowledgeRevision FromSuggestion(Guid fileId, uint version, string body, string via, Guid botId, Guid suggestionId, DateTimeOffset now)
    {
        CheckVia(via);
        return Make(fileId, version, body, SourceSuggestion, via, botId, suggestionId, now);
    }

    /// <summary>A private addition of the assistant <paramref name="botId"/> made at once.</summary>
    public static KnowledgeRevision ByAssistant(Guid fileId, uint version, string body, Guid botId, Guid suggestionId, DateTimeOffset now)
        => Make(fileId, version, body, SourceAssistant, via: null, botId, suggestionId, now);

    private static void CheckVia(string via)
    {
        if (via is not (WaitingAccept.ViaParticipant or WaitingAccept.ViaFull or WaitingAccept.ViaPass))
            throw new ArgumentException("The owner acts with a participant key, a full bot key or the pass.", nameof(via));
    }

    private static KnowledgeRevision Make(
        Guid fileId, uint version, string body, string source, string? via, Guid? botId, Guid? suggestionId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (version == 0)
            throw new ArgumentOutOfRangeException(nameof(version), "A file never written has no revision.");
        return new KnowledgeRevision
        {
            Id = Guid.NewGuid(),
            FileId = fileId,
            Version = version,
            Body = body,
            Source = source,
            Via = via,
            BotId = botId,
            SuggestionId = suggestionId,
            CreatedAt = now
        };
    }
}
