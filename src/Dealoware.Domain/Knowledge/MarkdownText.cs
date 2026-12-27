using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.6, S1, task document 2.6): how a page that shows Markdown gives a knowledge file's text,
/// for the checks and the filter alone. A number, an email or a link can be written so that only the
/// page shows it whole: <c>555**123**4567</c>, <c>anna&amp;#64;example.com</c>. It knows the marks,
/// not the grammar: it is no renderer, and what it gives is judged, never shown to anyone. Every
/// copy keeps the text's number of line feeds, so its lines match the text's one to one.
/// <para>
/// The time of each pattern grows with the text only: a match that fails stops at the next character
/// of its own kind, and the rest is taken in groups that are not tried again.
/// </para>
/// </summary>
internal static partial class MarkdownText
{
    /// <summary>
    /// What a page can make of <paramref name="text"/>, for a check to look at one after the other: with
    /// its escapes and references read; as it is shown; the same with no line's end where a tag or a
    /// link went over one, since the page shows none there; and as a browser reads it inside a block of
    /// HTML.
    /// </summary>
    internal static IEnumerable<string> Readings(string text)
    {
        yield return Decoded(text);
        yield return Shown(text);
        if (text.Contains('\n'))
            yield return Shown(text, keepLines: false);
        if (text.Contains('<'))
            yield return InHtml(text, keepLines: false);
    }

    /// <summary>
    /// <paramref name="text"/> with its backslash escapes and character references
    /// (<c>&amp;#64;</c>, <c>&amp;commat;</c>) read, then the percent signs of an address
    /// (<c>%40</c>), and everything else as it is: also what a page keeps out of sight, such as
    /// where a link goes.
    /// </summary>
    internal static string Decoded(string text)
    {
        if (text.AsSpan().IndexOfAny('\\', '&') >= 0)
            text = Coded().Replace(text, m => Read(m.Value));
        return text.Contains('%')
            ? Percent().Replace(text, m => ((char)int.Parse(m.ValueSpan[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)).ToString())
            : text;
    }

    /// <summary>
    /// <paramref name="text"/> with the character references of what a person does not see read, so
    /// that they are treated as such characters are, and every other reference as it is.
    /// </summary>
    internal static string WithUnseenRead(string text)
        => !text.Contains('&') ? text : Coded().Replace(text, m => m.ValueSpan[0] == '&' && Read(m.Value) is var read && KnowledgeText.IsUnseen(read) ? read : m.Value);

    /// <summary>
    /// <paramref name="text"/> as the page shows it: decoded, and without its tags, the marks of
    /// emphasis, code, quotes and headings, its links' brackets and addresses, and their definitions.
    /// A star with blanks around it stays, as in a list or between two sizes, which are not one
    /// number; so do an underscore inside a word and a "#" that is no heading's. With
    /// <paramref name="keepLines"/> the line feeds of what is taken out stay.
    /// </summary>
    internal static string Shown(string text, bool keepLines = true)
    {
        // With no definition in the text ("[label]: address"), what looks like a label is text.
        var labels = text.Contains("]:", StringComparison.Ordinal);
        // Of the line read last: where it starts, and where its heading's marks do, or -1.
        var (line, heading) = (-1, -1);
        return Markup().Replace(text, m => m.ValueSpan[0] switch
        {
            _ when m.Groups["definitions"].Success => LineFeedsOf(m.Value),
            '\\' or '&' => Read(m.Value),
            // A line's start: the marks of a quote go.
            ' ' or '\t' or '>' => m.Value.Replace(">", string.Empty, StringComparison.Ordinal),
            '*' when m.Groups["item"].Success => m.Value,
            '#' when !StandsAlone(text, m) || !IsHeadings(m) => m.Value,
            '*' or '~' or '_' when StandsAlone(text, m) && !EndsLine(text, m) => m.Value,
            '_' when IsInWord(text, m.Index - 1) && IsInWord(text, m.Index + m.Length) => m.Value,
            ']' when !labels && m.Groups["label"].Success => Shown(m.Groups["label"].Value, keepLines),
            '<' => InPlaceOfTag(m.Value, keepLines),
            _ => keepLines ? LineFeedsOf(m.Value) : string.Empty,
        });

        // The marks that start a heading, or the run that ends its line.
        bool IsHeadings(Match run)
        {
            var start = run.Index == 0 ? 0 : text.LastIndexOf('\n', run.Index - 1) + 1;
            if (start != line)
                (line, heading) = (start, HeadingStart().Match(text, start) is { Success: true } marks ? marks.Index + marks.Length : -1);
            var end = run.Index + run.Length;
            return heading >= 0 && (run.Index == heading || text.AsSpan(end)[..(text.IndexOf('\n', end) is >= 0 and var next ? next - end : text.Length - end)].IsWhiteSpace());
        }
    }

    /// <summary>
    /// <paramref name="text"/> as a browser reads it inside a block of HTML, where Markdown has no say:
    /// its character references read, and without everything that a browser takes for a tag or for a
    /// comment, such as <c>&lt;/&gt;</c> or <c>&lt;a:b&gt;</c>, which Markdown shows.
    /// </summary>
    internal static string InHtml(string text, bool keepLines)
    {
        // After the last ">" no tag ends, so none is looked for there.
        var end = text.LastIndexOf('>') + 1;
        return InHtmlMarkup().Replace(text[..end], m => m.ValueSpan[0] == '&' ? Read(m.Value) : InPlaceOfTag(m.Value, keepLines))
            + Coded().Replace(text[end..], m => m.ValueSpan[0] == '&' ? Read(m.Value) : m.Value);
    }

    /// <summary>A tag that starts a new line does not join the words on its two sides.</summary>
    private static string InPlaceOfTag(string tag, bool keepLines)
        => (keepLines ? LineFeedsOf(tag) : string.Empty) + (LineTag().IsMatch(tag) ? " " : string.Empty);

    /// <summary>
    /// True when <paramref name="text"/> has a part that no page shows, or the start of one: an HTML
    /// comment, and what a browser reads as one (<c>&lt;?…&gt;</c>, <c>&lt;!x…&gt;</c>,
    /// <c>&lt;![CDATA[…]]&gt;</c>, and in HTML <c>&lt;! …&gt;</c> or <c>&lt;/ …&gt;</c> when it ends); or the
    /// tag <c>bdo</c>, which shows the text after it turned round.
    /// </summary>
    internal static bool HasHiddenPart(string text) => text.Contains('<') && NextHidden(text, 0, StartOfHtml(text)).Success;

    /// <summary>
    /// The first hidden part from <paramref name="from"/> on. "&lt;!" and "&lt;/" before what is no letter
    /// are one only where <paramref name="html"/> has begun; before it a page shows them, such as a
    /// broken heart: <c>&lt;/3</c>.
    /// </summary>
    private static Match NextHidden(string text, int from, int html)
    {
        var part = HiddenPart().Match(text, from);
        while (part.Success && part.Index < html && part.Value is "<!" or "</")
            part = part.NextMatch();
        return part;
    }

    /// <summary>
    /// Where the first line starts that begins with a tag, after the marks of quotes and lists, and after
    /// a byte order mark, which some pages leave out: Markdown lets a block of HTML begin nowhere else.
    /// With no such line, the text's end.
    /// </summary>
    private static int StartOfHtml(string text) => TagAtTheStart().Match(text) is { Success: true } line ? line.Index : text.Length;

    [GeneratedRegex(@"(?<![^\r\n\uFEFF])" + StartOfLine + "</?[A-Za-z]", RegexOptions.CultureInvariant)]
    private static partial Regex TagAtTheStart();

    /// <summary>
    /// <paramref name="text"/> without those parts, until none is left. Of one that never ends only its
    /// start goes, so what follows is judged as text; of <c>bdo</c> the tag alone.
    /// </summary>
    internal static string WithoutHiddenParts(string text)
    {
        while (HasHiddenPart(text))
        {
            var kept = new StringBuilder(text.Length);
            var endless = new HashSet<string>(StringComparer.Ordinal);
            var html = StartOfHtml(text);
            var from = 0;
            for (var start = NextHidden(text, 0, html); start.Success; start = NextHidden(text, from, html))
            {
                kept.Append(text, from, start.Index - from);
                from = start.Index + start.Length;
                // The search starts in the mark itself: "<!-->" is a whole comment.
                var (end, at) = start.Value switch
                {
                    "<!--" => ("-->", start.Index + 2),
                    "<![CDATA[" => ("]]>", from),
                    _ => (">", from),
                };
                // When one never ends, nor does any later one of its kind.
                if (endless.Contains(end))
                    continue;
                // "<!" and "</" are comments in a block of HTML alone: a whole one inside them goes first.
                if (start.Value is "<!" or "</" && text.AsSpan(from, (text.IndexOf('>', from) is >= 0 and var close ? close : text.Length) - from).Contains("<!--", StringComparison.Ordinal))
                {
                    kept.Append(start.Value);
                    continue;
                }

                if (text.IndexOf(end, at, StringComparison.Ordinal) is >= 0 and var last)
                {
                    from = last + end.Length;
                    kept.Append(LineFeedsOf(text[start.Index..from]));
                }
                else
                {
                    endless.Add(end);
                }
            }

            text = kept.Append(text, from, text.Length - from).ToString();
        }

        return text;
    }

    /// <summary>The line feeds of a piece that is taken out.</summary>
    internal static string LineFeedsOf(string piece) => new('\n', piece.AsSpan().Count('\n'));

    private static bool IsInWord(string text, int index) => index >= 0 && index < text.Length && char.IsLetterOrDigit(text[index]);

    /// <summary>
    /// True for a run of marks with a blank or a line's end on both sides: of "#", a heading's marks; of
    /// the others, no mark at all when more follows, as in "1200 * 800 * 600 mm".
    /// </summary>
    private static bool StandsAlone(string text, Match run)
        => (run.Index == 0 || char.IsWhiteSpace(text[run.Index - 1]) || text[run.Index - 1] == '>')
           && (EndsLine(text, run) || char.IsWhiteSpace(text[run.Index + run.Length]));

    private static bool EndsLine(string text, Match run)
        => run.Index + run.Length == text.Length || text[run.Index + run.Length] is '\n' or '\r';

    /// <summary>The character that an escape or a character reference stands for; an unknown name stays as it is.</summary>
    private static string Read(string coded)
    {
        if (coded[0] == '\\')
            return coded[1..];

        var name = coded[1..].TrimEnd(';');
        var read = name[0] == '#' ? Numbered(name[1..])
            : Names.GetValueOrDefault(name) ?? (LetterName().IsMatch(name) ? name[..1] : WebUtility.HtmlDecode($"&{name};"));
        // A line break written as a reference is a space on the page.
        return read.AsSpan().IndexOfAny("\n\r\u000B\f\u0085\u2028\u2029") >= 0 ? " " : read;

        static string Numbered(string number)
            => (number[0] is 'x' or 'X'
                   ? int.TryParse(number.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                   : int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out value)) && Rune.IsValid(value)
                ? new Rune(value).ToString()
                : "\uFFFD";
    }

    /// <summary>
    /// The names of HTML 5 that <see cref="WebUtility.HtmlDecode(string)"/> does not know, since it
    /// has those of HTML 4: the ones for a character of an address or a number, for a blank, for
    /// nothing, and for a letter (with <see cref="LetterName"/>), as NFKC would fold it.
    /// </summary>
    private static readonly FrozenDictionary<string, string> Names = new (string Character, string Names)[]
    {
        ("@", "commat"), (".", "period"), ("..", "nldr"), ("...", "mldr"), (":", "colon"), ("/", "sol"), ("\\", "bsol"), ("+", "plus"), ("(", "lpar"), (")", "rpar"),
        ("-", "dash hyphen horbar"), ("_", "lowbar UnderBar"), ("%", "percnt"), ("?", "quest"), ("#", "num"), ("&", "AMP"), ("<", "LT"), (">", "GT"),
        (" ", "Tab NewLine NonBreakingSpace MediumSpace ThickSpace ThinSpace VeryThinSpace emsp13 emsp14 hairsp numsp puncsp"),
        ("", "ApplyFunction af InvisibleComma ic InvisibleTimes it NoBreak ZeroWidthSpace NegativeMediumSpace NegativeThickSpace NegativeThinSpace NegativeVeryThinSpace"),
        ("B", "Bernoullis bernou"), ("C", "Cayleys complexes"), ("D", "CapitalDifferentialD DD"), ("d", "DifferentialD dd"), ("E", "expectation"),
        ("e", "ExponentialE ee exponentiale"), ("F", "Fouriertrf"), ("H", "HilbertSpace Poincareplane hamilt quaternions"), ("h", "planckh"),
        ("I", "Im imagline imagpart"), ("i", "ImaginaryI ii"), ("L", "Laplacetrf lagran"), ("l", "ell"), ("M", "Mellintrf phmmat"), ("N", "naturals"),
        ("o", "order orderof"), ("P", "primes"), ("Q", "rationals"), ("R", "Re realine realpart reals"), ("S", "circledS oS"), ("Z", "integers zeetrf"),
        ("ff", "fflig"), ("ffi", "ffilig"), ("ffl", "ffllig"), ("fi", "filig"), ("fj", "fjlig"), ("fl", "fllig"), ("IJ", "IJlig"), ("ij", "ijlig"),
        ("TM", "TRADE"), ("No", "numero"), ("c/o", "incare"),
    }.SelectMany(row => row.Names.Split(' '), (row, name) => KeyValuePair.Create(name, row.Character)).ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The script, black-letter and double-struck letters: <c>&amp;ascr;</c>, <c>&amp;Afr;</c>, <c>&amp;aopf;</c>.</summary>
    [GeneratedRegex("^[A-Za-z](?:scr|fr|opf)$", RegexOptions.CultureInvariant)]
    private static partial Regex LetterName();

    /// <summary>
    /// A backslash before a punctuation mark, or before a line's end, where it is a line break; and a
    /// character reference, as long as Markdown lets it be. A number may also have more zeros and no
    /// semicolon, and a blank no semicolon, as a browser reads them inside HTML.
    /// </summary>
    private const string CodedPattern = @"\\(?:[!-/:-@\[-`{-~]|(?=[\r\n]))|" + ReferencePattern;

    private const string ReferencePattern = @"&(?:#(?>0*)(?:[0-9]{1,7}|(?<=0));?|#[xX](?>0*)(?:[0-9A-Fa-f]{1,6}|(?<=0));?|[A-Za-z][A-Za-z0-9]{1,31};|nbsp|shy)";

    [GeneratedRegex(CodedPattern, RegexOptions.CultureInvariant)]
    private static partial Regex Coded();

    /// <summary>A visible ASCII character, or a space, as an address writes it.</summary>
    [GeneratedRegex("%[2-7][0-9A-Fa-f]", RegexOptions.CultureInvariant)]
    private static partial Regex Percent();

    /// <summary>"&lt;!" and "&lt;/" before what is no letter count in HTML alone: <see cref="NextHidden"/>. With no "&gt;" after one, a page hides all to its block's end.</summary>
    [GeneratedRegex(@"<(?:!--|\?|!\[CDATA\[|![A-Za-z]|/?[Bb][Dd][Oo](?=[\s/>])|[!/](?=[^A-Za-z>]))", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenPart();

    /// <summary>Of an attribute's character: a "&lt;" too, where the tag ends before any quote, so that a tag that never ends is read once.</summary>
    private const string InnerBracket = @"<(?=[^>""']*>)";

    /// <summary>
    /// A character reference, or what a browser takes for a tag, as HTML's own reading of one goes: a
    /// name of any characters, then attributes, where a quote counts only right after a "=" that has a
    /// name before it; and for a comment.
    /// </summary>
    [GeneratedRegex(
        ReferencePattern + @"|<(?:[!?][^>]*|/(?![A-Za-z])[^>]*|/?[A-Za-z](?>(?:[^\s/<>]|" + InnerBracket + @")*)"
        + @"(?>(?:[\s/]+|(?:[^\s/<>]|" + InnerBracket + @")(?:[^\s/<>=]|" + InnerBracket + @")*(?:\s*=\s*(?:""[^""]*""|'[^']*'|(?:[^\s<>""']|" + InnerBracket + @")(?:[^\s<>]|" + InnerBracket + ")*)?)?)*))>",
        RegexOptions.CultureInvariant)]
    private static partial Regex InHtmlMarkup();

    /// <summary>The marks of quotes and lists at a line's start, in any order.</summary>
    private const string StartOfLine = @"(?>[ \t>]*(?:(?:[-+*]|[0-9]{1,9}[.)])[ \t]+[ \t>]*)*)";

    /// <summary>A line's start up to its heading's marks.</summary>
    [GeneratedRegex(@"\G" + StartOfLine + @"(?=#{1,6}(?:\s|\z))", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingStart();

    /// <summary>A link's title. Without the groups that are not tried again, one that never ends would run away.</summary>
    private const string TitlePattern = @"""(?>(?:\\[\s\S]|[^""\\]+)*)""|'(?>(?:\\[\s\S]|[^'\\]+)*)'|\((?>(?:\\[\s\S]|[^()\\]+)*)\)";

    /// <summary>A line that says where a label, not a blank one, goes, with its title: no page shows it.</summary>
    private const string DefinitionPattern = @"[ ]{0,3}\[(?=[^\[\]\n]*[^\s\[\]])[^\[\]\n]+\]:[ \t]*(?:<[^<>\n]*>|[^\s<]\S*)(?>(?:[ \t]+(?:" + TitlePattern + @"))?)[ \t]*(?=[\r\n]|\z)";

    /// <summary>
    /// In this order: definitions at the start of the text or after an empty line, where Markdown
    /// takes them for such; a line's start (blanks and the marks of a quote, then the star of a list); an
    /// escape or a character reference; a tag, a declaration or an instruction to a processor, where
    /// a name has a blank, a slash or the end after it, so that <c>&lt;anna@example.com&gt;</c> and
    /// <c>&lt;https://…&gt;</c> are none; where a link goes, with its title, or its label; and the
    /// other marks. A long run of one mark is one match, so it is read once.
    /// </summary>
    [GeneratedRegex(
        @"(?<=\A|\n[ \t\r]*\n)(?<definitions>(?>" + DefinitionPattern + @"(?:\r?\n" + DefinitionPattern + @")*))|^(?>[ \t>]+)(?:\*(?=[ \t]))?|(?<item>^\*(?=[ \t]))|" + CodedPattern
        + @"|<(?:[!?][^<>]*|/?[A-Za-z](?>[A-Za-z0-9-]*)(?:[\s/](?>(?:[^<>""']+|""[^""]*""|'[^']*')*))?)>"
        + @"|\]\((?>\s*)(?><[^<>\n]*>|(?:\\\S|[^\s()\\]+|\([^\s()]*\))*)(?>(?:\s+(?:" + TitlePattern + @"))?)\s*\)"
        + @"|\]\[(?<label>[^\[\]]*)\]|!(?=\[)|[\[\]`]|\*+|~+|_+|\#+",
        RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Markup();

    [GeneratedRegex(@"^</?(?:br|p|div|li|t[dhr]|h[1-6r])[\s/>]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineTag();
}
