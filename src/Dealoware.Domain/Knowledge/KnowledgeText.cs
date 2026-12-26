using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.1, E9.6, S7, task document 2.6): the checks on a knowledge file's body. Every body:
/// no U+0000 and no lone surrogate (PostgreSQL can store neither), at most
/// <see cref="MaxLength"/> characters. A public body also: no contact details, found on a
/// normalised copy (<see cref="Normalize"/>), and no hidden characters. The stored body is never
/// changed. The listing checks of a public body go through <see cref="IPublicKnowledgeCheck"/>.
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
    /// rules) or a bare domain, in the normalised copy of <paramref name="text"/>.
    /// </summary>
    public static bool HasContactDetails(string text)
    {
        var copy = Normalize(text);
        return OfferTerms.HasContactDetails(copy) || BareDomain().IsMatch(copy);
    }

    /// <summary>
    /// A direction control, or a character of U+E0000 to U+E0FFF (the tag characters and the
    /// supplementary variation selectors): text that shows one thing on a page and says another to
    /// a model. The joiners and selectors emoji are written with (U+200D, U+FE0F) are allowed.
    /// </summary>
    public static bool HasHiddenCharacters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) or (>= 0xE0000 and <= 0xE0FFF))
                return true;
        }

        return false;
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
    /// The copy the checks and the filter judge, by code point, whatever the text: lone surrogates
    /// and noncharacters go first (NFKC throws on the former and on U+FFFE); then NFKC; then what a
    /// person does not see goes, every dash is <c>-</c> and the blank Braille cell a space; then
    /// NFKC once more, since a mark can meet its letter only now, so a second pass changes nothing.
    /// Tabs and line breaks stay.
    /// </summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var valid = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            // Not EnumerateRunes, which gives U+FFFD for a lone surrogate.
            if (Rune.TryGetRuneAt(text, i, out var rune))
            {
                if (!IsNoncharacter(rune.Value))
                    valid.Append(text, i, rune.Utf16SequenceLength);
                i += rune.Utf16SequenceLength - 1;
            }
        }

        var folded = valid.ToString().Normalize(NormalizationForm.FormKC);
        var seen = new StringBuilder(folded.Length);
        foreach (var rune in folded.EnumerateRunes())
        {
            if (IsNotSeen(rune))
                continue;
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.DashPunctuation || rune.Value == 0x2212)
                seen.Append('-');
            else if (rune.Value == 0x2800)
                seen.Append(' ');
            else
                seen.Append(rune.ToString());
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
        @"(?<![\p{L}\p{N}.-])[\p{L}\p{N}.-]*[\p{L}\p{N}-]\.(?:com|net|org|info|biz|io|co|app|dev|shop|xyz|ai|us|uk|ca|de|fr|eu|au|nz|ie|mx)(?![\p{L}\p{N}])(?:[:/?#]\S*)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex BareDomain();
}
