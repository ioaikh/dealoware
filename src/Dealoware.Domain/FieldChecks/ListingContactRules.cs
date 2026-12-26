using System.Text.RegularExpressions;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8's first layer, task document 2.2): whether a listing's text, or the intent of a start,
/// has a plain contact detail: an email address, a link or a phone number. The email and link
/// patterns are those of offer terms (<see cref="Negotiations.OfferTerms"/>). The phone rule is
/// narrower, since the offers' rule would refuse honest listings (a date with a time, an ISBN, a
/// bar code; deviation D5): a US number, or <c>+</c> and 8 to 15 digits, with neither a letter nor a
/// digit right before or after it. The text is read in its checking form
/// (<see cref="CheckingForm"/>). The rules only find; they never change a text.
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

    /// <summary>
    /// A US number: an optional 1 or +1, an area code from 2 to 9, then grouped 3-3-4 by spaces, dots
    /// or hyphens, or with the area code in brackets, or its 10 digits unbroken.
    /// </summary>
    [GeneratedRegex(
        @"(?<![\p{L}\p{Nd}])(?:\+?1[ .\-\u2010-\u2015\u2212]{0,3})?" +
        @"(?:[2-9][0-9]{2}[ .\-\u2010-\u2015\u2212]{1,3}[0-9]{3}[ .\-\u2010-\u2015\u2212]{1,3}[0-9]{4}" +
        @"|\([2-9][0-9]{2}\)[ .\-\u2010-\u2015\u2212]{0,3}[0-9]{3}[ .\-\u2010-\u2015\u2212]{0,3}[0-9]{4}" +
        @"|[2-9][0-9]{9})(?![\p{L}\p{Nd}])",
        RegexOptions.CultureInvariant)]
    private static partial Regex UsPhone();

    /// <summary><c>+</c> and 8 to 15 digits, with spaces, dots, hyphens or brackets between them.</summary>
    [GeneratedRegex(
        @"(?<![\p{L}\p{Nd}])\+\(?[0-9](?:[ .()\-\u2010-\u2015\u2212]{0,3}[0-9]){7,14}(?![\p{L}\p{Nd}])",
        RegexOptions.CultureInvariant)]
    private static partial Regex InternationalPhone();
}
