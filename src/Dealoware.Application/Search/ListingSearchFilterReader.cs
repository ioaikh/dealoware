using System.Globalization;
using System.Text.RegularExpressions;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Domain.Artifacts;

namespace Dealoware.Application.Search;

/// <summary>
/// T11 (spec §3.2, §3.3, §3.5 rows 2 and 8 to 20, §7): the checks of the filter parameters, in
/// the order of the table. A value is trimmed first; a blank one counts as left out. Category
/// and state are read by the create's own functions; the unit is made upper case by the rule
/// the engine stores it by; numbers and times are read by strict readers of their own, not the
/// framework's lenient parse.
/// </summary>
public static partial class ListingSearchFilterReader
{
    /// <summary>The widths of the columns the filters are compared with (spec §3.2).</summary>
    public const int MostIntentCharacters = ArtifactValidator.MaxIntentLength;

    public const int MostCityCharacters = Artifact.LocationCityMaxLength;

    public const int MostUnitCharacters = ArtifactValidator.MaxCurrencyLength;

    /// <summary>A bound's size must stay below a listing's own (spec §7.5).</summary>
    public const decimal AmountLimit = ArtifactValidator.AmountLimit;

    // The refusals of spec §3.5, word for word.
    public const string IntentTooLongMessage = "Query parameter 'intent' must be at most 256 characters.";
    public const string CategoryMessage = "Query parameter 'category' must be one of: goods, vehicles, property, services, rentals, other.";
    public const string StateMessage = "Query parameter 'state' must be the two-letter code of a US state or DC.";
    public const string CityNeedsStateMessage = "Query parameter 'state' is required when 'city' is given.";
    public const string CityTooLongMessage = "Query parameter 'city' must be at most 100 characters.";
    public const string ZipMessage = "Query parameter 'zip' must be 5 digits.";
    public const string UnitNeededMessage = "Query parameter 'valueUnit' is required when 'valueMin' or 'valueMax' is given.";
    public const string UnitNeedsBoundMessage = "Query parameter 'valueUnit' needs 'valueMin' or 'valueMax'.";
    public const string UnitTooLongMessage = "Query parameter 'valueUnit' must be at most 16 characters.";
    public const string ValueOrderMessage = "Query parameter 'valueMin' must not be greater than 'valueMax'.";
    public const string TimeOrderMessage = "Query parameter 'timeFrom' must not be later than 'timeTo'.";

    /// <summary>Row 2, for the parameter named.</summary>
    public static string ControlCharactersMessage(string name) => $"Query parameter '{name}' must not contain control characters.";

    /// <summary>Row 17, for the parameter named.</summary>
    public static string NumberMessage(string name)
        => $"Query parameter '{name}' must be a plain number with at most 4 decimal places, smaller than 100,000,000,000,000 in size.";

    /// <summary>Row 19, for the parameter named.</summary>
    public static string TimeMessage(string name)
        => $"Query parameter '{name}' must be a date and time with a time zone, such as 2026-12-01T00:00:00Z.";

    /// <summary>
    /// Row 2: the first of <c>intent</c>, <c>city</c> and <c>valueUnit</c>, in that order, that
    /// holds a control character after trimming; null when none does. It comes before every
    /// other check: PostgreSQL refuses U+0000 in a text even as a parameter (spec §3.5).
    /// </summary>
    public static string? ControlCharacterRefusal(ListingSearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var (name, value) in new[] { ("intent", request.Intent), ("city", request.City), ("valueUnit", request.ValueUnit) })
        {
            if (Given(value) is { } text && text.Any(IsControlCharacter))
                return ControlCharactersMessage(name);
        }

        return null;
    }

    /// <summary>
    /// Rows 8 to 20, in their order: the filters as checked, or the first refusal. Row 2 has
    /// passed before this is called.
    /// </summary>
    public static bool TryRead(ListingSearchRequest request, out ListingSearchFilters filters, out string? error)
    {
        ArgumentNullException.ThrowIfNull(request);
        filters = ListingSearchFilters.None;
        error = null;

        // Row 8.
        var intent = Given(request.Intent);
        if (intent is not null && intent.Length > MostIntentCharacters)
            return Refuse(IntentTooLongMessage, out error);

        // Row 9: the category's key, by the create's own function.
        string? category = null;
        if (Given(request.Category) is { } categoryText)
        {
            if (!ListingCategories.TryNormalize(categoryText, out var key))
                return Refuse(CategoryMessage, out error);
            category = key;
        }

        // Row 10: the state's code, by the create's own function.
        string? state = null;
        if (Given(request.State) is { } stateText)
        {
            if (!UsStates.TryNormalize(stateText, out var code))
                return Refuse(StateMessage, out error);
            state = code;
        }

        // Rows 11 and 12: a city needs a state, and fits its column.
        var city = Given(request.City);
        if (city is not null && state is null)
            return Refuse(CityNeedsStateMessage, out error);
        if (city is not null && city.Length > MostCityCharacters)
            return Refuse(CityTooLongMessage, out error);

        // Row 13: exactly five of the digits 0 to 9.
        var zip = Given(request.Zip);
        if (zip is not null && !(zip.Length == Artifact.LocationZipLength && zip.All(c => c is >= '0' and <= '9')))
            return Refuse(ZipMessage, out error);

        // Rows 14 to 16: the unit, needed with a bound and only with one.
        var unit = Given(request.ValueUnit);
        var minText = Given(request.ValueMin);
        var maxText = Given(request.ValueMax);
        if (unit is null && (minText is not null || maxText is not null))
            return Refuse(UnitNeededMessage, out error);
        if (unit is not null && minText is null && maxText is null)
            return Refuse(UnitNeedsBoundMessage, out error);
        if (unit is not null && unit.Length > MostUnitCharacters)
            return Refuse(UnitTooLongMessage, out error);

        // Rows 17 and 18: plain numbers, the lower not above the upper.
        decimal? min = null;
        decimal? max = null;
        if (minText is not null)
        {
            if (!TryReadPlainNumber(minText, out var value))
                return Refuse(NumberMessage("valueMin"), out error);
            min = value;
        }

        if (maxText is not null)
        {
            if (!TryReadPlainNumber(maxText, out var value))
                return Refuse(NumberMessage("valueMax"), out error);
            max = value;
        }

        if (min > max)
            return Refuse(ValueOrderMessage, out error);

        // Rows 19 and 20: dates and times with their offsets, the earlier not after the later.
        DateTimeOffset? from = null;
        DateTimeOffset? to = null;
        if (Given(request.TimeFrom) is { } fromText)
        {
            if (!TryReadTime(fromText, out var moment))
                return Refuse(TimeMessage("timeFrom"), out error);
            from = moment;
        }

        if (Given(request.TimeTo) is { } toText)
        {
            if (!TryReadTime(toText, out var moment))
                return Refuse(TimeMessage("timeTo"), out error);
            to = moment;
        }

        if (from > to)
            return Refuse(TimeOrderMessage, out error);

        filters = new ListingSearchFilters(
            intent,
            category,
            state,
            city,
            zip,
            // The unit as the engine stores one (ArtifactValue.Create): upper case, by the invariant rule.
            unit?.ToUpperInvariant(),
            min,
            max,
            from,
            to);
        return true;
    }

    /// <summary>
    /// A plain number (spec §7.5): an optional <c>-</c>, then 1 to 15 of the digits 0 to 9, then
    /// optionally a <c>.</c> and 1 to 4 of them; its size below 100,000,000,000,000. Nothing else:
    /// no <c>+</c>, exponent, separator or white space.
    /// </summary>
    public static bool TryReadPlainNumber(string text, out decimal value)
    {
        value = 0;
        if (text is null || !PlainNumber().IsMatch(text))
            return false;
        value = decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return Math.Abs(value) < AmountLimit;
    }

    /// <summary>
    /// A date and time with its offset (spec §7.6): <c>yyyy-MM-ddTHH:mm:ss</c>, optionally a
    /// <c>.</c> and 1 to 7 digits, then <c>Z</c> or <c>+hh:mm</c> or <c>-hh:mm</c>, each letter a
    /// capital. A real date and time of the years 0001 to 9999; an offset of at most 14 hours;
    /// the moment, taken to UTC, still in those years. The moment is given in UTC.
    /// </summary>
    public static bool TryReadTime(string text, out DateTimeOffset moment)
    {
        moment = default;
        var match = text is null ? Match.Empty : DateAndTime().Match(text);
        if (!match.Success)
            return false;

        var year = Number(match, "year");
        var month = Number(match, "month");
        var day = Number(match, "day");
        var hour = Number(match, "hour");
        var minute = Number(match, "minute");
        var second = Number(match, "second");
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        var ticks = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).Ticks;
        if (match.Groups["fraction"].Success)
            ticks += long.Parse(match.Groups["fraction"].Value.PadRight(7, '0'), NumberStyles.None, CultureInfo.InvariantCulture);

        if (match.Groups["sign"].Success)
        {
            var offsetHours = Number(match, "offsetHours");
            var offsetMinutes = Number(match, "offsetMinutes");
            var offset = offsetHours * 60 + offsetMinutes;
            if (offsetMinutes > 59 || offset > 14 * 60)
                return false;
            // Local time minus its offset is UTC.
            ticks -= (match.Groups["sign"].Value == "-" ? -offset : offset) * TimeSpan.TicksPerMinute;
        }

        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
            return false;

        moment = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    /// <summary>
    /// One of U+0000 to U+001F or U+007F to U+009F (spec §2).
    /// </summary>
    public static bool IsControlCharacter(char c) => c is <= '\u001F' or (>= '\u007F' and <= '\u009F');

    /// <summary>The trimmed value, or null when it is left out or blank (spec §3.3, rules 3 and 4).</summary>
    private static string? Given(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool Refuse(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static int Number(Match match, string group)
        => int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\A-?[0-9]{1,15}(?:\.[0-9]{1,4})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainNumber();

    [GeneratedRegex(
        @"\A(?<year>[0-9]{4})-(?<month>[0-9]{2})-(?<day>[0-9]{2})T(?<hour>[0-9]{2}):(?<minute>[0-9]{2}):(?<second>[0-9]{2})"
        + @"(?:\.(?<fraction>[0-9]{1,7}))?(?:Z|(?<sign>[+-])(?<offsetHours>[0-9]{2}):(?<offsetMinutes>[0-9]{2}))\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex DateAndTime();
}
