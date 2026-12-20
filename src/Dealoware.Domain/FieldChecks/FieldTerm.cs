namespace Dealoware.Domain.FieldChecks;

/// <summary>T61 (E1.8): one accepted or refused word for a field kind. The operator keeps the list.</summary>
public sealed class FieldTerm
{
    public const string TableName = "FieldTerms";

    public Guid Id { get; private set; }

    public string FieldKind { get; private set; } = string.Empty;

    public string Word { get; private set; } = string.Empty;

    public string Verdict { get; private set; } = FieldCheck.Deny;

    public DateTimeOffset CreatedAt { get; private set; }

    private FieldTerm() { }

    public static FieldTerm Create(string fieldKind, string word, string verdict, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            FieldKind = fieldKind,
            Word = word.Trim(),
            Verdict = verdict,
            CreatedAt = now.ToUniversalTime()
        };
}
