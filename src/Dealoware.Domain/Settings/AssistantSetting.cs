using System.Globalization;

namespace Dealoware.Domain.Settings;

/// <summary>
/// T22 (task document 2.9; A6, PRD decision 110) and T47 (task document 2.9): the settings of the
/// assistant doorway, each a row of the engine settings table with a key and a row ID fixed in the
/// code, so every audit row of a setting points at one record (T10's rule). None is seeded: a
/// missing row means the default.
/// <list type="bullet">
/// <item>The two switches, on or off, default on: "every accept waits" (E5.5) and, from T47,
/// "private additions wait" (E9.4). Only the exact text <see cref="Off"/> is off; anything else, a
/// missing row included, is on, so no fault ever turns one off. Each is read by one row read in the
/// decision it is for (each doorway accept, each private addition), so a change acts at once.</item>
/// <item>The round limit (E5.7): a side's assistant rounds in one negotiation, 1 to 100, default 20.</item>
/// <item>The daily call limit (E5.7): a side's assistant's doorway calls on one negotiation in a
/// UTC day, 1 to 10,000, default 100.</item>
/// <item>The safety limit (E6.4): a participant's doorway calls in a UTC day, all tools and all its
/// assistant keys, 1 to 1,000,000, default 1,000.</item>
/// </list>
/// The three limits are read with T18's speed settings, at most a minute old; a row holding a value
/// a limit does not allow is read as the default, and the engine says so once a minute, as T18's
/// speed rows (<c>SpeedLimit</c>).
/// </summary>
public static class AssistantSetting
{
    /// <summary>"Every accept waits" (E5.5): the sets' <c>everyAcceptWaits</c>.</summary>
    public const string EveryAcceptWaitsKey = "assistant-every-accept-waits";

    /// <summary>The round limit (E5.7): the sets' <c>platformRoundLimit</c>.</summary>
    public const string RoundLimitKey = "assistant-rounds-per-negotiation";

    /// <summary>The daily call limit (E5.7): the sets' <c>dailyCallLimit</c>.</summary>
    public const string DailyCallLimitKey = "assistant-calls-per-negotiation-per-day";

    /// <summary>The safety limit (E6.4): the sets' <c>doorwayActionLimit</c>.</summary>
    public const string SafetyLimitKey = "assistant-calls-per-participant-per-day";

    /// <summary>T47: "private additions wait" (E9.4): what an assistant adds to its owner's private knowledge waits for the owner.</summary>
    public const string PrivateAdditionsWaitKey = "assistant-private-additions-wait";

    /// <summary>The one value that turns a switch off.</summary>
    public const string Off = "off";

    /// <summary>The value that turns a switch on (the default).</summary>
    public const string On = "on";

    /// <summary>The round limit with no row: 20 (question 3 (a)).</summary>
    public const int RoundLimitDefault = 20;

    /// <summary>The daily call limit with no row: 100 a day per side (question 3 (a)).</summary>
    public const int DailyCallLimitDefault = 100;

    /// <summary>The safety limit with no row: 1,000 a participant a UTC day (question 2 (a)).</summary>
    public const int SafetyLimitDefault = 1_000;

    /// <summary>Every key, in the order the engine settings page shows them.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        EveryAcceptWaitsKey,
        RoundLimitKey,
        DailyCallLimitKey,
        SafetyLimitKey,
        PrivateAdditionsWaitKey,
    ];

    /// <summary>The three limits, read with T18's speed settings.</summary>
    public static readonly IReadOnlyList<string> LimitKeys =
    [
        RoundLimitKey,
        DailyCallLimitKey,
        SafetyLimitKey,
    ];

    /// <summary>Each setting's row id, fixed in the code, so every audit row of a setting points at one record.</summary>
    public static readonly IReadOnlyDictionary<string, Guid> RowIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        [EveryAcceptWaitsKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100900"),
        [RoundLimitKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100a00"),
        [DailyCallLimitKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100b00"),
        [SafetyLimitKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100c00"),
        [PrivateAdditionsWaitKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100d00"),
    };

    /// <summary>T47: whether a key is one of the switches, on or off; every other key is a limit.</summary>
    public static bool IsSwitch(string key) => key is EveryAcceptWaitsKey or PrivateAdditionsWaitKey;

    /// <summary>Whether a key is one of the three limits.</summary>
    public static bool IsLimitKey(string key) => key is RoundLimitKey or DailyCallLimitKey or SafetyLimitKey;

    /// <summary>A limit's default.</summary>
    public static int DefaultOf(string key) => key switch
    {
        RoundLimitKey => RoundLimitDefault,
        DailyCallLimitKey => DailyCallLimitDefault,
        SafetyLimitKey => SafetyLimitDefault,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not an assistant limit."),
    };

    /// <summary>The smallest value a limit allows: 1 for each.</summary>
    public static int MinOf(string key) => key switch
    {
        RoundLimitKey or DailyCallLimitKey or SafetyLimitKey => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not an assistant limit."),
    };

    /// <summary>The largest value a limit allows: 100 rounds, 10,000 calls a day per side, 1,000,000 a participant a day.</summary>
    public static int MaxOf(string key) => key switch
    {
        RoundLimitKey => 100,
        DailyCallLimitKey => 10_000,
        SafetyLimitKey => 1_000_000,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not an assistant limit."),
    };

    /// <summary>Whether a whole number may be set for the limit <paramref name="key"/>.</summary>
    public static bool IsLimit(string key, int value) => value >= MinOf(key) && value <= MaxOf(key);

    /// <summary>A limit as the setting's value stores it: plain digits.</summary>
    public static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The limit a stored row of <paramref name="key"/> gives, or null when it is not one (plain digits in its range).</summary>
    public static int? Parse(string key, string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && IsLimit(key, parsed)
            ? parsed
            : null;

    /// <summary>The limit a stored row gives: its value when allowed, otherwise (and with no row) the default.</summary>
    public static int LimitFrom(string key, string? value) => Parse(key, value) ?? DefaultOf(key);

    /// <summary>Whether a value is one a switch allows: exactly <see cref="On"/> or <see cref="Off"/>.</summary>
    public static bool IsSwitchValue(string? value) => value is On or Off;

    /// <summary>
    /// Whether a switch is on, from its stored value: false only for exactly <see cref="Off"/>;
    /// anything else, a missing row (null) included, is on.
    /// </summary>
    public static bool SwitchFrom(string? value) => !string.Equals(value, Off, StringComparison.Ordinal);

    /// <summary>A switch as the setting's value stores it.</summary>
    public static string SwitchText(bool on) => on ? On : Off;
}
