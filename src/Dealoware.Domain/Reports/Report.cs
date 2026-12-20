namespace Dealoware.Domain.Reports;

/// <summary>
/// T24 (E8.1, A3): a signed-in participant reports a listing or a participant.
/// The reported party is never told who filed it.
/// </summary>
public sealed class Report
{
    public const string TableName = "Reports";

    public const int ReasonMax = 2000;

    public Guid Id { get; private set; }

    public string ReporterSub { get; private set; } = string.Empty;

    public string SubjectKind { get; private set; } = string.Empty;

    public string SubjectId { get; private set; } = string.Empty;

    public string Reason { get; private set; } = string.Empty;

    public string Status { get; private set; } = "open";

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    private Report() { }

    public static Report File(string reporterSub, string subjectKind, string subjectId, string reason, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ReporterSub = reporterSub,
            SubjectKind = subjectKind,
            SubjectId = subjectId,
            Reason = reason.Trim(),
            CreatedAt = now.ToUniversalTime()
        };

    public void Decide(string status, DateTimeOffset now)
    {
        Status = status;
        DecidedAt = now.ToUniversalTime();
    }
}
