using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Dealoware.Application.Search;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §3: the search call. Its answer and old-style calls (T11-01), sign-in first
/// (T11-02), the refusals of rows 3 to 5, 7, 21 and 22 (T11-03), how the parameters are read
/// (T11-04, but its state clause, which is T11d's), a search text with no word (T11-05) and the
/// bounds (T11-12). Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its
/// name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchCallTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    private static readonly string[] AnswerFields = ["query", "results", "totalCount", "nextCursor"];

    private static readonly string[] ResultFields = ["id", "entities", "intent", "values", "locations", "timePeriods", "createdAt", "cover", "photoCount"];

    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchCallTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T11-01 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_01_AnOldStyleCall_Gets200_WithItsFieldsAndNextCursor_NewestFirst_AndLimitAsBuilt()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var seeded = await SeedAsync(_factory, owner.Sub, word, 102);
        var newestFirst = Enumerable.Reverse(seeded).ToList();

        // ?q=word: the four fields and no other; each result the seven fields and no other;
        // newest first; at most 50 with no limit; totalCount the number on the page.
        var page = await OkAsync(searcher.Client, Url(word));
        Assert.Equal(AnswerFields, page.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(word, page.GetProperty("query").GetString());
        var results = page.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(50, results.Count);
        Assert.Equal(50, page.GetProperty("totalCount").GetInt32());
        Assert.All(results, r => Assert.Equal(ResultFields, r.EnumerateObject().Select(p => p.Name).ToArray()));
        Assert.Equal(newestFirst.Take(50), Ids(page));
        var times = results.Select(r => r.GetProperty("createdAt").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times);
        Assert.NotNull(Next(page));

        // ?q=word&limit=2.
        page = await OkAsync(searcher.Client, Url(word, "&limit=2"));
        Assert.Equal(AnswerFields, page.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(newestFirst.Take(2), Ids(page));
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());

        // Out of bounds, moved to the nearest bound, as built.
        Assert.Single(Ids(await OkAsync(searcher.Client, Url(word, "&limit=0"))));
        Assert.Single(Ids(await OkAsync(searcher.Client, Url(word, "&limit=-5"))));
        page = await OkAsync(searcher.Client, Url(word, "&limit=1000"));
        Assert.Equal(newestFirst.Take(100), Ids(page));
        Assert.Equal(100, page.GetProperty("totalCount").GetInt32());

        // The last page: nextCursor present and null.
        var few = Word();
        await SeedAsync(_factory, owner.Sub, few, 2);
        page = await OkAsync(searcher.Client, Url(few));
        Assert.Equal(2, Ids(page).Count);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    // ---- T11-02 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_02_NoSignInABadTokenAndABadKey_Get401WithNoBody_AlsoWithABadParameter_AndAKeyAndATokenWork()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var id = await CreateListingAsync(owner.Client, word);

        var anonymous = _factory.CreateClient();
        var badToken = _factory.CreateClient();
        badToken.DefaultRequestHeaders.Add("Authorization", "Bearer invalid.jwt.token");
        var badKey = _factory.CreateClient();
        badKey.DefaultRequestHeaders.Add("Authorization", "ApiKey dlw_invalid_notarealapikey");

        foreach (var client in new[] { anonymous, badToken, badKey })
        {
            foreach (var url in new[] { Url(word), "/search/artifacts", "/search/artifacts?q=", Url(word, "&sort=oldest"), Url(word, "&cursor=!!!"), Url(new string('a', 201)) })
            {
                using var response = await client.GetAsync(url);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
            }
        }

        Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url(word))));
        var token = await TokenClientAsync(_factory, searcher);
        Assert.Equal(new[] { id }, Ids(await OkAsync(token, Url(word))));
    }

    // ---- T11-03 -------------------------------------------------------------------------------

    public static TheoryData<string, string> Refusals()
    {
        var newest = Encode("1:n:638000000000000000:" + new string('a', 32));
        var best = Encode("1:b:0:638000000000000000:" + new string('a', 32));
        return new TheoryData<string, string>
        {
            // Row 3: q left out or blank.
            { "/search/artifacts", ListingSearch.QRequiredMessage },
            { "/search/artifacts?q=", ListingSearch.QRequiredMessage },
            { "/search/artifacts?q=%20%09%20", ListingSearch.QRequiredMessage },
            { "/search/artifacts?limit=5", ListingSearch.QRequiredMessage },
            // Row 4: over 200 characters after trimming.
            { Url(new string('a', 201)), ListingSearch.QTooLongMessage },
            { Url(" " + new string('a', 199) + " b "), ListingSearch.QTooLongMessage },
            { Url(" " + string.Join(' ', Enumerable.Repeat("ab", 68)) + " "), ListingSearch.QTooLongMessage },
            // Row 5: over 10 words.
            { Url("a b c d e f g h i j k"), ListingSearch.QTooManyWordsMessage },
            { Url("one,two,three;four.five-six_seven/eight%nine!ten&eleven"), ListingSearch.QTooManyWordsMessage },
            // Row 7: the order.
            { Url("lamp", "&sort=oldest"), ListingSearch.SortMessage },
            { Url("lamp", "&sort=new"), ListingSearch.SortMessage },
            { Url("lamp", "&sort=newest,best"), ListingSearch.SortMessage },
            { Url("lamp", "&sort=be%C5%BFt"), ListingSearch.SortMessage },
            // Row 21: a cursor that cannot be read.
            { Url("lamp", "&cursor=!!!"), ListingSearch.CursorMessage },
            { Url("lamp", "&cursor=" + Encode("1:n:5")), ListingSearch.CursorMessage },
            // Row 22: a cursor of the other order.
            { Url("lamp", "&sort=best&cursor=" + newest), ListingSearch.CursorOrderMessage },
            { Url("lamp", "&sort=newest&cursor=" + best), ListingSearch.CursorOrderMessage },
            { Url("lamp", "&cursor=" + best), ListingSearch.CursorOrderMessage },
        };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task T11_03_EachRefusal_HasItsCodeAndExactWording_AndSendsNoStatementOfSearch(string url, string message)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        _factory.CommandCounter.Reset();

        await AssertRefusedAsync(searcher.Client, url, message);

        Assert.NotEmpty(_factory.CommandCounter.Statements); // the sign-in's own reads
        Assert.Empty(SearchStatements(_factory.CommandCounter.Statements));
    }

    [Fact]
    public async Task T11_03_TheSortIsReadWithoutRegardToTheCaseOfTheEnglishLetters()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var id = await CreateListingAsync(owner.Client, word);

        foreach (var sort in new[] { "newest", "NEWEST", "%20Newest%20", "best", "BeSt", "%09best" })
            Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url(word, "&sort=" + sort))));
    }

    // ---- T11-04 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_04_TwoFaults_GetTheEarlierRow_ABlankValueCountsAsLeftOut_ButForQ_AndNamesAreReadWithoutRegardToCase()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var ids = await SeedAsync(_factory, owner.Sub, word, 3);

        // The earlier row of §3.5 is the answer.
        await AssertRefusedAsync(searcher.Client, Url(new string('a', 201), "&sort=oldest"), ListingSearch.QTooLongMessage);
        await AssertRefusedAsync(searcher.Client, Url("a b c d e f g h i j k", "&cursor=!!!"), ListingSearch.QTooManyWordsMessage);
        await AssertRefusedAsync(searcher.Client, Url(word, "&sort=oldest&cursor=!!!"), ListingSearch.SortMessage);
        await AssertRefusedAsync(searcher.Client, "/search/artifacts?q=&sort=oldest", ListingSearch.QRequiredMessage);

        // A blank sort or cursor counts as left out.
        var expected = Enumerable.Reverse(ids).ToList();
        Assert.Equal(expected, Ids(await OkAsync(searcher.Client, Url(word, "&sort=&cursor="))));
        Assert.Equal(expected, Ids(await OkAsync(searcher.Client, Url(word, "&sort=%20&cursor=%20%20"))));

        // Names without regard to case.
        var page = await OkAsync(searcher.Client, "/search/artifacts?Q=" + word + "&LIMIT=2&SORT=newest");
        Assert.Equal(expected.Take(2), Ids(page));
        Assert.Equal(word, page.GetProperty("query").GetString());
    }

    [Fact]
    public async Task T11_04_ARepeatedQ_IsItsValuesJoinedWithCommas_AndOwnerKindAndStatusChangeNothing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var red = Word();
        var lamp = Word();
        var both = await CreateListingAsync(owner.Client, $"{red} {lamp}");
        await CreateListingAsync(owner.Client, red);

        var page = await OkAsync(searcher.Client, $"/search/artifacts?q={red}&q={lamp}");
        Assert.Equal($"{red},{lamp}", page.GetProperty("query").GetString());
        Assert.Equal(new[] { both }, Ids(page));

        // Parameters of any other name are ignored.
        var plain = Ids(await OkAsync(searcher.Client, Url(red)));
        Assert.Equal(2, plain.Count);
        Assert.Equal(plain, Ids(await OkAsync(searcher.Client, Url(red,
            $"&owner={owner.Sub}&ownerParticipantId={owner.Sub}&kind=bundle&status=Paused"))));
    }

    [Fact]
    public async Task T11_04_Limit_IsReadAsBuilt_AndWhatTheFrameworkCannotRead_Is400WithNoBody_EvenWithoutSignIn()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        await SeedAsync(_factory, owner.Sub, word, 7);

        Assert.Equal(5, Ids(await OkAsync(searcher.Client, Url(word, "&limit=%2B5"))).Count);
        Assert.Equal(5, Ids(await OkAsync(searcher.Client, Url(word, "&limit=%205%20"))).Count);
        Assert.Equal(7, Ids(await OkAsync(searcher.Client, Url(word, "&limit=2147483647"))).Count);

        // A test host runs as Development, where the framework throws on a value it cannot bind
        // and the developer page writes a body. Shipped, it answers 400 with no body: the host
        // below binds as the shipped engine does.
        using var shipped = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false)));
        var anonymous = shipped.CreateClient();
        foreach (var limit in new[] { "2147483648", "5.0", "abc", "", "2&limit=2" })
        {
            foreach (var client in new[] { ClientOf(shipped, searcher), anonymous })
            {
                using var response = await client.GetAsync(Url(word, "&limit=" + limit));
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
            }
        }
    }

    // ---- T11-05 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_05_ASearchTextWithNoWord_Gets200WithNoResults_AndSendsNoStatement()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        // A listing that today's % would find: every listing holds the empty run.
        await CreateListingAsync(owner.Client, "100% wool, hand_made! " + Word());

        foreach (var q in new[] { "%", "_", "!!!", "ß", "% _ ! ß" })
        {
            _factory.CommandCounter.Reset();
            var page = await OkAsync(searcher.Client, Url(q));
            Assert.Empty(Ids(page));
            Assert.Equal(0, page.GetProperty("totalCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
            Assert.Equal(q, page.GetProperty("query").GetString());
            Assert.Empty(SearchStatements(_factory.CommandCounter.Statements));
        }
    }

    // ---- T11-12 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_12_TwoHundredCharactersAndTenWords_AreAccepted_AndOneMoreOfEitherIsRefused()
    {
        var searcher = await RegisterAsync(_factory, "searcher");

        await OkAsync(searcher.Client, Url(new string('a', 200)));
        await OkAsync(searcher.Client, Url("  " + new string('a', 200) + "\t "));
        await AssertRefusedAsync(searcher.Client, Url(new string('a', 201)), ListingSearch.QTooLongMessage);

        // Characters are UTF-16 units: 100 characters of two units are 200.
        await OkAsync(searcher.Client, Url(string.Concat(Enumerable.Repeat("😀", 100))));
        await AssertRefusedAsync(searcher.Client, Url(string.Concat(Enumerable.Repeat("😀", 100)) + "a"), ListingSearch.QTooLongMessage);

        await OkAsync(searcher.Client, Url("a b c d e f g h i j"));
        await AssertRefusedAsync(searcher.Client, Url("a b c d e f g h i j k"), ListingSearch.QTooManyWordsMessage);
    }
}
