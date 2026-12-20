using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Events;

/// <summary>T17 (E7.2): one delivery pass at start, then every minute. Tests turn it off.</summary>
public sealed class EventDeliveryService : BackgroundService
{
    public const string DisabledSetting = "DEALOWARE_EVENT_DELIVERY_DISABLED";

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<EventDeliveryService> _logger;
    private readonly bool _disabled;

    public EventDeliveryService(IServiceScopeFactory scopes, ILogger<EventDeliveryService> logger, IConfiguration configuration)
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
                await using var scope = _scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
                var probe = scope.ServiceProvider.GetRequiredService<ICallbackProbe>();
                await EventDeliveryPass.RunAsync(db, probe, DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("Event delivery failed: {FaultType}", ex.GetType().Name);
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
