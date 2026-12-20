using System.Globalization;

namespace Dealoware.Domain.Speed;

/// <summary>
/// T18 (E6.5): the sizes of the speed limits. The exact sizes come back to the
/// operator as settings; a missing or unusable row uses the default here.
/// </summary>
public static class SpeedLimit
{
    public const string KeyPerMinuteKey = "speed-key-per-minute";

    public const string AddressPerMinuteKey = "speed-address-per-minute";

    public const string StartsPerDayKey = "negotiation-starts-per-day";

    public const int KeyPerMinuteDefault = 600;

    public const int AddressPerMinuteDefault = 100_000;

    public const int StartsPerDayDefault = 100;

    public const int Min = 1;

    public const int Max = 1_000_000;

    public static readonly TimeSpan CallWindow = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan StartWindow = TimeSpan.FromHours(24);

    public static int From(string? value, int fallback)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed is >= Min and <= Max
            ? parsed
            : fallback;
}
