namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.1, RAT-9): the finished score, level and reasons.
/// The scoring method stays with the Platform. The engine only stores the result.
/// A missing row means the New level.
/// </summary>
public sealed class Standing
{
    public const string TableName = "Standings";

    public const string New = "New";
    public const string Known = "Known";
    public const string Trusted = "Trusted";

    public static readonly string[] Levels = [New, Known, Trusted];

    public Guid Id { get; private set; }

    public string SubjectKind { get; private set; } = string.Empty;

    public string SubjectId { get; private set; } = string.Empty;

    public decimal? Score { get; private set; }

    public string Level { get; private set; } = New;

    public string? Reasons { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private Standing() { }

    public static int Rank(string? level) => level switch
    {
        Known => 1,
        Trusted => 2,
        _ => 0
    };

    public static Standing Open(string kind, string subjectId, decimal? score, string level, string? reasons, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            SubjectKind = kind,
            SubjectId = subjectId,
            Score = score,
            Level = level,
            Reasons = reasons,
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime()
        };

    public void Replace(decimal? score, string level, string? reasons, DateTimeOffset now)
    {
        Score = score;
        Level = level;
        Reasons = reasons;
        UpdatedAt = now.ToUniversalTime();
    }
}
