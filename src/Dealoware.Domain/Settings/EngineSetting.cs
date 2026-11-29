using System.Globalization;

namespace Dealoware.Domain.Settings;

/// <summary>
/// One engine setting (T10 spec §8.1): a row of the EngineSettings table,
/// its value kept as text and read by the code for its key. The id is fixed
/// in the code, so every audit row of a setting points at one record. T10
/// has one setting, the listing limit (§8.2); T22 adds its three as more rows.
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

    public Guid Id { get; private set; }

    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    /// <summary>Concurrency token, as on the other records. Every edit moves it.</summary>
    public uint Version { get; private set; }

    /// <summary>Time of the last change (UTC), or null until the first.</summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    private EngineSetting() { }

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

    /// <summary>
    /// The limit in force for one participant (spec §7.2): the participant's
    /// override if it is set, otherwise the setting. An override that is not a
    /// limit (only a hand edit of the database can store one) is ignored, as a
    /// setting value that is not one is.
    /// </summary>
    public static int ListingLimitFor(int? participantOverride, string? settingValue)
        => participantOverride is { } own && IsListingLimit(own) ? own : ListingLimitFrom(settingValue);
}
