using System.Globalization;
using System.Text;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (task document 2.2, "The checking form"): the copy of a text that the listing's contact rules
/// and the word matcher read. Format characters (Unicode category Cf: zero-width characters, the
/// soft hyphen) are dropped, the text is put in Unicode form KC, and every decimal digit of any
/// script becomes 0 to 9. So full-width digits or a zero-width space hide nothing. It is for
/// checking only: what is stored is the text as sent. The rule of offer terms does not use it.
/// </summary>
public static class CheckingForm
{
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Ascii.IsValid(text))
            return text;

        // EnumerateRunes gives U+FFFD for a lone surrogate, which Normalize would throw on.
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format)
                kept.Append(rune.ToString());
        }

        var normal = kept.ToString().Normalize(NormalizationForm.FormKC);
        var form = new StringBuilder(normal.Length);
        foreach (var rune in normal.EnumerateRunes())
        {
            if (!rune.IsAscii && Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber)
                form.Append((char)('0' + (int)Rune.GetNumericValue(rune)));
            else
                form.Append(rune.ToString());
        }

        return form.ToString();
    }
}
