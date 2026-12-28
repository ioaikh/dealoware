using System.Globalization;

namespace Dealoware.Domain.Speed;

/// <summary>
/// T18 (E6.5, task document §2.3): the five speed limits the operator sets, each a row of the
/// engine settings table, read by its key. No row is seeded: a missing row uses the default here
/// (or, in a development host, the default configuration names, <see cref="DefaultsSection"/>),
/// with no log line. A row whose value is not a whole number from the setting's minimum
/// (<see cref="MinOf"/>) to <see cref="Max"/> uses the default too, and the engine says so once a
/// minute.
/// </summary>
public static class SpeedLimit
{
    /// <summary>Calls a minute per key (owner's decision 1 (a): 600).</summary>
    public const string KeyPerMinuteKey = "speed-key-per-minute";

    /// <summary>Calls a minute per address, signed in or not (3,000).</summary>
    public const string AddressPerMinuteKey = "speed-address-per-minute";

    /// <summary>Changing calls (POST, PUT, PATCH, DELETE) a minute per participant, across its keys (120).</summary>
    public const string ParticipantChangesPerMinuteKey = "speed-participant-changes-per-minute";

    /// <summary>Searches (<c>GET /search/artifacts</c>) a minute per participant, across its keys (30).</summary>
    public const string ParticipantSearchesPerMinuteKey = "speed-participant-searches-per-minute";

    /// <summary>Negotiation starts per participant in any 24 hours (NEG-9; 100).</summary>
    public const string StartsPerDayKey = "negotiation-starts-per-day";

    /// <summary>
    /// T20 (task document 2.10, 3.1): the Platform's signed calls a minute, all of them, counted
    /// under the one subject <c>platform</c> instead of their addresses (30,000).
    /// </summary>
    public const string PlatformPerMinuteKey = "speed-platform-per-minute";

    /// <summary>
    /// T23 (E1.5, task document 3.12): upload addresses for listings' photos per participant in any 24
    /// hours (200). Read at each one, not from the copy's minute, so a change counts at once.
    /// </summary>
    public const string PhotoSlotsPerDayKey = "photo-slots-per-day";

    public const int KeyPerMinuteDefault = 600;

    public const int AddressPerMinuteDefault = 3_000;

    public const int ParticipantChangesPerMinuteDefault = 120;

    public const int ParticipantSearchesPerMinuteDefault = 30;

    public const int StartsPerDayDefault = 100;

    public const int PlatformPerMinuteDefault = 30_000;

    public const int PhotoSlotsPerDayDefault = 200;

    /// <summary>The smallest value any limit may hold (the configured development defaults).</summary>
    public const int Min = 1;

    /// <summary>
    /// Review fix (security S2): the smallest value the operator may set for each limit, so no
    /// setting can lock every caller out, the admin console included (it is counted per address).
    /// </summary>
    public static int MinOf(string key) => key switch
    {
        KeyPerMinuteKey => 60,
        AddressPerMinuteKey => 300,
        ParticipantChangesPerMinuteKey => 10,
        ParticipantSearchesPerMinuteKey => 5,
        StartsPerDayKey => 1,
        PhotoSlotsPerDayKey => 1,
        // T20 (task document 2.10): never lower than one address's may be set.
        PlatformPerMinuteKey => MinOf(AddressPerMinuteKey),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not a speed limit."),
    };

    /// <summary>The largest value a row may hold.</summary>
    public const int Max = 1_000_000;

    /// <summary>
    /// The configuration section that may name another default for a setting with no row, by its
    /// key (<c>SpeedLimits:Defaults:speed-key-per-minute</c>). The shipped settings leave it empty;
    /// the development settings raise every default, as they do for the two auth limits, so tests
    /// run with high limits and each limit test sets its own. A value that is not a whole number
    /// from 1 to 1,000,000 is ignored.
    /// </summary>
    public const string DefaultsSection = "SpeedLimits:Defaults";

    /// <summary>The keys (T18's five, T20's Platform limit and T23's photo limit), in the order the engine settings page shows them.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        KeyPerMinuteKey,
        ParticipantChangesPerMinuteKey,
        ParticipantSearchesPerMinuteKey,
        AddressPerMinuteKey,
        StartsPerDayKey,
        PlatformPerMinuteKey,
        PhotoSlotsPerDayKey,
    ];

    /// <summary>Each setting's row id, fixed in the code, so every audit row of a setting points at one record.</summary>
    public static readonly IReadOnlyDictionary<string, Guid> RowIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        [KeyPerMinuteKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100300"),
        [AddressPerMinuteKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100400"),
        [ParticipantChangesPerMinuteKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100500"),
        [ParticipantSearchesPerMinuteKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100600"),
        [StartsPerDayKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100700"),
        [PlatformPerMinuteKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100800"),
        [PhotoSlotsPerDayKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d102000"),
    };

    /// <summary>The engine's own default for a key.</summary>
    public static int DefaultOf(string key) => key switch
    {
        KeyPerMinuteKey => KeyPerMinuteDefault,
        AddressPerMinuteKey => AddressPerMinuteDefault,
        ParticipantChangesPerMinuteKey => ParticipantChangesPerMinuteDefault,
        ParticipantSearchesPerMinuteKey => ParticipantSearchesPerMinuteDefault,
        StartsPerDayKey => StartsPerDayDefault,
        PlatformPerMinuteKey => PlatformPerMinuteDefault,
        PhotoSlotsPerDayKey => PhotoSlotsPerDayDefault,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not a speed limit."),
    };

    /// <summary>Whether a whole number is a speed limit: 1 to 1,000,000.</summary>
    public static bool IsLimit(int value) => value is >= Min and <= Max;

    /// <summary>Whether a whole number may be set for <paramref name="key"/>: its minimum to 1,000,000.</summary>
    public static bool IsLimit(string key, int value) => value >= MinOf(key) && value <= Max;

    /// <summary>A limit as the setting's value stores it: plain digits.</summary>
    public static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The limit a stored text gives, or null when it is not one (plain digits, 1 to 1,000,000).</summary>
    public static int? Parse(string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && IsLimit(parsed)
            ? parsed
            : null;

    /// <summary>The limit a stored row of <paramref name="key"/> gives, or null (plain digits, its minimum to 1,000,000).</summary>
    public static int? Parse(string key, string? value)
        => Parse(value) is { } parsed && IsLimit(key, parsed) ? parsed : null;
}
