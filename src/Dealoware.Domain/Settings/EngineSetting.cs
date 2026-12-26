using System.Globalization;

namespace Dealoware.Domain.Settings;

/// <summary>
/// One engine setting (T10 spec §8.1): a row of the EngineSettings table,
/// its value kept as text and read by the code for its key. The id is fixed
/// in the code, so every audit row of a setting points at one record. T10
/// has one setting, the listing limit (§8.2); T13 adds the pause limit (T13 spec
/// §9.1); T18 adds its speed limits (<c>SpeedLimit</c>), and T22 and T47 the assistant's
/// (<see cref="AssistantSetting"/>), as more rows.
/// </summary>
public sealed class EngineSetting
{
    public const int MaxKeyLength = 64;
    public const int MaxValueLength = 256;

    /// <summary>The listing limit's key (spec §8.2).</summary>
    public const string ListingLimitKey = "listing-limit";

    /// <summary>The listing limit's row, the same in every database.</summary>
    public static readonly Guid ListingLimitId = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100100");

    /// <summary>
    /// The limit when the row is missing or holds no limit (spec §8.2). A
    /// different default is a change here, never to the seeded row.
    /// </summary>
    public const int ListingLimitDefault = 100;

    /// <summary>The smallest limit, of the setting and of an override (spec §8.2, §8.4).</summary>
    public const int ListingLimitMin = 1;

    /// <summary>The largest limit, of the setting and of an override (spec §8.2, §8.4).</summary>
    public const int ListingLimitMax = 10_000;

    /// <summary>T13 (spec §9.1): the pause limit's key, in whole days.</summary>
    public const string PauseLimitKey = "negotiation-pause-limit-days";

    /// <summary>T13 (spec §9.1): the pause limit's row, the same in every database.</summary>
    public static readonly Guid PauseLimitId = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100200");

    /// <summary>
    /// T13 (spec §9.1, PRD decision 95): the pause limit when the row is missing or holds no
    /// limit. A different default is a change here, never to the seeded row.
    /// </summary>
    public const int PauseLimitDefaultDays = 7;

    /// <summary>The shortest pause limit, in days (spec §9.1).</summary>
    public const int PauseLimitMinDays = 1;

    /// <summary>The longest pause limit, in days (spec §9.1).</summary>
    public const int PauseLimitMaxDays = 90;

    public Guid Id { get; private set; }

    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    /// <summary>Concurrency token, as on the other records. Every edit moves it.</summary>
    public uint Version { get; private set; }

    /// <summary>Time of the last change (UTC), or null until the first.</summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    private EngineSetting() { }

    /// <summary>
    /// T18 (task document §2.12): a setting with no row yet, as the console shows it: version 0, no
    /// value, never changed. The first change stores it (version 1); its id is fixed in the code,
    /// so every audit row of the setting points at one record.
    /// </summary>
    public static EngineSetting Unsaved(Guid id, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > MaxKeyLength)
            throw new ArgumentException("A setting's key is at most 64 characters.", nameof(key));
        return new EngineSetting { Id = id, Key = key, Value = string.Empty, Version = 0, UpdatedAt = null };
    }

    /// <summary>
    /// The admin edit: the new value, the next <see cref="Version"/> and the
    /// time of the change. The caller checks the value for its key, and that
    /// it differs from the one stored.
    /// </summary>
    public void Edit(string value, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > MaxValueLength)
            throw new ArgumentException("A setting's value is at most 256 characters.", nameof(value));

        Value = value;
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Whether a whole number is a listing limit: 1 to 10,000.</summary>
    public static bool IsListingLimit(int value) => value is >= ListingLimitMin and <= ListingLimitMax;

    /// <summary>A listing limit as the setting's value stores it: plain digits.</summary>
    public static string ListingLimitText(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The listing limit a stored value gives: the value when it is a whole
    /// number from 1 to 10,000, otherwise (and with no row) the default.
    /// </summary>
    public static int ListingLimitFrom(string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && IsListingLimit(limit)
            ? limit
            : ListingLimitDefault;

    /// <summary>Whether a whole number is a pause limit: 1 to 90 days (spec §9.1).</summary>
    public static bool IsPauseLimit(int days) => days is >= PauseLimitMinDays and <= PauseLimitMaxDays;

    /// <summary>A pause limit as the setting's value stores it: plain digits.</summary>
    public static string PauseLimitText(int days) => days.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The pause limit a stored value gives, in days (spec §9.1): the value when it is a whole
    /// number from 1 to 90, otherwise (and with no row) the default, 7.
    /// </summary>
    public static int PauseLimitDaysFrom(string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && IsPauseLimit(days)
            ? days
            : PauseLimitDefaultDays;

    /// <summary>
    /// The limit in force for one participant (spec §7.2): the participant's
    /// override if it is set, otherwise the setting. An override that is not a
    /// limit (only a hand edit of the database can store one) is ignored, as a
    /// setting value that is not one is.
    /// </summary>
    public static int ListingLimitFor(int? participantOverride, string? settingValue)
        => participantOverride is { } own && IsListingLimit(own) ? own : ListingLimitFrom(settingValue);
}
