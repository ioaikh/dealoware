using System.Text.RegularExpressions;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T15 (E3.12): offer terms have a length limit and cannot carry contact details.
/// Terms are stored exactly as sent, or the offer is refused. T61 (task document 2.2): the
/// operator can switch the contact check off (<c>offer-terms-contact-check</c>, on by default);
/// nothing else reads what offer terms say: no term list, no chain and no model.
/// </summary>
public static partial class OfferTerms
{
    public const int MaxLength = 2000;

    public const string TooLong = "Terms must be at most 2000 characters.";

    public const string ContactDetails = "Terms cannot contain contact details.";

    /// <summary>
    /// An offer's terms holding U+0000, which PostgreSQL cannot hold in their text column
    /// (<see cref="StoredText"/>). Checked by <see cref="Offer.Create"/> only: a strategy's
    /// accepted terms are stored as JSON, where it is escaped, so they keep it as before.
    /// </summary>
    public static readonly string HasNul = StoredText.NulFault("Terms");

    /// <summary>Null when the terms may be stored. The refusal sentence otherwise.</summary>
    /// <param name="terms">The terms as sent.</param>
    /// <param name="checkContact">
    /// T61: whether contact details are refused: the operator's switch, read by the caller. No
    /// default, so that each caller says it. The length limit holds either way.
    /// </param>
    public static string? Refusal(string? terms, bool checkContact)
    {
        if (string.IsNullOrWhiteSpace(terms))
            return null;

        var text = terms.Trim();
        if (text.Length > MaxLength)
            return TooLong;

        if (checkContact && HasContactDetails(text))
            return ContactDetails;

        return null;
    }

    public static bool HasContactDetails(string text)
        => Email().IsMatch(text) || Link().IsMatch(text) || Phone(text);

    private static bool Phone(string text)
    {
        foreach (Match match in PhoneRun().Matches(text))
        {
            if (IsPhone(match.Value))
                return true;
        }

        return false;
    }

    /// <summary>A run of <see cref="PhoneRun"/> is a phone number when it holds ten digits or more.</summary>
    internal static bool IsPhone(string run)
    {
        var digits = 0;
        foreach (var ch in run)
        {
            if (char.IsDigit(ch))
                digits++;
        }

        return digits >= 10;
    }

    /// <summary>T47 (task document 2.6): also what the knowledge filter removes, so the two never differ.</summary>
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    internal static partial Regex Email();

    [GeneratedRegex(@"https?://|www\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    /// <summary>T47 (task document 2.6): also what the knowledge filter removes, when <see cref="IsPhone"/>.</summary>
    [GeneratedRegex(@"\+?\d[\d\s().-]{8,}\d", RegexOptions.CultureInvariant)]
    internal static partial Regex PhoneRun();
}
