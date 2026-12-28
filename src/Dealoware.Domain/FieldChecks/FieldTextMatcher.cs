using System.Text;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (task document 2.4, "Matching words"): the term lists, made ready for one write. Text and
/// entries are compared in their matching form: the checking form (<see cref="CheckingForm"/>), in
/// lower case, with every run of other characters than letters and digits as one space. The entries
/// are kept as a tree of words, so a text is read in one pass and the time does not grow with the
/// number of entries. T23 uses it for its prohibited list.
/// </summary>
public sealed class FieldTextMatcher
{
    private sealed class Node
    {
        public Dictionary<string, Node>? Next;

        /// <summary>The entry that ends here, in matching form; null where none does.</summary>
        public string? Term;

        public List<string>? RefusedFor;
        public List<string>? AcceptedFor;
    }

    private readonly Node _root = new();

    /// <param name="entries">The kind (or <see cref="FieldKinds.Every"/>), the list and the text of each entry.</param>
    public FieldTextMatcher(IEnumerable<(string Kind, string List, string Term)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var (kind, list, term) in entries)
        {
            var node = _root;
            var form = MatchingForm(term);
            foreach (var word in form.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                node.Next ??= new Dictionary<string, Node>(StringComparer.Ordinal);
                if (!node.Next.TryGetValue(word, out var next))
                    node.Next[word] = next = new Node();
                node = next;
            }

            if (node == _root)
                continue;

            node.Term = form;
            var kinds = list == FieldTermLists.Refuse
                ? node.RefusedFor ??= []
                : node.AcceptedFor ??= [];
            kinds.Add(kind);
        }
    }

    /// <summary>
    /// Refused when an entry of the refused list for the kind, or for every kind, stands anywhere in
    /// the text as whole words; the first one found is given. Allowed when the whole text is an
    /// accepted entry. Otherwise not sure. A refused entry wins over an accepted one.
    /// </summary>
    public FieldFinding Find(string kind, string text) => FindInForm(kind, CheckingForm.Of(text));

    /// <summary>The same for a text already in its checking form.</summary>
    public FieldFinding FindInForm(string kind, string form)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(form);
        if (_root.Next is null)
            return FieldFinding.NotSure(FieldCheckReasons.NotListed);

        form = form.ToLowerInvariant();
        var words = WordsOf(form);
        var accepted = false;
        for (var start = 0; start < words.Count; start++)
        {
            var node = _root;
            for (var at = start; at < words.Count; at++)
            {
                if (node.Next is not { } next
                    || !next.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(form.AsSpan(words[at].Start, words[at].Length), out var found))
                    break;
                node = found;
                if (Holds(node.RefusedFor, kind))
                    return FieldFinding.Deny(FieldCheckReasons.RefusedWord, node.Term);
                if (start == 0 && at == words.Count - 1 && Holds(node.AcceptedFor, kind))
                    accepted = true;
            }
        }

        return accepted
            ? FieldFinding.Allow(FieldCheckReasons.AcceptedWord)
            : FieldFinding.NotSure(FieldCheckReasons.NotListed);
    }

    private static bool Holds(List<string>? kinds, string kind)
        => kinds is not null && (kinds.Contains(kind) || kinds.Contains(FieldKinds.Every));

    /// <summary>An entry or a text as it is compared; empty when it has no letter and no digit.</summary>
    public static string MatchingForm(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WordsOfForm(CheckingForm.Of(text));
    }

    /// <summary>
    /// The words of a text already in the form its caller compares, in lower case with one space
    /// between them. T23's prohibited list has a form of its own (<see cref="Prohibited.ProhibitedForm"/>).
    /// </summary>
    public static string WordsOfForm(string form)
    {
        ArgumentNullException.ThrowIfNull(form);
        form = form.ToLowerInvariant();
        return string.Join(' ', WordsOf(form).Select(w => form.Substring(w.Start, w.Length)));
    }

    /// <summary>Where each run of letters and digits of a text stands.</summary>
    private static List<(int Start, int Length)> WordsOf(string form)
    {
        var words = new List<(int, int)>();
        var start = -1;
        for (var at = 0; at < form.Length;)
        {
            Rune.DecodeFromUtf16(form.AsSpan(at), out var rune, out var used);
            if (Rune.IsLetterOrDigit(rune))
            {
                if (start < 0)
                    start = at;
            }
            else if (start >= 0)
            {
                words.Add((start, at - start));
                start = -1;
            }

            at += used;
        }

        if (start >= 0)
            words.Add((start, form.Length - start));
        return words;
    }
}
