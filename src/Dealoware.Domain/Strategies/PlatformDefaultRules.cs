using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63c (E5.9, A8, task document 2.5, 3.3, 3.4, 4.3): the rules of the operator's text and
/// fixed guardrails on a platform default strategy, and the sentences the console answers with.
/// The name and the guidance are sized as an original's (<see cref="StrategyRules"/>: at most 500
/// and 10,000 characters, no U+0000); <b>new in T63</b>, both are refused when they hold contact
/// details (<see cref="OfferTerms.HasContactDetails"/>), and so are the accepted terms, unlike an
/// original's: these are the platform's own texts and reach every assistant on a platform default
/// copy (4.3). The accepted terms, the most rounds and the end time are else checked as T21 and T62
/// check them; a platform default never holds a price, a currency or an accept rule, and always ends.
/// </summary>
public static class PlatformDefaultRules
{
    /// <summary>The end time missing, out of range, or "no limit" asked (point W).</summary>
    public const string MustEnd = "A platform default strategy must end: give its end time in minutes.";

    /// <summary>A price, a currency, the accept flag or an end date sent.</summary>
    public const string NoPrice = "A platform default strategy holds no price, currency or accept rule.";

    /// <summary><c>inUse</c> false: a type always has one in use; another is chosen instead.</summary>
    public const string ChooseAnother = "Choose another default to use instead.";

    /// <summary>The name holding an email address, a link or a phone number. New for this text (2.5).</summary>
    public const string NameHasContactDetails = "name cannot contain contact details.";

    /// <summary>The guidance holding an email address, a link or a phone number. New for this text (2.5).</summary>
    public const string BodyHasContactDetails = "strategyBody cannot contain contact details.";

    /// <summary>An accepted term holding one, after the entry's place.</summary>
    public const string TermHasContactDetails = "Terms cannot contain contact details.";

    /// <summary>A type that is not one of the five codes.</summary>
    public static readonly string TypeNotKnown = "type must be one of: " + string.Join(", ", NegotiationTypes.All) + ".";

    /// <summary>A type sent on a change: a row's type is fixed at its create (2.5).</summary>
    public const string TypeFixed = "type cannot be changed: create a new default strategy for another type.";

    /// <summary>The 409 of a create past <see cref="PlatformDefaultStrategy.MaxLive"/> rows not deleted (3.4).</summary>
    public const string TooMany = "There are the most default strategies allowed. Delete one first.";

    /// <summary>The 409 of a delete-intent or a delete of the row in use (3.4).</summary>
    public const string InUseCannotBeDeleted = "This default is in use for its type. Choose another to use first.";

    /// <summary>The members of a guardrails body a platform default never takes (3.3), refused with <see cref="NoPrice"/>.</summary>
    public static readonly IReadOnlyList<string> PriceMembers = ["lowestValue", "highestValue", "currency", "acceptNeedsOwner", "latestEndAt"];

    /// <summary>The faults of a name, each a sentence: as an original's (size, U+0000), and no contact details.</summary>
    public static IReadOnlyList<string> NameFaults(string? name)
    {
        var faults = StrategyRules.NameAndBodyFaults(name, null).ToList();
        if (name is not null && OfferTerms.HasContactDetails(name))
            faults.Add(NameHasContactDetails);
        return faults;
    }

    /// <summary>The faults of a guidance, each a sentence: as an original's (size, U+0000), and no contact details.</summary>
    public static IReadOnlyList<string> BodyFaults(string? body)
    {
        var faults = StrategyRules.NameAndBodyFaults(null, body).ToList();
        if (body is not null && OfferTerms.HasContactDetails(body))
            faults.Add(BodyHasContactDetails);
        return faults;
    }

    /// <summary>True for an end time a platform default may hold: 1 to 525,600 whole minutes.</summary>
    public static bool IsEndsAfterMinutes(long minutes)
        => minutes >= StrategyRules.EndsAfterMinutesLowest && minutes <= StrategyRules.EndsAfterMinutesHighest;

    /// <summary>
    /// The most rounds and the accepted terms, checked as T21 checks them (<see cref="StrategyRules.Validate"/>),
    /// and then the terms for contact details: on success the rounds and the terms as stored;
    /// otherwise the faults, each a sentence.
    /// </summary>
    public static (int? MaxRounds, string? AcceptedTermsJson, IReadOnlyList<string> Faults) CheckRoundsAndTerms(
        long? maxRounds,
        IReadOnlyList<string?>? acceptedTerms)
    {
        var (guardrails, faults) = StrategyRules.Validate(
            new StrategyGuardrailsInput(MaxRounds: maxRounds, AcceptedTerms: acceptedTerms),
            DateTimeOffset.MinValue,
            stored: null);
        if (guardrails is null)
            return (null, null, faults);

        faults = guardrails.AcceptedTerms.Entries
            .Select((term, position) => OfferTerms.HasContactDetails(term) ? StrategyRules.TermRefused(position, TermHasContactDetails) : null)
            .OfType<string>()
            .ToList();
        return faults.Count > 0 ? (null, null, faults) : (guardrails.MaxRounds, guardrails.AcceptedTerms.ToStored(), []);
    }
}
