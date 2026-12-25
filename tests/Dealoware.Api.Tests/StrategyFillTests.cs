using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Dealoware.Api.Strategies;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62a (question 1 (a), task document 2.9): the fill of the negotiations whose start did not run
/// T62's copy step, as the migrate step runs it and as the engine's background run does. Such a
/// negotiation is made here as a release before T62 left it: started with no listing copy, the
/// listing copy attached afterwards, its marker false in the store. On both databases (the
/// PostgreSQL CI job runs this class by name). T62-16.
/// <para>
/// The tests share the collection's store, and its tests run one at a time; each test first runs
/// the fill once to leave nothing due from tests before it, so the counts it reads are its own.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class StrategyFillTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyFillTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private const string ListingOriginal = """{"name":"TEST on the listing","strategyBody":"Hold at the asking price.","guardrails":{"lowestValue":90,"currency":"USD","maxRounds":4,"stricterAfterDeal":true}}""";

    /// <summary>T62 (T62-24): the listing copy's end time, a date, and no highest value, given at the attach.</summary>
    private static readonly object ListingParameters = new { latestEndAt = "2031-01-31T10:00:00Z", noLimit = new[] { "highestValue" } };

    /// <summary>A clock that always reads one time.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private Task<ListingParty> PartyAsync(string role) => ListingTestHarness.RegisterAsync(_factory, role);

    private async Task<StrategyFillResult> FillAsync(TimeProvider? clock = null, Action<Exception>? fault = null)
    {
        using var scope = _factory.Services.CreateScope();
        return await StrategyFill.RunAsync(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), clock, fault);
    }

    /// <summary>Leaves nothing due from the tests before this one.</summary>
    private Task DrainAsync() => FillAsync();

    /// <summary>
    /// A seller's listing and a buyer's negotiation on it, as a release before T62 left it: the
    /// start ran with no listing copy, then <paramref name="beforeTheListingCopy"/> ran, then the
    /// seller's listing copy was attached, and the marker is false. T63f (T63-28): a release before
    /// T62 made no default copy either, so the negotiation is unmarked right after the start, its
    /// default copies removed (<see cref="StrategyTestSupport.UnmarkAsync"/>).
    /// </summary>
    private async Task<(ListingParty Seller, ListingParty Buyer, Guid Listing, Guid Negotiation, Guid ListingCopy)> PreviousReleaseAsync(
        Func<ListingParty, Guid, Task>? beforeTheListingCopy = null)
    {
        var seller = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        await UnmarkAsync(_factory, negotiation);
        Assert.Empty(await SideRowsAsync(_factory, seller.Sub, negotiation));
        if (beforeTheListingCopy is not null)
            await beforeTheListingCopy(seller, negotiation);
        var listingCopy = await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, ListingOriginal), ListingParameters);
        return (seller, buyer, listing, negotiation, listingCopy.GetProperty("copyId").GetGuid());
    }

    private Task<Negotiation> StoredAsync(Guid negotiation)
        => ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));

    private static async Task<JsonAppliesView> AppliesAsync(HttpClient client, Guid negotiation)
    {
        var applies = (await ReadTargetAsync(client, OnNegotiation(negotiation))).GetProperty("applies");
        return applies.ValueKind == System.Text.Json.JsonValueKind.Null
            ? new JsonAppliesView(null, null)
            : new JsonAppliesView(applies.GetProperty("copyId").GetGuid(), applies.GetProperty("from").GetString());
    }

    private sealed record JsonAppliesView(Guid? CopyId, string? From);

    // ---- T62-16: what the fill does -------------------------------------------------------------

    [Fact]
    public async Task T62_16_OpenAndPausedUnmarked_GetAStartCopyAndTheMarker_ALiveCopyNone_ADetachedOneTheNextVersion_ANonPartyOwnerNone_EndedUntouched_ASecondRunNothing()
    {
        await DrainAsync();

        // Open, the listing copy applying until the fill (T21's rule 3).
        var open = await PreviousReleaseAsync();
        Assert.Equal(new JsonAppliesView(open.ListingCopy, "listing"), await AppliesAsync(open.Seller.Client, open.Negotiation));

        // Paused.
        var paused = await PreviousReleaseAsync();
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, paused.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);

        // The seller has a live copy on the negotiation.
        Guid liveCopy = default;
        var live = await PreviousReleaseAsync(async (seller, negotiation) =>
            liveCopy = (await AttachOkAsync(seller.Client, OnNegotiation(negotiation), await CreateIdAsync(seller.Client))).GetProperty("copyId").GetGuid());

        // The seller attached twice on the negotiation (versions 0 and 1), then detached.
        var detached = await PreviousReleaseAsync(async (seller, negotiation) =>
        {
            await AttachOkAsync(seller.Client, OnNegotiation(negotiation), await CreateIdAsync(seller.Client));
            await AttachOkAsync(seller.Client, OnNegotiation(negotiation), await CreateIdAsync(seller.Client));
            using var detach = await DetachAsync(seller.Client, OnNegotiation(negotiation));
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
            // T63f (T63-28): the previous release's detach gave no default copy.
            await WithoutDefaultCopiesAsync(_factory, negotiation);
        });

        // The listing's owner is not a party: the listing written to a stranger in the store,
        // who attaches a copy of their own.
        var nonParty = await PreviousReleaseAsync();
        var stranger = await PartyAsync("strategy-stranger");
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == nonParty.Listing)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.OwnerParticipantId, stranger.Sub)));
        await AttachOkAsync(stranger.Client, OnListing(nonParty.Listing), await CreateIdAsync(stranger.Client));

        // Ended, and soft-deleted: not touched.
        var ended = new List<Guid>();
        foreach (var status in new[] { NegotiationStatus.Agreed, NegotiationStatus.Closed, NegotiationStatus.Expired })
        {
            var made = await PreviousReleaseAsync();
            await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, made.Negotiation, status);
            ended.Add(made.Negotiation);
        }

        var deleted = await PreviousReleaseAsync();
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == deleted.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        ended.Add(deleted.Negotiation);

        var openBefore = await StoredAsync(open.Negotiation);
        var at = new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567);

        Assert.Equal(new StrategyFillResult(5, 3), await FillAsync(new FixedClock(at)));

        // Open and Paused: a start copy of the listing copy, version 0, attached at the fill's
        // time; the end time copied as stored; the marker; the negotiation's version and time kept.
        foreach (var made in new[] { open, paused })
        {
            Assert.True(await MarkedAsync(_factory, made.Negotiation));
            var row = Assert.Single(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation));
            var source = Assert.Single(await SideRowsAsync(_factory, made.Seller.Sub, made.Listing));
            Assert.Equal((made.ListingCopy, 0u, StrategyRules.ToStoredInstant(at)), (row.SourceCopyId!.Value, row.Version, row.AttachedAt));
            Assert.Equal((source.Name, source.StrategyBody, source.Guardrails, source.SourceStrategyId, source.SourceVersion),
                (row.Name, row.StrategyBody, row.Guardrails, row.SourceStrategyId, row.SourceVersion));
            Assert.Equal(new JsonAppliesView(row.Id, "negotiation"), await AppliesAsync(made.Seller.Client, made.Negotiation));
            Assert.Empty(await SideRowsAsync(_factory, made.Buyer.Sub, made.Negotiation));
        }

        var openAfter = await StoredAsync(open.Negotiation);
        Assert.Equal((openBefore.Version, openBefore.UpdatedAt, openBefore.Status), (openAfter.Version, openAfter.UpdatedAt, openAfter.Status));
        Assert.Equal(NegotiationStatus.Paused, (await StoredAsync(paused.Negotiation)).Status);

        // A live copy: kept, no other; marked.
        Assert.True(await MarkedAsync(_factory, live.Negotiation));
        Assert.Equal(liveCopy, Assert.Single(await SideRowsAsync(_factory, live.Seller.Sub, live.Negotiation)).Id);

        // Detached: a copy of the listing copy, its version one more than the highest there.
        Assert.True(await MarkedAsync(_factory, detached.Negotiation));
        var rows = await SideRowsAsync(_factory, detached.Seller.Sub, detached.Negotiation);
        Assert.Equal([0u, 1u, 2u], rows.Select(r => r.Version).ToArray());
        Assert.Equal((detached.ListingCopy, (DateTimeOffset?)null), (rows[2].SourceCopyId!.Value, rows[2].DetachedAt));

        // A non-party owner: marked, no copy for anyone.
        Assert.True(await MarkedAsync(_factory, nonParty.Negotiation));
        Assert.Empty(await SideRowsAsync(_factory, stranger.Sub, nonParty.Negotiation));
        Assert.Empty(await SideRowsAsync(_factory, nonParty.Seller.Sub, nonParty.Negotiation));

        // Ended and soft-deleted: unmarked, no copy.
        foreach (var negotiation in ended)
        {
            Assert.False(await MarkedAsync(_factory, negotiation));
            Assert.Empty(await ReadAsync(_factory, db => db.AttachedStrategies.AsNoTracking()
                .Where(a => a.TargetKind == StrategyTargetKind.Negotiation && a.TargetId == negotiation).ToListAsync()));
        }

        // A second run changes nothing.
        var copiesBefore = await ReadAsync(_factory, db => db.AttachedStrategies.AsNoTracking().OrderBy(a => a.Id).ToListAsync());
        Assert.Equal(new StrategyFillResult(0, 0), await FillAsync());
        var copiesAfter = await ReadAsync(_factory, db => db.AttachedStrategies.AsNoTracking().OrderBy(a => a.Id).ToListAsync());
        Assert.Equal(copiesBefore.Select(RowOf), copiesAfter.Select(RowOf));
    }

    // The end time of a duration on the listing copy counts from the negotiation's start, not
    // from the fill (2.9), so it is the date a start copy would have had.
    [Fact]
    public async Task T62_16_AListingCopysDuration_CountsFromTheNegotiationsStart()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();
        await ReadAsync(_factory, db => db.AttachedStrategies.Where(a => a.Id == made.ListingCopy)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndsAfterMinutes, 120).SetProperty(a => a.LatestEndAt, (DateTimeOffset?)null)));

        Assert.Equal(new StrategyFillResult(1, 1), await FillAsync(new FixedClock(DateTimeOffset.UtcNow.AddDays(2))));

        var row = Assert.Single(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation));
        Assert.Equal(StrategyRules.ToStoredInstant((await StoredAsync(made.Negotiation)).CreatedAt).AddMinutes(120), row.LatestEndAt);
    }

    // A due negotiation whose listing row is gone: marked, no copy (2.9).
    [Fact]
    public async Task T62_16_AListingRowMissing_TheNegotiationIsMarked_WithNoCopy()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();
#pragma warning disable EF1002
        await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"Artifacts\" WHERE \"Id\" = {0}", made.Listing));
#pragma warning restore EF1002

        Assert.Equal(new StrategyFillResult(1, 0), await FillAsync());

        Assert.True(await MarkedAsync(_factory, made.Negotiation));
        Assert.Empty(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation));
    }

    // A fault in one negotiation, with a handler (the engine's run): that one rolled back and
    // skipped, the run goes on; the next run fills it.
    [Fact]
    public async Task T62_16_AFaultInOneNegotiation_WithAHandler_IsSkipped_TheRunGoesOn_TheNextRunFillsIt()
    {
        await DrainAsync();
        var first = await PreviousReleaseAsync();
        var second = await PreviousReleaseAsync();
        var hook = new ListingSearchHookInterceptor { Marker = "SET \"StrategyCopiedAtStart\"" };
        var calls = 0;
        hook.Hook = _ => ++calls == 1 ? throw new InvalidOperationException("the test made the write fail") : Task.CompletedTask;
        var faults = new List<Exception>();

        using (var scope = _factory.Services.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<DealowareDbContext>>();
            await using var db = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>(options).AddInterceptors(hook).Options);
            var result = await StrategyFill.RunAsync(db, negotiationFault: faults.Add);
            Assert.Equal((1, 1, 1), (result.Negotiations, result.Copies, result.Failed));
        }

        Assert.IsType<InvalidOperationException>(Assert.Single(faults));
        var marks = new[] { await MarkedAsync(_factory, first.Negotiation), await MarkedAsync(_factory, second.Negotiation) };
        Assert.Equal(1, marks.Count(m => m));
        Assert.Equal(new StrategyFillResult(1, 1), await FillAsync());
        Assert.True(await MarkedAsync(_factory, first.Negotiation));
        Assert.True(await MarkedAsync(_factory, second.Negotiation));
        Assert.Single(await SideRowsAsync(_factory, first.Seller.Sub, first.Negotiation));
        Assert.Single(await SideRowsAsync(_factory, second.Seller.Sub, second.Negotiation));
    }

    // ---- T62-16: the engine's run -----------------------------------------------------------------

    [Fact]
    public async Task T62_16_TheEnginesRun_CalledDirectly_FillsANegotiationWrittenThePreviousReleasesWay()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();
        var service = _factory.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single();
        Assert.True(service.Disabled);

        Assert.Equal(new StrategyFillResult(1, 1), await service.RunOnceAsync(CancellationToken.None));

        Assert.True(await MarkedAsync(_factory, made.Negotiation));
        Assert.Equal(made.ListingCopy, Assert.Single(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation)).SourceCopyId);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" true ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    public void T62_16_OnlyTheValueTrue_TurnsTheBackgroundRunOff(string? setting, bool off)
        => Assert.Equal(off, StrategyFillService.IsDisabled(setting));

    [Fact]
    public void T62_16_TheTestRun_TurnsTheBackgroundRunOff_AndTheEngineRunsItEveryFiveMinutes()
    {
        Assert.True(StrategyFillService.IsDisabled(Environment.GetEnvironmentVariable(StrategyFillService.DisabledSetting)));
        Assert.Equal(TimeSpan.FromMinutes(5), StrategyFillService.Interval);
        Assert.Equal(100, StrategyFill.ReadSize);
    }

    // With the setting, a host does not fill; with it absent, as in production, a host fills at start.
    // The second host runs on the collection's shared store, so it would fill any test's unmarked
    // negotiations: it is safe only because the collection runs one test at a time, this test
    // drains first, and the host is disposed at the test's end. Keep it short-lived.
    [Fact]
    public async Task T62_16_WithTheSettingAHostDoesNotFill_WithoutItAHostFillsAtStart()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();

        await using (var off = _factory.WithWebHostBuilder(_ => { }))
        {
            using var client = off.CreateClient();
            using (await client.GetAsync("/health")) { }
            Assert.True(off.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single().Disabled);
            await Task.Delay(500);
            Assert.False(await MarkedAsync(_factory, made.Negotiation));
        }

        await using var on = _factory.WithWebHostBuilder(builder => builder.UseSetting(StrategyFillService.DisabledSetting, string.Empty));
        using (var client = on.CreateClient())
        using (await client.GetAsync("/health")) { }
        Assert.False(on.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single().Disabled);

        var marked = false;
        for (var attempt = 0; attempt < 100 && !marked; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(100);
            marked = await MarkedAsync(_factory, made.Negotiation);
        }

        Assert.True(marked, "The host did not run the fill at start.");
        Assert.Single(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation));
    }

    // ---- T62-26: the fill and a listing copy's duration ----------------------------------------------

    // Two negotiations started a day apart get start copies ending a day apart (2.9, 2.14).
    [Fact]
    public async Task T62_26_TheFill_TwoNegotiationsStartedADayApart_GetEndTimesADayApart()
    {
        await DrainAsync();
        var seller = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var negotiations = new List<Guid>();
        for (var i = 0; i < 2; i++)
            negotiations.Add(await NegotiationStartHelper.StartIdAsync((await PartyAsync("strategy-buyer")).Client, listing));
        await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, ListingOriginal), new { endsAfterMinutes = 1440, noLimit = new[] { "highestValue" } });
        var first = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow.AddDays(-3));
        for (var i = 0; i < 2; i++)
        {
            var startedAt = first.AddDays(i);
            var id = negotiations[i];
            await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, startedAt)));
            await UnmarkAsync(_factory, id);
        }

        Assert.Equal(new StrategyFillResult(2, 2), await FillAsync());

        var ends = new List<DateTimeOffset?>();
        foreach (var id in negotiations)
            ends.Add(Assert.Single(await SideRowsAsync(_factory, seller.Sub, id)).LatestEndAt);
        Assert.Equal(first.AddDays(1), ends[0]);
        Assert.Equal(first.AddDays(2), ends[1]);
    }

    // A stored duration outside 1 to 525,600, which no call writes, is held to that range: the
    // negotiation is marked, its copy made, its end time the start plus 1 minute (2.2, 4.3).
    [Fact]
    public async Task T62_26_TheFill_AStoredDurationOfMinus2000000000_OneMarked_OneCopy_TheStartPlusOneMinute()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();
#pragma warning disable EF1002
        // A value no call writes: only a hand-written row could hold it.
        await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"AttachedStrategies\" SET \"EndsAfterMinutes\" = -2000000000, \"LatestEndAt\" = NULL WHERE \"Id\" = {0}", made.ListingCopy));
#pragma warning restore EF1002

        Assert.Equal(new StrategyFillResult(1, 1), await FillAsync());

        Assert.True(await MarkedAsync(_factory, made.Negotiation));
        var row = Assert.Single(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation));
        Assert.Equal(StrategyRules.ToStoredInstant((await StoredAsync(made.Negotiation)).CreatedAt).AddMinutes(1), row.LatestEndAt);
    }

    // ---- T62-29: the originals' end times ------------------------------------------------------------

    /// <summary>An original of <paramref name="owner"/>'s, with <paramref name="date"/> written as a T21 release wrote it, from its last change.</summary>
    private async Task<(Guid Id, DateTimeOffset UpdatedAt, uint Version)> T21OriginalAsync(ListingParty owner, Func<DateTimeOffset, DateTimeOffset> date, int? minutes = null)
    {
        var id = await CreateIdAsync(owner.Client, """{"name":"TEST a T21 original"}""");
        var stored = (await OriginalAsync(id))!;
        var end = StrategyRules.ToStoredInstant(date(stored.UpdatedAt));
        await ReadAsync(_factory, db => db.Strategies.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LatestEndAt, end).SetProperty(x => x.EndsAfterMinutes, minutes)));
        return (id, stored.UpdatedAt, stored.Version);
    }

    private Task<Strategy?> OriginalAsync(Guid id) => StrategyTestSupport.StoredAsync(_factory, id);

    [Fact]
    public async Task T62_29_TheFill_ConvertsAnOriginalsDate_ToTheMinutesFromItsLastChange_RoundedDown_VersionAndUpdatedAtKept()
    {
        await DrainAsync();
        var owner = await PartyAsync("strategy-owner");
        var cases = new List<((Guid Id, DateTimeOffset UpdatedAt, uint Version) Original, int? Expected)>
        {
            (await T21OriginalAsync(owner, at => at.AddDays(3).AddMinutes(5).AddSeconds(59)), 3 * 1440 + 5),
            (await T21OriginalAsync(owner, at => at.AddSeconds(30)), 1),
            (await T21OriginalAsync(owner, at => at), null),
            (await T21OriginalAsync(owner, at => at.AddHours(-1)), null),
            (await T21OriginalAsync(owner, at => at.AddDays(400)), 525600),
            // A duration held and a date written back by the previous release: the duration kept.
            (await T21OriginalAsync(owner, at => at.AddDays(1), minutes: 77), 77),
        };

        var result = await FillAsync();
        Assert.Equal((0, 0, 6, 1), (result.Negotiations, result.Copies, result.Originals, result.Clamped));
        Assert.Equal("Strategy end times converted: Originals=6, Clamped=1", result.ConversionLine);

        foreach (var ((id, updatedAt, version), expected) in cases)
        {
            var row = (await OriginalAsync(id))!;
            Assert.Equal((expected, (DateTimeOffset?)null, version, updatedAt), (row.EndsAfterMinutes, row.LatestEndAt, row.Version, row.UpdatedAt));
        }

        // The answer shows the duration; a second run changes nothing.
        var answer = await GetAsync(owner.Client, cases[0].Original.Id);
        Assert.Equal(3 * 1440 + 5, answer.GetProperty("guardrails").GetProperty("endsAfterMinutes").GetInt32());
        Assert.Equal(0u, answer.GetProperty("version").GetUInt32());
        var again = await FillAsync();
        Assert.Equal((0, 0), (again.Originals, again.Clamped));
    }

    [Fact]
    public async Task T62_29_TheMigrateStep_AndTheEnginesRun_ConvertTheOriginals()
    {
        await DrainAsync();
        var owner = await PartyAsync("strategy-owner");
        var byStep = await T21OriginalAsync(owner, at => at.AddMinutes(90));
        var output = new StringWriter(CultureInfo.InvariantCulture);
        using (var scope = _factory.Services.CreateScope())
            Assert.Equal(0, await DatabaseMigrateCommand.FillStrategyCopiesAsync(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), output));
        Assert.Equal(
            "Strategy copies filled: Negotiations=0, Copies=0" + Environment.NewLine
            + "Strategy end times converted: Originals=1, Clamped=0" + Environment.NewLine,
            output.ToString());
        Assert.Equal(90, (await OriginalAsync(byStep.Id))!.EndsAfterMinutes);

        var byRun = await T21OriginalAsync(owner, at => at.AddDays(500));
        var service = _factory.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single();
        var result = await service.RunOnceAsync(CancellationToken.None);
        Assert.Equal((1, 1), (result.Originals, result.Clamped));
        Assert.Equal((525600, (DateTimeOffset?)null), ((await OriginalAsync(byRun.Id))!.EndsAfterMinutes, (await OriginalAsync(byRun.Id))!.LatestEndAt));
    }

    // ---- T62-16: the migrate step -------------------------------------------------------------------

    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    [Fact]
    public async Task T62_16_TheMigrateStep_PrintsTheCounts_AndNoId_AndEnds0()
    {
        await DrainAsync();
        await PreviousReleaseAsync();
        await PreviousReleaseAsync(async (seller, negotiation) =>
            await AttachOkAsync(seller.Client, OnNegotiation(negotiation), await CreateIdAsync(seller.Client)));
        var output = new StringWriter(CultureInfo.InvariantCulture);

        using (var scope = _factory.Services.CreateScope())
            Assert.Equal(0, await DatabaseMigrateCommand.FillStrategyCopiesAsync(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), output));

        // T62e: and the line of the originals' end times (task document 2.9).
        Assert.Equal(
            "Strategy copies filled: Negotiations=2, Copies=1" + Environment.NewLine
            + "Strategy end times converted: Originals=0, Clamped=0" + Environment.NewLine,
            output.ToString());
        Assert.DoesNotMatch(AnyId, output.ToString());
    }

    [Fact]
    public async Task T62_16_TheMigrateStep_Ends1_OnAFault_AndPrintsItsTypeOnly_TheNegotiationLeftUnmarked()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();
        var hook = new ListingSearchHookInterceptor
        {
            Marker = "SET \"StrategyCopiedAtStart\"",
            Hook = _ => throw new InvalidOperationException("TEST on the listing: the test made the write fail."),
        };
        var output = new StringWriter(CultureInfo.InvariantCulture);

        using (var scope = _factory.Services.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<DealowareDbContext>>();
            await using var faulty = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>(options).AddInterceptors(hook).Options);
            Assert.Equal(1, await DatabaseMigrateCommand.FillStrategyCopiesAsync(faulty, output));
        }

        Assert.Equal("Strategy copy fill failed: InvalidOperationException" + Environment.NewLine, output.ToString());
        Assert.False(await MarkedAsync(_factory, made.Negotiation));
        Assert.Empty(await SideRowsAsync(_factory, made.Seller.Sub, made.Negotiation));
    }

    [Fact]
    public void T62_16_TheMigrateStep_RunsTheFillAfterTheMigrationsAndTheSearchRefill_BeforeTheGrants_AndStopsWhenItFails()
    {
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!, "src/Dealoware.Api/DatabaseMigrateCommand.cs"));
        var migrations = source.IndexOf("await DatabaseSchemaBootstrap.ApplyMigrationsAsync(", StringComparison.Ordinal);
        var refill = source.IndexOf("await RefillSearchTextAsync(db, output)", StringComparison.Ordinal);
        var fill = source.IndexOf("await FillStrategyCopiesAsync(db, output)", StringComparison.Ordinal);
        var stop = source.IndexOf("return 1;", fill, StringComparison.Ordinal);
        var grants = source.IndexOf("await DatabaseRoles.ApplyAppGrantsAsync(", StringComparison.Ordinal);

        Assert.True(migrations >= 0 && refill > migrations && fill > refill, "The fill must run after the migrations and the search refill.");
        Assert.True(stop > fill && stop < grants, "A failed fill must end the migrate step before the grants.");
    }
}
