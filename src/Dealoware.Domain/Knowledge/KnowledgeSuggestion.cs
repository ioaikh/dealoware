using Dealoware.Domain.Doorway;

namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.4, KNO-7, KNO-8, task document 2.7, 3.6): the lines an assistant proposed for one of its
/// owner's files, after the filter. It waits for the owner, who approves or rejects it as it
/// stands, or is stored as added at once: only a private one, only while "private additions wait"
/// is off. The owner's own record: no other party sees it. No foreign key.
/// </summary>
public sealed class KnowledgeSuggestion
{
    public const string TableName = "KnowledgeSuggestions";

    public const string Waiting = "waiting";

    public const string Approved = "approved";

    public const string Rejected = "rejected";

    /// <summary>A private addition made at once, with no decision of the owner.</summary>
    public const string Added = "added";

    /// <summary>
    /// Read, never stored: a <see cref="Waiting"/> suggestion for a listing its owner no longer owns
    /// or has removed, or for a cancelled bot (2.7).
    /// </summary>
    public const string Ended = "ended";

    /// <summary>The longest status stored.</summary>
    public const int StatusMax = 12;

    /// <summary>The database's check that the status is one of the four.</summary>
    public const string StatusCheck = "CK_KnowledgeSuggestions_Status";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string StatusCheckSql = "\"Status\" IN ('waiting', 'approved', 'rejected', 'added')";

    /// <summary>The longest <see cref="DecidedVia"/> stored.</summary>
    public const int DecidedViaMax = WaitingAccept.DecidedViaMax;

    public Guid Id { get; private set; }

    /// <summary>The owner of the file the lines are for, who decides.</summary>
    public Guid ParticipantId { get; private set; }

    /// <summary>One of <see cref="KnowledgeSubjectKind"/>.</summary>
    public string SubjectKind { get; private set; } = string.Empty;

    public Guid SubjectId { get; private set; }

    /// <summary>One of <see cref="KnowledgeAudience"/>.</summary>
    public string Audience { get; private set; } = string.Empty;

    /// <summary>The lines the filter kept, joined by line breaks, at most <see cref="KnowledgeFilter.MaxKept"/> characters.</summary>
    public string Lines { get; private set; } = string.Empty;

    /// <summary>The assistant bot whose key proposed them.</summary>
    public Guid BotId { get; private set; }

    /// <summary>The negotiation the call named, if any, so the owner sees where it was learned.</summary>
    public Guid? NegotiationId { get; private set; }

    /// <summary><see cref="Waiting"/>, <see cref="Approved"/>, <see cref="Rejected"/> or <see cref="Added"/>.</summary>
    public string Status { get; private set; } = Waiting;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The time of the approval or the rejection; null while waiting, and for one added at once.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>How the owner decided, as on a waiting accept: with the pass, a participant key or a full bot key.</summary>
    public string? DecidedVia { get; private set; }

    /// <summary>The full bot whose key decided, when <see cref="DecidedVia"/> is <see cref="WaitingAccept.ViaFull"/>.</summary>
    public Guid? DecidedByBotId { get; private set; }

    /// <summary>The engine's concurrency version, as on <c>WaitingAccepts</c>.</summary>
    public uint Version { get; private set; }

    private KnowledgeSuggestion() { }

    /// <summary>A suggestion that waits for the owner.</summary>
    public static KnowledgeSuggestion Waits(
        Guid participantId, string subjectKind, Guid subjectId, string audience, string lines, Guid botId, Guid? negotiationId, DateTimeOffset now)
        => Make(participantId, subjectKind, subjectId, audience, lines, botId, negotiationId, Waiting, now);

    /// <summary>A private addition made at once. A public one always waits (KNO-8), so no audience is asked for.</summary>
    public static KnowledgeSuggestion AddedAtOnce(
        Guid participantId, string subjectKind, Guid subjectId, string lines, Guid botId, Guid? negotiationId, DateTimeOffset now)
        => Make(participantId, subjectKind, subjectId, KnowledgeAudience.Private, lines, botId, negotiationId, Added, now);

    /// <summary>
    /// 2.7's join, the one way a suggestion's lines enter a file, at an approval and at an addition
    /// made at once: after the body, with one line break between, only when the body is not empty and
    /// does not already end with one. A line break is what Markdown takes as one, so a carriage
    /// return alone at the end counts. The break added counts toward the file's size.
    /// </summary>
    public static string Join(string body, string lines)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentException.ThrowIfNullOrEmpty(lines);
        return body.Length == 0 || body[^1] is '\n' or '\r' ? body + lines : body + '\n' + lines;
    }

    private static KnowledgeSuggestion Make(
        Guid participantId, string subjectKind, Guid subjectId, string audience, string lines, Guid botId, Guid? negotiationId, string status, DateTimeOffset now)
    {
        KnowledgeTarget.Check(participantId, subjectKind, subjectId, audience);
        if (string.IsNullOrEmpty(lines) || lines.Length > KnowledgeFilter.MaxKept)
            throw new ArgumentException("A suggestion holds the lines the filter kept: at least one, within its limit.", nameof(lines));
        if (botId == Guid.Empty)
            throw new ArgumentException("A suggestion names the assistant bot that made it.", nameof(botId));
        return new KnowledgeSuggestion
        {
            Id = Guid.NewGuid(),
            ParticipantId = participantId,
            SubjectKind = subjectKind,
            SubjectId = subjectId,
            Audience = audience,
            Lines = lines,
            BotId = botId,
            NegotiationId = negotiationId,
            Status = status,
            CreatedAt = now
        };
    }
}
