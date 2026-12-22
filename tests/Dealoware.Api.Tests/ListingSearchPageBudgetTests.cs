using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>A database of its own on PostgreSQL: these tests write many large listings.</summary>
public sealed class ListingPageBudgetWebApplicationFactory : IsolatedWebApplicationFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_listing_page_budget";
}

/// <summary>
/// T18-26 (task document 2.11, owner's decision 4 (a); closes T11 limit 1): a search page keeps,
/// in the find's order, the listings whose stored sizes fit 4 MiB and the parts budget, at least
/// one; stale sizes count as the whole of both, so such a listing is alone on its page; the cursor
/// is the last listing kept, so the walk loses and repeats none. The sizes are written at create
/// and edit, and filled and corrected by the refill. On PostgreSQL the many-row case and the 1 MB
/// case are timed (the measurement the parts budget was set from, task document 5.5). In CI's
/// PostgreSQL list by name.
/// </summary>
public sealed class ListingSearchPageBudgetTests : IClassFixture<ListingPageBudgetWebApplicationFactory>
{
    /// <summary>A page must load well within the search's 2-second limit: at most half of it.</summary>
    private static readonly TimeSpan LoadBound = TimeSpan.FromSeconds(1);

    private readonly ListingPageBudgetWebApplicationFactory _factory;
    private readonly ITestOutputHelper _output;

    public ListingSearchPageBudgetTests(ListingPageBudgetWebApplicationFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    // ---- The listings ---------------------------------------------------------------------------

    /// <summary>A listing at the validator's limits with short texts: the many-row case.</summary>
    internal static string ManyRows(string word, int n)
    {
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("entities");
            for (var e = 0; e < ArtifactValidator.MaxEntities; e++)
            {
                json.WriteStartObject();
                json.WriteString("name", $"{word} {n} e{e}");
                json.WriteString("description", $"d{e}");
                json.WriteStartArray("properties");
                for (var p = 0; p < ArtifactValidator.MaxPropertiesPerEntity; p++)
                {
                    json.WriteStartObject();
                    json.WriteString("name", $"p{p}");
                    json.WriteString("type", "s");
                    json.WriteString("value", $"v{p}");
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteStartArray("facts");
                for (var f = 0; f < ArtifactValidator.MaxFactsPerEntity; f++)
                    json.WriteStringValue($"f{f}");
                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteString("intent", "sell");
            json.WriteStartArray("values");
            for (var v = 0; v < ArtifactValidator.MaxValues; v++)
            {
                json.WriteStartObject();
                json.WriteNumber("amount", 10 + v);
                json.WriteString("currency", $"C{v:D2}");
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("locations");
            for (var l = 0; l < ArtifactValidator.MaxLocations; l++)
                json.WriteStringValue($"l{l}");
            json.WriteEndArray();
            json.WriteStartArray("timePeriods");
            for (var t = 0; t < ArtifactValidator.MaxTimePeriods; t++)
            {
                json.WriteStartObject();
                json.WriteString("start", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(t));
                json.WriteString("end", new DateTimeOffset(2027, 1, 1, 1, 0, 0, TimeSpan.Zero).AddDays(t));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The many-row listing's parts: 50 entities, 2,500 properties, 5,000 facts, 20 values, 50 locations, 50 periods.</summary>
    internal const int ManyRowsParts = 50 + 2_500 + 5_000 + 20 + 50 + 50;

    /// <summary>A listing of nearly 1 MB of text: 50 entities with a description of 4,000 characters and 4 facts of 4,000.</summary>
    internal static string OneMegabyte(string word, int n)
    {
        var random = new Random(n);
        string Text(int length)
        {
            var text = new StringBuilder(length);
            while (text.Length < length)
            {
                if (text.Length > 0)
                    text.Append(' ');
                for (var i = 0; i < 7; i++)
                    text.Append((char)('a' + random.Next(26)));
            }

            return text.ToString(0, length);
        }

        var entities = Enumerable.Range(0, ArtifactValidator.MaxEntities).Select(e => new
        {
            name = $"{word} {n} e{e}",
            description = Text(4_000),
            facts = Enumerable.Range(0, 4).Select(_ => Text(4_000)).ToArray(),
        }).ToArray();
        return JsonSerializer.Serialize(new { entities, intent = "sell" });
    }

    private async Task<HttpClient> SearcherAsync() => (await RegisterAsync(_factory, "searcher")).Client;

    private Task<List<(Guid Id, long? Bytes, int? Parts, uint? SizeVersion, uint Version)>> SizesAsync(IEnumerable<Guid> ids)
    {
        var wanted = ids.ToList();
        return ReadAsync(_factory, async db => (await db.Artifacts.AsNoTracking().Where(a => wanted.Contains(a.Id))
                .Select(a => new { a.Id, a.StoredBytes, a.StoredParts, a.StoredSizeVersion, a.Version }).ToListAsync())
            .Select(a => (a.Id, a.StoredBytes, a.StoredParts, a.StoredSizeVersion, a.Version)).ToList());
    }

    /// <summary>The listing with all its content, a query per table (one query would multiply its rows).</summary>
    private Task<Artifact> ContentAsync(Guid id)
        => ReadAsync(_factory, db => db.Artifacts.AsNoTracking().AsSplitQuery()
            .Include(a => a.Entities).ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .SingleAsync(a => a.Id == id));

    private static void AssertWalkHoldsEachOnce(List<List<Guid>> pages, IReadOnlyCollection<Guid> ids)
    {
        var seen = pages.SelectMany(p => p).ToList();
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Equal(ids.Order(), seen.Order());
    }

    // ---- The sizes --------------------------------------------------------------------------------

    [Fact]
    public async Task T18_26_TheSizes_AreWrittenAtCreateAndEdit_WithTheVersionTheyWereMadeFor()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client, PreviousReleaseBody);
        var created = Assert.Single(await SizesAsync([id]));
        Assert.Equal(0u, created.Version);
        Assert.Equal(0u, created.SizeVersion);
        // 1 entity, 1 property, 2 facts, 1 value, 2 locations, 1 period.
        Assert.Equal(8, created.Parts);
        var first = await ContentAsync(id);
        Assert.Equal(
            ListingStoredSize.Of(first.Intent, first.LocationCity, first.Entities, first.Values, first.Locations, first.TimePeriods).Bytes,
            created.Bytes);

        await EditOkAsync(owner.Client, id, ManyRows(ListingSearchCalls.Word(), 0), version: 0);
        var edited = Assert.Single(await SizesAsync([id]));
        Assert.Equal((1u, 1u, ManyRowsParts), (edited.Version, edited.SizeVersion!.Value, edited.Parts!.Value));
        var listing = await ContentAsync(id);
        var recomputed = ListingStoredSize.Of(listing.Intent, listing.LocationCity, listing.Entities, listing.Values, listing.Locations, listing.TimePeriods);
        Assert.Equal((recomputed.Bytes, recomputed.Parts), (edited.Bytes!.Value, edited.Parts!.Value));
    }

    [Fact]
    public async Task T18_26_TheRefill_FillsTheSizesOfExistingListings_AndCorrectsOneWhoseVersionMovedWithoutThem()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var word = ListingSearchCalls.Word();
        var ids = await ListingSearchCalls.SeedAsync(_factory, owner.Sub, word, 3);
        foreach (var size in await SizesAsync(ids))
        {
            Assert.Equal(size.Version, size.SizeVersion);
            Assert.Equal(1, size.Parts);
            Assert.True(size.Bytes > 0);
        }

        // The previous release's edit during an overlap or after a rollback: the version moves,
        // the sizes do not.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await ListingSearchSupport.RenameAsThePreviousReleaseAsync(db, ids[0], $"{word} renamed with a much longer name", DateTimeOffset.UtcNow);
            var stale = Assert.Single(await SizesAsync([ids[0]]));
            Assert.NotEqual(stale.Version, stale.SizeVersion);
            var before = stale.Bytes;
            await ListingSearchSupport.SettleAsync(db);
            var corrected = Assert.Single(await SizesAsync([ids[0]]));
            Assert.Equal(corrected.Version, corrected.SizeVersion);
            Assert.True(corrected.Bytes > before);
        }
    }

    // ---- The page ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_26_AListingWithStaleSizes_IsAloneOnItsPage_AndTheWalkLosesAndRepeatsNone()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var word = ListingSearchCalls.Word();
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
            ids.Add(await ListingSearchCalls.CreateListingAsync(owner.Client, $"{word} item {i}"));
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == ids[2])
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.StoredSizeVersion, (uint?)null)));

        var pages = await ListingSearchCalls.WalkAsync(await SearcherAsync(), ListingSearchCalls.Url(word), limit: 100);
        AssertWalkHoldsEachOnce(pages, ids);
        Assert.Contains(pages, p => p.Count == 1 && p[0] == ids[2]);
        Assert.All(pages.Where(p => p.Contains(ids[2])), p => Assert.Single(p));
        Assert.True(pages.Count is >= 2 and <= 3, $"{pages.Count} pages");
    }

    [Fact]
    public async Task T18_26_ListingsOf1MB_APageOf100Asked_HoldsWhatFitsTheByteBudget_AndTheCursorContinues()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var word = ListingSearchCalls.Word();
        var ids = new List<Guid>();
        for (var i = 0; i < 7; i++)
        {
            var json = OneMegabyte(word, i);
            Assert.InRange(Encoding.UTF8.GetByteCount(json), 1_000_000, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);
            ids.Add(await CreateIdAsync(owner.Client, json));
        }

        var sizes = await SizesAsync(ids);
        Assert.All(sizes, s => Assert.InRange(s.Bytes!.Value, 1_000_000, ListingPageBudget.Bytes / 4));
        var pages = await ListingSearchCalls.WalkAsync(await SearcherAsync(), ListingSearchCalls.Url(word), limit: 100);
        AssertWalkHoldsEachOnce(pages, ids);
        // Four at most to a page: the first page holds four, the rest the three left.
        Assert.Equal([4, 3], pages.Select(p => p.Count).ToArray());
    }

    [Fact]
    public async Task T18_26_ListingsAtTheValidatorsLimits_APageOf100Asked_HoldsWhatFitsThePartsBudget_AndTheCursorContinues()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var word = ListingSearchCalls.Word();
        var perPage = ListingPageBudget.Parts / ManyRowsParts;
        Assert.True(perPage >= 1);
        var ids = new List<Guid>();
        for (var i = 0; i < perPage + 2; i++)
            ids.Add(await CreateIdAsync(owner.Client, ManyRows(word, i)));

        var pages = await ListingSearchCalls.WalkAsync(await SearcherAsync(), ListingSearchCalls.Url(word), limit: 100);
        AssertWalkHoldsEachOnce(pages, ids);
        Assert.Equal([perPage, 2], pages.Select(p => p.Count).ToArray());
    }

    // ---- The measurement (PostgreSQL) -------------------------------------------------------------

    [PostgresOnlyFact("The load times that set the parts budget are PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_26_OnPostgres_APageAtEitherBudget_LoadsWithinHalfTheSearchLimit_TheMeasurement()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var manyWord = ListingSearchCalls.Word();
        var many = new List<Guid>();
        for (var i = 0; i < 12; i++)
            many.Add(await CreateIdAsync(owner.Client, ManyRows(manyWord, i)));
        var bigWord = ListingSearchCalls.Word();
        var big = new List<Guid>();
        for (var i = 0; i < 4; i++)
            big.Add(await CreateIdAsync(owner.Client, OneMegabyte(bigWord, i)));

        async Task<TimeSpan> LoadAsync(IReadOnlyList<Guid> ids)
        {
            var times = new List<TimeSpan>();
            for (var run = 0; run < 3; run++)
            {
                using var scope = _factory.Services.CreateScope();
                var listings = scope.ServiceProvider.GetRequiredService<IArtifactRepository>();
                var watch = Stopwatch.StartNew();
                var loaded = await listings.LoadSearchPageAsync(ids, "participant:" + Guid.NewGuid().ToString("N"));
                watch.Stop();
                Assert.Equal(ids.Count, loaded.Count);
                times.Add(watch.Elapsed);
            }

            return times.Order().ElementAt(1);
        }

        var lines = new List<string>();
        foreach (var k in new[] { 1, 2, 4, 6, 8, 12 })
        {
            var took = await LoadAsync(many.Take(k).ToList());
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"many-row listings: {k,2} ({k * ManyRowsParts,6} parts): {took.TotalMilliseconds,7:F0} ms"));
        }

        foreach (var k in new[] { 1, 2, 4 })
        {
            var took = await LoadAsync(big.Take(k).ToList());
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"1 MB listings:     {k,2}: {took.TotalMilliseconds,7:F0} ms"));
        }

        foreach (var line in lines)
        {
            _output.WriteLine("[T18 measurement] " + line);
            Console.WriteLine("[T18 measurement] " + line);
        }

        var atPartsBudget = await LoadAsync(many.Take(ListingPageBudget.Parts / ManyRowsParts).ToList());
        Assert.True(atPartsBudget <= LoadBound, $"A page at the parts budget took {atPartsBudget.TotalMilliseconds:F0} ms.");
        var atByteBudget = await LoadAsync(big);
        Assert.True(atByteBudget <= LoadBound, $"A page at the byte budget took {atByteBudget.TotalMilliseconds:F0} ms.");
    }
}
