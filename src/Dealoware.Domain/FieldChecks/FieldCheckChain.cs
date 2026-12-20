namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8): how a field kind ends when the term list is not sure,
/// and whether an outside adapter is switched on. Switched on, it still counts as not sure
/// until a working call exists. No outside service is called from here.
/// </summary>
public sealed class FieldCheckChain
{
    public const string TableName = "FieldCheckChains";

    public string FieldKind { get; private set; } = string.Empty;

    public string UnsureOutcome { get; private set; } = FieldCheck.Allow;

    public bool JevEnabled { get; private set; }

    public bool LlmEnabled { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private FieldCheckChain() { }

    public static FieldCheckChain Create(string fieldKind, string unsureOutcome, bool jev, bool llm, DateTimeOffset now)
        => new()
        {
            FieldKind = fieldKind,
            UnsureOutcome = unsureOutcome,
            JevEnabled = jev,
            LlmEnabled = llm,
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime()
        };

    public void Edit(string unsureOutcome, bool jev, bool llm, DateTimeOffset now)
    {
        UnsureOutcome = unsureOutcome;
        JevEnabled = jev;
        LlmEnabled = llm;
        UpdatedAt = now.ToUniversalTime();
    }
}
