using System.Globalization;
using System.Text;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8, PRD decision 88, task document 2.7): which word an AI model proposes may wait for the
/// operator. The model is only believed about words that stand in the text it read, so nothing it
/// makes up is stored; and a word that could be a piece of a hidden phone number, address or name is
/// not kept: one with a digit, one with a number written in words, one with more than three words,
/// one the contact rules find something in.
/// </summary>
public static class ProposedWords
{
    /// <summary>The most words of one proposal.</summary>
    public const int MaxWords = 3;

    /// <summary>
    /// The numbers written in words that are looked for, in English and the ten digits in Spanish.
    /// "Once" is left out, since it is an English word too.
    /// </summary>
    private static readonly HashSet<string> Numbers = new(StringComparer.Ordinal)
    {
        "zero", "oh", "nil", "nought", "naught",
        "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
        "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety",
        "hundred", "thousand", "million",
        "cero", "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve", "diez"
    };

    private static readonly int LongestNumber = Numbers.Max(n => n.Length);

    /// <summary>Whether <paramref name="word"/>, proposed from <paramref name="text"/>, may be kept.</summary>
    public static bool MayWait(string? word, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (word is null || !FieldCheckTerm.IsTerm(word) || HasDigit(word) || ListingContactRules.Finds(word))
            return false;

        var words = FieldTextMatcher.MatchingForm(word).Split(' ');
        return words.Length <= MaxWords
               && !words.Any(IsNumber)
               && new FieldTextMatcher([(FieldKinds.Every, FieldTermLists.Refuse, word)])
                   .Find(FieldKinds.Description, text).Answer == FieldAnswer.Deny;
    }

    /// <summary>A digit or another number sign of any script, in the checking form.</summary>
    private static bool HasDigit(string word)
        => CheckingForm.Of(word).EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune)
            is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber);

    /// <summary>Whether a word is made of nothing but numbers written in words, joined ones ("fivefive") included.</summary>
    private static bool IsNumber(string word)
    {
        var reached = new bool[word.Length + 1];
        reached[0] = true;
        for (var end = 1; end <= word.Length; end++)
        {
            for (var start = Math.Max(0, end - LongestNumber); start < end && !reached[end]; start++)
                reached[end] = reached[start] && Numbers.Contains(word[start..end]);
        }

        return reached[word.Length];
    }
}
