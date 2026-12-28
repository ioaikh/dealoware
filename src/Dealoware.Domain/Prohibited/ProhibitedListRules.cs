namespace Dealoware.Domain.Prohibited;

/// <summary>T23 (A5, task document 3.11): why the operator's change of the list is refused.</summary>
public enum ProhibitedListProblem
{
    /// <summary>Neither a category nor a term.</summary>
    UnknownKind,

    /// <summary>No letter and no digit in its matching form.</summary>
    EmptyText,

    /// <summary>Over 100 characters, as written or in its matching form.</summary>
    LongText,

    /// <summary>Neither hold nor block.</summary>
    UnknownOutcome,

    /// <summary>A category, or a term without a category, with no outcome of its own.</summary>
    NoOutcome,

    /// <summary>A category inside a category.</summary>
    CategoryInCategory,

    /// <summary>The category named is not a live category of the list.</summary>
    UnknownCategory,

    /// <summary>A live row of the same kind has the same matching form.</summary>
    Repeated,

    /// <summary>The list has <see cref="ProhibitedListRules.MaxLive"/> live rows.</summary>
    ListFull,

    /// <summary>A category that still has live words is not deleted.</summary>
    CategoryHasWords,

    /// <summary>A category that the photo check uses is not deleted.</summary>
    CategoryOfThePhotoCheck,

    /// <summary>The text has U+0000, which the database cannot hold (<see cref="StoredText"/>).</summary>
    NulInText
}

/// <summary>
/// T23 (E1.6, A5, task document 3.2, 3.6, 3.11): the rules of the prohibited list, over its live
/// rows (those not deleted), which the caller reads in the change's own transaction. The unique
/// index is the last word on a repeated row.
/// </summary>
public static class ProhibitedListRules
{
    /// <summary>The most live rows, categories and terms together.</summary>
    public const int MaxLive = 1_000;

    /// <summary>What is wrong with a row by itself; null when nothing is.</summary>
    public static ProhibitedListProblem? ShapeProblem(string? kind, string? text, Guid? categoryId, string? outcome)
    {
        if (kind is not (ProhibitedEntry.KindCategory or ProhibitedEntry.KindTerm))
            return ProhibitedListProblem.UnknownKind;
        if (string.IsNullOrWhiteSpace(text))
            return ProhibitedListProblem.EmptyText;
        if (StoredText.HasNul(text))
            return ProhibitedListProblem.NulInText;
        if (text.Trim().Length > ProhibitedEntry.MaxTextLength)
            return ProhibitedListProblem.LongText;
        switch (ProhibitedForm.WordsOf(text).Length)
        {
            case 0:
                return ProhibitedListProblem.EmptyText;
            case > ProhibitedEntry.MaxTextLength:
                return ProhibitedListProblem.LongText;
        }

        if (outcome is not null && !ProhibitedOutcome.IsOutcome(outcome))
            return ProhibitedListProblem.UnknownOutcome;
        if (kind == ProhibitedEntry.KindCategory && categoryId is not null)
            return ProhibitedListProblem.CategoryInCategory;
        return outcome is null && categoryId is null ? ProhibitedListProblem.NoOutcome : null;
    }

    /// <summary>Whether a row may be added.</summary>
    public static ProhibitedListProblem? ProblemOfAdd(
        IReadOnlyCollection<ProhibitedEntry> live, string? kind, string? text, Guid? categoryId, string? outcome)
        => ProblemOf(live, null, kind, text, categoryId, outcome)
           ?? (live.Count >= MaxLive ? ProhibitedListProblem.ListFull : null);

    /// <summary>Whether a live row may become this. Its kind stays.</summary>
    public static ProhibitedListProblem? ProblemOfChange(
        IReadOnlyCollection<ProhibitedEntry> live, ProhibitedEntry entry, string? text, Guid? categoryId, string? outcome)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ProblemOf(live, entry.Id, entry.Kind, text, categoryId, outcome);
    }

    /// <summary>Whether a live row may be deleted: a term always, a category without live words that the photo check does not use.</summary>
    public static ProhibitedListProblem? ProblemOfDelete(IReadOnlyCollection<ProhibitedEntry> live, ProhibitedEntry entry)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(entry);
        if (ProhibitedListStart.PhotoCheckCategories.Contains(entry.Id))
            return ProhibitedListProblem.CategoryOfThePhotoCheck;
        return live.Any(e => e.CategoryId == entry.Id) ? ProhibitedListProblem.CategoryHasWords : null;
    }

    /// <summary>What a match of a term does: its own outcome, or its category's.</summary>
    public static string OutcomeOf(ProhibitedEntry term, ProhibitedEntry? category)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (term.Kind != ProhibitedEntry.KindTerm || (category is not null && category.Id != term.CategoryId))
            throw new ArgumentException("A term, with its own category.", nameof(term));
        return term.Outcome ?? category?.Outcome
            ?? throw new ArgumentException("A term without an outcome needs its category.", nameof(category));
    }

    private static ProhibitedListProblem? ProblemOf(
        IReadOnlyCollection<ProhibitedEntry> live, Guid? id, string? kind, string? text, Guid? categoryId, string? outcome)
    {
        ArgumentNullException.ThrowIfNull(live);
        if (ShapeProblem(kind, text, categoryId, outcome) is { } problem)
            return problem;
        if (categoryId is { } category && !live.Any(e => e.Id == category && e.Kind == ProhibitedEntry.KindCategory))
            return ProhibitedListProblem.UnknownCategory;
        var words = ProhibitedForm.WordsOf(text!);
        return live.Any(e => e.Id != id && e.Kind == kind && e.Normalized == words) ? ProhibitedListProblem.Repeated : null;
    }
}
