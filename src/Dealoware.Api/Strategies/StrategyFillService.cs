using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Strategies;

/// <summary>
/// T62 (task document 2.9): the engine's own run of the strategy fill (<see cref="StrategyFill"/>),
/// once right after it starts and then every <see cref="Interval"/>, as T11's search-text refill
/// runs. A negotiation that the previous release starts during a release, or after a rollback, is
/// unmarked; it is filled here within minutes, not at the next release.
/// <list type="bullet">
/// <item>The run's line is written at Information when it marked a negotiation, and not
/// otherwise; T62e: the conversion's line when it converted an original's end time. Counts only,
/// never an ID.</item>
/// <item>A fault in one negotiation is caught: that negotiation is skipped and the run goes on;
/// the next run tries it again. A run writes at most two lines at Error: its first fault, with its
/// type only, never its message, and a summary. A fault elsewhere ends the run, and the next run
/// tries again. It never stops the engine.</item>
/// <item>T63c (task document 2.5): the run starts with the seed of the built-in platform default
/// strategies (<see cref="PlatformDefaultSeed"/>); a fault there is one more line at Error, with
/// its type only, so a run writes at most three; the fill goes on.</item>
/// <item>T63f (task document 2.13): after T62's fill, the default fill
/// (<see cref="DefaultStrategyFill"/>): each Open or Paused negotiation whose new marker is false
/// gets the marker and, for each side without a copy, its default copy. Its line,
/// <c>Strategy defaults given: Negotiations=n, Copies=m</c>, at Information when it marked a
/// negotiation; its faults counted with the fill's, in the same two lines at Error.</item>
/// <item>The setting <see cref="DisabledSetting"/> set to <c>true</c> turns it off. The test
/// project sets it for its whole run, so that no test host fills by itself; tests call
/// <see cref="StrategyFill"/> or <see cref="RunOnceAsync"/> directly. The migrate step's fill is
/// not affected by it.</item>
/// </list>
/// </summary>
public sealed class StrategyFillService : BackgroundService
{
    /// <summary>The setting that turns the background run off when it is <c>true</c>.</summary>
    public const string DisabledSetting = "DEALOWARE_STRATEGY_FILL_DISABLED";

    /// <summary>How long after one run the next starts.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<StrategyFillService> _logger;
    private readonly TimeProvider _clock;
    private readonly bool _disabled;

    public StrategyFillService(
        IServiceScopeFactory scopes,
        ILogger<StrategyFillService> logger,
        IConfiguration configuration,
        TimeProvider clock)
    {
        _scopes = scopes;
        _logger = logger;
        _clock = clock;
        _disabled = IsDisabled(configuration[DisabledSetting]);
    }

    /// <summary>Only the value <c>true</c>, in any case and with spaces around it, turns the run off.</summary>
    public static bool IsDisabled(string? setting)
        => string.Equals(setting?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this service was made with its background run turned off.</summary>
    public bool Disabled => _disabled;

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
    /// One run of the fill in a scope of its own. Null when the run itself failed (logged).
    /// </summary>
    public async Task<StrategyFillResult?> RunOnceAsync(CancellationToken cancellationToken)
    {
        var faults = 0;
        var types = new SortedSet<string>(StringComparer.Ordinal);
        void NegotiationFault(Exception ex)
        {
            if (++faults == 1)
                LogFault(ex);
            types.Add(ex.GetType().Name);
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await SeedAsync(db, cancellationToken).ConfigureAwait(false);
            var result = await StrategyFill.RunAsync(db, _clock, NegotiationFault, cancellationToken).ConfigureAwait(false);
            if (result.Negotiations != 0)
                _logger.LogInformation(
                    "Strategy copies filled: Negotiations={Negotiations}, Copies={Copies}",
                    result.Negotiations, result.Copies);
            if (result.Originals != 0)
                _logger.LogInformation(
                    "Strategy end times converted: Originals={Originals}, Clamped={Clamped}",
                    result.Originals, result.Clamped);

            // T63f (task document 2.13): after T62's fill, so an unmarked negotiation gets its listing copy first.
            var given = await DefaultStrategyFill.RunAsync(db, full: false, _clock, NegotiationFault, cancellationToken).ConfigureAwait(false);
            if (given.Negotiations != 0)
                _logger.LogInformation(
                    "Strategy defaults given: Negotiations={Negotiations}, Copies={Copies}",
                    given.Negotiations, given.Copies);
            if (faults != 0)
                LogSummary(faults, types);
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

    /// <summary>
    /// T63c (task document 2.5): the seed of the built-in platform default strategies, at the head
    /// of the run. Its line at Information when it inserted a row, and not otherwise (a count only);
    /// a fault is logged by its type only and the fill goes on: the next run seeds again.
    /// </summary>
    private async Task SeedAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            var seeded = await PlatformDefaultSeed.RunAsync(db, _clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (seeded.Inserted != 0)
                _logger.LogInformation("Platform default strategies seeded: Inserted={Inserted}", seeded.Inserted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            _logger.LogError("Platform default seed failed: {FaultType}", ex.GetType().Name);
        }
    }

    private void LogSummary(int faults, IEnumerable<string> types)
        => _logger.LogError("Strategy copy fill: {Failed} negotiations failed ({FaultTypes})", faults, string.Join(", ", types));

    /// <summary>The fault's type only: its message could hold a value of a copy.</summary>
    private void LogFault(Exception ex) => _logger.LogError("Strategy copy fill failed: {FaultType}", ex.GetType().Name);
}
