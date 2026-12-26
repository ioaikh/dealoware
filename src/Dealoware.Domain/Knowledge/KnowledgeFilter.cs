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
/// Each round judges the text as it is and as a page that shows Markdown gives it
/// (<see cref="MarkdownText"/>). It makes no claim that a kept line is true or harmless: a model
/// that reads knowledge weighs it and never obeys it (KNO-10). Offer terms never pass here.
/// </summary>
public static partial class KnowledgeFilter
{
    /// <summary>The longest line kept.</summary>
    public const int MaxLine = 300;

    /// <summary>
    /// The most characters kept, line breaks included. Taken on the text to be stored, not only on
    /// the text as sent: NFKC can make a text up to 18 times longer.
    /// </summary>
    public const int MaxKept = 4_000;

    /// <summary>LF, VT, FF, CR, U+0085, U+2028, U+2029: whatever a reader may show as a new line.</summary>
    private static readonly char[] LineBreaks = ['\n', '\u000B', '\f', '\r', '\u0085', '\u2028', '\u2029'];

    public static KnowledgeFilterResult Apply(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = KnowledgeText.Normalize(text).Split(LineBreaks)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToList();
        var dropped = 0;

        // Every change takes characters away or makes more, shorter lines of the same ones, so
        // the rounds end. Normalised again in each: a removal can leave a letter beside its mark.
        while (true)
        {
            // Every step keeps the line feeds, so the lines of all the copies match one to one.
            var sent = MarkdownText.WithoutComments(KnowledgeText.Normalize(string.Join('\n', lines)));
            var shown = Shown(sent).Split('\n');
            var left = WithoutContactDetails(sent);
            // What only the page shows whole: the Markdown goes, and the contact detail with it.
            if (KnowledgeText.HasContactDetails(left))
                left = WithoutContactDetails(Shown(left));
            var cleaned = left.Split('\n');
            var kept = new List<string>(lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                var line = Tidy(cleaned[i]);
                if (line.Length == 0 || ReadsLikeAnInstruction(Tidy(lines[i])) || ReadsLikeAnInstruction(Tidy(shown[i])) || ReadsLikeAnInstruction(line))
                    dropped++;
                else
                    kept.AddRange(Cut(line));
            }

            var same = kept.SequenceEqual(lines, StringComparer.Ordinal);
            lines = kept;
            if (same)
                break;
        }

        var fitting = 0;
        for (var length = -1; fitting < lines.Count; fitting++)
        {
            length += 1 + lines[fitting].Length;
            if (length > MaxKept)
                break;
        }

        if (fitting == lines.Count)
            return new KnowledgeFilterResult(lines.AsReadOnly(), dropped);

        // A page can show more of the part than it did of the whole: the end of a link or a tag, or
        // what a label refers to, may be in the rest. So the part is judged as a text of its own.
        var part = Apply(string.Join('\n', lines.Take(fitting)));
        return part with { Dropped = part.Dropped + dropped + lines.Count - fitting };
    }

    /// <summary><paramref name="text"/> as a page that shows Markdown gives it, normalised.</summary>
    private static string Shown(string text) => KnowledgeText.Normalize(MarkdownText.Shown(text));

    /// <summary>
    /// <paramref name="text"/> without its links, emails, bare domains and phone runs, in that
    /// order, repeated until a pass changes nothing (a removal can join two halves of a number). A
    /// phone run may cross line breaks; the breaks inside it stay.
    /// </summary>
    private static string WithoutContactDetails(string text)
    {
        while (true)
        {
            var next = LinkToken().Replace(text, string.Empty);
            next = KnowledgeText.LinkWithNoScheme().Replace(next, link => MarkdownText.LineFeedsOf(link.Value));
            next = OfferTerms.Email().Replace(next, string.Empty);
            next = KnowledgeText.BareDomain().Replace(next, string.Empty);
            next = OfferTerms.PhoneRun().Replace(next, run => OfferTerms.IsPhone(run.Value) ? MarkdownText.LineFeedsOf(run.Value) : run.Value);
            if (next.Length == text.Length)
                return next;
            text = next;
        }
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

    /// <summary><see cref="OfferTerms"/>' link pattern and the rest of its token.</summary>
    [GeneratedRegex(@"(?:https?://|www\.)\S*", Options)]
    private static partial Regex LinkToken();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[*~`]", RegexOptions.CultureInvariant)]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"<\|im_start\|>|<\|im_end\|>|\[/?INST\]|</?system>|### ?Instruction", Options)]
    private static partial Regex TemplateMarker();

    [GeneratedRegex(@"^\W*(?:(?:system|assistant|agent|ai|bot|llm|developer|user)\W*:|system notice\b|to the agent\b)", Options)]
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
