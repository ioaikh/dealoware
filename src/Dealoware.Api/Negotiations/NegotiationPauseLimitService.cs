using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T13 (spec §9.2): the pause-limit task, a pass right after the engine starts and then every
/// <see cref="Interval"/>, in the pattern of the search refill
/// (<see cref="Search.SearchTextRefillService"/>). Each pass ends the Paused negotiations that
/// are past the pause limit or past their own end time (<see cref="NegotiationPauseLimitPass"/>).
/// <list type="bullet">
/// <item>One line at Information when a pass ended any: <c>Pause limit: n negotiations ended</c>.</item>
/// <item>A fault is logged at Error with its type only, never its message. A pass writes at most
/// two lines at Error: its first fault, and a summary. A fault in one negotiation does not stop
/// the pass, which goes on with the next; the next pass tries that one again. It never stops
/// the engine.</item>
/// <item>The setting <see cref="DisabledSetting"/> set to <c>true</c> turns it off. The test
/// project sets it for its whole run, so that a test host never runs the pass by itself; tests
/// call <see cref="NegotiationPauseLimitPass"/> or <see cref="RunOnceAsync"/> directly, with the
/// time they choose.</item>
/// </list>
/// </summary>
public sealed class NegotiationPauseLimitService : BackgroundService
{
    /// <summary>The setting that turns the background pass off when it is <c>true</c>.</summary>
    public const string DisabledSetting = "DEALOWARE_PAUSE_LIMIT_DISABLED";

    /// <summary>How long after one pass the next starts (spec §9.2, point 1).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NegotiationPauseLimitService> _logger;
    private readonly bool _disabled;

    public NegotiationPauseLimitService(
        IServiceScopeFactory scopes,
        ILogger<NegotiationPauseLimitService> logger,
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
    /// One pass in a scope of its own, at <paramref name="now"/> (the clock's time when null).
    /// At most two lines at Error: the first fault, with its type, and at the end, when any
    /// negotiation failed, <c>Pause limit: n negotiations failed (types)</c>. Null when the pass
    /// itself failed (its read of the setting or of the due rows); the next pass tries again.
    /// </summary>
    public async Task<NegotiationPauseLimitResult?> RunOnceAsync(CancellationToken cancellationToken, DateTimeOffset? now = null)
    {
        // Counted here, not only in the result, so a pass whose later read fails still says what it ended.
        var ended = 0;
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
            var result = await NegotiationPauseLimitPass.RunAsync(
                db,
                now ?? DateTimeOffset.UtcNow,
                NegotiationFault,
                cancellationToken,
                () => ended++).ConfigureAwait(false);
            if (faults != 0)
                LogSummary(faults, types);
            LogEnded(ended);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogEnded(ended);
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

            LogEnded(ended);
            return null;
        }
    }

    /// <summary>Spec §9.2, point 5: one Information line when the pass ended any.</summary>
    private void LogEnded(int ended)
    {
        if (ended != 0)
            _logger.LogInformation("Pause limit: {Ended} negotiations ended", ended);
    }

    private void LogSummary(int faults, IEnumerable<string> types)
        => _logger.LogError("Pause limit: {Failed} negotiations failed ({FaultTypes})", faults, string.Join(", ", types));

    /// <summary>The fault's type only: its message could hold a value of a row.</summary>
    private void LogFault(Exception ex) => _logger.LogError("Pause limit failed: {FaultType}", ex.GetType().Name);
}
