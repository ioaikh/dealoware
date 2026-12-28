using System.Globalization;
using System.Text.RegularExpressions;
using Dealoware.Api.Strategies;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63f's host for the fill: the Platform's test host, with a PostgreSQL database of its own,
/// since the tests write the platform defaults' table and count every open negotiation's sides.
/// </summary>
public sealed class DefaultStrategyFillHost : PlatformTestHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_default_strategy_fills";
}

/// <summary>
/// T63f (E5.8; T63 task document 2.13): the fill of the default copies, for the negotiations no
/// start from T63 made. The engine's run (after T62's fill and the seed) gives each side with no
/// copy of an Open or Paused negotiation whose new marker is false its default copy, and the
/// marker; the migrate step's full pass does so for every Open or Paused negotiation, marked or
/// not, and clears a not-set bit beside a value (the copy's UpdatedAt set to its clock, its
/// Version kept). Such a negotiation is made here as the previous release left it: started, its
/// default copies removed and its marker set false in the store.
/// T63-12. On both databases (the PostgreSQL CI job runs this class by name).
/// <para>
/// The class's tests run one at a time on the host's own store; each first runs both fills, the
/// full pass included, so every open side has a copy and the counts it reads are its own.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyFillTests : IClassFixture<DefaultStrategyFillHost>
{
    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private const int Prices = StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit;

    private readonly DefaultStrategyFillHost _host;

    public DefaultStrategyFillTests(DefaultStrategyFillHost host)
    {
        _host = host;
    }

    /// <summary>A clock that always reads one time.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private Task<ListingParty> PartyAsync() => PlatformTestSupport.PlatformPartyAsync(_host);

    private async Task<T> WithDbAsync<T>(Func<DealowareDbContext, Task<T>> run)
    {
        using var scope = _host.Services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    private Task<DefaultStrategyFillResult> FillAsync(bool full = false, TimeProvider? clock = null)
        => WithDbAsync(db => DefaultStrategyFill.RunAsync(db, full, clock));

    /// <summary>Leaves nothing due from the tests before this one: T62's fill, then the full pass.</summary>
    private async Task DrainAsync()
    {
        await WithDbAsync(db => StrategyFill.RunAsync(db));
        await FillAsync(full: true);
    }

    private Task<bool> GivenAsync(Guid negotiation)
        => ReadAsync(_host, db => db.Negotiations.AsNoTracking().Where(n => n.Id == negotiation).Select(n => n.StrategyDefaultsGiven).SingleAsync());

    /// <summary>
    /// A negotiation as the previous release left it: started, then its default copies and goal
    /// rows removed and the new marker false in the store; with <paramref name="t62Marked"/>
    /// false, T62's marker too (a start before T62). Then <paramref name="then"/> runs.
    /// </summary>
    private async Task<(ListingParty Seller, ListingParty Buyer, Guid Listing, Guid Negotiation)> PreviousReleaseAsync(
        bool t62Marked = true,
        Func<ListingParty, ListingParty, Guid, Guid, Task>? then = null)
    {
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        if (t62Marked)
        {
            await WithoutDefaultCopiesAsync(_host, negotiation);
            await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == negotiation)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.StrategyDefaultsGiven, false)));
        }
        else
        {
            await UnmarkAsync(_host, negotiation);
        }

        Assert.Empty(await SideRowsAsync(_host, seller.Sub, negotiation));
        Assert.Empty(await SideRowsAsync(_host, buyer.Sub, negotiation));
        if (then is not null)
            await then(seller, buyer, listing, negotiation);
        return (seller, buyer, listing, negotiation);
    }

    [Fact]
    public async Task T63_12_TheEnginesRun_OpenAndPaused_GetDefaultsAndTheMarker_ASideWithACopyUntouched_EndedUntouched_ASecondRunNothing()
    {
        await DrainAsync();
        var open = await PreviousReleaseAsync();
        var paused = await PreviousReleaseAsync();
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, paused.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        Guid buyersCopy = default;
        var withCopy = await PreviousReleaseAsync(then: async (_, buyer, _, negotiation) =>
            buyersCopy = (await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, """{"name":"TEST buyer's"}"""))).GetProperty("copyId").GetGuid());
        var ended = new List<Guid>();
        foreach (var status in new[] { NegotiationStatus.Agreed, NegotiationStatus.Closed, NegotiationStatus.Expired })
        {
            var made = await PreviousReleaseAsync();
            await NegotiationDealHelper.SetNegotiationStatusAsync(_host, made.Negotiation, status);
            ended.Add(made.Negotiation);
        }

        var deleted = await PreviousReleaseAsync();
        await NegotiationDealHelper.SoftDeleteNegotiationAsync(_host, deleted.Negotiation);
        ended.Add(deleted.Negotiation);
        var at = StrategyRules.ToStoredInstant(new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567));

        Assert.Equal(new DefaultStrategyFillResult(3, 5), await FillAsync(clock: new FixedClock(at)));

        // Open and Paused: each side its platform default copy, version 0, made at the fill's time.
        foreach (var (made, party) in new[] { (open, open.Seller), (open, open.Buyer), (paused, paused.Seller), (paused, paused.Buyer), (withCopy, withCopy.Seller) })
        {
            var row = Assert.Single(await SideRowsAsync(_host, party.Sub, made.Negotiation));
            Assert.Equal((StrategyDefaultKind.Platform, NegotiationTypes.Sale, 0u, Prices, at, (DateTimeOffset?)null),
                (row.DefaultKind, row.DefaultType, row.Version, row.NotSet, row.AttachedAt, row.DetachedAt));
            Assert.Equal(StrategyRules.EndOf(at, PlatformDefaultBuiltIns.EndsAfterMinutes), row.LatestEndAt);
            Assert.True(await GivenAsync(made.Negotiation));
        }

        // A side with a copy: untouched.
        Assert.Equal(buyersCopy, Assert.Single(await SideRowsAsync(_host, withCopy.Buyer.Sub, withCopy.Negotiation)).Id);

        // Ended or soft-deleted: no copy, the marker still false.
        foreach (var negotiation in ended)
        {
            Assert.False(await GivenAsync(negotiation));
            Assert.Empty(await ReadAsync(_host, db => db.AttachedStrategies.AsNoTracking().Where(a => a.TargetId == negotiation).ToListAsync()));
        }

        // Run again: nothing more; the engine's run passes no marked negotiation.
        Assert.Equal(new DefaultStrategyFillResult(0, 0), await FillAsync());
        Assert.Single(await SideRowsAsync(_host, open.Buyer.Sub, open.Negotiation));
    }

    [Fact]
    public async Task T63_12_TheEnginesRun_CalledDirectly_T62sFillFirst_TheSellerItsStartCopy_TheBuyerItsDefault()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync(t62Marked: false, then: async (seller, _, listing, _) =>
            await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, """{"name":"TEST on the listing"}""")));
        var service = _host.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single();
        Assert.True(service.Disabled);

        var result = await service.RunOnceAsync(CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal((1, 1), (result.Negotiations, result.Copies));

        var sellers = Assert.Single(await SideRowsAsync(_host, made.Seller.Sub, made.Negotiation));
        Assert.Equal(StrategyDefaultKind.None, sellers.DefaultKind);
        Assert.NotNull(sellers.SourceCopyId);
        var buyers = Assert.Single(await SideRowsAsync(_host, made.Buyer.Sub, made.Negotiation));
        Assert.Equal(StrategyDefaultKind.Platform, buyers.DefaultKind);
        Assert.True(await GivenAsync(made.Negotiation));
        Assert.True(await MarkedAsync(_host, made.Negotiation));
    }

    [Fact]
    public async Task T63_12_TheMigrateStepsFullPass_AMarkedNegotiationsSideWithNoCopy_GetsItsDefault_ABitBesideAValueCleared_TheLineCountsOnly()
    {
        await DrainAsync();

        // Marked by the start (the new marker true), its sides left with no copy in the store, as
        // the previous release's detach left them.
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        var marked = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        await WithoutDefaultCopiesAsync(_host, marked);
        Assert.True(await GivenAsync(marked));

        // A default copy whose lowest the previous release's edit wrote: its bit no longer in force.
        var edited = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        var copy = await PreviousReleasesEditAsync(buyer.Sub, edited, lowest: 5m);

        var before = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow);
        var output = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await WithDbAsync(db => DatabaseMigrateCommand.GiveStrategyDefaultsAsync(db, output)));
        var ran = DateTimeOffset.UtcNow;

        var line = output.ToString();
        Assert.Matches(new Regex("^Strategy defaults given: Negotiations=[0-9]+, Copies=2" + Regex.Escape(Environment.NewLine) + "$"), line);
        Assert.DoesNotMatch(AnyId, line);
        foreach (var party in new[] { seller, buyer })
        {
            var row = Assert.Single(await SideRowsAsync(_host, party.Sub, marked));
            Assert.Equal((StrategyDefaultKind.Platform, 0u), (row.DefaultKind, row.Version));
        }

        // The bit cleared, the copy's Version kept, its UpdatedAt the pass's time (the owner's
        // answer of 25 December 2026, 17:48 ET).
        var cleared = Assert.Single(await SideRowsAsync(_host, buyer.Sub, edited));
        Assert.Equal((StrategyParameters.HighestValueBit, 5m, copy.Version), (cleared.NotSet, cleared.LowestValue!.Value, cleared.Version));
        Assert.Equal(["highestValue"], StrategyParameters.NotSetNamesOf(cleared.NotSet));
        Assert.NotNull(cleared.UpdatedAt);
        Assert.InRange(cleared.UpdatedAt.Value, before, ran);

        // Run again: nothing more is made.
        var again = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await WithDbAsync(db => DatabaseMigrateCommand.GiveStrategyDefaultsAsync(db, again)));
        Assert.EndsWith("Copies=0" + Environment.NewLine, again.ToString(), StringComparison.Ordinal);
        // And no bit is left to clear: a third pass changes no copy.
        var third = await FillAsync(full: true);
        Assert.Equal((0, 0), (third.Copies, third.Cleared));
        var after = Assert.Single(await SideRowsAsync(_host, buyer.Sub, edited));
        Assert.Equal((cleared.NotSet, RowOf(cleared)), (after.NotSet, RowOf(after)));
    }

    [Fact]
    public async Task T63_12_TheFullPassesBitClear_SetsTheCopysUpdatedAtToItsClock_NotItsVersion_ACopyWithNothingToClearKeepsItsUpdatedAt()
    {
        await DrainAsync();
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));

        // The previous release's edits: the buyer's gives the highest value beside its bit; the
        // seller's changes the name only, so both its prices stay not set (nothing to clear).
        var buyers = await PreviousReleasesEditAsync(buyer.Sub, negotiation, highest: 80m);
        var sellers = await PreviousReleasesEditAsync(seller.Sub, negotiation);
        // The clock reads finer than the store keeps (a seventh digit of 9, which PostgreSQL would
        // round up), so a pass that stored its clock without cutting it to the microsecond would
        // not give the expected UpdatedAt on either database.
        var clockReads = new DateTimeOffset(2030, 7, 1, 9, 30, 0, TimeSpan.Zero).AddTicks(7654329);
        var at = StrategyRules.ToStoredInstant(clockReads);
        Assert.NotEqual(clockReads, at);

        var result = await FillAsync(full: true, clock: new FixedClock(clockReads));
        Assert.Equal((0, 1), (result.Copies, result.Cleared));

        // The cleared copy: its bit gone, its Version kept, its UpdatedAt the pass's clock.
        var cleared = Assert.Single(await SideRowsAsync(_host, buyer.Sub, negotiation));
        Assert.Equal((StrategyParameters.LowestValueBit, 80m, buyers.Version, (DateTimeOffset?)at),
            (cleared.NotSet, cleared.HighestValue!.Value, cleared.Version, cleared.UpdatedAt));
        Assert.NotEqual(buyers.UpdatedAt, cleared.UpdatedAt);

        // The copy with nothing to clear: not written, its UpdatedAt the edit's.
        var kept = Assert.Single(await SideRowsAsync(_host, seller.Sub, negotiation));
        Assert.Equal((Prices, RowOf(sellers)), (kept.NotSet, RowOf(kept)));

        // A pass again clears nothing and writes neither copy.
        var again = await FillAsync(full: true, clock: new FixedClock(clockReads.AddHours(1)));
        Assert.Equal((0, 0), (again.Copies, again.Cleared));
        var buyersAfter = Assert.Single(await SideRowsAsync(_host, buyer.Sub, negotiation));
        Assert.Equal((cleared.NotSet, RowOf(cleared)), (buyersAfter.NotSet, RowOf(buyersAfter)));
        var sellersAfter = Assert.Single(await SideRowsAsync(_host, seller.Sub, negotiation));
        Assert.Equal((Prices, RowOf(sellers)), (sellersAfter.NotSet, RowOf(sellersAfter)));
    }

    /// <summary>
    /// The party's default copy on the negotiation as the previous release's edit leaves it: the
    /// prices given written (the currency with them), the bits untouched (it knows none), its
    /// Version one more and its UpdatedAt the edit's time. Returns the copy as stored after it.
    /// </summary>
    private async Task<AttachedStrategy> PreviousReleasesEditAsync(string sub, Guid negotiation, decimal? lowest = null, decimal? highest = null)
    {
        var copy = Assert.Single(await SideRowsAsync(_host, sub, negotiation));
        Assert.Equal(Prices, copy.NotSet);
        var editedAt = StrategyRules.ToStoredInstant(new DateTimeOffset(2029, 3, 1, 8, 0, 0, TimeSpan.Zero));
        await ReadAsync(_host, db => db.AttachedStrategies.Where(a => a.Id == copy.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Name, "TEST edited by the previous release")
                .SetProperty(a => a.LowestValue, lowest)
                .SetProperty(a => a.HighestValue, highest)
                .SetProperty(a => a.Currency, lowest is null && highest is null ? null : "USD")
                .SetProperty(a => a.Version, a => a.Version + 1)
                .SetProperty(a => a.UpdatedAt, (DateTimeOffset?)editedAt)));
        var stored = Assert.Single(await SideRowsAsync(_host, sub, negotiation));
        Assert.Equal((copy.Version + 1, (DateTimeOffset?)editedAt), (stored.Version, stored.UpdatedAt));
        return stored;
    }

    [Fact]
    public async Task T63_12_TheMigrateStep_Ends1_OnAFault_AndPrintsItsTypeOnly_NothingMade()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();
        var hook = new ListingSearchHookInterceptor
        {
            Marker = "\"StrategyDefaultsGiven\" = ",
            Hook = _ => throw new InvalidOperationException("TEST: the test made the write fail."),
        };
        var output = new StringWriter(CultureInfo.InvariantCulture);

        using (var scope = _host.Services.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<DealowareDbContext>>();
            await using var faulty = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>(options).AddInterceptors(hook).Options);
            Assert.Equal(1, await DatabaseMigrateCommand.GiveStrategyDefaultsAsync(faulty, output));
        }

        Assert.Equal("Strategy defaults fill failed: InvalidOperationException" + Environment.NewLine, output.ToString());
        Assert.False(await GivenAsync(made.Negotiation));
        Assert.Empty(await SideRowsAsync(_host, made.Buyer.Sub, made.Negotiation));
    }

    [Fact]
    public void T63_12_TheMigrateStep_RunsTheDefaultFillAfterT62sFill_BeforeTheGrants_AndStopsWhenItFails()
    {
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!, "src/Dealoware.Api/DatabaseMigrateCommand.cs"));
        var seed = source.IndexOf("await SeedPlatformDefaultsAsync(db, output)", StringComparison.Ordinal);
        var fill = source.IndexOf("await FillStrategyCopiesAsync(db, output)", StringComparison.Ordinal);
        var defaults = source.IndexOf("await GiveStrategyDefaultsAsync(db, output)", StringComparison.Ordinal);
        var stop = source.IndexOf("return 1;", defaults, StringComparison.Ordinal);
        var grants = source.IndexOf("await DatabaseRoles.ApplyAppGrantsAsync(", StringComparison.Ordinal);

        Assert.True(seed >= 0 && fill > seed && defaults > fill, "The default fill must run after the seed and T62's fill.");
        Assert.True(stop > defaults && stop < grants, "A failed default fill must end the migrate step before the grants.");
    }

    // With the setting, as in the test run, a host does not run the fill: the marker stays false.
    [Fact]
    public async Task T63_12_WithTheSetting_TheEnginesRunDoesNotStart()
    {
        await DrainAsync();
        var made = await PreviousReleaseAsync();

        await using (var off = _host.WithWebHostBuilder(_ => { }))
        {
            using var client = off.CreateClient();
            using (await client.GetAsync("/health")) { }
            Assert.True(off.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single().Disabled);
            await Task.Delay(500);
            Assert.False(await GivenAsync(made.Negotiation));
        }

        Assert.Empty(await SideRowsAsync(_host, made.Buyer.Sub, made.Negotiation));
        await DrainAsync();
    }

    // The engine's run starts with the seed: the five built-ins in use where a type has none, and
    // nothing on a second run; the fill then copies the seeded row.
    [Fact]
    public async Task T63_12_TheSeed_TheFiveBuiltInsInUse_NothingOnASecondRun_TheFillCopiesTheSeededRow()
    {
        await DrainAsync();
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var service = _host.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single();
        var made = await PreviousReleaseAsync();

        await service.RunOnceAsync(CancellationToken.None);

        var rows = await ReadAsync(_host, db => db.PlatformDefaultStrategies.AsNoTracking().OrderBy(p => p.NegotiationType).ToListAsync());
        Assert.Equal(PlatformDefaultBuiltIns.All.Select(b => b.Id).Order(), rows.Select(r => r.Id).Order());
        Assert.All(rows, r => Assert.True(r.InUse && r.IsBuiltIn && r.DeletedAt is null));
        var buyers = Assert.Single(await SideRowsAsync(_host, made.Buyer.Sub, made.Negotiation));
        Assert.Equal((StrategyDefaultKind.Platform, PlatformDefaultBuiltIns.SaleId), (buyers.DefaultKind, buyers.SourceStrategyId));

        await service.RunOnceAsync(CancellationToken.None);
        Assert.Equal(5, await ReadAsync(_host, db => db.PlatformDefaultStrategies.CountAsync()));

        // T23-83: a row stored with a text of an earlier release stays as it is.
        const string stored = PlatformDefaultTextsTests.TermsSentenceBeforeT23;
        await ReadAsync(_host, db => db.PlatformDefaultStrategies.ExecuteUpdateAsync(s => s.SetProperty(p => p.StrategyBody, stored)));
        await service.RunOnceAsync(CancellationToken.None);
        Assert.All(
            await ReadAsync(_host, db => db.PlatformDefaultStrategies.AsNoTracking().ToListAsync()),
            r => Assert.Equal((stored, 0u), (r.StrategyBody, r.Version)));
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        await service.RunOnceAsync(CancellationToken.None);
    }
}
