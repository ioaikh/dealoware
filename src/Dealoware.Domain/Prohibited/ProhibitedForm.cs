using System.Buffers;
using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;

namespace Dealoware.Domain.Prohibited;

/// <summary>
/// T23 (E1.6, task document 3.7, "Matching"): the form in which a text and the entries of the
/// prohibited list are compared. First the text is made readable (<see cref="Readable"/>): what nobody
/// sees is dropped, and a sign or a small number after a word stands apart from it. Then T61's
/// checking form (<see cref="CheckingForm"/>), then Unicode form KD, and every mark (categories Mn
/// and Me) is dropped: so an accent, a stroke through a word and an unseen character hide nothing.
/// Last, what is left is put together again (form KC), since form KD also splits a Korean syllable
/// into its letters and T61's matcher joins them, and the two apostrophes that are letters by their
/// category end a word as any other does. The order matters: the checking form cuts what makes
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

    /// <summary>The Arabic phrase that is one character and eighteen in form KC, the most of any.</summary>
    private const int LongestLigature = 0xFDFA;

    /// <summary>
    /// How many <see cref="LongestLigature"/> of one text are read as their words; a further one is a
    /// space. What they say, the first ones have said, and a text of nothing else would take a second
    /// or more to compare.
    /// </summary>
    private const int MaxLongestLigatures = 10;

    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var form = CheckingForm.Of(Readable(text));
        if (Ascii.IsValid(form))
            return form;

        return WithoutMarks(form.Normalize(NormalizationForm.FormKD))
            .Normalize(NormalizationForm.FormKC)
            .Replace('\u02BC', ' ')
            .Replace('\uA78C', ' ');
    }

    /// <summary>The words of a text as they are compared: lower case, one space between them; empty when it has no letter and no digit.</summary>
    public static string WordsOf(string text) => FieldTextMatcher.WordsOfForm(Of(text));

    /// <summary>
    /// The text as a reader sees it; an ordinary ASCII text as it is.
    /// <list type="bullet">
    /// <item>What nobody sees is dropped (<see cref="KnowledgeText.IsNotSeen"/>: format and control
    /// characters, the Hangul fillers and the others Unicode marks as ignorable; and what is never a
    /// character). A tab and a line break stay, as the end of a word.</item>
    /// <item>A trademark sign and a raised, lowered or circled number get a space on both sides: form KC
    /// makes letters and digits of them, which would join the word they stand after.</item>
    /// <item>A letter in a filled circle or square is that letter, which form KC does not make of it.</item>
    /// </list>
    /// </summary>
    private static string Readable(string text)
    {
        if (Ascii.IsValid(text) && !text.AsSpan().ContainsAny(UnseenInAscii))
            return text;

        var ligatures = 0;
        return Rewritten(text, rune =>
        {
            if (KnowledgeText.IsNoncharacter(rune.Value) || KnowledgeText.IsNotSeen(rune))
                return string.Empty;
            var inside = KnowledgeText.InFilledShape(rune.Value);
            if (StandsApart(rune))
                return $" {inside ?? rune.ToString()} ";
            return rune.Value == LongestLigature && ++ligatures > MaxLongestLigatures ? " " : inside;
        });
    }

    /// <summary>The service mark, trademark and raised MC, MD and MR signs, and every number that is no digit.</summary>
    private static bool StandsApart(Rune rune)
        => rune.Value is 0x2120 or 0x2122 or (>= 0x1F16A and <= 0x1F16C)
           || Rune.GetUnicodeCategory(rune) == UnicodeCategory.OtherNumber;

    private static string WithoutMarks(string text) => Rewritten(text, rune =>
        KnowledgeText.IsNotSeen(rune)
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
            ? string.Empty
            : null);

    /// <summary>
    /// The text with what <paramref name="read"/> says in the place of a character, null being the
    /// character itself. It is not asked about an ordinary ASCII character, and the text is copied only
    /// when something changes: a listing can be a megabyte of text.
    /// </summary>
    private static string Rewritten(string text, Func<Rune, string?> read)
    {
        StringBuilder? kept = null;
        var from = 0;
        for (var at = 0; at < text.Length;)
        {
            if (text[at] is >= ' ' and <= '~')
            {
                at++;
                continue;
            }

            Rune.DecodeFromUtf16(text.AsSpan(at), out var rune, out var used);
            if (read(rune) is { } other)
            {
                (kept ??= new StringBuilder(text.Length)).Append(text, from, at - from).Append(other);
                from = at + used;
            }

            at += used;
        }

        return kept is null ? text : kept.Append(text, from, text.Length - from).ToString();
    }
}
