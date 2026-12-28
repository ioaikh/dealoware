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

        /// <summary>T23: the numbers of the entries that end here; null where none does.</summary>
        public List<int>? Numbers;
    }

    private readonly Node _root = new();

    /// <param name="entries">The kind (or <see cref="FieldKinds.Every"/>), the list and the text of each entry.</param>
    public FieldTextMatcher(IEnumerable<(string Kind, string List, string Term)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var (kind, list, term) in entries)
        {
            var form = MatchingForm(term);
            var node = NodeOf(form);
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
    /// T23 (task document 3.7): a matcher of entries that have a number and no kind and no list, each
    /// in the words of the form its caller compares (<see cref="WordsOfForm"/>), for
    /// <see cref="FindEvery"/>. An entry without a word is left out. A number may stand on several.
    /// </summary>
    public static FieldTextMatcher OfNumbered(IEnumerable<(int Number, string Words)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var matcher = new FieldTextMatcher(Array.Empty<(string, string, string)>());
        foreach (var (number, words) in entries)
        {
            var node = matcher.NodeOf(words);
            if (node != matcher._root)
                (node.Numbers ??= []).Add(number);
        }

        return matcher;
    }

    /// <summary>The place of these words in the tree, made when it is not there; the root for no word.</summary>
    private Node NodeOf(string words)
    {
        var node = _root;
        foreach (var word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            node.Next ??= new Dictionary<string, Node>(StringComparer.Ordinal);
            if (!node.Next.TryGetValue(word, out var next))
                node.Next[word] = next = new Node();
            node = next;
        }

        return node;
    }

    /// <summary>
    /// T23 (task document 3.7): every numbered entry that stands in the text as whole words, each time
    /// it does, in the order of where it begins. The text is in the form its caller compares, and the
    /// places are places in it.
    /// </summary>
    public IReadOnlyList<FieldTextMatch> FindEvery(string form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (_root.Next is null)
            return [];

        form = form.ToLowerInvariant();
        var words = WordsOf(form);
        var found = new List<FieldTextMatch>();
        for (var start = 0; start < words.Count; start++)
        {
            var node = _root;
            for (var at = start; at < words.Count && Step(node, form, words[at]) is { } next; at++)
            {
                node = next;
                if (node.Numbers is null)
                    continue;
                var length = words[at].Start + words[at].Length - words[start].Start;
                foreach (var number in node.Numbers)
                    found.Add(new FieldTextMatch(number, words[start].Start, length));
            }
        }

        return found;
    }

    /// <summary>The next place in the tree for one word of the text; null when no entry goes on with it.</summary>
    private static Node? Step(Node node, string form, (int Start, int Length) word)
        => node.Next is { } next
           && next.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(form.AsSpan(word.Start, word.Length), out var found)
            ? found
            : null;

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
            for (var at = start; at < words.Count && Step(node, form, words[at]) is { } next; at++)
            {
                node = next;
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

/// <summary>T23 (task document 3.7): one place where an entry stands in a text: its number, and where in the text's compared form.</summary>
public readonly record struct FieldTextMatch(int Number, int Start, int Length);
