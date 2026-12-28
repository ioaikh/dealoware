using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.Speed;

/// <summary>
/// The speed limits as one copy holds them for a minute (T18's five, and T20's Platform limit), and
/// T22's three assistant limits, read with them (task document 2.9). T23's photo limit is here for
/// its default and its warning; each upload address reads its own row (<see cref="SpeedSettings.ValueOf"/>).
/// </summary>
public sealed record SpeedLimits(
    int KeyPerMinute,
    int AddressPerMinute,
    int ChangesPerMinute,
    int SearchesPerMinute,
    int StartsPerDay,
    int PlatformPerMinute = SpeedLimit.PlatformPerMinuteDefault,
    int RoundLimit = AssistantSetting.RoundLimitDefault,
    int DailyCallLimit = AssistantSetting.DailyCallLimitDefault,
    int SafetyLimit = AssistantSetting.SafetyLimitDefault,
    int PhotoSlotsPerDay = SpeedLimit.PhotoSlotsPerDayDefault)
{
    public int Of(string key) => key switch
    {
        AssistantSetting.RoundLimitKey => RoundLimit,
        AssistantSetting.DailyCallLimitKey => DailyCallLimit,
        AssistantSetting.SafetyLimitKey => SafetyLimit,
        SpeedLimit.KeyPerMinuteKey => KeyPerMinute,
        SpeedLimit.AddressPerMinuteKey => AddressPerMinute,
        SpeedLimit.ParticipantChangesPerMinuteKey => ChangesPerMinute,
        SpeedLimit.ParticipantSearchesPerMinuteKey => SearchesPerMinute,
        SpeedLimit.StartsPerDayKey => StartsPerDay,
        SpeedLimit.PlatformPerMinuteKey => PlatformPerMinute,
        SpeedLimit.PhotoSlotsPerDayKey => PhotoSlotsPerDay,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not a speed limit."),
    };
}

/// <summary>
/// T18 (task document §2.3, §2.12): the five speed limits, read from the engine settings table at
/// most once a minute per copy, not per request, on the counter's own connections. A missing row
/// uses the default (the engine's, or one the configuration names under
/// <see cref="SpeedLimit.DefaultsSection"/>), with no log line. A row whose value is not a whole
/// number from 1 to 1,000,000 uses the default, and each read (so once a minute) writes one
/// Warning line naming the setting. If the read fails, the copy keeps what it held (the defaults
/// before the first read); the counter's own statement decides whether the request is served.
/// <para>
/// T22 (task document 2.9): the assistant's three limits (<see cref="AssistantSetting.LimitKeys"/>)
/// are read in the same read, at most a minute old. A missing row uses the engine's default, with
/// no log line (no configuration names another); a row whose value the limit does not allow uses
/// the default, and each read writes one Warning line naming the setting, as the speed limits.
/// </para>
/// </summary>
public sealed class SpeedSettings
{
    public static readonly TimeSpan ReadEvery = TimeSpan.FromMinutes(1);

    private readonly ISpeedCounter _counter;
    private readonly TimeProvider _clock;
    private readonly ILogger<SpeedSettings> _logger;
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly SpeedLimits _defaults;
    private SpeedLimits _current;
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;

    /// <param name="configuredDefaults">
    /// Whether <see cref="SpeedLimit.DefaultsSection"/> is read: only outside strict mode
    /// (Development and tests), so in production a limit changes only through the audited
    /// settings page (review fix).
    /// </param>
    public SpeedSettings(ISpeedCounter counter, TimeProvider clock, IConfiguration configuration, ILogger<SpeedSettings> logger, bool configuredDefaults = true)
    {
        _counter = counter;
        _clock = clock;
        _logger = logger;
        _defaults = configuredDefaults ? DefaultsFrom(configuration) : DefaultsFrom(null);
        _current = _defaults;
    }

    /// <summary>The defaults this copy uses for a setting with no row.</summary>
    public SpeedLimits Defaults => _defaults;

    /// <summary>The default of one key for this copy.</summary>
    public int DefaultOf(string key) => _defaults.Of(key);

    /// <summary>T23: a limit from its row just read, or this copy's default when there is none or it holds no limit.</summary>
    public int ValueOf(string key, string? stored) => SpeedLimit.Parse(key, stored) ?? _defaults.Of(key);

    /// <summary>The engine's defaults, each replaced by a valid value the configuration names.</summary>
    public static SpeedLimits DefaultsFrom(IConfiguration? configuration)
    {
        int Read(string key) => SpeedLimit.Parse(configuration?[$"{SpeedLimit.DefaultsSection}:{key}"]) ?? SpeedLimit.DefaultOf(key);
        return new SpeedLimits(
            Read(SpeedLimit.KeyPerMinuteKey),
            Read(SpeedLimit.AddressPerMinuteKey),
            Read(SpeedLimit.ParticipantChangesPerMinuteKey),
            Read(SpeedLimit.ParticipantSearchesPerMinuteKey),
            Read(SpeedLimit.StartsPerDayKey),
            Read(SpeedLimit.PlatformPerMinuteKey),
            PhotoSlotsPerDay: Read(SpeedLimit.PhotoSlotsPerDayKey));
    }

    /// <summary>The rows one read names: the speed limits' and the assistant's three (T22).</summary>
    private static readonly IReadOnlyList<string> ReadKeys = [.. SpeedLimit.Keys, .. AssistantSetting.LimitKeys];

    /// <summary>The limits, read again when the last read is a minute old.</summary>
    public async ValueTask<SpeedLimits> CurrentAsync(CancellationToken cancellationToken)
    {
        if (_clock.GetUtcNow() - _readAt < ReadEvery)
            return _current;

        await _reading.WaitAsync(cancellationToken);
        try
        {
            var now = _clock.GetUtcNow();
            if (now - _readAt < ReadEvery)
                return _current;
            try
            {
                var rows = await _counter.ReadSettingsAsync(ReadKeys, cancellationToken);
                _current = From(rows);
            }
            catch (SpeedCounterUnavailableException ex)
            {
                // Review fix N4: the fault's type only, as the counter's own warning.
                _logger.LogWarning(
                    "[SpeedLimits] The speed settings could not be read ({FaultType}); the copy keeps the limits it holds.",
                    (ex.InnerException ?? ex).GetType().Name);
            }

            _readAt = now;
            return _current;
        }
        finally
        {
            _reading.Release();
        }
    }

    private SpeedLimits From(IReadOnlyDictionary<string, string> rows)
    {
        int Value(string key)
        {
            if (!rows.TryGetValue(key, out var text))
                return _defaults.Of(key);
            if (SpeedLimit.Parse(key, text) is { } value)
                return value;
            _logger.LogWarning(
                "[SpeedLimits] The engine setting {Setting} is not a whole number from {Min} to {Max}; the default {Default} is used.",
                key, SpeedLimit.MinOf(key), SpeedLimit.Max, _defaults.Of(key));
            return _defaults.Of(key);
        }

        // T22: the assistant's limits, with the engine's defaults only.
        int Assistant(string key)
        {
            if (!rows.TryGetValue(key, out var text))
                return AssistantSetting.DefaultOf(key);
            if (AssistantSetting.Parse(key, text) is { } value)
                return value;
            _logger.LogWarning(
                "[AssistantLimits] The engine setting {Setting} is not a whole number from {Min} to {Max}; the default {Default} is used.",
                key, AssistantSetting.MinOf(key), AssistantSetting.MaxOf(key), AssistantSetting.DefaultOf(key));
            return AssistantSetting.DefaultOf(key);
        }

        return new SpeedLimits(
            Value(SpeedLimit.KeyPerMinuteKey),
            Value(SpeedLimit.AddressPerMinuteKey),
            Value(SpeedLimit.ParticipantChangesPerMinuteKey),
            Value(SpeedLimit.ParticipantSearchesPerMinuteKey),
            Value(SpeedLimit.StartsPerDayKey),
            Value(SpeedLimit.PlatformPerMinuteKey),
            Assistant(AssistantSetting.RoundLimitKey),
            Assistant(AssistantSetting.DailyCallLimitKey),
            Assistant(AssistantSetting.SafetyLimitKey),
            Value(SpeedLimit.PhotoSlotsPerDayKey));
    }
}
