using Dealoware.Domain.Artifacts;

namespace Dealoware.Api.Search;

/// <summary>
/// T11 (spec §10.2): the search's first-call work done once at start. The time limit counts
/// everything from the first statement of a search to its last, and the first search of a
/// process would otherwise also pay for EF Core building the find's reader and the page load's
/// split query. So, once after start, this sends the find in each order and the page load, as
/// a search would, and keeps nothing: how the limit is measured is unchanged.
/// <list type="bullet">
/// <item>The find is for a caller ID no participant has (no sub has this form), one word, and
/// a place before every listing, so that the newest-first statement ends at once on the
/// newest-order index. The load asks for an ID no listing has.</item>
/// <item>It has a generous time of its own, not the search's limit, and writes no line when it
/// succeeds. A fault is logged at Warning with its type only and never stops the engine.</item>
/// <item>The setting <see cref="DisabledSetting"/> set to <c>true</c> turns it off. The test
/// project sets it for its whole run, as it does for the refill pass.</item>
/// </list>
/// </summary>
public sealed class ListingSearchWarmUpService : BackgroundService
{
    /// <summary>The setting that turns the warm-up off when it is <c>true</c>.</summary>
    public const string DisabledSetting = "DEALOWARE_SEARCH_WARMUP_DISABLED";

    /// <summary>The caller of the warm-up's statements: no participant has this ID.</summary>
    public const string Caller = "search-warm-up:no-participant";

    /// <summary>The one word of the warm-up's find.</summary>
    public const string Word = "warmup";

    /// <summary>How long the warm-up may take in all.</summary>
    public static readonly TimeSpan MostTime = TimeSpan.FromSeconds(60);

    /// <summary>A place before every listing: the first moment the engine's time type holds.</summary>
    private static readonly ListingSearchPlace BeforeEveryListing = new(0, DateTimeOffset.MinValue, Guid.Empty);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ListingSearchWarmUpService> _logger;
    private readonly bool _disabled;

    public ListingSearchWarmUpService(
        IServiceScopeFactory scopes,
        ILogger<ListingSearchWarmUpService> logger,
        IConfiguration configuration)
    {
        _scopes = scopes;
        _logger = logger;
        _disabled = SearchTextRefillService.IsDisabled(configuration[DisabledSetting]);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => _disabled ? Task.CompletedTask : RunOnceAsync(stoppingToken);

    /// <summary>One warm-up, in a scope of its own. True when it ran to its end.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(MostTime);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var listings = scope.ServiceProvider.GetRequiredService<IArtifactRepository>();
            foreach (var order in new[] { ListingSearchOrder.Newest, ListingSearchOrder.Best })
            {
                await listings.FindSearchPageAsync(
                    new ListingSearchPageQuery(Caller, [Word], order, BeforeEveryListing, Take: 2),
                    time.Token).ConfigureAwait(false);
            }

            await listings.LoadSearchPageAsync([Guid.Empty], Caller, time.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            // The type only: a message from the database layer could hold a statement's text.
            _logger.LogWarning("Search warm-up failed: {FaultType}", ex.GetType().Name);
            return false;
        }
    }
}
