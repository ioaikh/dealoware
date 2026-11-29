using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Search;

/// <summary>
/// T11 (spec §9.4): the engine's own refill pass, once right after it starts and then
/// every <see cref="Interval"/>. An older release can keep writing after the migrate
/// step ran (during a release, until it is stopped, and during a rollback); the rows it
/// leaves stale are filled here.
/// <list type="bullet">
/// <item>The pass's line is written at Information when it filled a listing, and not
/// otherwise.</item>
/// <item>A fault is caught and logged at Error with its type only, never its message,
/// which could hold text of a listing. A fault in one listing does not stop the run: it
/// goes on with the next listing, and the next run tries that one again. A fault
/// elsewhere ends the run, and the next run tries again. It never stops the
/// engine.</item>
/// <item>The setting <see cref="DisabledSetting"/> set to <c>true</c> turns it off.
/// The test project sets it for its whole run, so that a test host never runs the pass
/// by itself; tests call <see cref="SearchTextRefill"/> directly.</item>
/// </list>
/// </summary>
public sealed class SearchTextRefillService : BackgroundService
{
    /// <summary>The setting that turns the background pass off when it is <c>true</c>.</summary>
    public const string DisabledSetting = "DEALOWARE_SEARCH_REFILL_DISABLED";

    /// <summary>How long after one run the next starts.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SearchTextRefillService> _logger;
    private readonly bool _disabled;

    public SearchTextRefillService(
        IServiceScopeFactory scopes,
        ILogger<SearchTextRefillService> logger,
        IConfiguration configuration)
    {
        _scopes = scopes;
        _logger = logger;
        _disabled = IsDisabled(configuration[DisabledSetting]);
    }

    /// <summary>Only the value <c>true</c>, in any case and with spaces around it, turns the pass off.</summary>
    public static bool IsDisabled(string? setting)
        => string.Equals(setting?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_disabled)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// One run of the pass in a scope of its own. Null when it failed: the fault is
    /// logged at Error with its type, and nothing else happens.
    /// </summary>
    public async Task<SearchTextRefillResult?> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            // A fault in one listing is logged and the pass goes on with the next (spec §9.4, point 7).
            var result = await SearchTextRefill.RunAsync(
                db,
                cancellationToken: cancellationToken,
                listingFault: LogFault).ConfigureAwait(false);
            if (result.Listings != 0)
                _logger.LogInformation(
                    "Search text refilled: Listings={Listings}, StaleLeft={StaleLeft}, StaleNew={StaleNew}",
                    result.Listings, result.StaleLeft, result.StaleNew);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogFault(ex);
            return null;
        }
    }

    /// <summary>The fault's type only: its message could hold text of a listing.</summary>
    private void LogFault(Exception ex) => _logger.LogError("Search text refill failed: {FaultType}", ex.GetType().Name);
}
