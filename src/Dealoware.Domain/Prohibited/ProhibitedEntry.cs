namespace Dealoware.Domain.Prohibited;

/// <summary>
/// T23 (E1.6, A5, task document 3.2, 3.11): one row of the prohibited list, kept by the operator: a
/// category, or a term (a word or a phrase) with or without a category. A category's own name is a
/// heading and matches nothing. A category always has an outcome; a term without one takes its
/// category's, so a term without a category has its own. The kind never changes. The delete is
/// soft, so a deleted starting word stays deleted. The caller checks a change against the live rows
/// first (<see cref="ProhibitedListRules"/>).
/// </summary>
public sealed class ProhibitedEntry
{
    public const string TableName = "ProhibitedEntries";

    /// <summary>The unique index on the kind and the matching form, among the rows not deleted.</summary>
    public const string TextIndexName = "IX_ProhibitedEntries_Kind_Normalized";

    /// <summary>The database's check of the kind, of the outcome, and of which of them a row must have.</summary>
    public const string ShapeCheck = "CK_ProhibitedEntries_Shape";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string ShapeCheckSql =
        "(\"Outcome\" IS NULL OR \"Outcome\" IN ('hold', 'block')) AND "
        + "((\"Kind\" = 'category' AND \"CategoryId\" IS NULL AND \"Outcome\" IS NOT NULL) OR "
        + "(\"Kind\" = 'term' AND (\"CategoryId\" IS NOT NULL OR \"Outcome\" IS NOT NULL)))";

    public const string KindCategory = "category";
    public const string KindTerm = "term";
    public const int MaxKindLength = 10;

    public const int MaxTextLength = 100;

    public Guid Id { get; private set; }

    /// <summary><see cref="KindCategory"/> or <see cref="KindTerm"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The name or the word as the operator wrote it.</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>The words of <see cref="Text"/> as they are compared (<see cref="ProhibitedForm.WordsOf"/>).</summary>
    public string Normalized { get; private set; } = string.Empty;

    /// <summary>A term's category; null on a category, and on a term with none.</summary>
    public Guid? CategoryId { get; private set; }

    /// <summary>One of <see cref="ProhibitedOutcome"/>; null on a term that takes its category's.</summary>
    public string? Outcome { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>The engine's concurrency version; every change moves it.</summary>
    public uint Version { get; private set; }

    private ProhibitedEntry() { }

    public static ProhibitedEntry Category(string name, string outcome, DateTimeOffset now)
        => New(KindCategory, name, null, outcome, now);

    /// <summary>A term; without an <paramref name="outcome"/> it takes its category's.</summary>
    public static ProhibitedEntry Term(string text, Guid? categoryId, string? outcome, DateTimeOffset now)
        => New(KindTerm, text, categoryId, outcome, now);

    /// <summary>The operator's change. The kind stays.</summary>
    public void Change(string text, Guid? categoryId, string? outcome, DateTimeOffset now)
    {
        Set(text, categoryId, outcome);
        Touch(now);
    }

    /// <summary>The soft delete: true once.</summary>
    public bool Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
            return false;
        DeletedAt = now.ToUniversalTime();
        Touch(now);
        return true;
    }

    private static ProhibitedEntry New(string kind, string text, Guid? categoryId, string? outcome, DateTimeOffset now)
    {
        var at = now.ToUniversalTime();
        var entry = new ProhibitedEntry { Id = Guid.NewGuid(), Kind = kind, CreatedAt = at, UpdatedAt = at };
        entry.Set(text, categoryId, outcome);
        return entry;
    }

    private void Set(string text, Guid? categoryId, string? outcome)
    {
        if (ProhibitedListRules.ShapeProblem(Kind, text, categoryId, outcome) is { } problem)
            throw new ArgumentException($"Not an entry of the prohibited list: {problem}.");
        Text = text.Trim();
        Normalized = ProhibitedForm.WordsOf(text);
        CategoryId = categoryId;
        Outcome = outcome;
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }
}

/// <summary>T23 (E1.6, task document 3.2): what a match does.</summary>
public static class ProhibitedOutcome
{
    /// <summary>The listing waits for the operator.</summary>
    public const string Hold = "hold";

    /// <summary>The write is refused.</summary>
    public const string Block = "block";

    public const int MaxLength = 10;

    public static bool IsOutcome(string? outcome) => outcome is Hold or Block;
}
