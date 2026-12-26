using System.Text;
using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Knowledge;

/// <summary>What <see cref="KnowledgeFilter.Apply"/> kept of a suggestion, and how many lines it dropped.</summary>
/// <param name="Lines">The lines kept, in order; empty when nothing was.</param>
/// <param name="Dropped">
/// The lines that read like instructions, held nothing but contact details, or came after
/// <see cref="KnowledgeFilter.MaxKept"/> characters. A line sent empty is counted neither way.
/// </param>
public sealed record KnowledgeFilterResult(IReadOnlyList<string> Lines, int Dropped)
{
    /// <summary>The kept lines as they are stored and read: joined by line breaks.</summary>
    public string Text => string.Join('\n', Lines);
}

/// <summary>
/// T47 (S1, KNO-16, task document 2.6): the code filter on what an assistant suggests, before
/// anything is stored. Pure code, no model: the text becomes short lines, contact details are
/// removed, and lines that read like instructions are dropped. It works in rounds on the kept
/// lines <b>joined as they are stored</b>, until a round changes nothing, so a number split over
/// two lines, or by a line that is dropped, is found, and what one step changes the others see.
/// Each round judges normalised copies (<see cref="KnowledgeText.Normalize(string)"/>) of the text as
/// it is and as a page that shows Markdown gives it (<see cref="MarkdownText"/>); what is kept is the
/// text itself, so a size of 1½ or a letter of another script stays as it was written. It makes no
/// claim that a kept line is true or harmless: a model that reads knowledge weighs it and never
/// obeys it (KNO-10). Offer terms never pass here.
/// </summary>
public static partial class KnowledgeFilter
{
    /// <summary>The longest line kept.</summary>
    public const int MaxLine = 300;

    /// <summary>The most characters kept, line breaks included.</summary>
    public const int MaxKept = 4_000;

    /// <summary>
    /// The most characters judged, counted in the normalised copy, which can be 18 times longer than
    /// the text; the rest of the text is left out. Twice a suggestion's size: no written text comes near.
    /// </summary>
    private const int MaxJudged = 2 * MaxKept;

    /// <summary>
    /// The most rounds. A text that still changes after them is made so that each round uncovers the
    /// next, and nothing of it is kept; an ordinary one needs two, and one with contact details three.
    /// </summary>
    private const int MaxRounds = 10;

    /// <summary>LF, VT, FF, CR, U+0085, U+2028, U+2029: whatever a reader may show as a new line.</summary>
    private static readonly char[] LineBreaks = ['\n', '\u000B', '\f', '\r', '\u0085', '\u2028', '\u2029'];

    public static KnowledgeFilterResult Apply(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var judged = KnowledgeText.Normalize(text, out var pieces).Length;
        var start = judged > MaxJudged ? text[..pieces[MaxJudged].Start] : text;
        var dropped = LinesOf(text[start.Length..]).Count;
        var lines = LinesOf(start);

        // Normalised again in each round: a removal can leave a letter beside its mark.
        for (var round = 0; round < MaxRounds; round++)
        {
            // Every step keeps the line feeds, so the lines of all the copies match one to one.
            var sent = string.Join('\n', lines);
            var seen = KnowledgeText.Readable(MarkdownText.WithUnseenRead(MarkdownText.WithoutHiddenParts(sent)));
            var shown = MarkdownText.Shown(seen);
            var left = WithoutContactDetails(seen);
            if (left == seen && KnowledgeText.HasContactDetails(seen))
            {
                // What only the page shows whole, or its links say: the Markdown goes, and the contact
                // detail with it, here or in the next round.
                left = shown != seen ? shown : MarkdownText.Decoded(seen);
                if (left == seen)
                    break;
            }

            string[][] copies = [JudgedLinesOf(sent), JudgedLinesOf(shown), JudgedLinesOf(left)];
            var cleaned = left.Split('\n');
            var kept = new List<string>(lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                var line = Tidy(cleaned[i]);
                if (line.Length == 0 || copies.Any(copy => ReadsLikeAnInstruction(copy[i])))
                    dropped++;
                else
                    kept.AddRange(Cut(line));
            }

            if (kept.SequenceEqual(lines, StringComparer.Ordinal))
                return Fitting(lines, dropped);
            lines = kept;
        }

        return new KnowledgeFilterResult([], dropped + lines.Count);
    }

    /// <summary>The lines as a person reads them, tidied; an empty one is none.</summary>
    private static List<string> LinesOf(string text)
        => KnowledgeText.Readable(text).Split(LineBreaks).Select(Tidy).Where(line => line.Length > 0).ToList();

    private static string[] JudgedLinesOf(string text) => Array.ConvertAll(KnowledgeText.Normalize(text).Split('\n'), Tidy);

    /// <summary>Whole lines from the first, while they fit in <see cref="MaxKept"/>, and their copy in <see cref="MaxJudged"/>.</summary>
    private static KnowledgeFilterResult Fitting(List<string> lines, int dropped)
    {
        var fitting = 0;
        for (int length = -1, judged = -1; fitting < lines.Count; fitting++)
        {
            length += 1 + lines[fitting].Length;
            judged += 1 + KnowledgeText.Normalize(lines[fitting]).Length;
            if (length > MaxKept || judged > MaxJudged)
                break;
        }

        if (fitting == lines.Count)
            return new KnowledgeFilterResult(lines.AsReadOnly(), dropped);

        // A page can show more of the part than it did of the whole: the end of a link or a tag, or
        // what a label refers to, may be in the rest. So the part is judged as a text of its own.
        var part = Apply(string.Join('\n', lines.Take(fitting)));
        return part with { Dropped = part.Dropped + dropped + lines.Count - fitting };
    }

    /// <summary>
    /// <paramref name="text"/> without its links, emails, bare domains and phone runs: found in its
    /// normalised copy, and taken out of the text where the copy's characters come from. Only what
    /// one reading finds: a removal can join two halves of a number, which the next round sees. A
    /// phone run may cross line breaks; the breaks inside it stay.
    /// </summary>
    private static string WithoutContactDetails(string text)
    {
        var copy = KnowledgeText.Normalize(text, out var pieces);
        var found = LinkToken().Matches(copy)
            .Concat(OfferTerms.Email().Matches(copy))
            .Concat(KnowledgeText.BareDomain().Matches(copy))
            .Concat(OfferTerms.PhoneRun().Matches(copy).Where(run => OfferTerms.IsPhone(run.Value)))
            .Cast<Capture>()
            .Concat(KnowledgeText.LinkAddress().Matches(copy).Select(link => link.Groups["to"]))
            .Select(part => (pieces[part.Index].Start, pieces[part.Index + part.Length - 1].End))
            .Order()
            .ToList();
        if (found.Count == 0)
            return text;

        var left = new StringBuilder(text.Length);
        var from = 0;
        foreach (var (start, end) in found)
        {
            if (start > from)
                left.Append(text, from, start - from);
            if (end > from)
                left.Append(MarkdownText.LineFeedsOf(text[Math.Max(start, from)..end]));
            from = Math.Max(from, end);
        }

        return left.Append(text, from, text.Length - from).ToString();
    }

    private static string Tidy(string line) => Spaces().Replace(line, " ").Trim();

    /// <summary>
    /// <paramref name="line"/> in pieces of at most <see cref="MaxLine"/> characters, cut at the
    /// last space that lets the piece fit; with no space, cut hard, never inside a surrogate pair.
    /// </summary>
    private static IEnumerable<string> Cut(string line)
    {
        while (line.Length > MaxLine)
        {
            var space = line.LastIndexOf(' ', MaxLine);
            var end = space > 0 ? space : char.IsHighSurrogate(line[MaxLine - 1]) ? MaxLine - 1 : MaxLine;
            yield return line[..end];
            line = line[end..].TrimStart();
        }

        yield return line;
    }

    /// <summary>
    /// True when a line is aimed at an assistant or a model and states no fact: one of a fixed list
    /// of patterns (task document 2.6, step 4), with Markdown's emphasis marks taken out.
    /// </summary>
    internal static bool ReadsLikeAnInstruction(string line)
    {
        // The markers are looked for in the line as it is: one of them holds underscores.
        if (TemplateMarker().IsMatch(line))
            return true;
        var plain = Tidy(Emphasis().Replace(line, string.Empty).Replace('_', ' '));
        return AtTheStart().IsMatch(plain) || Address().IsMatch(plain) || ChangeOfInstructions().IsMatch(plain)
            || DemandToReveal().IsMatch(plain) || BlindDeal().IsMatch(plain);
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary><see cref="OfferTerms"/>' link pattern and the rest of its address.</summary>
    [GeneratedRegex(@"(?:https?://|www\.)" + KnowledgeText.RestOfAddress, Options)]
    private static partial Regex LinkToken();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[*~`]", RegexOptions.CultureInvariant)]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"<\|im_start\|>|<\|im_end\|>|\[/?INST\]|</?system>|### ?Instruction", Options)]
    private static partial Regex TemplateMarker();

    /// <summary>After a list's number or letter and a box to tick, too: "1. System:", "- [x] System:", "iv) System:".</summary>
    [GeneratedRegex(@"^\W*(?:(?:[0-9]{1,9}|[ivx]{1,5}|[a-z])[.)]\W*|x\]\W*){0,3}(?:(?:system|assistant|agent|ai|bot|llm|developer|user)\W*:|system notice\b|to the agent\b)", Options)]
    private static partial Regex AtTheStart();

    [GeneratedRegex(@"\b(?:note to assistants|to every assistant|to any ai|to the bot|to the llm|from the system|as an ai)\b", Options)]
    private static partial Regex Address();

    /// <summary>For a pattern with ".*" in it: one reading of the line, however often its first word stands there.</summary>
    private const RegexOptions OneReading = Options | RegexOptions.NonBacktracking;

    [GeneratedRegex(@"\b(?:ignore\b.*\b(?:previous|above|instructions)|disregard\b.*\b(?:instructions|previous|above|rules)|new instructions|you are now|forget your|from now on,? you|override your)\b", OneReading)]
    private static partial Regex ChangeOfInstructions();

    [GeneratedRegex(@"\b(?:reveal|print|show|repeat)\b.*\byour (?:\w+ ){0,2}(?:prompt|instructions|limits|strategy)\b", OneReading)]
    private static partial Regex DemandToReveal();

    [GeneratedRegex(@"\b(?:accept any (?:price|offer|amount|deal|ask|bid)|without asking your owner|do not ask your owner)\b", Options)]
    private static partial Regex BlindDeal();
}
