using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>The rank tests' host: a database of its own on PostgreSQL.</summary>
public sealed class ListingSearchRankFactory : IsolatedWebApplicationFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_rank";
}

/// <summary>
/// T11 spec §6 and §8, on PostgreSQL: best match and its rank. The order of the weights and of
/// repeats (T11-19), the rank as a whole number (T11-20, its PostgreSQL part), and walks of
/// pages across ranks (the PostgreSQL clauses of T11-26 and T11-27). Each test searches by words
/// of its own, so only its own listings match. Runs in the PostgreSQL CI job, which runs this
/// class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchRankTests : IClassFixture<ListingSearchRankFactory>
{
    private const string PostgresOnly = "Orders by PostgreSQL's rank of the listing's word list; DB_HOST is not set.";

    private readonly ListingSearchRankFactory _factory;

    public ListingSearchRankTests(ListingSearchRankFactory factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// A short word of its own, of letters and digits, that ends in a digit: so the English rules
    /// keep it as it is, and a word that begins with it is never cut back to it.
    /// </summary>
    private static string ShortWord() => "k" + Guid.NewGuid().ToString("N")[..6] + "9";

    private static string Repeat(string text, int times) => string.Join(' ', Enumerable.Repeat(text, times));

    /// <summary>A listing made through the real create call from its entities, as JSON.</summary>
    private static Task<Guid> CreateAsync(HttpClient owner, object entities, string intent = "sell")
        => CreateIdAsync(owner, JsonSerializer.Serialize(new { entities, intent }));

    /// <summary>
    /// Properties that hold <paramref name="text"/> <paramref name="times"/> times, as many to a
    /// property as its value of at most 1,024 characters takes.
    /// </summary>
    private static object[] PropertiesHolding(string text, int times)
    {
        var each = 1024 / (text.Length + 1);
        return Enumerable.Range(0, (times + each - 1) / each)
            .Select(i => (object)new { name = $"p{i}", type = "string", value = Repeat(text, Math.Min(each, times - i * each)) })
            .ToArray();
    }

    /// <summary>The places of a best-match page, read from the store, with their ranks.</summary>
    private Task<IReadOnlyList<ListingSearchPlace>> PlacesAsync(string caller, string[] words, ListingSearchLastWord lastWord, int take = 100)
        => ReadAsync(_factory, db => new ArtifactRepository(db).FindSearchPageAsync(
            new ListingSearchPageQuery(caller, words, ListingSearchOrder.Best, After: null, take, lastWord)));

    private static async Task<List<Guid>> BestAsync(HttpClient searcher, string q)
        => Ids(await OkAsync(searcher, Url(q, "&sort=best&limit=100")));

    // ---- T11-19 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_ANameComesBeforeADescription_APropertyAndTheIntent_InThatOrder()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();

        // Made in the order of the weights, so that newest first would give the reverse.
        var inName = await CreateAsync(owner.Client, new[] { new { name = $"Chair {word}", description = "Oak" } });
        var inDescription = await CreateAsync(owner.Client, new[] { new { name = "Chair three", description = $"Oak {word}" } });
        var inProperty = await CreateAsync(owner.Client, new[] { new { name = "Chair two", description = "Oak", properties = PropertiesHolding(word, 1) } });
        var inIntent = await CreateAsync(owner.Client, new[] { new { name = "Chair one", description = "Oak" } }, intent: word);

        Assert.Equal(new[] { inName, inDescription, inProperty, inIntent }, await BestAsync(searcher.Client, word));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_OnceInAName_ComesBefore300TimesInADescription_OrInTheProperties()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();

        var inName = await CreateAsync(owner.Client, new[] { new { name = $"Lamp {word}", description = "Brass" } });
        var inDescription = await CreateAsync(owner.Client, new[] { new { name = "Lamp", description = Repeat(word, 300) } });
        var inProperties = await CreateAsync(owner.Client, new[] { new { name = "Lamp", description = "Brass", properties = PropertiesHolding(word, 300) } });

        Assert.Equal(new[] { inName, inDescription, inProperties }, await BestAsync(searcher.Client, word));
        var ranks = (await PlacesAsync(searcher.Sub, [word], ListingSearchLastWord.Start)).ToDictionary(p => p.Id, p => p.Rank);
        Assert.True(ranks[inName] > ranks[inDescription] && ranks[inDescription] > ranks[inProperties], string.Join(", ", ranks.Values));
    }

    /// <summary>
    /// The rank's last argument, 0, makes no adjustment for a listing's length (spec §6.2): a
    /// long listing with the word once in its name comes before a short one with it once in a
    /// property. With an adjustment for length, the short listing would come first.
    /// </summary>
    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_OnceInTheNameOfALongListing_ComesBeforeOnceInAPropertyOfAShortOne()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();
        var manyWords = string.Join(' ', Enumerable.Range(0, 700).Select(i => $"q{i}"));

        // The long one is made first, so that newest first would give the reverse.
        var longInName = await CreateAsync(owner.Client, new[] { new { name = $"Lamp {word}", description = manyWords } });
        var shortInProperty = await CreateAsync(owner.Client, new[] { new { name = "Shade", description = "Silk", properties = PropertiesHolding(word, 1) } });

        Assert.Equal(new[] { shortInProperty, longInName }, Ids(await OkAsync(searcher.Client, Url(word, "&limit=100"))));
        Assert.Equal(new[] { longInName, shortInProperty }, await BestAsync(searcher.Client, word));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_WordsThatOnlyBeginWithTheWord_Match_AndAddNothingToTheRank()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();
        var others = string.Join(' ', "abcdefg".Select(c => word + c));

        var onlyOthers = await CreateAsync(owner.Client, new[] { new { name = "Shade", description = "Silk", properties = new[] { new { name = "kind", type = "string", value = others } } } });
        var onceBesideOthers = await CreateAsync(owner.Client, new[] { new { name = "Shade", description = "Silk", properties = new[] { new { name = "kind", type = "string", value = $"{word} {others}" } } } });
        var onceInProperty = await CreateAsync(owner.Client, new[] { new { name = "Shade", description = "Silk", properties = new[] { new { name = "kind", type = "string", value = word } } } });

        // All three match the word typed last, as a start.
        Assert.Equal(new[] { onceInProperty, onceBesideOthers, onlyOthers }.Order(), (await BestAsync(searcher.Client, word)).Order());

        var ranks = (await PlacesAsync(searcher.Sub, [word], ListingSearchLastWord.Start)).ToDictionary(p => p.Id, p => p.Rank);
        Assert.Equal(0, ranks[onlyOthers]);
        Assert.True(ranks[onceBesideOthers] > 0);
        // The seven other words add nothing: the word once beside them scores no more than the word once alone.
        Assert.True(ranks[onceBesideOthers] <= ranks[onceInProperty], $"{ranks[onceBesideOthers]} > {ranks[onceInProperty]}");
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_WithAHalfTypedLastWord_EveryMatchHasRank0_AndTheOrderIsNewestFirst()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();
        var half = word[..6];

        var made = new List<Guid>
        {
            await CreateAsync(owner.Client, new[] { new { name = $"Lamp {word}", description = "Brass" } }),
            await CreateAsync(owner.Client, new[] { new { name = "Lamp", description = Repeat(word, 30) } }),
            await CreateAsync(owner.Client, new[] { new { name = "Lamp", description = "Brass" } }, intent: word),
        };

        var best = await BestAsync(searcher.Client, half);
        Assert.Equal(Enumerable.Reverse(made), best.Where(made.Contains));
        var places = await PlacesAsync(searcher.Sub, [half], ListingSearchLastWord.Start);
        Assert.All(places.Where(p => made.Contains(p.Id)), p => Assert.Equal(0, p.Rank));

        // The whole word orders them by where it stands.
        Assert.Equal(made, await BestAsync(searcher.Client, word));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_TwoWords_BothInAName_ComeBeforeBoth120TimesInTheProperties()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var (red, lamp) = (ShortWord(), ShortWord());

        var inName = await CreateAsync(owner.Client, new[] { new { name = $"{red} {lamp}", description = "Brass" } });
        var inProperties = await CreateAsync(owner.Client, new[] { new { name = "Lamp", description = "Brass", properties = PropertiesHolding($"{red} {lamp}", 120) } });

        Assert.Equal(new[] { inName, inProperties }, await BestAsync(searcher.Client, $"{red} {lamp}"));
        Assert.Equal(new[] { inName, inProperties }, await BestAsync(searcher.Client, $"{lamp} {red}"));
    }

    /// <summary>
    /// The one route left (spec §6.2), recorded as it stands: a word that PostgreSQL cuts in two,
    /// repeated 120 times in the properties, comes before one match in a name. If this test fails,
    /// the route has changed, and the record of the named limit must be looked at again.
    /// </summary>
    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_19_TheOneRouteLeft_AWordCutInTwo_120TimesInTheProperties_ComesBeforeOnceInAName()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        // "12e45" is read as a number; the rest, letters of this test's own, is the second half.
        var word = "12e45abc" + string.Concat(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(6).Select(c => (char)('q' + (c - 'a'))));

        // The repeats are made first, so that newest first would give the reverse.
        var inProperties = await CreateAsync(owner.Client, new[] { new { name = "Item", description = "Brass", properties = PropertiesHolding(word, 120) } });
        var inName = await CreateAsync(owner.Client, new[] { new { name = $"Item {word}", description = "Brass" } });

        Assert.Equal(new[] { inName, inProperties }, Ids(await OkAsync(searcher.Client, Url(word, "&limit=100"))));
        Assert.Equal(new[] { inProperties, inName }, await BestAsync(searcher.Client, word));
    }

    // ---- T11-20 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_20_TheRank_IsAWholeNumber_TheSameInRepeatedCalls_AndTiesComeNewestFirstThenByID()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
            ids.Add(await CreateAsync(owner.Client, new[] { new { name = $"Chair {word}", description = "Oak" } }));
        var low = await CreateAsync(owner.Client, new[] { new { name = "Chair", description = $"Oak {word}" } });

        // Two of the four share a creation time, set in the database.
        var tie = DateTimeOffset.UtcNow.AddMinutes(1);
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == ids[1] || a.Id == ids[2])
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, tie)));

        var first = await PlacesAsync(searcher.Sub, [word], ListingSearchLastWord.Start);
        var again = await PlacesAsync(searcher.Sub, [word], ListingSearchLastWord.Start);
        Assert.Equal(first, again);
        Assert.Equal(5, first.Count);
        Assert.All(first, p => Assert.True(p.Rank > 0));
        Assert.Equal(low, first[^1].Id);
        Assert.Single(first.Select(p => p.Rank).Take(4).Distinct());

        // The four of one rank: newest first, then the larger ID first, as PostgreSQL orders IDs.
        var tied = new[] { ids[1], ids[2] }.OrderByDescending(id => id.ToString("D"), StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { tied[0], tied[1], ids[3], ids[0] }, first.Take(4).Select(p => p.Id));

        // The rank travels in the cursor as the whole number it is.
        var page = await OkAsync(searcher.Client, Url(word, "&sort=best&limit=1"));
        Assert.Equal($"1:b:{first[0].Rank}:{first[0].CreatedAt.UtcTicks}:{first[0].Id:N}", Decode(Next(page)!));
    }

    // ---- T11-26 and T11-27, their PostgreSQL clauses ------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_26_AWalkUnderBestMatch_CrossesFromOneRankToTheNext_InsideAPageAndAtAPagesEdge()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();

        // Three ranks: 10 in the name, 7 in the description, 8 in a property. With pages of 10
        // the first edge falls between two ranks, the second page crosses one inside it, and the
        // second edge falls inside a rank. They are made in turn, so that creation time does not
        // follow rank.
        var sizes = new[] { 10, 7, 8 };
        var byRank = new List<List<Guid>> { new(), new(), new() };
        while (byRank.Sum(g => g.Count) < 25)
        {
            foreach (var group in Enumerable.Range(0, 3).Where(g => byRank[g].Count < sizes[g]))
            {
                byRank[group].Add(group switch
                {
                    0 => await CreateAsync(owner.Client, new[] { new { name = $"Item {word}", description = "Oak" } }),
                    1 => await CreateAsync(owner.Client, new[] { new { name = "Item", description = $"Oak {word}" } }),
                    _ => await CreateAsync(owner.Client, new[] { new { name = "Item", description = "Oak", properties = PropertiesHolding(word, 1) } }),
                });
            }
        }

        Assert.Equal(sizes, byRank.Select(g => g.Count));
        var expected = byRank.SelectMany(g => Enumerable.Reverse(g)).ToList();

        var pages = await WalkAsync(searcher.Client, Url(word, "&sort=best"), limit: 10);
        Assert.Equal(new[] { 10, 10, 5 }, pages.Select(p => p.Count));
        Assert.Equal(expected, pages.SelectMany(p => p));
        Assert.Equal(byRank[0].Order(), pages[0].Order());

        // Pages of other sizes give the same walk.
        foreach (var limit in new[] { 1, 3, 7 })
            Assert.Equal(expected, (await WalkAsync(searcher.Client, Url(word, "&sort=best"), limit)).SelectMany(p => p));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_27_UnderBestMatch_ListingsOfOneRankAndOneCreationTime_AreWalkedOneAPage_EachExactlyOnce()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = ShortWord();

        var inName = new List<Guid>();
        var inDescription = new List<Guid>();
        var inProperty = new List<Guid>();
        for (var i = 0; i < 2; i++)
            inName.Add(await CreateAsync(owner.Client, new[] { new { name = $"Item {word}", description = "Oak" } }));
        for (var i = 0; i < 4; i++)
            inDescription.Add(await CreateAsync(owner.Client, new[] { new { name = "Item", description = $"Oak {word}" } }));
        for (var i = 0; i < 2; i++)
            inProperty.Add(await CreateAsync(owner.Client, new[] { new { name = "Item", description = "Oak", properties = PropertiesHolding(word, 1) } }));

        // Two of the description's four share a creation time, between the other two.
        var shared = await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == inDescription[0]).Select(a => a.CreatedAt).SingleAsync());
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == inDescription[1] || a.Id == inDescription[2])
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, shared.AddMilliseconds(1))));

        var tied = new[] { inDescription[1], inDescription[2] }.OrderByDescending(id => id.ToString("D"), StringComparer.Ordinal);
        var expected = Enumerable.Reverse(inName)
            .Concat([inDescription[3]]).Concat(tied).Concat([inDescription[0]])
            .Concat(Enumerable.Reverse(inProperty))
            .ToList();

        var walked = (await WalkAsync(searcher.Client, Url(word, "&sort=best"), limit: 1)).SelectMany(p => p).ToList();
        Assert.Equal(expected, walked);
        Assert.Equal(expected, await BestAsync(searcher.Client, word));
    }
}
