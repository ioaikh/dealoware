using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Prohibited;
using Microsoft.Extensions.Logging;

namespace Dealoware.Application.Prohibited;

/// <summary>
/// T23 (E1.6, E9.6, task document 3.7): the prohibited list's check of one write's texts, just before
/// the field check and before the transaction, so that a refused text makes no outside call. The
/// list is read at each write, so the operator's change counts from the next one. A block refuses the
/// write wherever it stands; a hold goes with it, for the operator. It stores nothing.
/// </summary>
public sealed class ProhibitedListCheck
{
    private readonly IProhibitedListRepository _list;
    private readonly IListingHoldRepository _holds;
    private readonly ILogger<ProhibitedListCheck> _logger;

    public ProhibitedListCheck(IProhibitedListRepository list, IListingHoldRepository holds, ILogger<ProhibitedListCheck> logger)
    {
        _list = list;
        _holds = holds;
        _logger = logger;
    }

    /// <summary>What the list says of these texts, each with its kind and its field's name in an error.</summary>
    public async Task<ProhibitedCheckResult> CheckAsync(IReadOnlyList<CheckedText> texts, CancellationToken cancellationToken)
        => ProhibitedCheckResult.Of(await FindAsync(texts, cancellationToken));

    /// <summary>
    /// The same for its owner's edit of a stored listing to <paramref name="content"/>. When all of its
    /// checked text is what the operator released last, a word that only holds is passed over, unless
    /// it or its category changed after that release: the operator saw it there. A block never is.
    /// </summary>
    public async Task<ProhibitedCheckResult> CheckEditAsync(
        Guid listing, ListingContent content, IReadOnlyList<CheckedText> texts, CancellationToken cancellationToken)
    {
        var found = await FindAsync(texts, cancellationToken);
        if (found.Count > 0 && !found.Any(f => f.Match.Blocks)
            && await _holds.GetNewestReleasedAsync(listing, cancellationToken) is { EndedAt: { } released, ReleasedTextHash: { } text }
            && text == ListingTextHash.Of(content))
        {
            found.RemoveAll(f => f.Match.ChangedAt <= released);
        }

        return ProhibitedCheckResult.Of(found);
    }

    /// <summary>
    /// The sentence that refuses a text which has no held state, a public knowledge file's: of the
    /// first word that blocks, otherwise of the first that holds; null when the text passes.
    /// </summary>
    public async Task<string?> RefusalAsync(CheckedText text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = await FindAsync([text], cancellationToken);
        if (found.Count == 0)
            return null;
        Log(text.Field, ProhibitedCheckResult.Of(found));
        var blocks = found.FindIndex(f => f.Match.Blocks);
        return ProhibitedCheckResult.Refused(text.Field, found[Math.Max(0, blocks)].Match);
    }

    /// <summary>
    /// The line of an outcome that is not a pass (task document 3.13): the listing's ID, or what else
    /// was checked, the outcome and the list's rows. Never a word or a text.
    /// </summary>
    public void Log(string subject, ProhibitedCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.EntryIds.Count > 0)
        {
            _logger.LogInformation(
                "[Prohibited] {Subject}: {Outcome}, entries {EntryIds}, left out {LeftOut}",
                subject,
                result.IsRefused ? ProhibitedOutcome.Block : ProhibitedOutcome.Hold,
                string.Join(',', result.EntryIds.Take(ProhibitedCheckResult.MaxLoggedEntries)),
                Math.Max(0, result.EntryIds.Count - ProhibitedCheckResult.MaxLoggedEntries));
        }
    }

    /// <summary>Every match, in the order of the texts. No text, no read.</summary>
    private async Task<List<(CheckedText Text, ProhibitedMatch Match)>> FindAsync(
        IReadOnlyList<CheckedText> texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
            return [];
        var list = new ProhibitedList(await _list.GetLiveAsync(cancellationToken));
        return texts.SelectMany(t => list.FindIn(t.Text).Select(m => (t, m))).ToList();
    }
}

/// <summary>One listed word that refuses a write: the field as the validator names it, and the sentence to show.</summary>
public sealed record ProhibitedRefusal(string Field, string Message);

/// <summary>
/// T23 (task document 3.7, "Outcomes"): what the list says of one write: refused, with at most
/// <see cref="MaxRefusals"/> lines; or stored and held, with the words that hold it; or neither.
/// </summary>
public sealed record ProhibitedCheckResult(IReadOnlyList<ProhibitedRefusal> Refusals, ListingHoldFindings Doubts, IReadOnlyList<Guid> EntryIds)
{
    /// <summary>The most lines one answer has, as the field check's.</summary>
    public const int MaxRefusals = 10;

    /// <summary>The most entry IDs in one log line.</summary>
    public const int MaxLoggedEntries = 50;

    public bool IsRefused => Refusals.Count > 0;

    /// <summary>The refusals' sentences, in the order of the write's fields.</summary>
    public string[] Messages => Refusals.Select(r => r.Message).ToArray();

    /// <summary><c>Entities[0]: Description cannot contain "cocaine" (Controlled substances).</c></summary>
    public static string Refused(string field, ProhibitedMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        return $"{field} cannot contain \"{match.Entry.Text}\"" + (match.Category is { } category ? $" ({category.Text})." : ".");
    }

    internal static ProhibitedCheckResult Of(IReadOnlyList<(CheckedText Text, ProhibitedMatch Match)> found)
    {
        var blocks = found.Where(f => f.Match.Blocks).ToList();
        if (blocks.Count > 0)
        {
            return new(
                blocks.DistinctBy(f => (f.Text.Field, f.Match.Entry.Id))
                    .Take(MaxRefusals)
                    .Select(f => new ProhibitedRefusal(f.Text.Field, Refused(f.Text.Field, f.Match)))
                    .ToList(),
                ListingHoldFindings.None,
                EntriesOf(blocks));
        }

        // A word counts once for a kind of field, which is what the hold names.
        var words = found.DistinctBy(f => (f.Text.Kind, f.Match.Entry.Id)).ToList();
        return new(
            [],
            new ListingHoldFindings(
                words.Take(ListingHoldFindings.MaxWords)
                    .Select(f => ListingDoubt.OfWord(f.Text.Kind, f.Match.Entry.Id, f.Match.Entry.Text))
                    .ToList(),
                Math.Max(0, words.Count - ListingHoldFindings.MaxWords)),
            EntriesOf(found));
    }

    private static List<Guid> EntriesOf(IEnumerable<(CheckedText Text, ProhibitedMatch Match)> found)
        => found.Select(f => f.Match.Entry.Id).Distinct().ToList();
}
