using System.Net;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §5: the cut and the every-word rule (T11-10), symbols and operators as separators
/// (T11-11), the SQLite path pinned (T11-18), a word typed twice and the word limit (T11-51,
/// its part on both databases), and on SQLite every rank 0 (T11-20, its SQLite part). The
/// tests on both databases search by whole words that are not ignored words and have no
/// accented letter, so that they mean the same on both (spec §5.8). Runs on SQLite, and in
/// the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchWordsTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    private const string SqliteOnly = "Pins the SQLite path; DB_HOST is set, so the test host is on PostgreSQL.";

    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchWordsTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T11_10_EveryWord_InAnyOrder_InAnyOfTheFiveFields_FindsTheListing_AndAWordItLacks_FindsNothing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var (name, description, propertyName, propertyValue, intent) = (Word(), Word(), Word(), Word(), Word());
        var id = await CreateIdAsync(owner.Client, System.Text.Json.JsonSerializer.Serialize(new
        {
            entities = new[]
            {
                new
                {
                    name = $"Old {name}",
                    description = $"With {description}",
                    properties = new[] { new { name = propertyName, type = "string", value = propertyValue } }
                }
            },
            intent
        }));

        foreach (var one in new[] { name, description, propertyName, propertyValue, intent })
        {
            Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url(one))));
            Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url(one.ToUpperInvariant()))));
        }

        Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url($"{name} {description} {propertyName} {propertyValue} {intent}"))));
        Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url($"{intent} {propertyValue} {propertyName} {description} {name}"))));
        Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url($"{propertyValue.ToUpperInvariant()} {name}"))));
        Assert.Empty(Ids(await OkAsync(searcher.Client, Url($"{name} {description} {propertyName} {propertyValue} {intent} {Word()}"))));
    }

    /// <summary>The symbols and operators of T11-11, as typed.</summary>
    public static readonly string[] Symbols =
    [
        "&", "|", "!", ":*", ":", "*", "'", "\"", "(", ")", "<", ">", "<->", "\\", "%", "_", ";", "--", "/*", "@", ".", "-",
        "\t", "\n", "\u0000", "\u0001", "\u007F", "\u0085"
    ];

    [Fact]
    public async Task T11_11_EachSymbolAndOperator_AloneBetweenTwoWordsAndAttached_IsASeparator_AndNothingElse()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var red = Word();
        var lamp = Word();
        var jazz = Word();
        var both = await CreateListingAsync(owner.Client, $"{red} {lamp}");
        var onlyRed = await CreateListingAsync(owner.Client, $"{red} chair");
        var logged = _factory.LogCollector.Lines.Count;

        foreach (var symbol in Symbols)
        {
            // Alone: no word, so no search and no result; % and _ do not match everything. A
            // white-space character alone is a blank q, refused as today.
            if (string.IsNullOrWhiteSpace(symbol))
                await AssertRefusedAsync(searcher.Client, Url(symbol), ListingSearch.QRequiredMessage);
            else
                Assert.Empty(Ids(await OkAsync(searcher.Client, Url(symbol))));

            // Between two words: both words must be in the listing, so | is not "or".
            Assert.Equal(new[] { both }, Ids(await OkAsync(searcher.Client, Url($"{red}{symbol}{lamp}"))));
            Assert.Equal(new[] { both }, Ids(await OkAsync(searcher.Client, Url($"{red} {symbol} {lamp}"))));
            Assert.Empty(Ids(await OkAsync(searcher.Client, Url($"{red}{symbol}{jazz}"))));

            // Attached to a word: the word alone; ! is not "not".
            Assert.Equal(new[] { onlyRed, both }, Ids(await OkAsync(searcher.Client, Url($"{symbol}{red}"))));
            Assert.Equal(new[] { onlyRed, both }, Ids(await OkAsync(searcher.Client, Url($"{red}{symbol}"))));
        }

        // red and lamp with U+0000 between them find what "red lamp" finds.
        Assert.Equal(
            Ids(await OkAsync(searcher.Client, Url($"{red} {lamp}"))),
            Ids(await OkAsync(searcher.Client, Url($"{red}\u0000{lamp}"))));

        Assert.Empty(ErrorLines(_factory.LogCollector.Lines.Skip(logged)));
    }

    [SqliteOnlyFact(SqliteOnly)]
    public async Task T11_18_TheSqlitePath_MatchesFragments_HasNoWordRules_AndDoesNotFoldTheListing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");

        // Each listing holds a tag of its own, searched with the words, so that only it can match.
        // The tag is made of letters that none of the searched words holds, so that no word can
        // be found in it as a fragment.
        async Task<(string Tag, Guid Id)> ListingAsync(string text)
        {
            var tag = "z" + string.Concat(Enumerable.Range(0, 15).Select(_ => "gjqvxz"[Random.Shared.Next(6)]));
            return (tag, await CreateListingAsync(owner.Client, text, description: tag));
        }

        async Task<bool> FindsAsync((string Tag, Guid Id) listing, string q)
            => Ids(await OkAsync(searcher.Client, Url($"{listing.Tag} {q}"))).Contains(listing.Id);

        // Every "SQLite:" note of spec §5.9.
        var headphones = await ListingAsync("Headphones with 3.5mm jack");
        Assert.True(await FindsAsync(headphones, "3.5"));
        var lamp = await ListingAsync("A well-known mid-century lamp");
        Assert.False(await FindsAsync(lamp, "centuries"));
        Assert.False(await FindsAsync(lamp, "lamps"));
        Assert.True(await FindsAsync(lamp, "la"));
        Assert.True(await FindsAsync(lamp, "amp"));
        Assert.True(await FindsAsync(lamp, "lam mid"));
        Assert.False(await FindsAsync(lamp, "the lamp"));
        Assert.False(await FindsAsync(lamp, "of"));
        var wool = await ListingAsync("100% wool, hand_made");
        Assert.True(await FindsAsync(wool, "w%l"));
        var records = await ListingAsync("Rock & roll records");
        Assert.True(await FindsAsync(records, "ro:*"));
        var trash = await ListingAsync("Trash can");
        Assert.True(await FindsAsync(trash, "can"));
        var cafe = await ListingAsync("Café table");
        Assert.False(await FindsAsync(cafe, "café"));
        Assert.False(await FindsAsync(cafe, "cafe"));
        var pokemon = await ListingAsync("Pokémon cards");
        Assert.False(await FindsAsync(pokemon, "pokemon"));
        Assert.False(await FindsAsync(pokemon, "pokémon"));
        var smorrebrod = await ListingAsync("Smørrebrød plate");
        Assert.False(await FindsAsync(smorrebrod, "smorrebrod"));

        // "the" is searched, as a run of characters.
        var theatre = await ListingAsync("Theatre seats");
        Assert.True(await FindsAsync(theatre, "the"));

        // The cut is the same as on PostgreSQL: a hyphen and an apostrophe are separators.
        var brien = await ListingAsync("O'Brien's (old) clock");
        Assert.True(await FindsAsync(brien, "o'brien"));
        Assert.True(await FindsAsync(lamp, "well-known"));
    }

    [Fact]
    public async Task T11_51_AWordTypedTwice_FindsWhatItFindsOnce_AndCountsTwiceTowardTheLimit()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var lamp = Word();
        var ids = new[] { await CreateListingAsync(owner.Client, $"{lamp} one"), await CreateListingAsync(owner.Client, $"{lamp} two") };

        var once = Ids(await OkAsync(searcher.Client, Url(lamp)));
        Assert.Equal(Enumerable.Reverse(ids), once);
        Assert.Equal(once, Ids(await OkAsync(searcher.Client, Url($"{lamp} {lamp}"))));

        // Ten words of which two are the same are accepted; eleven are refused.
        var nine = string.Join(' ', Enumerable.Range(0, 8).Select(i => $"x{i}")) + $" {lamp}";
        await OkAsync(searcher.Client, Url($"{nine} {lamp}"));
        await AssertRefusedAsync(searcher.Client, Url($"{nine} {lamp} {lamp}"), ListingSearch.QTooManyWordsMessage);
    }

    [PostgresOnlyFact("Counts the words PostgreSQL ignores; DB_HOST is not set.")]
    public async Task T11_51_OnPostgreSQL_IgnoredWords_CountTowardTheLimit_AndFindWhatTheOtherWordFinds()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var lamp = Word();
        var ids = new[] { await CreateListingAsync(owner.Client, $"{lamp} one"), await CreateListingAsync(owner.Client, $"{lamp} two") };
        var once = Ids(await OkAsync(searcher.Client, Url(lamp)));
        Assert.Equal(Enumerable.Reverse(ids), once);

        // Ten words of which nine are ignored words: accepted, and they find what the tenth finds.
        const string nine = "the of a an and or but is it";
        Assert.Equal(once, Ids(await OkAsync(searcher.Client, Url($"{nine} {lamp}"))));
        Assert.Equal(once, Ids(await OkAsync(searcher.Client, Url($"{lamp} {nine}"))));

        // Eleven words of which ten are ignored: refused with row 5, before the database is asked.
        _factory.CommandCounter.Reset();
        await AssertRefusedAsync(searcher.Client, Url($"{nine} to {lamp}"), ListingSearch.QTooManyWordsMessage);
        Assert.DoesNotContain(_factory.CommandCounter.Statements, SlowSearchStatements.IsIgnoredWords);
    }

    [SqliteOnlyFact(SqliteOnly)]
    public async Task T11_20_OnSqlite_EveryRankIs0_AndBestMatchGivesTheNewestFirstOrder()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var lamp = Word();
        var ids = await SeedAsync(_factory, owner.Sub, lamp, 5);
        // One that holds the word three times, in its name, its description and a property.
        var repeated = await CreateListingAsync(owner.Client, $"{lamp} {lamp}", description: lamp, property: ("kind", lamp));
        var newestFirst = new[] { repeated }.Concat(Enumerable.Reverse(ids)).ToList();

        Assert.Equal(newestFirst, Ids(await OkAsync(searcher.Client, Url(lamp, "&sort=best"))));
        Assert.Equal(newestFirst, (await WalkAsync(searcher.Client, Url(lamp, "&sort=best"), limit: 2)).SelectMany(p => p));

        var places = await ReadAsync(_factory, db => new ArtifactRepository(db).FindSearchPageAsync(
            new ListingSearchPageQuery(searcher.Sub, [lamp], ListingSearchOrder.Best, After: null, Take: 10)));
        Assert.Equal(newestFirst, places.Select(p => p.Id));
        Assert.All(places, p => Assert.Equal(0, p.Rank));

        // A best-match cursor holds the rank 0.
        var page = await OkAsync(searcher.Client, Url(lamp, "&sort=best&limit=1"));
        Assert.StartsWith("1:b:0:", Decode(Next(page)!), StringComparison.Ordinal);
    }
}
