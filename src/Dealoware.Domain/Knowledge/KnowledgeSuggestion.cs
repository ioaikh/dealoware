namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.4): an addition the doorway proposed. A public one is stored only after the owner approves.
/// A private one waits while the beta setting is on.
/// </summary>
public sealed class KnowledgeSuggestion
{
    public const string TableName = "KnowledgeSuggestions";

    public Guid Id { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string SubjectKind { get; private set; } = string.Empty;

    public string SubjectId { get; private set; } = string.Empty;

    public string Audience { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public string Status { get; private set; } = "pending";

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    private KnowledgeSuggestion() { }

    public static KnowledgeSuggestion Propose(
        string ownerSub, string kind, string subjectId, string audience, string body, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            OwnerSub = ownerSub,
            SubjectKind = kind,
            SubjectId = subjectId,
            Audience = audience,
            Body = body,
            CreatedAt = now.ToUniversalTime()
        };

    public void Approve(DateTimeOffset now)
    {
        Status = "approved";
        DecidedAt = now.ToUniversalTime();
    }

    public void Reject(DateTimeOffset now)
    {
        Status = "rejected";
        DecidedAt = now.ToUniversalTime();
    }
}
