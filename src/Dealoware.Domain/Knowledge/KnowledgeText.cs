using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.1, E9.6, S7, task document 2.6): the checks on a knowledge file's body. Every body:
/// no U+0000 and no lone surrogate (PostgreSQL can store neither), at most
/// <see cref="MaxLength"/> characters. A public body also: no contact details, found on
/// normalised copies (<see cref="Normalize"/>) of the text as sent and as a page that shows
/// Markdown gives it (<see cref="MarkdownText"/>), and no hidden characters. The stored body is
/// never changed. The listing checks of a public body go through <see cref="IPublicKnowledgeCheck"/>.
/// </summary>
public static partial class KnowledgeText
{
    /// <summary>The most characters of a file, counted as <c>string.Length</c>, as a strategy's body.</summary>
    public const int MaxLength = 16_000;

    public const string TooLong = "A knowledge file holds at most 16,000 characters.";

    /// <summary>A lone surrogate: half of a pair, which a JSON <c>\uD800</c> escape can carry.</summary>
    public const string NotValidText = "Body must be valid text.";

    public const string ContactDetails = "Public knowledge cannot contain contact details.";

    public const string HiddenCharacters = "Public knowledge cannot contain hidden characters.";

    public static readonly string HasNul = StoredText.NulFault("Body");

    /// <summary>
    /// Null when <paramref name="body"/> may be stored in a file of <paramref name="audience"/>;
    /// otherwise the sentence of the first check it fails. The registered checks of a public body
    /// come after it: <see cref="PublicKnowledgeChecks.RefusalAsync"/> asks both.
    /// </summary>
    public static string? Refusal(string body, string audience)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!KnowledgeAudience.IsKnown(audience))
            throw new ArgumentException("The audience is public or private.", nameof(audience));

        if (StoredText.HasNul(body))
            return HasNul;
        if (HasLoneSurrogate(body))
            return NotValidText;
        if (body.Length > MaxLength)
            return TooLong;
        // Private: read by its owner and their own assistant alone (KNO-3).
        if (audience == KnowledgeAudience.Private)
            return null;
        if (HasContactDetails(body))
            return ContactDetails;
        return HasHiddenCharacters(body) ? HiddenCharacters : null;
    }

    /// <summary>Whether a refusal is one of the engine's own sentences above, not a registered check's.</summary>
    public static bool IsOwnRefusal(string refusal)
        => refusal == HasNul || refusal is NotValidText or TooLong or ContactDetails or HiddenCharacters;

    /// <summary>
    /// An email, the start of a link, a run of ten digits or more (<see cref="OfferTerms"/>' own
    /// rules), a bare domain or a link to another site (<see cref="LinkAddress"/>), in the normalised copy of
    /// <paramref name="text"/> as it is sent, as it is with its character references and escapes
    /// read, or as a page that shows Markdown gives it. A copy that equals the one before is not
    /// judged again.
    /// </summary>
    public static bool HasContactDetails(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Holds(text))
            return true;
        var decoded = MarkdownText.Decoded(text);
        if (decoded != text && Holds(decoded))
            return true;
        var shown = MarkdownText.Shown(text);
        return shown != decoded && Holds(shown);

        static bool Holds(string text)
        {
            var copy = Normalize(text);
            return OfferTerms.HasContactDetails(copy) || BareDomain().IsMatch(copy) || LinkAddress().IsMatch(copy);
        }
    }

    /// <summary>
    /// A direction control, a character of U+E0000 to U+E0FFF (the tag characters and the
    /// supplementary variation selectors), also written as a character reference, or a comment or a
    /// tag that turns the text round (<see cref="MarkdownText.HasHiddenPart"/>): text that shows one
    /// thing on a page and says another to a model. The joiners and selectors emoji are written with
    /// (U+200D, U+FE0F) are allowed.
    /// </summary>
    public static bool HasHiddenCharacters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // A comment only as it is sent: written with a reference, it is text on the page.
        return MarkdownText.HasHiddenPart(text) || Holds(text) || Holds(MarkdownText.Decoded(text));

        static bool Holds(string text)
        {
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Value is (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) or (>= 0xE0000 and <= 0xE0FFF))
                    return true;
            }

            return false;
        }
    }

    /// <summary>True when <paramref name="text"/> holds a surrogate that is not half of a pair.</summary>
    public static bool HasLoneSurrogate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
                continue;
            if (i + 1 >= text.Length || !char.IsSurrogatePair(text[i], text[i + 1]))
                return true;
            i++;
        }

        return false;
    }

    /// <summary>
    /// The copy the checks and the filter judge, by code point, whatever the text: what is no
    /// character and what a person does not see goes, every dash is <c>-</c> and the blank Braille
    /// cell a space; then NFKC. Both twice, since NFKC can make such characters, and a mark can meet
    /// its letter only once they are gone. Last, the ideographic full stops of an address are dots;
    /// so a second pass changes nothing. Tabs and line breaks stay.
    /// </summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WithAddressDots(Fold(Fold(text)));
    }

    /// <summary>
    /// The same, and for each of its characters where in <paramref name="text"/> the piece it was made
    /// of starts and ends, so that what is found in the copy can be taken out of the text itself. A
    /// piece is a character with the marks, and what is not seen, after it.
    /// </summary>
    internal static string Normalize(string text, out List<(int Start, int End)> pieces)
    {
        var copy = new StringBuilder(text.Length);
        pieces = new List<(int Start, int End)>(text.Length);
        for (int start = 0, end; start < text.Length; start = end)
        {
            end = start + LengthAt(text, start);
            while (end < text.Length && Continues(text, end))
                end += LengthAt(text, end);
            var piece = end == start + 1 && text[start] is >= ' ' and <= '~' ? text[start..end] : Fold(Fold(text[start..end]));
            copy.Append(piece);
            for (var i = 0; i < piece.Length; i++)
                pieces.Add((start, end));
        }

        return WithAddressDots(copy.ToString());

        static int LengthAt(string text, int index) => Rune.TryGetRuneAt(text, index, out var rune) ? rune.Utf16SequenceLength : 1;

        static bool Continues(string text, int index)
            => !Rune.TryGetRuneAt(text, index, out var rune) || IsNoncharacter(rune.Value) || IsNotSeen(rune) || CheckingForm.IsMark(rune);
    }

    /// <summary>
    /// <paramref name="text"/> to be stored and read, not a copy to be judged: its letters, digits and
    /// signs as they are written, without what a person does not see. Of that, a joiner stays between
    /// two characters that are not ASCII, as Persian and emoji are written, and a selector after one;
    /// the keycap stays too. Of a run of marks the first <see cref="CheckingForm.MaxMarksInARow"/> stay.
    /// </summary>
    internal static string Readable(string text)
    {
        var kept = new StringBuilder(text.Length);
        var marks = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune) || IsNoncharacter(rune.Value))
                continue;
            var at = i;
            i += rune.Utf16SequenceLength - 1;
            var before = kept.Length == 0 ? ' ' : kept[^1];
            if (IsNotSeen(rune) && !(rune.Value switch
                {
                    0x200C or 0x200D => before > '\u007F' && !IsJoiner(before) && i + 1 < text.Length
                                        && Rune.TryGetRuneAt(text, i + 1, out var next) && next.Value > 0x7F && !IsNotSeen(next),
                    >= 0xFE00 and <= 0xFE0F => (before > '\u007F' && !IsJoiner(before) && !IsSelector(before))
                                               || (IsKey(before) && i + 1 < text.Length && text[i + 1] == '\u20E3'),
                    0x20E3 => IsKey(before) || IsSelector(before),
                    _ => false,
                }))
                continue;
            marks = CheckingForm.IsMark(rune) ? marks + 1 : 0;
            if (marks > CheckingForm.MaxMarksInARow)
                continue;
            if (rune.Value == 0x2800)
                kept.Append(' ');
            else
                kept.Append(text, at, rune.Utf16SequenceLength);
        }

        return kept.ToString();

        static bool IsJoiner(char c) => c is '\u200C' or '\u200D';

        static bool IsSelector(char c) => c is >= '\uFE00' and <= '\uFE0F';

        static bool IsKey(char c) => c is (>= '0' and <= '9') or '#' or '*';
    }

    /// <summary>True when a person sees nothing of <paramref name="text"/>.</summary>
    internal static bool IsUnseen(string text) => Fold(text).Length == 0;

    /// <summary>
    /// <paramref name="copy"/> with U+3002, the ideographic full stop, as the dot a browser reads it as,
    /// where it may stand in an address: after a Latin letter or a digit with a small Latin letter after
    /// it, or before an ending that is no word. Elsewhere it ends a sentence, and the next one may
    /// start with "US" or "AI", also after a size ("54 cm").
    /// </summary>
    private static string WithAddressDots(string copy) => copy.Contains('\u3002') ? AddressDot().Replace(copy, ".") : copy;

    [GeneratedRegex(@"(?<=[0-9\p{L}-[^\u0000-\u024F]])\u3002(?=[a-z])|\u3002(?=(?i:com|net|org)(?![\p{L}\p{N}]))", RegexOptions.CultureInvariant)]
    private static partial Regex AddressDot();

    /// <summary>
    /// One pass of <see cref="Normalize"/>. NFKC sorts each run of combining marks, in a time that
    /// grows with the square of the run, so of a longer run only the first
    /// <see cref="CheckingForm.MaxMarksInARow"/> are kept, as T61's checking form does.
    /// </summary>
    private static string Fold(string text)
    {
        var seen = new StringBuilder(text.Length);
        var marks = 0;
        for (var i = 0; i < text.Length; i++)
        {
            // Not EnumerateRunes, which gives U+FFFD for a lone surrogate, on which NFKC throws, as on U+FFFE.
            if (!Rune.TryGetRuneAt(text, i, out var rune))
                continue;
            var at = i;
            i += rune.Utf16SequenceLength - 1;
            // What is not seen does not end a run: the marks on both sides of it then stand together.
            if (IsNoncharacter(rune.Value) || IsNotSeen(rune))
                continue;
            marks = CheckingForm.IsMark(rune) ? marks + 1 : 0;
            if (marks > CheckingForm.MaxMarksInARow)
                continue;
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.DashPunctuation || rune.Value == 0x2212)
                seen.Append('-');
            else if (rune.Value == 0x2800)
                seen.Append(' ');
            else
                seen.Append(text, at, rune.Utf16SequenceLength);
        }

        return seen.ToString().Normalize(NormalizationForm.FormKC);
    }

    /// <summary>U+FDD0 to U+FDEF and the last two code points of each plane: never a character.</summary>
    private static bool IsNoncharacter(int value) => value is >= 0xFDD0 and <= 0xFDEF || (value & 0xFFFE) == 0xFFFE;

    /// <summary>
    /// Format characters (Cf), control characters that are no tab or line break, every other
    /// character Unicode marks as ignorable, and the keycap U+20E3.
    /// </summary>
    private static bool IsNotSeen(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        UnicodeCategory.Format => true,
        UnicodeCategory.Control => rune.Value is not ((>= 0x09 and <= 0x0D) or 0x85),
        _ => rune.Value is 0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5
            or (>= 0x180B and <= 0x180F) or 0x2065 or 0x20E3 or 0x3164
            or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xFFF0 and <= 0xFFF8)
            or (>= 0xE0000 and <= 0xE0FFF),
    };

    /// <summary>
    /// A word that ends in a dot and one of the listed endings, with the port, path or query after
    /// it. Endings that are common English words (me, it, in, store) are left off, since a missing
    /// space after a full stop would refuse an ordinary text. The look-behind lets a match start
    /// only where a word does, so a long run is read once.
    /// </summary>
    [GeneratedRegex(
        @"(?<![\p{L}\p{N}.-])[\p{L}\p{N}.-]*[\p{L}\p{N}-]\.(?:com|net|org|info|biz|io|co|app|dev|shop|xyz|ai|us|uk|ca|de|fr|eu|au|nz|ie|mx)(?![\p{L}\p{N}])(?:[:/?#]" + RestOfAddress + ")?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex BareDomain();

    /// <summary>
    /// What follows the start of an address, up to a blank or to what ends the address in a link or a
    /// tag, so that a removal takes no word after it.
    /// </summary>
    internal const string RestOfAddress = @"(?>(?:[^\s""<>()]+|\([^\s""<>()]*\))*)";

    /// <summary>
    /// Where a link goes (<c>to</c>), when it leaves the page's own site and has no <c>://</c> to be
    /// known by: with no scheme, since a page adds its own, or as <c>http:shop</c>. In a link, a
    /// definition or a tag's attribute: <c>[our shop](//…)</c>, <c>[label]: //…</c>,
    /// <c>href="//…"</c>. A browser reads a backslash there as a slash. A comment in a line of code
    /// (<c>x = // the size</c>) is none.
    /// </summary>
    [GeneratedRegex(
        @"(?:\]\(\s*<?|\]:\s*<?|=\s*[""']\s*|=)(?<to>(?:[/\\]{2}|https?:)(?=[^\s""'<>()])" + RestOfAddress + ")",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex LinkAddress();
}
