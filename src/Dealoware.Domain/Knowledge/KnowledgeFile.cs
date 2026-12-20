namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.1): one public or private Markdown file for a participant, a bot, or a listing.
/// </summary>
public sealed class KnowledgeFile
{
    public const string TableName = "KnowledgeFiles";

    public const int MaxLength = 16_000;

    public const string Participant = "participant";

    public const string Bot = "bot";

    public const string Listing = "listing";

    public const string Public = "public";

    public const string Private = "private";

    public Guid Id { get; private set; }

    public string SubjectKind { get; private set; } = string.Empty;

    public string SubjectId { get; private set; } = string.Empty;

    public string Audience { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public uint Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private KnowledgeFile() { }

    public static bool KnownKind(string? kind)
        => kind is Participant or Bot or Listing;

    public static bool KnownAudience(string? audience)
        => audience is Public or Private;

    public static KnowledgeFile Open(string kind, string subjectId, string audience, string body, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            SubjectKind = kind,
            SubjectId = subjectId,
            Audience = audience,
            Body = body,
            Version = 1,
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime()
        };

    public string? Replace(string body, uint version, DateTimeOffset now)
    {
        if (version != Version)
            return "The file has changed. Read it again.";
        if (body.Length > MaxLength)
            return "The file is longer than " + MaxLength + " characters.";
        Body = body;
        Version++;
        UpdatedAt = now.ToUniversalTime();
        return null;
    }
}
