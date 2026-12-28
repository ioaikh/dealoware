using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Domain.Prohibited;

/// <summary>
/// T23 (E1.6, task document 3.7, "Matching"): the form in which a text and the entries of the
/// prohibited list are compared. First T61's checking form (<see cref="CheckingForm"/>), then
/// Unicode form KD, and every mark (categories Mn and Me), format character (Cf) and Hangul filler
/// is dropped: so an accent, a stroke through a word and a character nobody sees hide nothing. Last,
/// what is left is put together again (form KC), since form KD also splits a Korean syllable into its
/// letters and T61's matcher joins them. The order matters: the checking form first cuts what makes
/// the conversion slow or fail (very long runs of marks, broken characters).
/// <para>
/// <b>Both sides use this one form</b>: <see cref="ProhibitedEntry.Normalized"/> is
/// <see cref="WordsOf"/> of the entry, and a text is matched as <see cref="Of"/> of it. T61's matching
/// form leaves <see cref="WordsOf"/> as it is, so an entry can go through T61's matcher. What T61's own
/// lists compare does not change.
/// </para>
/// </summary>
public static class ProhibitedForm
{
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var form = CheckingForm.Of(text);
        if (Ascii.IsValid(form))
            return form;

        var kept = new StringBuilder(form.Length);
        Span<char> chars = stackalloc char[2];
        foreach (var rune in form.Normalize(NormalizationForm.FormKD).EnumerateRunes())
        {
            if (!IsDropped(rune))
                kept.Append(chars[..rune.EncodeToUtf16(chars)]);
        }

        return kept.ToString().Normalize(NormalizationForm.FormKC);
    }

    /// <summary>The words of a text as they are compared: lower case, one space between them; empty when it has no letter and no digit.</summary>
    public static string WordsOf(string text) => FieldTextMatcher.WordsOfForm(Of(text));

    /// <summary>The four Hangul fillers are letters by their category and show as nothing.</summary>
    private static bool IsDropped(Rune rune)
        => rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0
           || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
               or UnicodeCategory.EnclosingMark
               or UnicodeCategory.Format;
}
