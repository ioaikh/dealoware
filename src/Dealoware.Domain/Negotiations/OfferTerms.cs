using System.Text.RegularExpressions;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T15 (E3.12): offer terms have a length limit and cannot carry contact details.
/// Terms are stored exactly as sent, or the offer is refused. The fuller field
/// check (E1.8) is T61.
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
    public static string? Refusal(string? terms)
    {
        if (string.IsNullOrWhiteSpace(terms))
            return null;

        var text = terms.Trim();
        if (text.Length > MaxLength)
            return TooLong;

        if (HasContactDetails(text))
            return ContactDetails;

        return null;
    }

    public static bool HasContactDetails(string text)
        => Email().IsMatch(text) || Link().IsMatch(text) || Phone(text);

    private static bool Phone(string text)
    {
        foreach (Match match in PhoneRun().Matches(text))
        {
            var digits = 0;
            foreach (var ch in match.Value)
            {
                if (char.IsDigit(ch))
                    digits++;
            }

            if (digits >= 10)
                return true;
        }

        return false;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"https?://|www\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    [GeneratedRegex(@"\+?\d[\d\s().-]{8,}\d", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneRun();
}
