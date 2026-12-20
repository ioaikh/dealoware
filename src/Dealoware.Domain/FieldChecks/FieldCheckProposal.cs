namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8): a term an outside model proposes. It is not on the list until the operator approves it.
/// </summary>
public sealed class FieldCheckProposal
{
    public const string TableName = "FieldCheckProposals";

    public Guid Id { get; private set; }

    public string FieldKind { get; private set; } = string.Empty;

    public string Word { get; private set; } = string.Empty;

    public string Verdict { get; private set; } = FieldCheck.Deny;

    public string Status { get; private set; } = "pending";

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    private FieldCheckProposal() { }

    public static FieldCheckProposal Propose(string fieldKind, string word, string verdict, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            FieldKind = fieldKind,
            Word = word.Trim(),
            Verdict = verdict,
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
