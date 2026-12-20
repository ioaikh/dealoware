namespace Dealoware.Domain.Knowledge;

/// <summary>T47 (E9.1, KNO-13): the body a file had before a rewrite. Rows are only added.</summary>
public sealed class KnowledgeRevision
{
    public const string TableName = "KnowledgeRevisions";

    public Guid Id { get; private set; }

    public Guid FileId { get; private set; }

    public uint Version { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public DateTimeOffset At { get; private set; }

    private KnowledgeRevision() { }

    public static KnowledgeRevision Of(KnowledgeFile file, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            FileId = file.Id,
            Version = file.Version,
            Body = file.Body,
            At = now.ToUniversalTime()
        };
}
