namespace Dealoware.Api.Events;

/// <summary>
/// T17 (E7.2, task document 2.5): a delivery pass right after start, then every
/// <see cref="Interval"/>, on each copy of the engine; only the copy holding the lease goes on.
/// <c>DEALOWARE_EVENT_DELIVERY_DISABLED=true</c> stops it (tests); events are still written.
/// A fault is logged at Error with its type only, never its message.
/// </summary>
public sealed class EventDeliveryService : BackgroundService
{
    public const string DisabledSetting = "DEALOWARE_EVENT_DELIVERY_DISABLED";

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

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
        {
            _logger.LogWarning("Event delivery is off: {Setting} is true", DisabledSetting);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("Event delivery pass failed: {FaultType}", ex.GetType().Name);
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

    /// <summary>One pass at <paramref name="now"/>, or, when null, at the database's clock (review B5).</summary>
    public async Task<DeliveryPassResult> RunOnceAsync(DateTimeOffset? now, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var pass = scope.ServiceProvider.GetRequiredService<EventDeliveryPass>();
        var result = now is { } at
            ? await pass.RunAsync(at, cancellationToken)
            : await pass.RunAsync(cancellationToken);
        if (result.LeaseLost)
            _logger.LogWarning("Event delivery: the lease was lost during the pass; it stopped");
        else if (result.Expanded + result.Sent + result.Dropped != 0)
        {
            _logger.LogInformation(
                "Event delivery: {Expanded} events expanded, {Sent} sent ({Delivered} delivered), {Dropped} dropped",
                result.Expanded, result.Sent, result.Delivered, result.Dropped);
        }

        return result;
    }
}
