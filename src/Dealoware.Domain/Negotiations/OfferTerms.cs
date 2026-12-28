using System.Text.RegularExpressions;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T15 (E3.12): offer terms have a length limit. They are stored exactly as sent, or the offer is
/// refused. T23 (task document 3.14): nothing reads what they say, so a person can write contact
/// details there. <see cref="HasContactDetails"/> is for the platform's own texts and for the
/// cleaning of what a model wrote.
/// </summary>
public static partial class OfferTerms
{
    public const int MaxLength = 2000;

    public const string TooLong = "Terms must be at most 2000 characters.";

    /// <summary>
    /// An offer's terms holding U+0000, which PostgreSQL cannot hold in their text column
    /// (<see cref="StoredText"/>). Checked by <see cref="Offer.Create"/> only: a strategy's
    /// accepted terms are stored as JSON, where it is escaped, so they keep it as before.
    /// </summary>
    public static readonly string HasNul = StoredText.NulFault("Terms");

    /// <summary>Null when the terms may be stored. The refusal sentence otherwise.</summary>
    public static string? Refusal(string? terms)
        => !string.IsNullOrWhiteSpace(terms) && terms.Trim().Length > MaxLength ? TooLong : null;

    /// <summary>
    /// An email address, the start of a link or a run of ten digits or more. No user's write is
    /// refused for one: the reasons of a rating and the platform's default strategies are, which are
    /// the platform's own texts, and the knowledge filter takes them out of what a model wrote.
    /// </summary>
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
