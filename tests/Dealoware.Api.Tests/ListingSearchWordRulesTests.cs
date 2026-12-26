using System.Collections.Concurrent;
using System.Data.Common;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// The word-rules host: a database of its own on PostgreSQL, and every statement's text with
/// its parameters' values kept, so that a test can compare what two searches sent.
/// </summary>
public sealed class ListingSearchWordRulesFactory : IsolatedWebApplicationFactory
{
    public ListingSearchStatementCapture Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_word_rules";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Sent];
}

/// <summary>Keeps each statement read sent: its text, and its parameters' names and values.</summary>
public sealed class ListingSearchStatementCapture : DbCommandInterceptor
{
    private readonly ConcurrentQueue<(string Sql, string Parameters)> _sent = new();

    public IReadOnlyList<(string Sql, string Parameters)> Sent => _sent.ToArray();

    public void Clear() => _sent.Clear();

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        var parameters = string.Join(
            "; ",
            command.Parameters.Cast<DbParameter>().Select(p => p.ParameterName + "=" + (p.Value is string[] a ? string.Join(",", a) : Convert.ToString(p.Value))));
        _sent.Enqueue((command.CommandText, parameters));
        return ValueTask.FromResult(result);
    }

    /// <summary>Statement 1 of T11 spec §9.5: the one that asks which words are ignored.</summary>
    public static bool IsStatement1(string sql) => sql.Contains("unnest(@words::text[])", StringComparison.Ordinal);

    /// <summary>The search's own statements, in order: statement 1, the find, and the page's loads.</summary>
    public IReadOnlyList<(string Sql, string Parameters)> Search()
        => Sent.Where(s => IsStatement1(s.Sql) || s.Sql.Contains("\"Artifacts\"", StringComparison.Ordinal)).ToList();
}

/// <summary>
/// T11 spec §5.3 to §5.6 and §5.9, on PostgreSQL, where words match by the listing's word list:
/// word endings (T11-13), ignored words (T11-14), the last word (T11-15), the worked examples
/// (T11-16) and the listing as a whole, on the one row (T11-17). The searches use fixed English
/// words, so each test asks only whether its own listings are on the first page, which holds the
/// newest matches; the database is the class's own. Runs in the PostgreSQL CI job, which runs
/// this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchWordRulesTests : IClassFixture<ListingSearchWordRulesFactory>
{
    private const string PostgresOnly = "Matches words by PostgreSQL's word list and English rules; DB_HOST is not set.";

    private readonly ListingSearchWordRulesFactory _factory;

    public ListingSearchWordRulesTests(ListingSearchWordRulesFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The first page of a search, of the most listings a page holds.</summary>
    private static async Task<List<Guid>> FindAsync(HttpClient searcher, string q)
        => Ids(await OkAsync(searcher, Url(q, "&limit=100")));

    private static async Task AssertFindsAsync(HttpClient searcher, string q, Guid listing, bool found)
    {
        var ids = await FindAsync(searcher, q);
        Assert.True(ids.Contains(listing) == found, $"\"{q}\" {(found ? "does not find" : "finds")} the listing");
    }

    // ---- T11-13 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_13_WordEndingsAreIgnored_AndAFragmentDoesNotMatch()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var lamp = await CreateListingAsync(owner.Client, "Red lamp");
        var lamps = await CreateListingAsync(owner.Client, "Desk lamps");
        var run = await CreateListingAsync(owner.Client, "Morning run");

        // As the last word, and as a word before it, which is matched whole.
        await AssertFindsAsync(searcher.Client, "lamps", lamp, true);
        await AssertFindsAsync(searcher.Client, "lamps red", lamp, true);
        await AssertFindsAsync(searcher.Client, "lamp", lamps, true);
        await AssertFindsAsync(searcher.Client, "lamp desk", lamps, true);
        await AssertFindsAsync(searcher.Client, "running", run, true);
        await AssertFindsAsync(searcher.Client, "running morning", run, true);

        await AssertFindsAsync(searcher.Client, "amp", lamp, false);
        await AssertFindsAsync(searcher.Client, "amps", lamps, false);
    }

    // ---- T11-14 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_14_AnIgnoredWord_IsLeftOut_AndTheStatementSentIsTheOneSentWithoutIt()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var lamp = await CreateListingAsync(owner.Client, "Brass lamp");
        var lampshade = await CreateListingAsync(owner.Client, "Silk lampshade");

        async Task<(List<Guid> Ids, (string Sql, string Parameters) Find)> SearchAsync(string q)
        {
            _factory.Sent.Clear();
            var ids = await FindAsync(searcher.Client, q);
            var search = _factory.Sent.Search();
            Assert.True(ListingSearchStatementCapture.IsStatement1(search[0].Sql), $"\"{q}\": statement 1 comes first");
            return (ids, Assert.Single(search, s => SlowSearchStatements.IsFind(s.Sql)));
        }

        var plain = await SearchAsync("lamp");
        var withThe = await SearchAsync("the lamp");
        Assert.Contains(lamp, plain.Ids);
        Assert.Contains(lampshade, plain.Ids);
        Assert.Equal(plain.Ids, withThe.Ids);
        Assert.Equal(plain.Find, withThe.Find);

        // "lamp the": the last word is ignored, so "lamp" gets no start and must be whole.
        var lampThe = await SearchAsync("lamp the");
        Assert.Contains(lamp, lampThe.Ids);
        Assert.DoesNotContain(lampshade, lampThe.Ids);
        Assert.Equal((await SearchAsync("lamp lamp the")).Find, lampThe.Find);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_14_OnlyIgnoredWords_ShortLast_Return200WithNoResults_AndNoStatementFollowsStatement1()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        await CreateListingAsync(owner.Client, "Of a theatre: the seats");

        foreach (var q in new[] { "of", "of a", "the of", "Of A", "it's" })
        {
            _factory.Sent.Clear();
            var page = await OkAsync(searcher.Client, Url(q));
            Assert.Empty(Ids(page));
            Assert.Null(Next(page));
            var search = _factory.Sent.Search();
            var only = Assert.Single(search);
            Assert.True(ListingSearchStatementCapture.IsStatement1(only.Sql), $"\"{q}\" sent: {only.Sql}");
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_14_NoSearchIsEverSentWithoutATextCondition()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        await CreateListingAsync(owner.Client, "The red canoe");
        _factory.Sent.Clear();

        foreach (var q in new[]
                 {
                     "the", "of", "can", "the can", "red the", "red", "re", "a b c", "lamp lamp", "x", "12e45abc", "it's the",
                     "the lamp of", "%", "rock' OR 1=1 --", "s", "ab cd", "lam", "no not can", "theatre",
                 })
        {
            foreach (var sort in new[] { "newest", "best" })
                await OkAsync(searcher.Client, Url(q, "&sort=" + sort));
        }

        var finds = _factory.Sent.Sent.Where(s => SlowSearchStatements.IsFind(s.Sql)).ToList();
        Assert.NotEmpty(finds);
        foreach (var (sql, _) in finds)
        {
            // Every find holds at least one condition on the word list, after who is shown.
            var where = sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..];
            Assert.Contains($"a.\"{ListingSearchRules.WordListColumn}\" @@ ", where, StringComparison.Ordinal);
        }
    }

    // ---- T11-15 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_15_TheLastWord_IsAStartFrom3Characters_TheOthersAreWhole_AndTheKnownGapIsAsItStands()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var redLamp = await CreateListingAsync(owner.Client, "red lamp");
        var tv = await CreateListingAsync(owner.Client, "TV stand");
        var shoes = await CreateListingAsync(owner.Client, "Running shoes");

        await AssertFindsAsync(searcher.Client, "lam", redLamp, true);
        await AssertFindsAsync(searcher.Client, "la", redLamp, false);
        await AssertFindsAsync(searcher.Client, "tv", tv, true);
        await AssertFindsAsync(searcher.Client, "lam red", redLamp, false);
        await AssertFindsAsync(searcher.Client, "red lam", redLamp, true);

        // The known gap of spec §5.5, its four rows pinned as they stand.
        await AssertFindsAsync(searcher.Client, "run", shoes, true);
        await AssertFindsAsync(searcher.Client, "runn", shoes, false);
        await AssertFindsAsync(searcher.Client, "runnin", shoes, false);
        await AssertFindsAsync(searcher.Client, "running", shoes, true);
    }

    /// <summary>
    /// A word typed twice asks nothing more than the word typed once (spec §5.1, rule 6), through
    /// the real route: "lam lam" finds what "lam" finds, so the earlier copy is not made a whole
    /// word beside the last word's start.
    /// </summary>
    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_51_TheLastWordTypedTwice_IsStillAStart_LamLamFindsLamp()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var lamp = await CreateListingAsync(owner.Client, "lamp");

        await AssertFindsAsync(searcher.Client, "lam lam", lamp, true);
        Assert.Equal(await FindAsync(searcher.Client, "lam"), await FindAsync(searcher.Client, "lam lam"));
        await AssertFindsAsync(searcher.Client, "lamp lam lam", lamp, true);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_15_AnIgnoredLastWord_IsAStartWhenAlone_AndLeftOutBesideAnother()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var canoe = await CreateListingAsync(owner.Client, "Red canoe");
        var candle = await CreateListingAsync(owner.Client, "Candle holder");
        var trashCan = await CreateListingAsync(owner.Client, "Trash can");
        var theatre = await CreateListingAsync(owner.Client, "Theatre seats");
        var redChair = await CreateListingAsync(owner.Client, "Red chair");
        var lamp = await CreateListingAsync(owner.Client, "Desk lamp");

        var can = await FindAsync(searcher.Client, "can");
        Assert.Contains(canoe, can);
        Assert.Contains(candle, can);
        Assert.DoesNotContain(trashCan, can);

        await AssertFindsAsync(searcher.Client, "the", theatre, true);
        await AssertFindsAsync(searcher.Client, "of the", theatre, true);

        Assert.Equal(await FindAsync(searcher.Client, "trash"), await FindAsync(searcher.Client, "trash can"));
        await AssertFindsAsync(searcher.Client, "trash can", trashCan, true);

        // "can" is ignored beside "red": a listing with "red" and no word that starts with "can".
        await AssertFindsAsync(searcher.Client, "red can", redChair, true);
        await AssertFindsAsync(searcher.Client, "red can", canoe, true);

        // "the" is ignored and "lam" is not the word typed last, so it must be whole.
        await AssertFindsAsync(searcher.Client, "lam the", lamp, false);
        await AssertFindsAsync(searcher.Client, "lamp the", lamp, true);
    }

    // ---- T11-16 -------------------------------------------------------------------------------

    /// <summary>The worked examples of spec §5.9: each listing, and each search with what it finds.</summary>
    public static readonly (string Listing, (string Q, bool Found)[] Searches)[] WorkedExamples =
    [
        ("Headphones with 3.5mm jack", [("3.5mm", true), ("jack 3.5mm", true), ("3.5", false)]),
        ("A well-known mid-century lamp",
        [
            ("well-known", true), ("mid-cent", true), ("centuries", true), ("lamps", true), ("lam", true), ("la", false),
            ("amp", false), ("lam mid", false), ("LAMP", true), ("the", false), ("the lamp", true), ("lam the", false),
            ("lamp red", false),
        ]),
        ("Mail bob@example.com", [("bob@example.com", true)]),
        ("100% wool, hand_made", [("100%", true), ("w%l", false), ("hand_made", true)]),
        ("Rock & roll records",
        [
            ("rock & roll", true), ("rock | jazz", false), ("!rock", true), ("roc:*", true), ("ro:*", false), ("'rock'", true),
            ("(rock)", true), ("rock <-> roll", true), ("rock' OR 1=1 --", false),
        ]),
        ("O'Brien's (old) clock", [("o'brien", true), ("brien's", true)]),
        ("Theatre seats", [("the", true)]),
        ("Red canoe", [("can", true), ("red can", true)]),
        ("Trash can", [("can", false), ("trash can", true)]),
        ("Café table", [("café", true), ("cafe", true)]),
        ("Pokémon cards", [("pokemon", true)]),
        ("Pokémon cards", [("pokemon", true)]),
        ("Smørrebrød plate", [("smorrebrod", true)]),
        ("Straße sign", [("straße", true), ("strasse", false)]),
        ("Sea kayak3f2a9c1e5d7b", [("kayak3f2a9c1e5d7b", true)]),
        ("Item 12e45abcdef0", [("12E45ABC", true)]),
    ];

    /// <summary>The searches of spec §5.9 that have no word, or only a short ignored one: no results, and no search is run.</summary>
    public static readonly string[] NoResults = ["of", "%", "_"];

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_16_EveryLineOfTheWorkedExamples_HoldsOnPostgreSQL16()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var version = await ReadAsync(_factory, db => db.Database.SqlQueryRaw<string>("SELECT version() AS \"Value\"").SingleAsync());
        Assert.StartsWith("PostgreSQL 16.", version, StringComparison.Ordinal);

        // T61 (task document 6): one worked example is an email address, so the listings are stored
        // with the listings' contact check switched off, as those stored before T61 are.
        var listings = new List<(string Listing, Guid Id)>();
        await FieldCheckTestSupport.SetAsync(_factory, FieldCheckSetting.ListingContactCheckKey, FieldCheckSetting.Off);
        foreach (var (listing, _) in WorkedExamples)
            listings.Add((listing, await CreateListingAsync(owner.Client, listing)));
        await FieldCheckTestSupport.ResetAsync(_factory);

        var wrong = new List<string>();
        for (var i = 0; i < WorkedExamples.Length; i++)
        {
            foreach (var (q, found) in WorkedExamples[i].Searches)
            {
                if ((await FindAsync(searcher.Client, q)).Contains(listings[i].Id) != found)
                    wrong.Add($"\"{q}\" on \"{listings[i].Listing}\": expected {(found ? "found" : "not found")}");
            }
        }

        foreach (var q in NoResults)
        {
            _factory.Sent.Clear();
            if ((await FindAsync(searcher.Client, q)).Count != 0)
                wrong.Add($"\"{q}\": expected no results");
            if (_factory.Sent.Search().Any(s => SlowSearchStatements.IsFind(s.Sql)))
                wrong.Add($"\"{q}\": a search was sent");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    // ---- T11-17 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_17_TheListingAsAWhole_OnTheOneRow_AndOnlyActiveListings()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var (inName, inValue) = (Word(), Word());
        var one = await CreateListingAsync(owner.Client, $"Old {inName}", property: ("finish", inValue));
        Assert.Equal(new[] { one }, await FindAsync(searcher.Client, $"{inName} {inValue}"));
        Assert.Equal(new[] { one }, await FindAsync(searcher.Client, $"{inValue} {inName}"));

        var (first, second) = (Word(), Word());
        var two = await CreateIdAsync(owner.Client, System.Text.Json.JsonSerializer.Serialize(new
        {
            entities = new[] { new { name = $"Chair {first}", description = "Oak" }, new { name = "Table", description = $"With {second}" } },
            intent = "sell"
        }));
        Assert.Equal(new[] { two }, await FindAsync(searcher.Client, $"{first} {second}"));

        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Held, ListingStatus.Reserved, ListingStatus.Completed, ListingStatus.Removed })
        {
            var word = Word();
            var id = await CreateListingAsync(owner.Client, $"Lamp {word}");
            Assert.Equal(new[] { id }, await FindAsync(searcher.Client, word));
            if (status == ListingStatus.Removed)
                await SetRemovedAsync(_factory, id);
            else
                await SetStatusAsync(_factory, id, status);
            Assert.Empty(await FindAsync(searcher.Client, word));
            Assert.Empty(Ids(await OkAsync(searcher.Client, Url(word, "&sort=best"))));
        }
    }

    // ---- The words sent (spec §5.5, §5.6) -----------------------------------------------------

    [Fact]
    public void T11_15_TheWordsSent_FollowTheRulesOfTheLastWord_AndOfIgnoredWords()
    {
        // The words sent and how the last is matched, as one text: "red lam:Start".
        static string? Sent(string[] words, params bool[] ignored)
            => ListingSearch.WordsToSend(words, ignored) is { } s ? string.Join(' ', s.Words) + ":" + s.LastWord : null;

        Assert.Equal("lamp:Start", Sent(["lamp"], false));
        Assert.Equal("lamp:Start", Sent(["the", "lamp"], true, false));
        Assert.Equal("lamp:Whole", Sent(["lamp", "the"], false, true));
        Assert.Equal("red lam:Start", Sent(["red", "lam"], false, false));
        Assert.Equal("red tv:Whole", Sent(["red", "tv"], false, false));
        Assert.Equal("the:StartAsTyped", Sent(["of", "the"], true, true));
        Assert.Equal("can:StartAsTyped", Sent(["can"], true));
        Assert.Null(Sent(["of"], true));
        Assert.Null(Sent(["the", "of"], true, true));

        // A word typed twice asks nothing more than once.
        Assert.Equal("lamp:Start", Sent(["lamp", "lamp"], false, false));
        Assert.Equal("red lamp:Start", Sent(["lamp", "red", "lamp"], false, false, false));
        Assert.Equal("red tv:Whole", Sent(["red", "red", "tv"], false, false, false));

        // On SQLite no word is ignored: every word is sent, the last as a start (which SQLite does not read).
        Assert.Equal("the of:Whole", Sent(["the", "of"], false, false));
    }
}
