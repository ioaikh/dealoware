using Dealoware.Domain.FieldChecks;

namespace Dealoware.Domain.Prohibited;

/// <summary>
/// T23 (E1.6, task document 3.7): one listed word or phrase in a text: the row, its category if it
/// has one, what the match does (<see cref="ProhibitedOutcome"/>), and where it stands in the text's
/// <see cref="ProhibitedForm"/>, which for an ASCII text is the text itself.
/// </summary>
public sealed record ProhibitedMatch(ProhibitedEntry Entry, ProhibitedEntry? Category, string Outcome, int Start, int Length)
{
    public bool Blocks => Outcome == ProhibitedOutcome.Block;

    /// <summary>When the row or its category last changed, whichever is later.</summary>
    public DateTimeOffset ChangedAt => Category is { } category && category.UpdatedAt > Entry.UpdatedAt ? category.UpdatedAt : Entry.UpdatedAt;
}

/// <summary>
/// T23 (E1.6, task document 3.7): the prohibited list, made ready for one write or one photo from its
/// live rows. Every match in a text is given, not only the first: a block wins over a hold wherever
/// it stands. A listed word or phrase also matches with <c>s</c> or <c>es</c> after its last word, and
/// never the other way round. A category's name matches nothing. The text and the rows are compared
/// in one form (<see cref="ProhibitedForm"/>).
/// </summary>
public sealed class ProhibitedList
{
    private readonly List<(ProhibitedEntry Entry, ProhibitedEntry? Category, string Outcome)> _terms = [];
    private readonly FieldTextMatcher _matcher;

    /// <param name="live">The rows not deleted, categories and terms.</param>
    public ProhibitedList(IReadOnlyCollection<ProhibitedEntry> live)
    {
        ArgumentNullException.ThrowIfNull(live);
        var categories = live.Where(e => e.Kind == ProhibitedEntry.KindCategory).ToDictionary(e => e.Id);
        var words = new List<(int, string)>();
        foreach (var term in live)
        {
            if (term.Kind != ProhibitedEntry.KindTerm)
                continue;
            var category = term.CategoryId is { } id ? categories.GetValueOrDefault(id) : null;
            // A term that takes the outcome of a category that is gone, which the rules do not allow, waits for the operator.
            var outcome = term.Outcome is null && category is null
                ? ProhibitedOutcome.Hold
                : ProhibitedListRules.OutcomeOf(term, category);
            words.Add((_terms.Count, term.Normalized));
            words.Add((_terms.Count, term.Normalized + "s"));
            words.Add((_terms.Count, term.Normalized + "es"));
            _terms.Add((term, category, outcome));
        }

        _matcher = FieldTextMatcher.OfNumbered(words);
    }

    /// <summary>Every match in a text as it was written, in the order of where it begins.</summary>
    public IReadOnlyList<ProhibitedMatch> FindIn(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return _matcher.FindEvery(ProhibitedForm.Of(text))
            .Select(m => new ProhibitedMatch(_terms[m.Number].Entry, _terms[m.Number].Category, _terms[m.Number].Outcome, m.Start, m.Length))
            .ToList();
    }
}
