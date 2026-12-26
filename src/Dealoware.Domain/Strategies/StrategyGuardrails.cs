using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Strategies;

/// <summary>
/// T21 (E5.1, task document 2.2): the eight guardrails of a strategy, the same on an original
/// and on each copy. Each has a default, so a strategy made without them, or made before T21,
/// means "no limit set, and every accept asks the owner" (<see cref="Default"/>).
/// <para>
/// Before T22 nothing reads them except the stricter after-deal rule. What each means when T22
/// checks a doorway move is in the task document's 2.2; what a round is, in its 2.3.
/// </para>
/// </summary>
public sealed record StrategyGuardrails(
    decimal? LowestValue,
    decimal? HighestValue,
    string? Currency,
    int? MaxRounds,
    DateTimeOffset? LatestEndAt,
    bool AcceptNeedsOwner,
    AcceptedTerms AcceptedTerms,
    bool StricterAfterDeal)
{
    /// <summary>No bounds, no unit, no limit on rounds, no end time, every accept asks, no listed terms, not stricter.</summary>
    public static readonly StrategyGuardrails Default = new(null, null, null, null, null, true, AcceptedTerms.None, false);
}

/// <summary>
/// T21 (task document 3.3): a guardrails body as the caller sent it, before it is checked. A
/// member left out or sent as null takes its default. T62 (task document 2.14, 3.3): and the end
/// time as a duration (<see cref="EndsAfterMinutes"/>) and the parameters named "no limit"
/// (<see cref="NoLimit"/>), taken by an original, a copy's edit and the profile defaults.
/// </summary>
public sealed record StrategyGuardrailsInput(
    decimal? LowestValue = null,
    decimal? HighestValue = null,
    string? Currency = null,
    long? MaxRounds = null,
    DateTimeOffset? LatestEndAt = null,
    bool? AcceptNeedsOwner = null,
    IReadOnlyList<string?>? AcceptedTerms = null,
    bool? StricterAfterDeal = null,
    long? EndsAfterMinutes = null,
    IReadOnlyList<string?>? NoLimit = null);

/// <summary>
/// T21 (task document 2.2, 3.3): the one validator for originals and copies. Every fault found
/// is listed, each as one sentence.
/// </summary>
public static class StrategyRules
{
    /// <summary>The name column's size (<c>Strategies.Name</c>, and the same on copies).</summary>
    public const int NameMax = 500;

    /// <summary>The body column's size (<c>Strategies.StrategyBody</c>, and the same on copies).</summary>
    public const int BodyMax = 10_000;

    /// <summary>The most originals not deleted one participant may keep (question 5 (a)); copies do not count.</summary>
    public const int MaxPerParticipant = 100;

    public const int MaxRoundsLowest = 1;

    public const int MaxRoundsHighest = 100;

    public const int CurrencyLength = 3;

    /// <summary>T62 (task document 2.14): the shortest end time held as a duration, in minutes.</summary>
    public const int EndsAfterMinutesLowest = 1;

    /// <summary>T62 (task document 2.14): the longest end time held as a duration, in minutes (365 days).</summary>
    public const int EndsAfterMinutesHighest = 525_600;

    /// <summary>A value must be below this (10^16), the most a <c>decimal(18,2)</c> column holds.</summary>
    public const decimal ValueLimit = 10_000_000_000_000_000m;

    public const string NameTooLong = "name must be at most 500 characters.";

    public const string BodyTooLong = "strategyBody must be at most 10000 characters.";

    public const string NameHasNul = "name cannot contain the character U+0000.";

    public const string BodyHasNul = "strategyBody cannot contain the character U+0000.";

    public const string CurrencyNotThreeLetters = "currency must be three letters A-Z.";

    public const string CurrencyNeeded = "currency is needed when lowestValue or highestValue is set.";

    public const string LowestAboveHighest = "lowestValue must not be above highestValue.";

    public const string MaxRoundsOutOfRange = "maxRounds must be a whole number from 1 to 100.";

    public const string LatestEndAtNotAfterNow = "latestEndAt must be after the time of the request.";

    public const string TooManyAcceptedTerms = "acceptedTerms may list at most 20 terms.";

    public const string VersionNotAWholeNumber = "version must be a whole number from 0 up.";

    /// <summary>T62 (task document 3.3): a duration out of range.</summary>
    public const string EndsAfterMinutesOutOfRange = "endsAfterMinutes must be a whole number of minutes from 1 to 525600.";

    /// <summary>T62 (task document 3.3): both forms of the end time sent.</summary>
    public const string EndTimeBothForms = "Give endsAfterMinutes or latestEndAt, not both.";

    /// <summary>T62 (task document 3.3): <c>noLimit</c> naming something else, or a parameter also given.</summary>
    public const string NoLimitFault = "noLimit may name endTime, lowestValue or highestValue, each not also given.";

    /// <summary>T62 (task document 3.3): a date for an original's end time (PRD decision 118).</summary>
    public const string LatestEndAtNotOnStrategy = "latestEndAt is not kept in a strategy: give endsAfterMinutes, a duration.";

    public static string ValueNegative(string member) => $"{member} must be 0 or more.";

    public static string ValueTooPrecise(string member) => $"{member} must have at most two decimal places.";

    public static string ValueTooLarge(string member) => $"{member} must be below 10000000000000000.";

    public static string TermEmpty(int position) => $"acceptedTerms[{position}]: a listed term cannot be empty.";

    public static string TermRefused(int position, string refusal) => $"acceptedTerms[{position}]: {refusal}";

    public static string TermRepeated(int position, int first)
        => $"acceptedTerms[{position}] is the same term as acceptedTerms[{first}].";

    /// <summary>
    /// Characters as PostgreSQL counts them in a <c>varchar(n)</c>: Unicode characters (code
    /// points), not .NET's UTF-16 units, so a character outside the Basic Multilingual Plane
    /// counts once.
    /// </summary>
    public static int CharacterCount(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
            count++;
        return count;
    }

    /// <summary>
    /// The faults of a name and a body, on the values as they would be stored. The character
    /// U+0000 is refused: PostgreSQL cannot store it in text, so it would otherwise be a 500.
    /// </summary>
    public static IEnumerable<string> NameAndBodyFaults(string? name, string? body)
    {
        if (name is not null && CharacterCount(name) > NameMax)
            yield return NameTooLong;
        if (name is not null && name.Contains('\0'))
            yield return NameHasNul;
        if (body is not null && CharacterCount(body) > BodyMax)
            yield return BodyTooLong;
        if (body is not null && body.Contains('\0'))
            yield return BodyHasNul;
    }

    /// <summary>The fault of a <c>version</c> member, or null.</summary>
    public static string? VersionFault(long? version)
        => version is { } v && (v < 0 || v > uint.MaxValue) ? VersionNotAWholeNumber : null;

    /// <summary>
    /// Checks a guardrails body. <paramref name="now"/> is the time of the request;
    /// <paramref name="stored"/> the end time stored now (null when none, or when nothing is
    /// stored yet): <c>latestEndAt</c> is refused for not being after the request only when it
    /// is another instant than the stored one, so a body that sends back what it read never
    /// fails on an end time that has since passed. On success the guardrails as they are
    /// stored: the unit upper-cased, the values at two decimal places, the end time in UTC to
    /// the microsecond (what PostgreSQL keeps), each term as sent but trimmed at both ends.
    /// T61 (task document 2.2): <paramref name="checkContact"/> says whether a contact detail in an
    /// accepted term is refused, as in an offer's terms; the caller reads the operator's switch.
    /// </summary>
    public static (StrategyGuardrails? Guardrails, IReadOnlyList<string> Errors) Validate(
        StrategyGuardrailsInput? input,
        DateTimeOffset now,
        DateTimeOffset? stored,
        bool checkContact)
    {
        if (input is null)
            return (StrategyGuardrails.Default, []);

        var errors = new List<string>();

        CheckValue(input.LowestValue, "lowestValue", errors);
        CheckValue(input.HighestValue, "highestValue", errors);
        if (input.LowestValue is { } low && input.HighestValue is { } high && low > high)
            errors.Add(LowestAboveHighest);

        string? currency = null;
        if (input.Currency is not null)
        {
            if (input.Currency.Length != CurrencyLength || !input.Currency.All(char.IsAsciiLetter))
                errors.Add(CurrencyNotThreeLetters);
            else
                currency = input.Currency.ToUpperInvariant();
        }
        else if (input.LowestValue is not null || input.HighestValue is not null)
        {
            errors.Add(CurrencyNeeded);
        }

        if (input.MaxRounds is { } rounds && (rounds < MaxRoundsLowest || rounds > MaxRoundsHighest))
            errors.Add(MaxRoundsOutOfRange);

        DateTimeOffset? latestEndAt = null;
        if (input.LatestEndAt is { } end)
        {
            latestEndAt = ToStoredInstant(end);
            if (latestEndAt != stored && latestEndAt <= now)
                errors.Add(LatestEndAtNotAfterNow);
        }

        var terms = CheckTerms(input.AcceptedTerms, checkContact, errors);

        if (errors.Count > 0)
            return (null, errors);

        return (new StrategyGuardrails(
            input.LowestValue is { } l ? TwoPlaces(l) : null,
            input.HighestValue is { } h ? TwoPlaces(h) : null,
            currency,
            input.MaxRounds is { } r ? (int)r : null,
            latestEndAt,
            input.AcceptNeedsOwner ?? true,
            terms,
            input.StricterAfterDeal ?? false), []);
    }

    /// <summary>
    /// T62 (task document 2.14, 3.3): checks the guardrails of an original (<c>POST</c>,
    /// <c>PUT</c>, <c>PATCH /strategies</c>) and, with the fixed four left out, the profile
    /// defaults. T21's rules, but the end time only as a duration: <c>latestEndAt</c> sent with a
    /// value is refused (JSON null counts as not sent); <c>endsAfterMinutes</c> 1 to 525,600;
    /// <c>noLimit</c> naming only the end time and the two prices, none also given. On success
    /// the guardrails as stored (the end time's date always null), the duration and the "no
    /// limit" bits (<see cref="StrategyParameters"/>).
    /// </summary>
    public static (StrategyGuardrails? Guardrails, int? EndsAfterMinutes, int NoLimit, IReadOnlyList<string> Errors) ValidateDefaults(
        StrategyGuardrailsInput? input,
        bool checkContact)
    {
        if (input is null)
            return (StrategyGuardrails.Default, null, 0, []);

        var errors = new List<string>();
        if (input.LatestEndAt is not null)
            errors.Add(LatestEndAtNotOnStrategy);

        // The end time's date is never taken here, so the check of a date against the request's
        // time never runs: the instant given is not used.
        var (guardrails, faults) = Validate(input with { LatestEndAt = null }, DateTimeOffset.MinValue, stored: null, checkContact);
        errors.AddRange(faults);
        var minutes = EndsAfterMinutesOf(input.EndsAfterMinutes, errors);
        var noLimit = StrategyParameters.NoLimitBits(
            input.NoLimit, input.EndsAfterMinutes is not null, input.LowestValue is not null, input.HighestValue is not null, errors);

        return errors.Count > 0 ? (null, null, 0, errors) : (guardrails, minutes, noLimit, []);
    }

    /// <summary>
    /// T62 (task document 2.14, 3.3): checks the guardrails of a copy's edit (<c>PATCH
    /// .../strategy</c>): T21's rules (<see cref="Validate"/>), and the end time may be given as a
    /// duration instead of a date, not both. <c>noLimit</c> is checked as on an original; on a copy
    /// a parameter with no value has no limit, so it changes nothing else. On success the
    /// guardrails as stored (the date null when a duration is given) and the duration.
    /// </summary>
    public static (StrategyGuardrails? Guardrails, int? EndsAfterMinutes, IReadOnlyList<string> Errors) ValidateCopyEdit(
        StrategyGuardrailsInput? input,
        DateTimeOffset now,
        DateTimeOffset? stored,
        bool checkContact)
    {
        if (input is null)
            return (StrategyGuardrails.Default, null, []);

        var errors = new List<string>();
        var (guardrails, faults) = Validate(input, now, stored, checkContact);
        errors.AddRange(faults);
        var minutes = EndsAfterMinutesOf(input.EndsAfterMinutes, errors);
        if (input.EndsAfterMinutes is not null && input.LatestEndAt is not null)
            errors.Add(EndTimeBothForms);
        StrategyParameters.NoLimitBits(
            input.NoLimit, input.EndsAfterMinutes is not null || input.LatestEndAt is not null,
            input.LowestValue is not null, input.HighestValue is not null, errors);

        return errors.Count > 0 ? (null, null, errors) : (guardrails, minutes, []);
    }

    /// <summary>T62 (task document 2.14): a duration sent, as stored; its fault added when out of range.</summary>
    internal static int? EndsAfterMinutesOf(long? sent, List<string> errors)
    {
        if (sent is not { } minutes)
            return null;
        if (minutes < EndsAfterMinutesLowest || minutes > EndsAfterMinutesHighest)
        {
            errors.Add(EndsAfterMinutesOutOfRange);
            return null;
        }

        return (int)minutes;
    }

    /// <summary>
    /// T62 (task document 2.14, "From a date to a duration"): the end time <paramref name="date"/>
    /// as a duration from <paramref name="reference"/>, rounded down to whole minutes. A date at or
    /// before the reference gives none; less than a minute after it gives 1; more than 525,600
    /// minutes is cut to 525,600, and <c>Clamped</c> says so.
    /// </summary>
    public static (int? Minutes, bool Clamped) DurationFrom(DateTimeOffset date, DateTimeOffset reference)
    {
        var ticks = date.UtcTicks - reference.UtcTicks;
        if (ticks <= 0)
            return (null, false);

        var minutes = ticks / TimeSpan.TicksPerMinute;
        if (minutes > EndsAfterMinutesHighest)
            return (EndsAfterMinutesHighest, true);
        return ((int)Math.Max(EndsAfterMinutesLowest, minutes), false);
    }

    /// <summary>
    /// T62 (task document 2.2, 2.14): the date a duration ends at, counted from
    /// <paramref name="from"/> as stored (cut to the microsecond), the duration held to 1 to
    /// 525,600 minutes so no stored value can make a write fail.
    /// </summary>
    public static DateTimeOffset EndOf(DateTimeOffset from, int minutes)
        => ToStoredInstant(from).AddMinutes(Math.Clamp(minutes, EndsAfterMinutesLowest, EndsAfterMinutesHighest));

    /// <summary>An instant in UTC, cut to the microsecond, as PostgreSQL's <c>timestamptz</c> keeps it.</summary>
    public static DateTimeOffset ToStoredInstant(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }

    internal static void CheckValue(decimal? value, string member, List<string> errors)
    {
        if (value is not { } v)
            return;
        if (v < 0)
            errors.Add(ValueNegative(member));
        if (decimal.Round(v, 2) != v)
            errors.Add(ValueTooPrecise(member));
        if (v >= ValueLimit)
            errors.Add(ValueTooLarge(member));
    }

    /// <summary>
    /// The same value with exactly two decimal places (80 becomes 80.00), as the column keeps it.
    /// Answers use it too, so a value reads the same whichever database returned it.
    /// </summary>
    public static decimal TwoPlaces(decimal value) => decimal.Round(value, 2) + 0.00m;

    private static AcceptedTerms CheckTerms(IReadOnlyList<string?>? entries, bool checkContact, List<string> errors)
    {
        if (entries is null || entries.Count == 0)
            return AcceptedTerms.None;

        // Over the cap, the one count fault and nothing else: no entry is read, so a long list
        // costs no per-entry work and gives no per-entry messages.
        if (entries.Count > AcceptedTerms.MaxEntries)
        {
            errors.Add(TooManyAcceptedTerms);
            return AcceptedTerms.None;
        }

        var kept = new List<string>(entries.Count);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (string.IsNullOrWhiteSpace(entry))
            {
                errors.Add(TermEmpty(i));
                continue;
            }

            if (OfferTerms.Refusal(entry, checkContact) is { } refusal)
            {
                errors.Add(TermRefused(i, refusal));
                continue;
            }

            var normalised = AcceptedTerms.Normalise(entry);
            if (seen.TryGetValue(normalised, out var first))
                errors.Add(TermRepeated(i, first));
            else
                seen[normalised] = i;

            // Stored trimmed, so the 2,000-character bound checked on the trimmed text holds on what is stored.
            kept.Add(entry.Trim());
        }

        return new AcceptedTerms(kept);
    }
}
