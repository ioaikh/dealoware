using Dealoware.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.Speed;

/// <summary>The assistant's three limits as one copy holds them, at most a minute old (T22 task document 2.9).</summary>
public sealed record AssistantLimits(int RoundLimit, int DailyCallLimit, int SafetyLimit);

/// <summary>
/// T22 (task document 2.9, 2.16): the engine's one handle on the assistant's four settings
/// (<see cref="AssistantSetting"/>). The three limits are read with T18's speed settings
/// (<see cref="SpeedSettings"/>), at most a minute old, since a limit a minute late costs at most a
/// minute of calls. "Every accept waits" is read by one row read per doorway accept, on the
/// accept's own context and so inside its transaction, since turning it on must hold the next
/// accept at once. Only the exact text <c>off</c> is off; a row holding any other value than
/// <c>on</c> or <c>off</c> is read as on, and the copy says so at most once a minute.
/// </summary>
public sealed class AssistantSettings
{
    private readonly SpeedSettings _speed;
    private readonly TimeProvider _clock;
    private readonly ILogger<AssistantSettings> _logger;
    private long _lastWarningTicks = long.MinValue;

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
    public async Task<bool> EveryAcceptWaitsAsync(IEngineSettingRepository settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var value = await settings.GetValueAsync(AssistantSetting.EveryAcceptWaitsKey, cancellationToken);
        if (value is not null && !AssistantSetting.IsEveryAcceptWaitsValue(value))
            WarnOnceAMinute();
        return AssistantSetting.EveryAcceptWaitsFrom(value);
    }

    private void WarnOnceAMinute()
    {
        var now = _clock.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastWarningTicks);
        if (last != long.MinValue && now - last < SpeedSettings.ReadEvery.Ticks)
            return;
        if (Interlocked.CompareExchange(ref _lastWarningTicks, now, last) != last)
            return;
        _logger.LogWarning(
            "[AssistantLimits] The engine setting {Setting} is neither {On} nor {Off}; every accept waits.",
            AssistantSetting.EveryAcceptWaitsKey, AssistantSetting.On, AssistantSetting.Off);
    }
}
