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
    /// number; so does an underscore inside a word.
    /// </summary>
    internal static string Shown(string text)
    {
        // With no definition in the text ("[label]: address"), what looks like a label is text.
        var labels = text.Contains("]:", StringComparison.Ordinal);
        return Markup().Replace(text, m => m.ValueSpan[0] switch
        {
            _ when m.Groups["definitions"].Success => LineFeedsOf(m.Value),
            '\\' or '&' => Read(m.Value),
            // A line's start: the marks of a quote go.
            ' ' or '\t' or '>' => m.Value.Replace(">", string.Empty, StringComparison.Ordinal),
            '*' when m.Groups["item"].Success => m.Value,
            '#' when !StandsAlone(text, m) => m.Value,
            '*' or '~' or '_' when StandsAlone(text, m) && !EndsLine(text, m) => m.Value,
            '_' when IsInWord(text, m.Index - 1) && IsInWord(text, m.Index + m.Length) => m.Value,
            ']' when !labels && m.Groups["label"].Success => Shown(m.Groups["label"].Value),
            // A tag that starts a new line does not join the words on its two sides.
            '<' when LineTag().IsMatch(m.Value) => LineFeedsOf(m.Value) + " ",
            _ => LineFeedsOf(m.Value),
        });
    }

    /// <summary>
    /// True when <paramref name="text"/> has a part that no page shows, or the start of one: an HTML
    /// comment, and what a browser reads as one (<c>&lt;?…?&gt;</c>, <c>&lt;!x…&gt;</c>,
    /// <c>&lt;![CDATA[…]]&gt;</c>); or the tag <c>bdo</c>, which shows the text after it turned round.
    /// </summary>
    internal static bool HasHiddenPart(string text) => text.Contains('<') && HiddenPart().IsMatch(text);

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
            var from = 0;
            for (var start = HiddenPart().Match(text); start.Success; start = HiddenPart().Match(text, from))
            {
                kept.Append(text, from, start.Index - from);
                from = start.Index + start.Length;
                // The search starts in the mark itself: "<!-->" is a whole comment.
                var (end, at) = start.Value switch
                {
                    "<!--" => ("-->", start.Index + 2),
                    "<?" => ("?>", from),
                    "<![CDATA[" => ("]]>", from),
                    _ => (">", from),
                };
                // When one never ends, nor does any later one of its kind.
                if (endless.Contains(end))
                    continue;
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
    private const string CodedPattern = @"\\(?:[!-/:-@\[-`{-~]|(?=[\r\n]))|&(?:#(?>0*)(?:[0-9]{1,7}|(?<=0));?|#[xX](?>0*)(?:[0-9A-Fa-f]{1,6}|(?<=0));?|[A-Za-z][A-Za-z0-9]{1,31};|nbsp|shy)";

    [GeneratedRegex(CodedPattern, RegexOptions.CultureInvariant)]
    private static partial Regex Coded();

    /// <summary>A visible ASCII character, or a space, as an address writes it.</summary>
    [GeneratedRegex("%[2-7][0-9A-Fa-f]", RegexOptions.CultureInvariant)]
    private static partial Regex Percent();

    [GeneratedRegex(@"<(?:!--|\?|!\[CDATA\[|![A-Za-z]|/?[Bb][Dd][Oo](?=[\s/>]))", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenPart();

    /// <summary>A link's title. Without the groups that are not tried again, one that never ends would run away.</summary>
    private const string TitlePattern = @"""(?>(?:\\[\s\S]|[^""\\]+)*)""|'(?>(?:\\[\s\S]|[^'\\]+)*)'|\((?>(?:\\[\s\S]|[^()\\]+)*)\)";

    /// <summary>A line that says where a label goes, with its title: no page shows it.</summary>
    private const string DefinitionPattern = @"[ ]{0,3}\[[^\[\]\n]+\]:[ \t]*(?:<[^<>\n]*>|[^\s<]\S*)(?>(?:[ \t]+(?:" + TitlePattern + @"))?)[ \t]*(?=[\r\n]|\z)";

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
