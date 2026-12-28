using System.Text.RegularExpressions;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (task document 2.2), T23 (task document 3.14): whether a listing's text, the intent of a start
/// or a public note has a plain contact detail: an email address, a link or a phone number. Nothing is
/// refused or held for one: a text these rules find one in is never sent to an outside service, and a
/// proposed word with one is not kept (<see cref="ProposedWords"/>). The email and link patterns are
/// those of <see cref="Negotiations.OfferTerms"/>. The phone rule is narrower, since that one would
/// take a date with a time, an ISBN or a bar code for a phone: a US number, or <c>+</c> and 8 to 15
/// digits, with neither a letter nor a digit right before or after it. Where a number could be both,
/// it is not taken for a phone. The text is read in its checking form (<see cref="CheckingForm"/>).
/// The rules only find; they never change a text.
/// </summary>
public static partial class ListingContactRules
{
    public static bool Finds(string text) => FindsInForm(CheckingForm.Of(text));

    /// <summary>The same for a text already in its checking form.</summary>
    public static bool FindsInForm(string form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return (form.Contains('@') && Email().IsMatch(form))
               || Link().IsMatch(form)
               || (form.Contains('+') && InternationalPhone().IsMatch(form))
               || UsPhone().IsMatch(form);
    }

    /// <summary>
    /// The email pattern of offer terms. The look-behind starts a match only where a run of its
    /// characters starts: it finds the same texts, in a time that grows with the text only.
    /// </summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"https?://|www\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    /// <summary>A hyphen or any dash, for a character class.</summary>
    private const string Dash = @"\-\u2010-\u2015\u2212";

    /// <summary>An area code, from 2 to 9; the round ones from 200 to 700 are no ordinary phone's ("ISO 200 400 1600").</summary>
    private const string Area = "(?![2-7]00)[2-9][0-9]{2}";

    /// <summary>The three digits after it; no phone has 000, which stands in amounts ("245 000 2015").</summary>
    private const string Exchange = "(?!000)[0-9]{3}";

    /// <summary>The words before ten digits that are an item's number and no phone's, up to the digits.</summary>
    private const string ItemNumber =
        @"(?i:\b(?:ISBN(?:[ -]?10)?|ASIN|SKU|MPN|OEM|[PS]/N|serial|part|item|model|ref)(?: (?:number|no|nr|id))?)[ .:#\-]{0,3}";

    /// <summary>
    /// A US number, with 1 or +1 before it or not, never right after a currency sign. Each form is as
    /// narrow as the honest numbers written like it ask for:
    /// <list type="number">
    /// <item>202-555-0143, 202.555.0143, 202 - 555 - 0143: the same separator twice, since a range
    /// and the number after it ("220-240 1500 W", "$300-400. 2019 model") have two;</item>
    /// <item>202 555 0143 and 202 555-0143, but not with an end that is a year from 1900 to 2049 or
    /// round hundreds, as a list of sizes or models has ("250 500 1000 ml", "320 330 2015");</item>
    /// <item>(202) 555-0143, with any separators after the bracket;</item>
    /// <item>2025550143, but neither as the decimals of a number nor named as an item's number.</item>
    /// </list>
    /// </summary>
    [GeneratedRegex(
        @"(?<![\p{L}\p{Nd}]|\p{Sc} ?)(?:\+?1[ ." + Dash + "]{0,3})?(?:" +
        Area + "(?<same> ?[." + Dash + "] ?)" + Exchange + @"\k<same>[0-9]{4}" +
        "|" + Area + " {1,3}" + Exchange + "(?: {1,3}|[" + Dash + "])(?!19|20[0-4]|[0-9]{2}00)[0-9]{4}" +
        @"|\(" + Area + @"\)[ ." + Dash + "]{0,3}" + Exchange + "[ ." + Dash + "]{0,3}[0-9]{4}" +
        "|(?<![0-9][.,]|" + ItemNumber + "1?)" + Area + Exchange + "[0-9]{4}" +
        @")(?![\p{L}\p{Nd}]|\.[0-9])",
        RegexOptions.CultureInvariant)]
    private static partial Regex UsPhone();

    /// <summary>
    /// <c>+</c> and 8 to 15 digits, the first not 0 (no country code has it), with spaces, dots,
    /// hyphens or brackets between them. Neither a decimal with its sign ("+37.7749295", one dot
    /// after 1 to 3 digits) nor two numbers with a sign each ("+12.50 -12.50").
    /// </summary>
    [GeneratedRegex(
        @"(?<![\p{L}\p{Nd}])\+(?![0-9]{1,3}\.[0-9]+(?![0-9.]| [0-9]+(?![0-9.])))\(?[1-9]" +
        "(?:(?! [" + Dash + "][0-9])[ .()" + Dash + @"]{0,3}[0-9]){7,14}(?![\p{L}\p{Nd}])",
        RegexOptions.CultureInvariant)]
    private static partial Regex InternationalPhone();
}
