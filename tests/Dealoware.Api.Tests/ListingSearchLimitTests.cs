using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Dealoware.Api.Search;
using Dealoware.Application.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §10.2 and §10.3: the time limit. A search past it gets 422 and one Warning line
/// (T11-33); a call the caller drops is no refusal (T11-34); the limit counts all statements
/// together (T11-50, but its clause on statement 1, which is T11c's). T11d adds the line's
/// filter names. The statements are made
/// slow by the test host's interceptor: on PostgreSQL by a wait in the database, which a cancel
/// stops; on SQLite by a wait nothing can stop. Runs on SQLite, and in the PostgreSQL CI job,
/// which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchLimitTests : IClassFixture<ListingSearchSlowFactory>, IDisposable
{
    private const string LineCategory = "Dealoware.Api.Search|";

    private readonly ListingSearchSlowFactory _factory;

    public ListingSearchLimitTests(ListingSearchSlowFactory factory)
    {
        _factory = factory;
        _factory.Slow.Reset();
        _factory.TimeLimit = ListingSearchTimeLimit.Default.Value;
    }

    public void Dispose()
    {
        _factory.Slow.Reset();
        _factory.Hook.Reset();
        _factory.TimeLimit = ListingSearchTimeLimit.Default.Value;
    }

    private static bool OnPostgres => ListingSearchDatabase.OnPostgres;

    /// <summary>A listing of one owner holding both words, found once by a second participant.</summary>
    private async Task<(ListingParty Searcher, string Red, string Lamp)> ListingAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var (red, lamp) = (Word(), Word());
        await CreateListingAsync(owner.Client, $"{red} {lamp} one");
        await CreateListingAsync(owner.Client, $"{red} {lamp} two");

        // Once with no wait and the default limit, so that the engine's own first-call work is
        // done and the time measured below is the statements'.
        Assert.Equal(2, Ids(await OkAsync(searcher.Client, Url($"{red} {lamp}"))).Count);
        Assert.Equal(2, Ids(await OkAsync(searcher.Client, Url($"{red} {lamp}", "&sort=best"))).Count);
        return (searcher, red, lamp);
    }

    private List<string> LinesSince(int count) => _factory.LogCollector.Lines.Skip(count).ToList();

    private static async Task AssertTimeLimitRefusalAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode} {text}");
        var only = Assert.Single(JsonDocument.Parse(text).RootElement.EnumerateObject());
        Assert.Equal("error", only.Name);
        Assert.Equal(ListingSearch.TimeLimitMessage, only.Value.GetString());
    }

    private async Task<int> SleepsRunningAsync()
        => await ReadAsync(_factory, db => db.Database
            .SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() "
                + "AND query LIKE 'SELECT pg_sleep(%'")
            .SingleAsync());

    // ---- T11-33 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_33_ASearchPastTheLimit_Gets422_WritesOneWarningLineWithItsFiveValues_AndNoLineAtError()
    {
        var (searcher, red, lamp) = await ListingAsync();
        var slow = OnPostgres ? TimeSpan.FromSeconds(6) : TimeSpan.FromMilliseconds(1500);
        _factory.TimeLimit = TimeSpan.FromMilliseconds(500);
        _factory.Slow.Find = slow;
        var logged = _factory.LogCollector.Lines.Count;

        var clock = Stopwatch.StartNew();
        using (var response = await searcher.Client.GetAsync(Url($"{red} {lamp}")))
        {
            clock.Stop();
            await AssertTimeLimitRefusalAsync(response);
        }

        var lines = LinesSince(logged);
        var line = Assert.Single(lines, l => l.StartsWith(LineCategory, StringComparison.Ordinal));
        Assert.Equal(
            "Dealoware.Api.Search|Warning|Search time limit reached: Sort=newest, Words=2, Filters=none, Page=first, LimitMs=500||",
            line);
        Assert.DoesNotContain(red, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(lamp, line, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ErrorLines(lines));

        if (OnPostgres)
        {
            // Cancelled while it ran: the answer came at the limit, not when the wait would have
            // ended, and the database is no longer running it.
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"answered after {clock.Elapsed}");
            Assert.Equal(0, await SleepsRunningAsync());
        }
        else
        {
            // A running SQLite statement cannot be cancelled: the answer comes once it has ended.
            Assert.True(clock.Elapsed >= slow, $"answered after {clock.Elapsed}");
        }
    }

    // ---- T11-34 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_34_ACallTheCallerDrops_GetsNoAnswer_WritesNoLineOfTheLimit_AndNoLineAtError()
    {
        var (searcher, red, lamp) = await ListingAsync();
        var slow = OnPostgres ? TimeSpan.FromSeconds(6) : TimeSpan.FromMilliseconds(1500);
        _factory.TimeLimit = TimeSpan.FromSeconds(30);
        _factory.Slow.Find = slow;
        var logged = _factory.LogCollector.Lines.Count;

        using (var drop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => searcher.Client.GetAsync(Url($"{red} {lamp}"), drop.Token));
        }

        // The engine's side of the call ends: on PostgreSQL at once, by the cancel; on SQLite
        // once the wait has ended.
        await Task.Delay(OnPostgres ? TimeSpan.FromSeconds(1) : slow + TimeSpan.FromSeconds(1));
        if (OnPostgres)
            Assert.Equal(0, await SleepsRunningAsync());

        var lines = LinesSince(logged);
        Assert.DoesNotContain(lines, l => l.StartsWith(LineCategory, StringComparison.Ordinal));
        Assert.Empty(ErrorLines(lines));
    }

    [Fact]
    public async Task T11_34_TheLimitHolds_OnALaterPage_AndUnderBestMatch()
    {
        var (searcher, red, lamp) = await ListingAsync();
        var newest = await OkAsync(searcher.Client, Url($"{red} {lamp}", "&limit=1"));
        var best = await OkAsync(searcher.Client, Url($"{red} {lamp}", "&limit=1&sort=best"));

        _factory.TimeLimit = TimeSpan.FromMilliseconds(500);
        _factory.Slow.Find = OnPostgres ? TimeSpan.FromSeconds(6) : TimeSpan.FromMilliseconds(1200);
        var logged = _factory.LogCollector.Lines.Count;

        using (var response = await searcher.Client.GetAsync(Url($"{red} {lamp}", "&limit=1&cursor=" + Next(newest))))
            await AssertTimeLimitRefusalAsync(response);
        using (var response = await searcher.Client.GetAsync(Url(red, "&sort=best")))
            await AssertTimeLimitRefusalAsync(response);
        using (var response = await searcher.Client.GetAsync(Url($"{red} {lamp}", "&limit=1&sort=BEST&cursor=" + Next(best))))
            await AssertTimeLimitRefusalAsync(response);

        var lines = LinesSince(logged).Where(l => l.StartsWith(LineCategory, StringComparison.Ordinal)).ToList();
        Assert.Equal(
            new[]
            {
                "Dealoware.Api.Search|Warning|Search time limit reached: Sort=newest, Words=2, Filters=none, Page=later, LimitMs=500||",
                "Dealoware.Api.Search|Warning|Search time limit reached: Sort=best, Words=1, Filters=none, Page=first, LimitMs=500||",
                "Dealoware.Api.Search|Warning|Search time limit reached: Sort=best, Words=2, Filters=none, Page=later, LimitMs=500||",
            },
            lines);
        Assert.Empty(ErrorLines(LinesSince(logged)));
    }

    // ---- T11d: the line's Filters (spec §10.3) ------------------------------------------------

    [Fact]
    public async Task T11_33_TheLinesFilters_NameTheFiltersSet_InTheirOrder_AndNoValue()
    {
        var (searcher, red, lamp) = await ListingAsync();
        _factory.TimeLimit = TimeSpan.FromMilliseconds(300);
        _factory.Slow.Find = OnPostgres ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(800);
        var logged = _factory.LogCollector.Lines.Count;

        var cases = new (string Filters, string Names)[]
        {
            (ListingSearchFilterCalls.AllFilters, "intent,category,state,city,zip,value,time"),
            ("&zip=78701&state=TX", "state,zip"),
            ("&timeTo=2027-03-31T00:00:00Z", "time"),
            ("&timeFrom=2027-03-01T00:00:00Z", "time"),
            ("&valueMax=100&valueUnit=USD", "value"),
            ("&category=goods&intent=%20", "category"),
            ("&intent=%20Sell%20&valueUnit=USD&valueMin=1&timeFrom=2027-03-01T00:00:00Z", "intent,value,time"),
        };
        foreach (var (filters, _) in cases)
        {
            using var response = await searcher.Client.GetAsync(Url($"{red} {lamp}", filters));
            await AssertTimeLimitRefusalAsync(response);
        }

        var lines = LinesSince(logged).Where(l => l.StartsWith(LineCategory, StringComparison.Ordinal)).ToList();
        Assert.Equal(
            cases.Select(c => $"Dealoware.Api.Search|Warning|Search time limit reached: Sort=newest, Words=2, Filters={c.Names}, Page=first, LimitMs=300||"),
            lines);
        Assert.Empty(ErrorLines(LinesSince(logged)));
    }

    // ---- The warm-up at start ---------------------------------------------------------------------

    [Fact]
    public async Task T11_33_TheApiHost_WarmsUpTheSearchAtStart_WhenItsSettingIsAbsent_InBothOrders_AndWritesNoLine()
    {
        await using var host = new ListingSearchWarmUpOnFactory();
        using var client = host.CreateClient();

        var finds = 0;
        var loads = 0;
        for (var attempt = 0; attempt < 200 && (finds < 2 || loads < 1); attempt++)
        {
            if (attempt > 0)
                await Task.Delay(50);
            var statements = host.CommandCounter.Statements;
            finds = statements.Count(SlowSearchStatements.IsFind);
            loads = statements.Count(SlowSearchStatements.IsLoad);
        }

        Assert.Equal(2, finds);
        Assert.Equal(1, loads);
        var statementsSent = host.CommandCounter.Statements;
        Assert.Contains(statementsSent, s => SlowSearchStatements.IsFind(s) && s.Contains("\"Rank\"", StringComparison.Ordinal));
        Assert.Contains(statementsSent, s => SlowSearchStatements.IsFind(s) && !s.Contains("\"Rank\"", StringComparison.Ordinal));
        Assert.DoesNotContain(host.LogCollector.Lines, l => l.StartsWith(typeof(ListingSearchWarmUpService).FullName!, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T11_33_TheTestRunTurnsTheWarmUpOff_AndAWarmUpFault_IsOneLineAtWarningWithItsTypeOnly()
    {
        Assert.True(SearchTextRefillService.IsDisabled(Environment.GetEnvironmentVariable(ListingSearchWarmUpService.DisabledSetting)));
        var warmUp = _factory.Services.GetServices<IHostedService>().OfType<ListingSearchWarmUpService>().Single();
        var logged = _factory.LogCollector.Lines.Count;

        Assert.True(await warmUp.RunOnceAsync(CancellationToken.None));
        Assert.DoesNotContain(LinesSince(logged), l => l.StartsWith(typeof(ListingSearchWarmUpService).FullName!, StringComparison.Ordinal));

        _factory.Hook.When = SlowSearchStatements.IsFind;
        _factory.Hook.Action = () => throw new InvalidOperationException("a message the warm-up must not write");
        Assert.False(await warmUp.RunOnceAsync(CancellationToken.None));

        var line = Assert.Single(LinesSince(logged), l => l.StartsWith(typeof(ListingSearchWarmUpService).FullName!, StringComparison.Ordinal));
        Assert.Equal($"{typeof(ListingSearchWarmUpService).FullName}|Warning|Search warm-up failed: InvalidOperationException||", line);
    }

    // ---- T11-50 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_50_TheLimitCountsAllStatementsTogether()
    {
        var (searcher, red, lamp) = await ListingAsync();
        var limit = TimeSpan.FromMilliseconds(1500);
        _factory.TimeLimit = limit;

        // The find and the load each a little over half the limit: neither is over it alone,
        // together they are.
        _factory.Slow.Find = limit * 0.55;
        _factory.Slow.Load = limit * 0.55;
        using (var response = await searcher.Client.GetAsync(Url($"{red} {lamp}")))
            await AssertTimeLimitRefusalAsync(response);

        // Each a third of it: together under it.
        _factory.Slow.Find = limit / 3;
        _factory.Slow.Load = limit / 3;
        Assert.Equal(2, Ids(await OkAsync(searcher.Client, Url($"{red} {lamp}"))).Count);
    }

    [PostgresOnlyFact("Slows the statement that asks PostgreSQL which words are ignored; DB_HOST is not set.")]
    public async Task T11_50_OnPostgreSQL_TheStatementThatAsksWhichWordsAreIgnored_CountsTowardTheLimit()
    {
        var (searcher, red, lamp) = await ListingAsync();
        var limit = TimeSpan.FromMilliseconds(1500);
        _factory.TimeLimit = limit;
        var logged = _factory.LogCollector.Lines.Count;

        // Statement 1 and the find each a little over half the limit.
        _factory.Slow.Ignored = limit * 0.55;
        _factory.Slow.Find = limit * 0.55;
        using (var response = await searcher.Client.GetAsync(Url($"{red} {lamp}")))
            await AssertTimeLimitRefusalAsync(response);

        // Statement 1 alone past the limit: cancelled while it runs, and no find is sent.
        _factory.Slow.Ignored = TimeSpan.FromSeconds(6);
        _factory.Slow.Find = TimeSpan.Zero;
        _factory.CommandCounter.Reset();
        var clock = Stopwatch.StartNew();
        using (var response = await searcher.Client.GetAsync(Url($"{red} {lamp}", "&sort=best")))
        {
            clock.Stop();
            await AssertTimeLimitRefusalAsync(response);
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"answered after {clock.Elapsed}");
        Assert.DoesNotContain(_factory.CommandCounter.Statements, SlowSearchStatements.IsFind);
        Assert.Equal(0, await SleepsRunningAsync());
        Assert.Empty(ErrorLines(LinesSince(logged)));

        // Each a third of it: together under it.
        _factory.Slow.Ignored = limit / 3;
        _factory.Slow.Find = limit / 3;
        Assert.Equal(2, Ids(await OkAsync(searcher.Client, Url($"{red} {lamp}"))).Count);
    }
}
