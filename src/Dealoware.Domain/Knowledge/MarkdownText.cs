using System.Collections.Frozen;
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
    private const string CommentStart = "<!--";
    private const string CommentEnd = "-->";

    /// <summary>
    /// <paramref name="text"/> with its backslash escapes and character references
    /// (<c>&amp;#64;</c>, <c>&amp;commat;</c>) read, and everything else as it is: also what a page
    /// keeps out of sight, such as where a link goes.
    /// </summary>
    internal static string Decoded(string text)
        => text.AsSpan().IndexOfAny('\\', '&') < 0 ? text : Coded().Replace(text, m => Read(m.Value));

    /// <summary>
    /// <paramref name="text"/> as the page shows it: decoded, and without its tags, the marks of
    /// emphasis, code and quotes, and its links' brackets and addresses. A star that starts a list's
    /// line stays, so a list of sizes is not read as one number; so does an underscore inside a word.
    /// </summary>
    internal static string Shown(string text)
    {
        // With no definition in the text ("[label]: address"), what looks like a label is text.
        var labels = text.Contains("]:", StringComparison.Ordinal);
        return Markup().Replace(text, m => m.ValueSpan[0] switch
        {
            '\\' or '&' => Read(m.Value),
            // A line's start: the marks of a quote go.
            ' ' or '\t' or '>' => m.Value.Replace(">", string.Empty, StringComparison.Ordinal),
            '*' when m.Groups["item"].Success => m.Value,
            '_' when IsInWord(text, m.Index - 1) && IsInWord(text, m.Index + m.Length) => m.Value,
            ']' when !labels && m.Groups["label"].Success => Shown(m.Groups["label"].Value),
            // A tag that starts a new line does not join the words on its two sides.
            '<' when LineTag().IsMatch(m.Value) => LineFeedsOf(m.Value) + " ",
            _ => LineFeedsOf(m.Value),
        });
    }

    /// <summary>True when <paramref name="text"/> has an HTML comment, or the start of one: no page shows it.</summary>
    internal static bool HasComment(string text) => text.Contains(CommentStart, StringComparison.Ordinal);

    /// <summary>
    /// <paramref name="text"/> without its HTML comments, until none is left. Of a comment that never
    /// ends only the mark goes, so what follows it is judged as text.
    /// </summary>
    internal static string WithoutComments(string text)
    {
        while (HasComment(text))
        {
            var kept = new StringBuilder(text.Length);
            var from = 0;
            for (int start; (start = text.IndexOf(CommentStart, from, StringComparison.Ordinal)) >= 0;)
            {
                kept.Append(text, from, start - from);
                // From the mark's own dashes: "<!-->" is a whole comment.
                var end = text.IndexOf(CommentEnd, start + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    // Nor does any later one end.
                    kept.Append(text[start..].Replace(CommentStart, string.Empty, StringComparison.Ordinal));
                    from = text.Length;
                    break;
                }

                from = end + CommentEnd.Length;
                kept.Append(LineFeedsOf(text[start..from]));
            }

            text = kept.Append(text, from, text.Length - from).ToString();
        }

        return text;
    }

    /// <summary>The line feeds of a piece that is taken out.</summary>
    internal static string LineFeedsOf(string piece) => new('\n', piece.AsSpan().Count('\n'));

    private static bool IsInWord(string text, int index) => index >= 0 && index < text.Length && char.IsLetterOrDigit(text[index]);

    /// <summary>The character that an escape or a character reference stands for; an unknown name stays as it is.</summary>
    private static string Read(string coded)
    {
        if (coded[0] == '\\')
            return coded[1..];

        var name = coded[1..^1];
        var read = Names.GetValueOrDefault(name) ?? (LetterName().IsMatch(name) ? name[..1] : WebUtility.HtmlDecode(coded));
        // A line break written as a reference is a space on the page.
        return read.AsSpan().IndexOfAny("\n\r\u000B\f\u0085\u2028\u2029") >= 0 ? " " : read;
    }

    /// <summary>
    /// The names of HTML 5 that <see cref="WebUtility.HtmlDecode(string)"/> does not know, since it
    /// has those of HTML 4: the ones for a character of an address or a number, for a blank, for
    /// nothing, and for a letter (with <see cref="LetterName"/>), as NFKC would fold it.
    /// </summary>
    private static readonly FrozenDictionary<string, string> Names = new (string Character, string Names)[]
    {
        ("@", "commat"), (".", "period"), ("..", "nldr"), (":", "colon"), ("/", "sol"), ("\\", "bsol"), ("+", "plus"), ("(", "lpar"), (")", "rpar"),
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
    /// character reference, as long as Markdown lets it be.
    /// </summary>
    private const string CodedPattern = @"\\(?:[!-/:-@\[-`{-~]|(?=[\r\n]))|&(?:#[0-9]{1,7}|#[xX][0-9A-Fa-f]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});";

    [GeneratedRegex(CodedPattern, RegexOptions.CultureInvariant)]
    private static partial Regex Coded();

    /// <summary>A link's title. Without the groups that are not tried again, one that never ends would run away.</summary>
    private const string TitlePattern = @"""(?>(?:\\[\s\S]|[^""\\]+)*)""|'(?>(?:\\[\s\S]|[^'\\]+)*)'|\((?>(?:\\[\s\S]|[^()\\]+)*)\)";

    /// <summary>
    /// In this order: a line's start (blanks and the marks of a quote, then the star of a list); an
    /// escape or a character reference; a tag, a declaration or an instruction to a processor, where
    /// a name has a blank, a slash or the end after it, so that <c>&lt;anna@example.com&gt;</c> and
    /// <c>&lt;https://…&gt;</c> are none; where a link goes, with its title, or its label; and the
    /// other marks.
    /// </summary>
    [GeneratedRegex(
        @"^(?>[ \t>]+)(?:\*(?=[ \t]))?|(?<item>^\*(?=[ \t]))|" + CodedPattern
        + @"|<(?:[!?][^<>]*|/?[A-Za-z](?>[A-Za-z0-9-]*)(?:[\s/](?>(?:[^<>""']+|""[^""]*""|'[^']*')*))?)>"
        + @"|\]\((?>\s*)(?><[^<>\n]*>|(?:\\\S|[^\s()\\]+|\([^\s()]*\))*)(?>(?:\s+(?:" + TitlePattern + @"))?)\s*\)"
        + @"|\]\[(?<label>[^\[\]]*)\]|!(?=\[)|[\[\]*~`]|_+",
        RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Markup();

    [GeneratedRegex(@"^</?(?:br|p|div|li|t[dhr]|h[1-6r])[\s/>]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineTag();
}
