using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T15 (E3.9): expires negotiations past their end time within five minutes.
/// A pass right after start, then every <see cref="Interval"/>. Tests turn it off.
/// </summary>
public sealed class NegotiationExpiryService : BackgroundService
{
    public const string DisabledSetting = "DEALOWARE_EXPIRY_DISABLED";

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NegotiationExpiryService> _logger;
    private readonly bool _disabled;

    public NegotiationExpiryService(
        IServiceScopeFactory scopes,
        ILogger<NegotiationExpiryService> logger,
        IConfiguration configuration)
    {
        _scopes = scopes;
        _logger = logger;
        _disabled = string.Equals(configuration[DisabledSetting]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_disabled)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("Expiry pass failed: {FaultType}", ex.GetType().Name);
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

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken, DateTimeOffset? now = null)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var ended = await NegotiationExpiryPass.RunAsync(db, now ?? DateTimeOffset.UtcNow, cancellationToken);
        if (ended != 0)
            _logger.LogInformation("Expiry: {Ended} negotiations ended", ended);
        return ended;
    }
}
