using System.Buffers;
using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;

namespace Dealoware.Domain.Prohibited;

/// <summary>
/// T23 (E1.6, task document 3.7, "Matching"): the form in which a text and the entries of the
/// prohibited list are compared. First every character nobody sees is dropped
/// (<see cref="KnowledgeText.IsNotSeen"/>: format and control characters, the Hangul fillers and the
/// others Unicode marks as ignorable; a tab and a line break stay, as the end of a word). Then T61's
/// checking form (<see cref="CheckingForm"/>), then Unicode form KD, and every mark (categories Mn
/// and Me) is dropped: so an accent, a stroke through a word and an unseen character hide nothing.
/// Last, what is left is put together again (form KC), since form KD also splits a Korean syllable
/// into its letters and T61's matcher joins them. The order matters: the checking form cuts what makes
/// the conversion slow or fail (very long runs of marks, broken characters), and an unseen character
/// dropped only after it would let two runs it has cut stand together again.
/// <para>
/// <b>Both sides use this one form</b>: <see cref="ProhibitedEntry.Normalized"/> is
/// <see cref="WordsOf"/> of the entry, and a text is matched as <see cref="Of"/> of it. T61's matching
/// form leaves <see cref="WordsOf"/> as it is, so an entry can go through T61's matcher. What T61's own
/// lists compare does not change.
/// </para>
/// </summary>
public static class ProhibitedForm
{
    /// <summary>The control characters of ASCII that are not seen.</summary>
    private static readonly SearchValues<char> UnseenInAscii = SearchValues.Create(
        Enumerable.Range(0, 128).Where(c => KnowledgeText.IsNotSeen(new Rune(c))).Select(c => (char)c).ToArray());

    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var form = CheckingForm.Of(Seen(text));
        if (Ascii.IsValid(form))
            return form;

        return Without(form.Normalize(NormalizationForm.FormKD), IsDropped).Normalize(NormalizationForm.FormKC);
    }

    /// <summary>The words of a text as they are compared: lower case, one space between them; empty when it has no letter and no digit.</summary>
    public static string WordsOf(string text) => FieldTextMatcher.WordsOfForm(Of(text));

    /// <summary>The text without the characters nobody sees; an ordinary ASCII text as it is.</summary>
    private static string Seen(string text)
        => Ascii.IsValid(text) && !text.AsSpan().ContainsAny(UnseenInAscii) ? text : Without(text, KnowledgeText.IsNotSeen);

    private static string Without(string text, Func<Rune, bool> dropped)
    {
        var kept = new StringBuilder(text.Length);
        Span<char> chars = stackalloc char[2];
        foreach (var rune in text.EnumerateRunes())
        {
            if (!dropped(rune))
                kept.Append(chars[..rune.EncodeToUtf16(chars)]);
        }

        return kept.ToString();
    }

    private static bool IsDropped(Rune rune)
        => KnowledgeText.IsNotSeen(rune)
           || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;
}
