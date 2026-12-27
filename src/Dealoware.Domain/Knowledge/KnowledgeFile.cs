namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.1, task document 2.2, 3.6): one knowledge file: a subject's Markdown text for one
/// audience, of one owner. The row is made by the first write (<see cref="FirstWrite"/>); a file
/// never written reads as an empty body at version 0. The owner is stored on the file and never
/// changes: when the operator moves a listing, its new owner starts with empty files and the former
/// owner's stay theirs. At most one row per kind, subject, audience and owner (a unique index). No
/// foreign key: a file stands whatever later happens to its subject's row.
/// </summary>
public sealed class KnowledgeFile
{
    public const string TableName = "KnowledgeFiles";

    /// <summary>The database's check that the subject's kind is one of the three.</summary>
    public const string SubjectKindCheck = "CK_KnowledgeFiles_SubjectKind";

    /// <summary>The check's text, valid on both databases (<see cref="KnowledgeSubjectKind.All"/>).</summary>
    public const string SubjectKindCheckSql = "\"SubjectKind\" IN ('participant', 'bot', 'listing')";

    /// <summary>The database's check that the audience is one of the two.</summary>
    public const string AudienceCheck = "CK_KnowledgeFiles_Audience";

    /// <summary>The check's text, valid on both databases (<see cref="KnowledgeAudience.All"/>).</summary>
    public const string AudienceCheckSql = "\"Audience\" IN ('public', 'private')";

    public Guid Id { get; private set; }

    /// <summary>The participant who owns the file and wrote it.</summary>
    public Guid ParticipantId { get; private set; }

    /// <summary>One of <see cref="KnowledgeSubjectKind"/>.</summary>
    public string SubjectKind { get; private set; } = string.Empty;

    /// <summary>The participant's, the bot's or the listing's ID.</summary>
    public Guid SubjectId { get; private set; }

    /// <summary>One of <see cref="KnowledgeAudience"/>.</summary>
    public string Audience { get; private set; } = string.Empty;

    /// <summary>The Markdown as sent, at most <see cref="KnowledgeText.MaxLength"/> characters; may be empty.</summary>
    public string Body { get; private set; } = string.Empty;

    /// <summary>
    /// The body's length, counted as the limit is, in UTF-16 units, and written with the body. The
    /// list of a person's files answers it without reading a body; neither database's own length()
    /// counts so.
    /// </summary>
    public int Size { get; private set; }

    /// <summary>
    /// 1 at the first write, moved by one at each change: the engine's concurrency token, and the
    /// version an owner's rewrite names.
    /// </summary>
    public uint Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private KnowledgeFile() { }

    /// <summary>The row of a file not written before, at version 1. The body has passed its checks.</summary>
    public static KnowledgeFile FirstWrite(
        Guid participantId, string subjectKind, Guid subjectId, string audience, string body, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        KnowledgeTarget.Check(participantId, subjectKind, subjectId, audience);
        return new KnowledgeFile
        {
            Id = Guid.NewGuid(),
            ParticipantId = participantId,
            SubjectKind = subjectKind,
            SubjectId = subjectId,
            Audience = audience,
            Body = body,
            Size = body.Length,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }
}
