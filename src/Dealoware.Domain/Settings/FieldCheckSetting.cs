using System.Globalization;

namespace Dealoware.Domain.Settings;

/// <summary>
/// T61 (E1.8, A6, task document 2.4, 3.1): the three settings of the field checks, each
/// a row of the engine settings table with a key and a row ID fixed in the code (T10's rule). None
/// is seeded: a missing row means the default.
/// <list type="bullet">
/// <item>The two outside services, Jev and the AI model: on or off, default off. Only the exact
/// text <see cref="On"/> is on, so no fault ever sends a text anywhere.</item>
/// <item>The calls each outside service may be asked in one UTC day: 0 to 100,000, default 1,000.</item>
/// </list>
/// They are read once in each checked write, so a change acts on the next one. The two contact
/// checks T61 had are gone (T23, task document 3.14): a row left of one is never read.
/// </summary>
public static class FieldCheckSetting
{
    /// <summary>Whether TypeSafe AI's Jev may be asked.</summary>
    public const string JevKey = "field-check-jev";

    /// <summary>Whether Anthropic's AI model may be asked.</summary>
    public const string ModelKey = "field-check-model";

    /// <summary>The calls a day for each outside service.</summary>
    public const string DailyCallsKey = "field-check-daily-calls";

    public const string On = "on";
    public const string Off = "off";

    public const int DailyCallsDefault = 1_000;
    public const int DailyCallsMin = 0;
    public const int DailyCallsMax = 100_000;

    /// <summary>The three keys, in the order the engine settings page shows them.</summary>
    public static readonly IReadOnlyList<string> Keys = [JevKey, ModelKey, DailyCallsKey];

    /// <summary>
    /// Each setting's row ID, the same in every database. The two that end in 1500 and 1600 were the
    /// contact checks' and are not given again.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Guid> RowIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        [JevKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101700"),
        [ModelKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101800"),
        [DailyCallsKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101900"),
    };

    /// <summary>One of the two outside services: off unless the row holds exactly <see cref="On"/>.</summary>
    public static bool IsServiceKey(string key) => key is JevKey or ModelKey;

    /// <summary>Whether the stored value of an outside service has it on; a missing row (null) has not.</summary>
    public static bool ServiceFrom(string? value) => string.Equals(value, On, StringComparison.Ordinal);

    /// <summary>The daily cap a stored value gives, or null when it is not one (plain digits, 0 to 100,000).</summary>
    public static int? ParseDailyCalls(string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var calls) && calls <= DailyCallsMax
            ? calls
            : null;

    /// <summary>The daily cap a stored value gives; the default with no row or a bad one.</summary>
    public static int DailyCallsFrom(string? value) => ParseDailyCalls(value) ?? DailyCallsDefault;

    /// <summary>Whether a value is one the setting <paramref name="key"/> allows.</summary>
    public static bool IsValue(string key, string? value) => key == DailyCallsKey
        ? ParseDailyCalls(value) is not null
        : value is On or Off;
}
