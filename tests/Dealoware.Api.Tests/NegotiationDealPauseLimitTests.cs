using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using Dealoware.Api.Negotiations;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>A store of its own for the pause-limit tests, whose passes read every Paused negotiation of it.</summary>
public sealed class PauseLimitWebApplicationFactory : IsolatedWebApplicationFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_pause_limit";
}

/// <summary>An API host on a SQLite store made beforehand, with the pause-limit task left on.</summary>
public sealed class PauseLimitOnFactory : IsolatedWebApplicationFactory
{
    public PauseLimitOnFactory(string sqliteConnectionString)
        : base(
            sqliteConnectionString,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
    {
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The setting absent, as in production: the test run's own value is cleared.
        builder.UseSetting(NegotiationPauseLimitService.DisabledSetting, string.Empty);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>
/// T13 spec §9: the pause limit's task. Each pass reads the setting, then the due Paused
/// negotiations in order of ID, 100 at a time after the last seen, and ends each in its own
/// transaction (lapsed: Expired; otherwise Closed), cancelling its open offers; it never takes
/// the listing row. T13-26 to T13-28, and T13-04's "not changed by the task". The class has a
/// store of its own (each test first ends the Paused rows an earlier test left), and runs on both
/// databases (the PostgreSQL job's filter names the class).
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealPauseLimitTests : IClassFixture<PauseLimitWebApplicationFactory>
{
    private static readonly string Category = typeof(NegotiationPauseLimitService).FullName!;

    private readonly PauseLimitWebApplicationFactory _factory;

    public NegotiationDealPauseLimitTests(PauseLimitWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T13-26: the pass ----------------------------------------------------------------------

    [Fact]
    public async Task T13_26_ThePass_DueClosed_LapsedExpired_PausedAtKept_OffersCancelled_NotDueOpenAgreedAndDeletedUnchanged()
    {
        await CleanSlateAsync();
        var now = Now();
        var due = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-7), offers: 2);
        var lapsedAndDue = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8), endsAt: now.AddHours(-1));
        var lapsed = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-1), endsAt: now);
        var never = await SeedAsync(NegotiationStatus.Paused, pausedAt: null);
        var notDue = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-7).AddMinutes(1), offers: 1);
        var open = await SeedAsync(NegotiationStatus.Open, pausedAt: null, endsAt: now.AddHours(-1), offers: 1);
        var agreed = await SeedAsync(NegotiationStatus.Agreed, pausedAt: null, endsAt: now.AddHours(-1));
        var deleted = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-30), offers: 1, deleted: true);
        var untouched = new[] { notDue, open, agreed, deleted };
        var before = new Dictionary<Guid, string>();
        foreach (var id in untouched)
            before[id] = await RowsAsync(id);
        var pausedAtBefore = (await NegotiationAsync(_factory, due)).PausedAt;

        var result = await PassAsync(now);

        Assert.Equal(new NegotiationPauseLimitResult(4, 0), result);
        await AssertEndedAsync(due, NegotiationStatus.Closed, now);
        Assert.Equal(pausedAtBefore, (await NegotiationAsync(_factory, due)).PausedAt);
        await AssertEndedAsync(lapsedAndDue, NegotiationStatus.Expired, now);
        await AssertEndedAsync(lapsed, NegotiationStatus.Expired, now);
        await AssertEndedAsync(never, NegotiationStatus.Closed, now);
        Assert.Null((await NegotiationAsync(_factory, never)).PausedAt);
        foreach (var id in untouched)
            Assert.Equal(before[id], await RowsAsync(id));

        // A second pass finds nothing due.
        Assert.Equal(new NegotiationPauseLimitResult(0, 0), await PassAsync(now));
    }

    // T13-04: an Agreed negotiation past its end time is not changed by the task, as a party reads it.
    [Fact]
    public async Task T13_04_AnAgreedNegotiationPastItsEndTime_IsNotChangedByTheTask()
    {
        await CleanSlateAsync();
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartEndingAsync(buyer.Client, listing, DateTimeOffset.UtcNow.AddDays(1));
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await OkAsync(AcceptAsync(buyer.Client, offer));
        await SetEndsAtAsync(_factory, negotiation, DateTimeOffset.UtcNow.AddMinutes(-5));
        var before = await SnapshotAsync(_factory, listing);

        Assert.Equal(0, (await PassAsync(Now().AddDays(100))).Ended);

        Assert.Equal(before, await SnapshotAsync(_factory, listing));
        Assert.Equal("Agreed", await StatusReadAsync(buyer.Client, negotiation));
    }

    [Fact]
    public async Task T13_26_AChangedLimit_TakesEffectAtTheNextPass_AMissingRowOrABadValueGives7()
    {
        await CleanSlateAsync();
        var now = Now();
        try
        {
            await SetPauseLimitAsync(_factory, "2");
            var twoDays = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-2));
            var tenDays = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-1));
            Assert.Equal(1, (await PassAsync(now)).Ended);
            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, twoDays)).Status);
            Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, tenDays)).Status);

            await SetPauseLimitAsync(_factory, "1");
            Assert.Equal(1, (await PassAsync(now)).Ended);
            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, tenDays)).Status);

            foreach (var bad in new[] { "abc", "0", "91", "1.5", " 7", "" })
            {
                await CleanSlateAsync();
                await SetPauseLimitAsync(_factory, bad);
                var seven = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-7));
                var six = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-6));
                Assert.Equal(1, (await PassAsync(now)).Ended);
                Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, seven)).Status);
                Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, six)).Status);
            }

            await CleanSlateAsync();
            await ReadAsync(_factory, db => db.EngineSettings.Where(s => s.Key == EngineSetting.PauseLimitKey).ExecuteDeleteAsync());
            var sevenWithNoRow = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-7));
            var sixWithNoRow = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-6));
            Assert.Equal(1, (await PassAsync(now)).Ended);
            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, sevenWithNoRow)).Status);
            Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, sixWithNoRow)).Status);
        }
        finally
        {
            await RestoreSettingRowAsync();
        }
    }

    [Fact]
    public async Task T13_26_TwoHundredFiftyDue_AllEndedInOnePass_ReadAHundredAtATime()
    {
        await CleanSlateAsync();
        var now = Now();
        var ids = await SeedManyAsync(250, now.AddDays(-10));

        var counter = new StatementCounter("FROM \"Negotiations\"");
        await using var host = WithInterceptor(counter);
        Assert.Equal(new NegotiationPauseLimitResult(250, 0), await PassAsync(now, host));

        Assert.Equal(250, await ReadAsync(_factory, db => db.Negotiations.CountAsync(n => ids.Contains(n.Id) && n.Status == NegotiationStatus.Closed)));
        Assert.Equal(NegotiationPauseLimitPass.ReadSize, 100);
        // Three reads of 100, 100 and 50 rows, and the fourth that returns none.
        Assert.Equal(4, counter.Reads);
    }

    [Fact]
    public async Task T13_26_TheService_OneInformationLineNamingTheCount_NoLineWhenNothingEnded()
    {
        await CleanSlateAsync();
        var now = Now();
        await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8));
        await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-9));
        await SeedAsync(NegotiationStatus.Paused, pausedAt: null);
        var (service, logs, loggers) = ServiceOn(_factory);
        using (loggers)
        {
            Assert.Equal(new NegotiationPauseLimitResult(3, 0), await service.RunOnceAsync(CancellationToken.None, now));
            Assert.Equal([$"{Category}|Information|Pause limit: 3 negotiations ended||"], logs.Lines);

            logs.Clear();
            Assert.Equal(new NegotiationPauseLimitResult(0, 0), await service.RunOnceAsync(CancellationToken.None, now));
            Assert.Empty(logs.Lines);
        }
    }

    // Two rows fault every time (by their IDs): the pass still ends, every other due row is ended in
    // it, each faulting row is tried once a pass, and the pass writes two Error lines, its first
    // fault and a summary, with the type only, never the message.
    [Fact]
    public async Task T13_26_ARowThatFaultsEveryTime_ThePassEnds_TheOthersEnded_TriedOnceAPass_TwoErrorLinesWithTheTypeOnly()
    {
        await CleanSlateAsync();
        var now = Now();
        var good = new List<Guid>();
        for (var i = 0; i < 3; i++)
            good.Add(await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8)));
        var faulty = new[]
        {
            await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8)),
            await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8), endsAt: now.AddHours(-1))
        };
        var fault = new FaultOnIds(faulty);
        await using var host = WithInterceptor(fault);
        var (service, logs, loggers) = ServiceOn(host);
        using (loggers)
        {
            Assert.Equal(new NegotiationPauseLimitResult(3, 2), await service.RunOnceAsync(CancellationToken.None, now));

            foreach (var id in good)
                Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, id)).Status);
            foreach (var id in faulty)
                Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, id)).Status);
            Assert.Equal(1, fault.SeenFor(faulty[0]));
            Assert.Equal(1, fault.SeenFor(faulty[1]));
            var errors = logs.Lines.Where(l => l.Contains("|Error|", StringComparison.Ordinal)).ToList();
            Assert.Equal(
                [
                    $"{Category}|Error|Pause limit failed: InvalidOperationException||",
                    $"{Category}|Error|Pause limit: 2 negotiations failed (InvalidOperationException)||"
                ],
                errors);
            Assert.Contains($"{Category}|Information|Pause limit: 3 negotiations ended||", logs.Lines);
            Assert.DoesNotContain(logs.Lines, l => l.Contains(FaultOnIds.Marker, StringComparison.Ordinal));

            // The next pass tries each once again, and nothing else is due.
            logs.Clear();
            Assert.Equal(new NegotiationPauseLimitResult(0, 2), await service.RunOnceAsync(CancellationToken.None, now));
            Assert.Equal(2, fault.SeenFor(faulty[0]));
            Assert.Equal(2, fault.SeenFor(faulty[1]));
            Assert.InRange(logs.Lines.Count(l => l.Contains("|Error|", StringComparison.Ordinal)), 1, 2);
        }

        // Once the fault is gone, the next pass ends them: the lapsed one Expired.
        fault.Off = true;
        Assert.Equal(new NegotiationPauseLimitResult(2, 0), await PassAsync(now));
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, faulty[0])).Status);
        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, faulty[1])).Status);
    }

    // A fault in the pass's own read: one Error line, the type only; the pass returns nothing and
    // the engine goes on.
    [Fact]
    public async Task T13_26_AFaultInTheRead_OneErrorLineWithTheTypeOnly()
    {
        await CleanSlateAsync();
        await SeedAsync(NegotiationStatus.Paused, pausedAt: Now().AddDays(-8));
        var fault = new FaultOnText("FROM \"Negotiations\"");
        await using var host = WithInterceptor(fault);
        var (service, logs, loggers) = ServiceOn(host);
        using (loggers)
        {
            Assert.Null(await service.RunOnceAsync(CancellationToken.None, Now()));
            Assert.Equal([$"{Category}|Error|Pause limit failed: InvalidOperationException||"], logs.Lines);
        }
    }

    // A cancellation that is not the pass's own (its token never asked) is that row's fault: the
    // pass goes on and ends the others, and counts it failed.
    [Fact]
    public async Task T13_26_ARowsOwnCancellation_IsThatRowsFault_ThePassGoesOn()
    {
        await CleanSlateAsync();
        var now = Now();
        var good = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8));
        var cancelled = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8));
        var fault = new FaultOnIds([cancelled], () => new OperationCanceledException("not the pass's token"));
        await using var host = WithInterceptor(fault);
        var (service, logs, loggers) = ServiceOn(host);
        using (loggers)
        {
            Assert.Equal(new NegotiationPauseLimitResult(1, 1), await service.RunOnceAsync(CancellationToken.None, now));
            Assert.Equal(
                [
                    $"{Category}|Error|Pause limit failed: OperationCanceledException||",
                    $"{Category}|Error|Pause limit: 1 negotiations failed (OperationCanceledException)||",
                    $"{Category}|Information|Pause limit: 1 negotiations ended||"
                ],
                logs.Lines);
        }
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, good)).Status);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, cancelled)).Status);
    }

    // The first read's rows are ended, then the next read fails: the Error line, and still the
    // Information line naming what the pass ended (spec §9.2, point 5).
    [Fact]
    public async Task T13_26_AReadFailsAfterSomeWereEnded_TheErrorLine_AndTheInformationLineStillNamesTheCount()
    {
        await CleanSlateAsync();
        var now = Now();
        var ids = new[]
        {
            await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8)),
            await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-9))
        };
        var fault = new FaultOnText("FROM \"Negotiations\"", letThrough: 1);
        await using var host = WithInterceptor(fault);
        var (service, logs, loggers) = ServiceOn(host);
        using (loggers)
        {
            Assert.Null(await service.RunOnceAsync(CancellationToken.None, now));
            Assert.Equal(
                [
                    $"{Category}|Error|Pause limit failed: InvalidOperationException||",
                    $"{Category}|Information|Pause limit: 2 negotiations ended||"
                ],
                logs.Lines);
        }
        foreach (var id in ids)
            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, id)).Status);
    }

    // ---- T13-27: the pass against the other writers, on PostgreSQL ------------------------------

    // The reopen holds the rows and has resumed the negotiation: the pass, which read it Paused and
    // due, waits on its row, then matches nothing. It never ends a negotiation after it resumed.
    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_TheReopenHoldsTheRows_ThePassWaitsThenSkips_NeverEndsAfterAResume()
    {
        await CleanSlateAsync();
        var (deal, other) = await ReservedWithAPausedOneAsync();
        var before = await NegotiationAsync(_factory, other.Negotiation);
        Task<NegotiationPauseLimitResult>? passing = null;
        await using var host = WithEngineWriteHooks(_factory, PostEndingWith("/reopen"), afterWrite: async () =>
        {
            passing = Task.Run(() => PassAsync(Now().AddDays(30)));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(passing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        using (var reopen = await ReopenAsync(owner, deal.Listing))
            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);

        Assert.Equal(0, (await passing!).Ended);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Open, before.Version + 1), (after.Status, after.Version));
        Assert.Equal(0u, (await OfferAsync(_factory, other.Offer)).Version);
    }

    // The pass holds the negotiation (ended, not committed): the reopen takes the listing, waits on
    // that row, then leaves it Closed and succeeds.
    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_ThePassHoldsTheRow_TheReopenWaitsThenLeavesItClosed()
    {
        await CleanSlateAsync();
        var (deal, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        Task<HttpResponseMessage>? reopening = null;
        await using var host = WithBeforeCommit(_factory, async () =>
        {
            reopening = ReopenAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(reopening.IsCompleted);
        });

        Assert.Equal(1, (await PassAsync(Now(), host)).Ended);

        using (var reopen = await reopening!)
            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
        Assert.Equal(1u, (await OfferAsync(_factory, other.Offer)).Version);
    }

    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_TheCompleteHoldsTheRows_ThePassWaitsThenSkips()
    {
        await CleanSlateAsync();
        var (deal, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        Task<NegotiationPauseLimitResult>? passing = null;
        await using var host = WithEngineWriteHooks(_factory, PostEndingWith("/complete"), afterWrite: async () =>
        {
            passing = Task.Run(() => PassAsync(Now()));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(passing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        using (var complete = await CompleteAsync(owner, deal.Listing))
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);

        Assert.Equal(0, (await passing!).Ended);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
        Assert.Equal(1u, (await OfferAsync(_factory, other.Offer)).Version);
    }

    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_ThePassHoldsTheRow_TheCompleteWaitsThenLeavesItAsThePassEndedIt()
    {
        await CleanSlateAsync();
        var (deal, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        Task<HttpResponseMessage>? completing = null;
        await using var host = WithBeforeCommit(_factory, async () =>
        {
            completing = CompleteAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(completing.IsCompleted);
        });

        Assert.Equal(1, (await PassAsync(Now(), host)).Ended);

        using (var complete = await completing!)
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
        Assert.Equal(1u, (await OfferAsync(_factory, other.Offer)).Version);
    }

    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_APartysCloseHoldsTheRow_ThePassWaitsThenSkips()
    {
        await CleanSlateAsync();
        var (_, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        Task<NegotiationPauseLimitResult>? passing = null;
        await using var host = WithEngineWriteHooks(_factory, PostEndingWith("/close"), afterWrite: async () =>
        {
            passing = Task.Run(() => PassAsync(Now()));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(passing.IsCompleted);
        });
        using var buyer = ClientOf(host, other.Buyer);

        using (var close = await CloseAsync(buyer, other.Negotiation))
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);

        Assert.Equal(0, (await passing!).Ended);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
    }

    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_ThePassHoldsTheRow_APartysCloseWaitsThen409()
    {
        await CleanSlateAsync();
        var (_, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        Task<HttpResponseMessage>? closing = null;
        await using var host = WithBeforeCommit(_factory, async () =>
        {
            closing = CloseAsync(other.Buyer.Client, other.Negotiation);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(closing.IsCompleted);
        });

        Assert.Equal(1, (await PassAsync(Now(), host)).Ended);

        using (var close = await closing!)
            await AssertEngineWriteConflictAsync(close);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
    }

    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_TheOperatorsCloseHoldsTheRow_ThePassWaitsThenSkips()
    {
        await CleanSlateAsync();
        var session = await AdminSessionAsync(_factory);
        var (_, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        var etag = await AdminNegotiationETagAsync(_factory, session, other.Negotiation);
        Task<NegotiationPauseLimitResult>? passing = null;
        await using var host = WithAdminAfterClaim(_factory, async () =>
        {
            passing = Task.Run(() => PassAsync(Now()));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(passing.IsCompleted);
        });

        using (var close = await AdminNegotiationStatusAsync(host, session, other.Negotiation, "Closed", etag))
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);

        Assert.Equal(0, (await passing!).Ended);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
    }

    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_ThePassHoldsTheRow_TheOperatorsCloseWaitsThenLoses409()
    {
        await CleanSlateAsync();
        var session = await AdminSessionAsync(_factory);
        var (_, other) = await ReservedWithAPausedOneAsync(pausedDaysAgo: 8);
        var before = await NegotiationAsync(_factory, other.Negotiation);
        var etag = await AdminNegotiationETagAsync(_factory, session, other.Negotiation);
        Task<HttpResponseMessage>? closing = null;
        await using var host = WithBeforeCommit(_factory, async () =>
        {
            closing = AdminNegotiationStatusAsync(_factory, session, other.Negotiation, "Closed", etag);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(closing.IsCompleted);
        });

        Assert.Equal(1, (await PassAsync(Now(), host)).Ended);

        using (var close = await closing!)
            Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
    }

    // Two passes at once (two engine copies): each negotiation is ended once.
    [PostgresOnlyFact]
    public async Task T13_27_PostgresLive_TwoPassesAtOnce_EachNegotiationEndedOnce()
    {
        await CleanSlateAsync();
        var now = Now();
        var first = await SeedAsync(NegotiationStatus.Paused, pausedAt: now.AddDays(-8), offers: 1);
        Task<NegotiationPauseLimitResult>? second = null;
        await using var host = WithBeforeCommit(_factory, async () =>
        {
            second = Task.Run(() => PassAsync(now));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });

        Assert.Equal(1, (await PassAsync(now, host)).Ended);

        Assert.Equal(0, (await second!).Ended);
        var ended = await NegotiationAsync(_factory, first);
        Assert.Equal((NegotiationStatus.Closed, 1u), (ended.Status, ended.Version));
        Assert.All(await OffersOfNegotiationAsync(_factory, first), o => Assert.Equal((OfferStatus.Cancelled, 1u), (o.Status, o.Version)));
    }

    // Sent together, many rounds: the pass and a reopen; each negotiation ends or resumes once.
    [PostgresOnlyFact]
    public async Task T13_27_PostgresParallel_ThePassAndAReopen_EachNegotiationEndsOrResumesOnce()
    {
        for (var round = 0; round < 10; round++)
        {
            await CleanSlateAsync();
            var (deal, other) = await ReservedWithAPausedOneAsync();
            var before = await NegotiationAsync(_factory, other.Negotiation);

            var passing = Task.Run(() => PassAsync(Now().AddDays(30)));
            using var reopen = await ReopenAsync(deal.Owner.Client, deal.Listing);
            var pass = await passing;

            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
            var after = await NegotiationAsync(_factory, other.Negotiation);
            Assert.Equal(before.Version + 1, after.Version);
            Assert.Equal(pass.Ended == 1 ? NegotiationStatus.Closed : NegotiationStatus.Open, after.Status);
        }
    }

    // ---- T13-28: the service ---------------------------------------------------------------------

    [Fact]
    public async Task T13_28_TheApiHost_RunsAPassAtStart_WhenItsSettingIsAbsent()
    {
        var connectionString = $"Data Source=PauseLimitOn_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(keeper).Options;
        Guid id;
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            id = await SeedOnAsync(db, NegotiationStatus.Paused, DateTimeOffset.UtcNow.AddDays(-8), endsAt: null, offers: 0, deleted: false);
        }

        await using var host = new PauseLimitOnFactory(connectionString);
        using var client = host.CreateClient();

        var status = NegotiationStatus.Paused;
        for (var attempt = 0; attempt < 100 && status == NegotiationStatus.Paused; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(100);
            await using var db = new DealowareDbContext(options);
            status = await db.Negotiations.AsNoTracking().Where(n => n.Id == id).Select(n => n.Status).SingleAsync();
        }

        Assert.Equal(NegotiationStatus.Closed, status);
        Assert.Contains(host.LogCollector.Lines, l =>
            l.StartsWith($"{Category}|Information|Pause limit: 1 negotiations ended", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T13_28_WithTheSettingTrue_AHostRunsNoPass()
    {
        await CleanSlateAsync();
        var id = await SeedAsync(NegotiationStatus.Paused, pausedAt: DateTimeOffset.UtcNow.AddDays(-8));

        await using var host = _factory.WithWebHostBuilder(_ => { });
        using var client = host.CreateClient();
        await Task.Delay(1000);

        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, id)).Status);
        Assert.DoesNotContain(_factory.LogCollector.Lines, l => l.StartsWith($"{Category}|", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" true ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    public void T13_28_OnlyTheValueTrue_TurnsTheTaskOff(string? setting, bool off)
        => Assert.Equal(off, NegotiationPauseLimitService.IsDisabled(setting));

    [Fact]
    public void T13_28_TheTestRun_TurnsTheTaskOff_AndTheEngineRunsItEvery60Seconds()
    {
        Assert.Equal("DEALOWARE_PAUSE_LIMIT_DISABLED", NegotiationPauseLimitService.DisabledSetting);
        Assert.True(NegotiationPauseLimitService.IsDisabled(Environment.GetEnvironmentVariable(NegotiationPauseLimitService.DisabledSetting)));
        Assert.Equal(TimeSpan.FromSeconds(60), NegotiationPauseLimitService.Interval);
    }

    // ---- Support ---------------------------------------------------------------------------------

    /// <summary>The pass's time: now, to the millisecond, as the store keeps times.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    /// <summary>Ends, in the store, the Paused rows an earlier test of this class left, so a pass sees only this test's.</summary>
    private Task CleanSlateAsync()
        => ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Status == NegotiationStatus.Paused)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Status, NegotiationStatus.Closed)));

    /// <summary>The setting's row back as the migration seeds it.</summary>
    private Task RestoreSettingRowAsync()
        => ReadAsync(_factory, async db =>
        {
            await db.EngineSettings.Where(s => s.Key == EngineSetting.PauseLimitKey).ExecuteDeleteAsync();
            return await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"EngineSettings\" (\"Id\", \"Key\", \"Value\", \"Version\") VALUES ({0}, {1}, {2}, 0)",
                EngineSetting.PauseLimitId, EngineSetting.PauseLimitKey, "7");
        });

    private async Task<NegotiationPauseLimitResult> PassAsync(DateTimeOffset now, WebApplicationFactory<Program>? host = null)
    {
        using var scope = (host ?? _factory).Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        return await NegotiationPauseLimitPass.RunAsync(db, now);
    }

    private static (NegotiationPauseLimitService Service, CollectingLoggerProvider Logs, ILoggerFactory Loggers) ServiceOn(
        WebApplicationFactory<Program> host)
    {
        var logs = new CollectingLoggerProvider();
        var loggers = LoggerFactory.Create(b => b.AddProvider(logs));
        var service = new NegotiationPauseLimitService(
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            loggers.CreateLogger<NegotiationPauseLimitService>(),
            new ConfigurationBuilder().Build());
        return (service, logs, loggers);
    }

    private WebApplicationFactory<Program> WithInterceptor(IInterceptor interceptor)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(interceptor))));

    /// <summary>A negotiation row seeded in the store, with <paramref name="offers"/> open offers in it.</summary>
    private Task<Guid> SeedAsync(
        NegotiationStatus status,
        DateTimeOffset? pausedAt,
        DateTimeOffset? endsAt = null,
        int offers = 0,
        bool deleted = false)
        => ReadAsync(_factory, db => SeedOnAsync(db, status, pausedAt, endsAt, offers, deleted));

    private static async Task<Guid> SeedOnAsync(
        DealowareDbContext db,
        NegotiationStatus status,
        DateTimeOffset? pausedAt,
        DateTimeOffset? endsAt,
        int offers,
        bool deleted)
    {
        var (negotiation, errors) = Negotiation.Create(
            Guid.NewGuid(), $"participant:a-{Guid.NewGuid():N}", $"participant:b-{Guid.NewGuid():N}", "buy", "sell");
        Assert.Empty(errors);
        db.Negotiations.Add(negotiation!);
        for (var i = 0; i < offers; i++)
        {
            var (offer, offerErrors) = Offer.Create(
                negotiation!.Id, negotiation.PartyBParticipantId, negotiation.PartyAParticipantId, 100m + i, "usd", "terms", checkContact: true);
            Assert.Empty(offerErrors);
            db.Offers.Add(offer!);
        }

        await db.SaveChangesAsync();
        var id = negotiation!.Id;
        await db.Negotiations.Where(n => n.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.Status, status)
            .SetProperty(n => n.PausedAt, pausedAt)
            .SetProperty(n => n.EndsAt, endsAt)
            .SetProperty(n => n.DeletedAt, deleted ? DateTimeOffset.UtcNow.AddDays(-1) : null));
        return id;
    }

    private Task<List<Guid>> SeedManyAsync(int count, DateTimeOffset pausedAt)
        => ReadAsync(_factory, async db =>
        {
            var ids = new List<Guid>();
            for (var i = 0; i < count; i++)
            {
                var (negotiation, _) = Negotiation.Create(
                    Guid.NewGuid(), $"participant:a-{Guid.NewGuid():N}", $"participant:b-{Guid.NewGuid():N}", "buy", "sell");
                db.Negotiations.Add(negotiation!);
                ids.Add(negotiation!.Id);
            }

            await db.SaveChangesAsync();
            await db.Negotiations.Where(n => ids.Contains(n.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, NegotiationStatus.Paused)
                .SetProperty(n => n.PausedAt, pausedAt));
            return ids;
        });

    /// <summary>A negotiation row and its offers' rows, as one string: equal means nothing was written.</summary>
    private async Task<string> RowsAsync(Guid negotiation)
    {
        var n = await NegotiationAsync(_factory, negotiation);
        var offers = await OffersOfNegotiationAsync(_factory, negotiation);
        return $"{NegotiationRowOf(n)} p{n.PausedAt?.UtcTicks} d{n.DeletedAt?.UtcTicks} "
               + string.Join(",", offers.Select(o => RowOf(o).ToString()));
    }

    /// <summary>Ended by the pass at <paramref name="now"/>: the status, the next version, the pass's time, its open offers Cancelled.</summary>
    private async Task AssertEndedAsync(Guid id, NegotiationStatus status, DateTimeOffset now)
    {
        var n = await NegotiationAsync(_factory, id);
        Assert.Equal((status, 1u), (n.Status, n.Version));
        Assert.Equal(now, n.UpdatedAt);
        Assert.All(await OffersOfNegotiationAsync(_factory, id), o =>
        {
            Assert.Equal((OfferStatus.Cancelled, 1u), (o.Status, o.Version));
            Assert.Equal(now, o.UpdatedAt);
        });
    }

    /// <summary>A single listing reserved by a deal, with one other buyer's negotiation Paused by it (paused that many days ago).</summary>
    private async Task<(Deal Deal, Side Other)> ReservedWithAPausedOneAsync(int pausedDaysAgo = 0)
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
        if (pausedDaysAgo > 0)
            await SetPausedAtAsync(_factory, other.Negotiation, DateTimeOffset.UtcNow.AddDays(-pausedDaysAgo));
        return (deal, other);
    }

    /// <summary>Counts the reads of the due negotiations (statements that select from the table and are not updates).</summary>
    private sealed class StatementCounter(string text) : DbCommandInterceptor
    {
        private int _reads;

        public int Reads => _reads;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(text, StringComparison.Ordinal)
                && command.CommandText.Contains("\"PausedAt\"", StringComparison.Ordinal)
                && !command.CommandText.Contains("UPDATE", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _reads);
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>Makes every write naming one of these negotiations fail, with a message that must never be logged.</summary>
    private sealed class FaultOnIds(IReadOnlyCollection<Guid> ids, Func<Exception>? fault = null) : DbCommandInterceptor
    {
        public const string Marker = "secret-marker-of-a-row";

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _seen = new();

        public bool Off { get; set; }

        public int SeenFor(Guid id) => _seen.TryGetValue(id, out var n) ? n : 0;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Off && command.CommandText.StartsWith("UPDATE \"Negotiations\"", StringComparison.Ordinal))
            {
                foreach (var id in ids)
                {
                    if (command.Parameters.Cast<DbParameter>().Any(p => Names(p.Value, id)))
                    {
                        _seen.AddOrUpdate(id, 1, (_, n) => n + 1);
                        throw fault?.Invoke() ?? new InvalidOperationException($"{Marker}: the test made the write fail.");
                    }
                }
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private static bool Names(object? value, Guid id)
            => value is Guid g ? g == id : value is string s && string.Equals(s, id.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Fails every read whose text holds <paramref name="text"/>, after the first <paramref name="letThrough"/> of them.</summary>
    private sealed class FaultOnText(string text, int letThrough = 0) : DbCommandInterceptor
    {
        private int _seen;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            => command.CommandText.Contains(text, StringComparison.Ordinal) && Interlocked.Increment(ref _seen) > letThrough
                ? throw new InvalidOperationException("secret-marker-of-a-read: the test made the read fail.")
                : base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}
