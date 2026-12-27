using System.Collections.Concurrent;
using Dealoware.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.Speed;

/// <summary>The assistant's three limits as one copy holds them, at most a minute old (T22 task document 2.9).</summary>
public sealed record AssistantLimits(int RoundLimit, int DailyCallLimit, int SafetyLimit);

/// <summary>
/// T22 (task document 2.9, 2.16): the engine's one handle on the assistant's settings
/// (<see cref="AssistantSetting"/>). The three limits are read with T18's speed settings
/// (<see cref="SpeedSettings"/>), at most a minute old, since a limit a minute late costs at most a
/// minute of calls. "Every accept waits" is read by one row read per doorway accept, on the
/// accept's own context and so inside its transaction, since turning it on must hold the next
/// accept at once. T47 (task document 2.9): "private additions wait" is read the same way, per
/// private addition. Only the exact text <c>off</c> is off; a row holding any other value than
/// <c>on</c> or <c>off</c> is read as on, and the copy says so at most once a minute a setting.
/// </summary>
public sealed class AssistantSettings
{
    private readonly SpeedSettings _speed;
    private readonly TimeProvider _clock;
    private readonly ILogger<AssistantSettings> _logger;
    private readonly ConcurrentDictionary<string, long> _lastWarningTicks = new(StringComparer.Ordinal);

    public AssistantSettings(SpeedSettings speed, TimeProvider clock, ILogger<AssistantSettings> logger)
    {
        _speed = speed;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>The three limits, read again with the speed limits when their last read is a minute old.</summary>
    public async ValueTask<AssistantLimits> LimitsAsync(CancellationToken cancellationToken)
    {
        var limits = await _speed.CurrentAsync(cancellationToken);
        return new AssistantLimits(limits.RoundLimit, limits.DailyCallLimit, limits.SafetyLimit);
    }

    /// <summary>
    /// Whether every accept waits for its owner: one read of the setting's row through
    /// <paramref name="settings"/>, the caller's own (so inside its transaction). False only for a
    /// row holding exactly <c>off</c>.
    /// </summary>
    public Task<bool> EveryAcceptWaitsAsync(IEngineSettingRepository settings, CancellationToken cancellationToken)
        => SwitchAsync(AssistantSetting.EveryAcceptWaitsKey, settings, cancellationToken);

    /// <summary>
    /// T47 (task document 2.9): whether what an assistant adds to its owner's private knowledge
    /// waits for the owner: one read of the setting's row through <paramref name="settings"/>, the
    /// caller's own (so inside its transaction). False only for a row holding exactly <c>off</c>.
    /// </summary>
    public Task<bool> PrivateAdditionsWaitAsync(IEngineSettingRepository settings, CancellationToken cancellationToken)
        => SwitchAsync(AssistantSetting.PrivateAdditionsWaitKey, settings, cancellationToken);

    private async Task<bool> SwitchAsync(string key, IEngineSettingRepository settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var value = await settings.GetValueAsync(key, cancellationToken);
        if (value is not null && !AssistantSetting.IsSwitchValue(value))
            WarnOnceAMinute(key);
        return AssistantSetting.SwitchFrom(value);
    }

    private void WarnOnceAMinute(string key)
    {
        var now = _clock.GetUtcNow().UtcTicks;
        if (_lastWarningTicks.TryGetValue(key, out var last))
        {
            if (now - last < SpeedSettings.ReadEvery.Ticks || !_lastWarningTicks.TryUpdate(key, now, last))
                return;
        }
        else if (!_lastWarningTicks.TryAdd(key, now))
        {
            return;
        }

        _logger.LogWarning(
            "[AssistantLimits] The engine setting {Setting} is neither {On} nor {Off}; it is read as on.",
            key, AssistantSetting.On, AssistantSetting.Off);
    }
}
