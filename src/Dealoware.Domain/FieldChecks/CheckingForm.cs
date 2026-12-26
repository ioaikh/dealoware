using System.Globalization;
using System.Text;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (task document 2.2, "The checking form"): the copy of a text that the listing's contact rules
/// and the word matcher read. Format characters (Unicode category Cf: zero-width characters, the
/// soft hyphen) are dropped, the text is put in Unicode form KC, and every decimal digit of any
/// script becomes 0 to 9. So full-width digits or a zero-width space hide nothing. It is for
/// checking only: what is stored is the text as sent. The rule of offer terms does not use it.
/// <para>
/// Its time grows with the text only. Form KC sorts each run of combining marks, in a time that grows
/// with the square of the run, so of a longer run only the first <see cref="MaxMarksInARow"/> are
/// read: the limit of Unicode's stream-safe text (UAX #15), which no written language comes near.
/// </para>
/// </summary>
public static class CheckingForm
{
    /// <summary>The most combining marks in a row that are read.</summary>
    public const int MaxMarksInARow = 30;

    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Ascii.IsValid(text))
            return text;

        // EnumerateRunes gives U+FFFD for a lone surrogate, which Normalize would throw on.
        var kept = new StringBuilder(text.Length);
        Span<char> chars = stackalloc char[2];
        var marks = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            // What is dropped does not end a run: the marks on both sides of it then stand together.
            if (IsDropped(rune))
                continue;
            marks = IsMark(rune) ? marks + 1 : 0;
            if (marks <= MaxMarksInARow)
                kept.Append(chars[..rune.EncodeToUtf16(chars)]);
        }

        var normal = kept.ToString().Normalize(NormalizationForm.FormKC);
        var form = new StringBuilder(normal.Length);
        foreach (var rune in normal.EnumerateRunes())
        {
            if (!rune.IsAscii && Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber)
                form.Append((char)('0' + (int)Rune.GetNumericValue(rune)));
            else
                form.Append(chars[..rune.EncodeToUtf16(chars)]);
        }

        return form.ToString();
    }

    /// <summary>A format character, or U+FFFE: no character of any text, and Normalize throws on it.</summary>
    private static bool IsDropped(Rune rune)
        => rune.Value == 0xFFFE || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format;

    /// <summary>
    /// A combining mark, or one of the two half-width katakana sound marks (U+FF9E, U+FF9F), which are
    /// letters by their category and become combining marks in form KC. A character with no category
    /// counts as one too: the categories are .NET's own table, while on Linux form KC comes from the
    /// system's library, which can follow a newer Unicode and sort marks that the table does not know.
    /// </summary>
    internal static bool IsMark(Rune rune)
        => rune.Value is 0xFF9E or 0xFF9F
           || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
               or UnicodeCategory.SpacingCombiningMark
               or UnicodeCategory.EnclosingMark
               or UnicodeCategory.OtherNotAssigned;
}
