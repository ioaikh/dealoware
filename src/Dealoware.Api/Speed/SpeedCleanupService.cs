using Dealoware.Api.RateLimiting;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.Extensions.Options;

namespace Dealoware.Api.Speed;

/// <summary>
/// T18 (task document §2.4): on every copy, every <see cref="Interval"/>, deletes the speed
/// counters whose window started more than two hours ago (T22: the two doorway kinds, two days ago)
/// and the issued-token records that expired
/// more than an hour ago (<see cref="SpeedCleanup"/>). Tests turn it off; when it is off, it says so
/// once, at Warning, at start. A fault is logged at Error with its type only.
/// </summary>
public sealed class SpeedCleanupService : BackgroundService
{
    public const string DisabledSetting = "DEALOWARE_SPEED_CLEANUP_DISABLED";

    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _clock;
    private readonly ILogger<SpeedCleanupService> _logger;
    private readonly bool _disabled;
    private readonly int _longestWindowSeconds;

    public SpeedCleanupService(
        IServiceScopeFactory scopes,
        TimeProvider clock,
        ILogger<SpeedCleanupService> logger,
        IConfiguration configuration,
        IOptions<AuthRateLimitOptions> authLimits)
    {
        _scopes = scopes;
        _clock = clock;
        _logger = logger;
        // Review fix N4: the longest window any counter uses (the auth limits' are configured).
        _longestWindowSeconds = Math.Max(
            SpeedLimitMiddleware.MinuteSeconds,
            Math.Max(authLimits.Value.AuthRegister.WindowSeconds, authLimits.Value.AuthToken.WindowSeconds));
        _disabled = string.Equals(configuration[DisabledSetting]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_disabled)
        {
            _logger.LogWarning("The speed clean-up is off: {Setting} is true", DisabledSetting);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
                await SpeedCleanup.RunOnceAsync(db, _clock.GetUtcNow(), stoppingToken, _longestWindowSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("Speed clean-up failed: {FaultType}", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
