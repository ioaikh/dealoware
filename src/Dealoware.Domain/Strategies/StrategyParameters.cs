namespace Dealoware.Domain.Strategies;

/// <summary>
/// T62 (E5.2, PRD decisions 116 to 118 and 120, task document 2.14): the four guardrails that are
/// <b>parameters</b>, asked at every assignment: the end time, the lowest value, the highest value
/// and the currency. Each is found in this order: the value the request gives (or "no limit" named
/// there), else the strategy's default, else the person's profile default; with none, the
/// assignment is refused. The currency is needed only when a price is set. "No limit" is an
/// explicit choice for the end time and each price, kept as bits: 1 the end time, 2 the lowest
/// value, 4 the highest value (<c>Strategies.NoLimitDefaults</c>,
/// <c>ParticipantStrategyDefaults.NoLimit</c>).
/// </summary>
public static class StrategyParameters
{
    public const int EndTimeBit = 1;

    public const int LowestValueBit = 2;

    public const int HighestValueBit = 4;

    /// <summary>Every "no limit" bit.</summary>
    public const int AllBits = EndTimeBit | LowestValueBit | HighestValueBit;

    public const string EndTime = "endTime";

    public const string LowestValue = "lowestValue";

    public const string HighestValue = "highestValue";

    /// <summary>Task document 3.3: the end time not found.</summary>
    public const string EndTimeMissing = "endsAfterMinutes or latestEndAt is needed: neither this strategy nor your profile has a default end time.";

    /// <summary>Task document 3.3: the lowest value not found.</summary>
    public const string LowestValueMissing = "lowestValue is needed: neither this strategy nor your profile has a default lowest value.";

    /// <summary>Task document 3.3: the highest value not found.</summary>
    public const string HighestValueMissing = "highestValue is needed: neither this strategy nor your profile has a default highest value.";

    /// <summary>Task document 3.3: the currency not found while a price is set.</summary>
    public const string CurrencyMissing = "currency is needed: neither this strategy nor your profile has a default currency.";

    /// <summary>
    /// Task document 3.2, 3.3 (the owner's answer of 23 December 2026): an assignment's save to
    /// the profile skipped because the profile's currency is not the copy's.
    /// </summary>
    public const string DefaultsCurrencyDiffers = "Your defaults were not saved: your profile's currency is different from this assignment's.";

    /// <summary>Task document 3.2, 3.3: a save skipped because the profile's lowest value would be above its highest.</summary>
    public const string DefaultsLowestAboveHighest = "Your defaults were not saved: your profile's lowest value would be above its highest value.";

    /// <summary>Task document 3.2, 3.3: a save skipped because the profile would fail another check of <c>PUT /profile/strategy-defaults</c>.</summary>
    public const string DefaultsNotValid = "Your defaults were not saved: your profile would not be a valid set of defaults.";

    /// <summary>Task document 3.2: a save skipped because the profile changed after the assignment read it.</summary>
    public const string DefaultsChanged = "Your defaults were not saved: your profile was changed by another request. Read it again.";

    /// <summary>The bit of a name of <c>noLimit</c>; 0 for any other text.</summary>
    public static int BitOf(string? name) => name switch
    {
        EndTime => EndTimeBit,
        LowestValue => LowestValueBit,
        HighestValue => HighestValueBit,
        _ => 0
    };

    /// <summary>The names of the bits set, in ordinal order, as an answer gives <c>noLimit</c>.</summary>
    public static List<string> NamesOf(int bits)
        => new[] { EndTime, LowestValue, HighestValue }
            .Where(n => (bits & BitOf(n)) != 0)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// T63d (task document 2.8, 2.11, 3.2): the names of the parameters not set, as
    /// <c>guardrails.notSet</c> and <c>atStart.notSet</c> answer them: in the bits' order (the end
    /// time, the lowest value, the highest value), as the document writes
    /// <c>["lowestValue", "highestValue"]</c>. <see cref="NamesOf"/> stays ordinal for <c>noLimit</c>.
    /// </summary>
    public static List<string> NotSetNamesOf(int bits)
        => new[] { EndTime, LowestValue, HighestValue }
            .Where(n => (bits & BitOf(n)) != 0)
            .ToList();

    /// <summary>
    /// Task document 2.14: a <c>noLimit</c> list as the engine binds it: sorted (ordinal), each
    /// name once, so the same set in another order is the same request. Null stays null.
    /// </summary>
    public static List<string?>? Normalised(IEnumerable<string?>? names)
        => names?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The bits of a <c>noLimit</c> list. One fault (<see cref="StrategyRules.NoLimitFault"/>)
    /// when it names anything else, or a parameter also given.
    /// </summary>
    internal static int NoLimitBits(IReadOnlyList<string?>? names, bool endGiven, bool lowestGiven, bool highestGiven, List<string> errors)
    {
        if (names is null || names.Count == 0)
            return 0;

        var bits = 0;
        var fault = false;
        foreach (var name in names)
        {
            var bit = BitOf(name);
            if (bit == 0
                || (bit == EndTimeBit && endGiven)
                || (bit == LowestValueBit && lowestGiven)
                || (bit == HighestValueBit && highestGiven))
                fault = true;
            bits |= bit;
        }

        if (fault)
            errors.Add(StrategyRules.NoLimitFault);
        return bits;
    }

    /// <summary>
    /// Task document 2.14, 3.3 ("Where the 400 falls"): the parameters' faults of form, found
    /// before anything is read: a duration out of range, both forms of the end time, a wrong
    /// <c>noLimit</c>, the prices, the currency and the date as T21 3.3 (a date must be after
    /// <paramref name="now"/>, the time of the request; the lowest not above the highest when both
    /// are given). On success the parameters given, as they would be stored. Null input: none given.
    /// </summary>
    public static (GivenParameters? Given, IReadOnlyList<string> Errors) CheckForm(StrategyParametersInput? input, DateTimeOffset now)
    {
        if (input is null)
            return (GivenParameters.None, []);

        var errors = new List<string>();
        var minutes = StrategyRules.EndsAfterMinutesOf(input.EndsAfterMinutes, errors);
        if (input.EndsAfterMinutes is not null && input.LatestEndAt is not null)
            errors.Add(StrategyRules.EndTimeBothForms);

        DateTimeOffset? date = null;
        if (input.LatestEndAt is { } end)
        {
            date = StrategyRules.ToStoredInstant(end);
            if (date <= now)
                errors.Add(StrategyRules.LatestEndAtNotAfterNow);
        }

        StrategyRules.CheckValue(input.LowestValue, LowestValue, errors);
        StrategyRules.CheckValue(input.HighestValue, HighestValue, errors);
        if (input.LowestValue is { } low && input.HighestValue is { } high && low > high)
            errors.Add(StrategyRules.LowestAboveHighest);

        string? currency = null;
        if (input.Currency is not null)
        {
            if (input.Currency.Length != StrategyRules.CurrencyLength || !input.Currency.All(char.IsAsciiLetter))
                errors.Add(StrategyRules.CurrencyNotThreeLetters);
            else
                currency = input.Currency.ToUpperInvariant();
        }

        var bits = NoLimitBits(
            input.NoLimit, input.EndsAfterMinutes is not null || input.LatestEndAt is not null,
            input.LowestValue is not null, input.HighestValue is not null, errors);

        if (errors.Count > 0)
            return (null, errors);

        return (new GivenParameters(
            minutes,
            date,
            input.LowestValue is { } l ? StrategyRules.TwoPlaces(l) : null,
            input.HighestValue is { } h ? StrategyRules.TwoPlaces(h) : null,
            currency,
            bits), []);
    }

    /// <summary>
    /// Task document 2.14 ("How each parameter is found", "The end time on the copy", "Saving to
    /// the profile"): each parameter from <paramref name="given"/>, else
    /// <paramref name="strategy"/>'s default, else <paramref name="profile"/>'s; one fault per
    /// parameter not found, then T21's faults on the four as found (the lowest above the highest).
    /// The end time on the copy: on a negotiation a duration becomes <paramref name="at"/> plus
    /// it and a date is kept; on a listing a duration is kept as a duration. "No limit": none.
    /// <para>
    /// What may be saved to the profile: the parameters that had no default, neither the
    /// strategy's nor the profile's, for which the request gave a value or "no limit"; never a
    /// date for the end time (the profile keeps durations only). A price saved with a value while
    /// the profile holds no currency takes the currency found for this copy with it (the owner's
    /// answer of 23 December 2026), so the profile never holds a price without its currency.
    /// </para>
    /// </summary>
    public static (ResolvedParameters? Resolved, IReadOnlyList<string> Errors) Resolve(
        GivenParameters given,
        ParameterDefaults strategy,
        ParameterDefaults profile,
        StrategyTargetKind targetKind,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(given);
        ArgumentNullException.ThrowIfNull(strategy);
        ArgumentNullException.ThrowIfNull(profile);

        var errors = new List<string>();
        var save = ParameterColumns.None;

        // The end time: a value given (a duration or a date), "no limit" given, then the defaults.
        int? minutes = null;
        DateTimeOffset? date = null;
        var endGiven = given.EndsAfterMinutes is not null || given.LatestEndAt is not null || (given.NoLimit & EndTimeBit) != 0;
        if (endGiven)
        {
            minutes = given.EndsAfterMinutes;
            date = given.LatestEndAt;
            if (!strategy.HasEndTime && !profile.HasEndTime && given.LatestEndAt is null)
                save |= ParameterColumns.EndTime;
        }
        else if (strategy.HasEndTime)
        {
            minutes = strategy.EndsAfterMinutes;
        }
        else if (profile.HasEndTime)
        {
            minutes = profile.EndsAfterMinutes;
        }
        else
        {
            errors.Add(EndTimeMissing);
        }

        var (lowest, lowestFound) = Price(given.LowestValue, given.NoLimit, LowestValueBit, strategy.LowestValue, strategy.NoLimit, profile.LowestValue, profile.NoLimit, ParameterColumns.LowestValue, ref save);
        if (!lowestFound)
            errors.Add(LowestValueMissing);
        var (highest, highestFound) = Price(given.HighestValue, given.NoLimit, HighestValueBit, strategy.HighestValue, strategy.NoLimit, profile.HighestValue, profile.NoLimit, ParameterColumns.HighestValue, ref save);
        if (!highestFound)
            errors.Add(HighestValueMissing);

        // The currency: needed only when a price is set (T21 3.3); taken when found either way.
        string? currency;
        if (given.Currency is not null)
        {
            currency = given.Currency;
            if (strategy.Currency is null && profile.Currency is null)
                save |= ParameterColumns.Currency;
        }
        else
        {
            currency = strategy.Currency ?? profile.Currency;
        }

        if (currency is null && (lowest is not null || highest is not null))
            errors.Add(CurrencyMissing);

        if (lowest is { } low && highest is { } high && low > high)
            errors.Add(StrategyRules.LowestAboveHighest);

        if (errors.Count > 0)
            return (null, errors);

        DateTimeOffset? endsAt = date;
        int? keptMinutes = null;
        if (minutes is { } m)
        {
            if (targetKind == StrategyTargetKind.Listing)
                keptMinutes = m;
            else
                endsAt = StrategyRules.EndOf(at, m);
        }

        // A price saved with a value takes its currency with it when the profile has none: the
        // currency found for this copy (given, the strategy's or the profile's), not only a given one.
        if (SavesAPrice(save, given.LowestValue, given.HighestValue) && profile.Currency is null)
            save |= ParameterColumns.Currency;

        var saved = new ParameterDefaults(
            given.EndsAfterMinutes,
            given.LowestValue,
            given.HighestValue,
            save.HasFlag(ParameterColumns.Currency) ? currency : given.Currency,
            given.NoLimit & AllBits);

        return (new ResolvedParameters(endsAt, keptMinutes, lowest, highest, currency, save, saved), []);
    }

    /// <summary>
    /// Task document 2.14 ("Saving to the profile", the owner's answer of 23 December 2026): why
    /// an assignment's save would leave <paramref name="profile"/> (the caller's defaults as read
    /// in the assignment's transaction) in a state it must not be in; null when the save may be
    /// made. In order: a price saved with a value while the profile holds another currency than
    /// the copy's (<see cref="DefaultsCurrencyDiffers"/>); then the profile as it would be after
    /// the save checked as <c>PUT /profile/strategy-defaults</c> checks a set: the lowest value
    /// above the highest (<see cref="DefaultsLowestAboveHighest"/>), any other fault
    /// (<see cref="DefaultsNotValid"/>). On a clash nothing is saved (no partial save); the
    /// assignment itself is not refused. A fixed text: no value is named.
    /// </summary>
    public static string? SaveClash(ParameterDefaults profile, ResolvedParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(parameters);

        var columns = parameters.Unknown;
        if (columns == ParameterColumns.None)
            return null;

        var saved = parameters.Given;
        if (SavesAPrice(columns, saved.LowestValue, saved.HighestValue)
            && profile.Currency is not null
            && !string.Equals(profile.Currency, parameters.Currency, StringComparison.Ordinal))
            return DefaultsCurrencyDiffers;

        var mask = (columns.HasFlag(ParameterColumns.EndTime) ? EndTimeBit : 0)
                   | (columns.HasFlag(ParameterColumns.LowestValue) ? LowestValueBit : 0)
                   | (columns.HasFlag(ParameterColumns.HighestValue) ? HighestValueBit : 0);
        var merged = new StrategyGuardrailsInput(
            LowestValue: columns.HasFlag(ParameterColumns.LowestValue) ? saved.LowestValue : profile.LowestValue,
            HighestValue: columns.HasFlag(ParameterColumns.HighestValue) ? saved.HighestValue : profile.HighestValue,
            Currency: columns.HasFlag(ParameterColumns.Currency) ? saved.Currency : profile.Currency,
            EndsAfterMinutes: columns.HasFlag(ParameterColumns.EndTime) ? saved.EndsAfterMinutes : profile.EndsAfterMinutes,
            NoLimit: NamesOf((profile.NoLimit & ~mask) | (saved.NoLimit & mask)));
        // The profile holds no accepted terms, so there is no text to check for contact details.
        var faults = StrategyRules.ValidateDefaults(merged, checkContact: true).Errors;
        if (faults.Count == 0)
            return null;
        return faults.Count == 1 && faults[0] == StrategyRules.LowestAboveHighest
            ? DefaultsLowestAboveHighest
            : DefaultsNotValid;
    }

    /// <summary>Whether a save of <paramref name="columns"/> writes a price with a value (not "no limit").</summary>
    private static bool SavesAPrice(ParameterColumns columns, decimal? lowest, decimal? highest)
        => (columns.HasFlag(ParameterColumns.LowestValue) && lowest is not null)
           || (columns.HasFlag(ParameterColumns.HighestValue) && highest is not null);

    private static (decimal? Value, bool Found) Price(
        decimal? given,
        int givenNoLimit,
        int bit,
        decimal? strategyValue,
        int strategyNoLimit,
        decimal? profileValue,
        int profileNoLimit,
        ParameterColumns column,
        ref ParameterColumns save)
    {
        var strategyHas = strategyValue is not null || (strategyNoLimit & bit) != 0;
        var profileHas = profileValue is not null || (profileNoLimit & bit) != 0;
        if (given is not null || (givenNoLimit & bit) != 0)
        {
            if (!strategyHas && !profileHas)
                save |= column;
            return (given, true);
        }

        if (strategyHas)
            return (strategyValue, true);
        if (profileHas)
            return (profileValue, true);
        return (null, false);
    }
}

/// <summary>
/// T62 (task document 2.14, 3.2): the <c>parameters</c> of an assignment (on the start,
/// <c>strategyParameters</c>) as the caller sent them, before they are checked. Each member optional.
/// </summary>
public sealed record StrategyParametersInput(
    long? EndsAfterMinutes = null,
    DateTimeOffset? LatestEndAt = null,
    decimal? LowestValue = null,
    decimal? HighestValue = null,
    string? Currency = null,
    IReadOnlyList<string?>? NoLimit = null);

/// <summary>T62 (task document 2.14): the parameters a request gave, checked, as they would be stored.</summary>
public sealed record GivenParameters(
    int? EndsAfterMinutes,
    DateTimeOffset? LatestEndAt,
    decimal? LowestValue,
    decimal? HighestValue,
    string? Currency,
    int NoLimit)
{
    public static readonly GivenParameters None = new(null, null, null, null, null, 0);
}

/// <summary>
/// T62 (task document 2.14, 2.15): the defaults of the four parameters, a strategy's or a
/// person's: the end time as a duration, the two prices, the currency and the "no limit" bits. A
/// parameter has a default when it has a value or its "no limit" bit (the currency has no bit).
/// </summary>
public sealed record ParameterDefaults(
    int? EndsAfterMinutes,
    decimal? LowestValue,
    decimal? HighestValue,
    string? Currency,
    int NoLimit)
{
    public static readonly ParameterDefaults None = new(null, null, null, null, 0);

    public bool HasEndTime => EndsAfterMinutes is not null || (NoLimit & StrategyParameters.EndTimeBit) != 0;
}

/// <summary>T62 (task document 2.14): the profile default columns an assignment's save writes.</summary>
[Flags]
public enum ParameterColumns
{
    None = 0,
    EndTime = 1,
    LowestValue = 2,
    HighestValue = 4,
    Currency = 8
}

/// <summary>
/// T62 (task document 2.14): the four parameters as found for one copy: its end time as a date
/// (<see cref="LatestEndAt"/>) or, on a listing, as a duration (<see cref="EndsAfterMinutes"/>),
/// both null for "no limit"; the prices and the currency. <see cref="Unknown"/> names the
/// parameters the request gave that had no default (those a save may write), and
/// <see cref="Given"/> holds what the request gave for them.
/// </summary>
public sealed record ResolvedParameters(
    DateTimeOffset? LatestEndAt,
    int? EndsAfterMinutes,
    decimal? LowestValue,
    decimal? HighestValue,
    string? Currency,
    ParameterColumns Unknown,
    ParameterDefaults Given);
