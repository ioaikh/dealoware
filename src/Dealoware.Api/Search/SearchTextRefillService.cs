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
/// goes on with the next listing, and the next run tries that one again; ten in a row end
/// the run. A run writes at most two lines at Error: its first fault, and a summary. A
/// fault elsewhere ends the run, and the next run tries again. It never stops the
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

    /// <summary>Listing faults in a row after which a run stops; the rest wait for the next run.</summary>
    public const int MostFaultsInARow = 10;

    /// <summary>How long after one run the next starts.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SearchTextRefillService> _logger;
    private readonly bool _disabled;

    /// <summary>Where the last run stopped after a run of faults; the next starts after it.</summary>
    private Guid? _resumeAfter;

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
    /// One run of the pass in a scope of its own. A run writes at most two lines at Error,
    /// because the alarms outside the engine count them: its first fault, with its type,
    /// and at its end, when any listing failed, <c>Search text refill: n listings failed
    /// (types)</c>. A fault in one listing does not stop the run (spec §9.4, point 7), but
    /// <see cref="MostFaultsInARow"/> of them in a row do; the next run starts after the
    /// last listing tried. Null when the run itself failed.
    /// </summary>
    public async Task<SearchTextRefillResult?> RunOnceAsync(CancellationToken cancellationToken)
    {
        var faults = 0;
        var types = new SortedSet<string>(StringComparer.Ordinal);
        void ListingFault(Exception ex)
        {
            if (++faults == 1)
                LogFault(ex);
            types.Add(ex.GetType().Name);
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            var result = await SearchTextRefill.RunAsync(
                db,
                cancellationToken: cancellationToken,
                listingFault: ListingFault,
                mostFaultsInARow: MostFaultsInARow,
                startAfter: _resumeAfter).ConfigureAwait(false);
            _resumeAfter = result.StoppedAfter;
            if (faults != 0)
                LogSummary(faults, types);
            if (result.Listings != 0)
                _logger.LogInformation(
                    "Search text refilled: Listings={Listings}, StaleLeft={StaleLeft}, StaleNew={StaleNew}, SizesStale={SizesStale}",
                    result.Listings, result.StaleLeft, result.StaleNew, result.SizesStale);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            if (faults == 0)
            {
                LogFault(ex);
            }
            else
            {
                types.Add(ex.GetType().Name);
                LogSummary(faults, types);
            }

            return null;
        }
    }

    private void LogSummary(int faults, IEnumerable<string> types)
        => _logger.LogError("Search text refill: {Failed} listings failed ({FaultTypes})", faults, string.Join(", ", types));

    /// <summary>The fault's type only: its message could hold text of a listing.</summary>
    private void LogFault(Exception ex) => _logger.LogError("Search text refill failed: {FaultType}", ex.GetType().Name);
}
