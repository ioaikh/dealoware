using System.Net;
using Dealoware.Application.Search;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingSearchFilterCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §3.5, rows 2 and 8 to 20: the filters' refusals, each with its exact wording, in the
/// order of the table, with no statement of search sent (T11-03); a repeated state is refused as
/// a state (T11-04's state clause); and the number and time readers, case by case (T11-49).
/// Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchFilterRefusalTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    // The wording of spec §3.5, written out here so that the test pins it.
    private const string Intent256 = "Query parameter 'intent' must be at most 256 characters.";
    private const string Category = "Query parameter 'category' must be one of: goods, vehicles, property, services, rentals, other.";
    private const string State = "Query parameter 'state' must be the two-letter code of a US state or DC.";
    private const string CityNeedsState = "Query parameter 'state' is required when 'city' is given.";
    private const string City100 = "Query parameter 'city' must be at most 100 characters.";
    private const string Zip = "Query parameter 'zip' must be 5 digits.";
    private const string UnitNeeded = "Query parameter 'valueUnit' is required when 'valueMin' or 'valueMax' is given.";
    private const string UnitAlone = "Query parameter 'valueUnit' needs 'valueMin' or 'valueMax'.";
    private const string Unit16 = "Query parameter 'valueUnit' must be at most 16 characters.";
    private const string ValueOrder = "Query parameter 'valueMin' must not be greater than 'valueMax'.";
    private const string TimeOrder = "Query parameter 'timeFrom' must not be later than 'timeTo'.";

    private static string Control(string name) => $"Query parameter '{name}' must not contain control characters.";

    private static string Number(string name)
        => $"Query parameter '{name}' must be a plain number with at most 4 decimal places, smaller than 100,000,000,000,000 in size.";

    private static string Time(string name)
        => $"Query parameter '{name}' must be a date and time with a time zone, such as 2026-12-01T00:00:00Z.";

    private static string Coded(string value) => Uri.EscapeDataString(value);

    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchFilterRefusalTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T11-03, rows 2 and 8 to 20 ------------------------------------------------------------

    public static TheoryData<string, string> Refusals()
    {
        var data = new TheoryData<string, string>
        {
            // Row 2: two at fault, the first in the order intent, city, valueUnit is named.
            { Url("lamp", "&valueUnit=a%01b&city=a%01b&intent=a%01b&state=TX&valueMin=1"), Control("intent") },
            { Url("lamp", "&valueUnit=a%01b&city=a%01b&state=TX&valueMin=1"), Control("city") },
            { Url("lamp", "&valueUnit=a%00b&intent=a%00b&valueMin=1"), Control("intent") },
            // Row 2 comes before every other row: before a q left out, and a city with no state.
            { "/search/artifacts?intent=a%00b", Control("intent") },
            { Url(new string('a', 201), "&city=a%7Fb"), Control("city") },
            { Url("lamp", "&city=a%00b&category=nothing"), Control("city") },
            // Row 8.
            { Url("lamp", "&intent=" + new string('i', 257)), Intent256 },
            { Url("lamp", "&intent=%20" + new string('i', 257) + "%20"), Intent256 },
            { Url("lamp", "&intent=" + string.Concat(Enumerable.Repeat("%F0%9F%98%80", 128)) + "a"), Intent256 },
            // Row 9.
            { Url("lamp", "&category=furniture"), Category },
            { Url("lamp", "&category=good"), Category },
            { Url("lamp", "&category=goods,goods"), Category },
            { Url("lamp", "&category=goods&category=goods"), Category },
            { Url("lamp", "&category=%C4%9Doods"), Category },
            { Url("lamp", "&category=_oods"), Category },
            // Row 10, and a state given twice (T11-04).
            { Url("lamp", "&state=XX"), State },
            { Url("lamp", "&state=PR"), State },
            { Url("lamp", "&state=T"), State },
            { Url("lamp", "&state=TEX"), State },
            { Url("lamp", "&state=%EF%BC%B4%EF%BC%B8"), State },
            { Url("lamp", "&state=T_"), State },
            { Url("lamp", "&state=TX&state=TX"), State },
            { Url("lamp", "&state=TX,TX"), State },
            // Row 11: a state left out or blank.
            { Url("lamp", "&city=Austin"), CityNeedsState },
            { Url("lamp", "&city=Austin&state=%20"), CityNeedsState },
            { Url("lamp", "&zip=78701&city=Austin"), CityNeedsState },
            // Row 12.
            { Url("lamp", "&state=TX&city=" + new string('c', 101)), City100 },
            // Row 13.
            { Url("lamp", "&zip=7870"), Zip },
            { Url("lamp", "&zip=787011"), Zip },
            { Url("lamp", "&zip=7870a"), Zip },
            { Url("lamp", "&zip=78%2001"), Zip },
            { Url("lamp", "&zip=%D9%A7%D9%A8%D9%A7%D9%A0%D9%A1"), Zip },
            { Url("lamp", "&zip=78701&zip=78701"), Zip },
            { Url("lamp", "&zip=-7870"), Zip },
            // Row 14.
            { Url("lamp", "&valueMin=5"), UnitNeeded },
            { Url("lamp", "&valueMax=5"), UnitNeeded },
            { Url("lamp", "&valueMin=abc&valueUnit=%20"), UnitNeeded },
            // Row 15.
            { Url("lamp", "&valueUnit=USD"), UnitAlone },
            { Url("lamp", "&valueUnit=USD&valueMin=&valueMax=%20"), UnitAlone },
            // Row 16.
            { Url("lamp", "&valueUnit=" + new string('U', 17) + "&valueMin=1"), Unit16 },
            // Row 17: the first of the two at fault is named.
            { Url("lamp", "&valueUnit=USD&valueMin=abc"), Number("valueMin") },
            { Url("lamp", "&valueUnit=USD&valueMax=abc"), Number("valueMax") },
            { Url("lamp", "&valueUnit=USD&valueMax=abc&valueMin=abc"), Number("valueMin") },
            { Url("lamp", "&valueUnit=USD&valueMin=5&valueMin=6"), Number("valueMin") },
            // Row 18.
            { Url("lamp", "&valueUnit=USD&valueMin=10&valueMax=9.9999"), ValueOrder },
            { Url("lamp", "&valueUnit=USD&valueMin=-1&valueMax=-2"), ValueOrder },
            // Row 19.
            { Url("lamp", "&timeFrom=abc"), Time("timeFrom") },
            { Url("lamp", "&timeTo=abc"), Time("timeTo") },
            { Url("lamp", "&timeTo=abc&timeFrom=abc"), Time("timeFrom") },
            // Row 20.
            { Url("lamp", "&timeFrom=2026-12-01T00:00:01Z&timeTo=2026-12-01T00:00:00Z"), TimeOrder },
            { Url("lamp", "&timeFrom=2026-12-01T00:00:00-01:00&timeTo=2026-12-01T00:00:00Z"), TimeOrder },
            // Rows in their order: each case has a fault of a later row as well.
            { Url("lamp", "&sort=oldest&category=furniture"), ListingSearch.SortMessage },
            { "/search/artifacts?intent=" + new string('i', 257), ListingSearch.QRequiredMessage },
            { Url("lamp", "&intent=" + new string('i', 257) + "&category=furniture"), Intent256 },
            { Url("lamp", "&category=furniture&state=XX"), Category },
            { Url("lamp", "&state=XX&city=" + new string('c', 101)), State },
            { Url("lamp", "&city=" + new string('c', 101)), CityNeedsState },
            { Url("lamp", "&state=TX&city=" + new string('c', 101) + "&zip=1"), City100 },
            { Url("lamp", "&zip=1&valueMin=1"), Zip },
            { Url("lamp", "&valueMin=abc&timeFrom=abc"), UnitNeeded },
            { Url("lamp", "&valueUnit=" + new string('U', 17)), UnitAlone },
            { Url("lamp", "&valueUnit=" + new string('U', 17) + "&valueMin=abc"), Unit16 },
            { Url("lamp", "&valueUnit=USD&valueMin=2&valueMax=1&timeFrom=abc"), ValueOrder },
            { Url("lamp", "&valueUnit=USD&valueMax=1e3&valueMin=2"), Number("valueMax") },
            { Url("lamp", "&timeFrom=abc&cursor=!!!"), Time("timeFrom") },
            { Url("lamp", "&timeFrom=2026-12-02T00:00:00Z&timeTo=2026-12-01T00:00:00Z&cursor=!!!"), TimeOrder },
        };
        return data;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task T11_03_EachFilterRefusal_HasItsCodeAndExactWording_InTheOrderOfTheTable_AndSendsNoStatementOfSearch(string url, string message)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        var logged = _factory.LogCollector.Lines.Count;
        _factory.CommandCounter.Reset();

        await AssertRefusedAsync(searcher.Client, url, message);

        Assert.NotEmpty(_factory.CommandCounter.Statements); // the sign-in's own reads
        Assert.Empty(SearchStatements(_factory.CommandCounter.Statements));
        Assert.Empty(ErrorLines(_factory.LogCollector.Lines.Skip(logged)));
    }

    [Fact]
    public async Task T11_03_Row2_EachControlCharacterInside_IsRefusedWithTheParametersName_AndOneAtAnEndIsTrimmed()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var listing = await CreateWithAsync(owner.Client, word, new Fields(Intent: "ab", State: "TX", City: "ab", Values: [(1m, "AB")]));
        var logged = _factory.LogCollector.Lines.Count;

        foreach (var control in new[] { "\u0000", "\u0001", "\t", "\u007F", "\u0085", "\u001F", "\u009F" })
        {
            var inside = Coded("a" + control + "b");
            await AssertRefusedAsync(searcher.Client, Url(word, "&intent=" + inside), Control("intent"));
            await AssertRefusedAsync(searcher.Client, Url(word, "&state=TX&city=" + inside), Control("city"));
            await AssertRefusedAsync(searcher.Client, Url(word, "&valueMin=1&valueUnit=" + inside), Control("valueUnit"));
        }

        // A control character that is white space is trimmed at an end, and not refused.
        foreach (var end in new[] { "\t", "\n", "\r", "\u000B", "\u000C", "\u0085" })
        {
            var trimmed = Coded(end + "ab" + end);
            Assert.Equal(new[] { listing }, await FindAsync(searcher.Client, word, "&intent=" + trimmed));
            Assert.Equal(new[] { listing }, await FindAsync(searcher.Client, word, "&state=TX&city=" + trimmed));
            Assert.Equal(new[] { listing }, await FindAsync(searcher.Client, word, "&valueMin=1&valueUnit=" + trimmed));
        }

        // One that is not white space stays at an end, and is refused.
        await AssertRefusedAsync(searcher.Client, Url(word, "&intent=" + Coded("ab\u0000")), Control("intent"));
        await AssertRefusedAsync(searcher.Client, Url(word, "&intent=" + Coded("\u0001ab")), Control("intent"));

        // Never a server error, and no line at Error or Critical.
        Assert.Empty(ErrorLines(_factory.LogCollector.Lines.Skip(logged)));
    }

    [Fact]
    public async Task T11_03_TheBounds_AreAccepted_AndABlankFilterCountsAsLeftOut()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var intent = new string('i', 256);
        var city = new string('c', 100);
        var unit = new string('U', 16);
        var listing = await CreateWithAsync(owner.Client, word, new Fields(Intent: intent, State: "TX", City: city, Values: [(1m, unit)]));

        Assert.Equal(new[] { listing }, await FindAsync(searcher.Client, word, "&intent=%20" + intent + "%20"));
        Assert.Equal(new[] { listing }, await FindAsync(searcher.Client, word, "&state=TX&city=%20" + city + "%20"));
        Assert.Equal(new[] { listing }, await FindAsync(searcher.Client, word, "&valueMin=1&valueUnit=%20" + unit.ToLowerInvariant() + "%20"));

        var other = await CreateWithAsync(owner.Client, word, new Fields());
        var all = NewestFirst(listing, other);
        Assert.Equal(all, await FindAsync(searcher.Client, word,
            "&intent=&category=%20&state=&city=%09&zip=&valueUnit=&valueMin=&valueMax=%20&timeFrom=&timeTo=%20"));
        Assert.Equal(all, await FindAsync(searcher.Client, word, "&Intent=&CATEGORY=%20&ValueUnit="));
    }

    [Fact]
    public async Task T11_04_FilterNames_AreReadWithoutRegardToCase()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var full = await CreateWithAsync(owner.Client, word, Full);
        await CreateWithAsync(owner.Client, word, new Fields());

        Assert.Equal(new[] { full }, await FindAsync(searcher.Client, word, AllFilters.ToUpperInvariant().Replace("USD", "usd")));
        await AssertRefusedAsync(searcher.Client, Url(word, "&STATE=tx&State=tx"), State);
        await AssertRefusedAsync(searcher.Client, Url(word, "&CITY=Austin"), CityNeedsState);
    }

    // ---- T11-49 -------------------------------------------------------------------------------

    public static TheoryData<string> RefusedNumbers()
        => new()
        {
            "-", "%2B5", "1e3", "1E3", "1,000", "1.", ".5", "1.23456", "0x10", "NaN", "Infinity", "1 000", "1%09000", "--1", "1-",
            "1234567890123456", "0000000000000001", "100000000000000", "-100000000000000", "100000000000000.0000", "99999999999999.99999",
            "%D9%A1", "%EF%BC%91", "1.2.3", "1_000",
        };

    public static TheoryData<string> AcceptedNumbers()
        => new() { "0", "-0", "007", "5", "-5.5", "0.0001", "99999999999999.9999", "-99999999999999.9999", "000000000000001.5000" };

    [Theory]
    [MemberData(nameof(RefusedNumbers))]
    public async Task T11_49_ANumberThatIsNotPlain_IsRefused_AsEitherBound(string number)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        await AssertRefusedAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMin=" + number), Number("valueMin"));
        await AssertRefusedAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMax=" + number), Number("valueMax"));
    }

    [Theory]
    [MemberData(nameof(AcceptedNumbers))]
    public async Task T11_49_APlainNumber_IsAccepted_AsEitherBound_AndEqualBoundsAreAccepted(string number)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        await OkAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMin=" + number));
        await OkAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMax=" + number));
        await OkAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMin=" + number + "&valueMax=" + number));
        await OkAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMin=%20" + number + "%20"));
    }

    public static TheoryData<string> RefusedTimes()
        => new()
        {
            "2026-12-01", "2026-12-01T00:00:00", "2026-12-01T00:00", "2026-12-01t00:00:00Z", "2026-12-01T00:00:00z",
            "2026-12-01%2000:00:00Z", "2026-02-30T00:00:00Z", "2025-02-29T00:00:00Z", "2026-04-31T00:00:00Z",
            "2026-12-01T24:00:00Z", "2026-12-01T00:60:00Z", "2026-12-01T00:00:60Z", "2026-13-01T00:00:00Z", "2026-00-01T00:00:00Z",
            "2026-12-00T00:00:00Z", "0000-12-01T00:00:00Z", "2026-12-01T00:00:00.12345678Z", "2026-12-01T00:00:00.Z",
            "2026-12-01T00:00:00%2B14:01", "2026-12-01T00:00:00-15:00", "2026-12-01T00:00:00%2B05:60", "2026-12-01T00:00:00%2B0500",
            "2026-12-01T00:00:00%2B05", "2026-12-01T00:00:00Z%2B01:00", "0001-01-01T00:00:00%2B01:00", "9999-12-31T23:59:59-00:01",
            "26-12-01T00:00:00Z", "2026-1-01T00:00:00Z", "2026-12-01T0:00:00Z", "%D9%A2026-12-01T00:00:00Z", "%2B2026-12-01T00:00:00Z",
            "2026-12-01T00:00:00 Z", "2026-12-01T00:00:00GMT", "2026-12-01T00:00:00UTC", "1764547200",
        };

    public static TheoryData<string> AcceptedTimes()
        => new()
        {
            "2026-12-01T00:00:00Z", "2026-12-01T00:00:00.1Z", "2026-12-01T00:00:00.1234567Z", "2026-12-01T00:00:00%2B14:00",
            "2026-12-01T00:00:00-14:00", "2024-02-29T23:59:59-05:00", "0001-01-01T00:00:00Z", "9999-12-31T23:59:59.9999999Z",
            "0001-01-01T00:00:00-01:00", "2026-12-01T00:00:00-00:00",
        };

    [Theory]
    [MemberData(nameof(RefusedTimes))]
    public async Task T11_49_ATimeThatIsNotADateAndTimeWithItsOffset_IsRefused_AsEitherBound(string time)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        await AssertRefusedAsync(searcher.Client, Url("lamp", "&timeFrom=" + time), Time("timeFrom"));
        await AssertRefusedAsync(searcher.Client, Url("lamp", "&timeTo=" + time), Time("timeTo"));
    }

    [Theory]
    [MemberData(nameof(AcceptedTimes))]
    public async Task T11_49_ADateAndTimeWithItsOffset_IsAccepted_AsEitherBound_AndEqualBoundsAreAccepted(string time)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        await OkAsync(searcher.Client, Url("lamp", "&timeFrom=" + time));
        await OkAsync(searcher.Client, Url("lamp", "&timeTo=" + time));
        await OkAsync(searcher.Client, Url("lamp", "&timeFrom=" + time + "&timeTo=" + time));
        await OkAsync(searcher.Client, Url("lamp", "&timeTo=%20" + time + "%09"));
    }

    [Fact]
    public async Task T11_49_EqualBoundsWrittenInTwoZones_AreAccepted_AndOneTickLaterIsRefused()
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        await OkAsync(searcher.Client, Url("lamp", "&timeFrom=2026-12-01T05:00:00%2B05:00&timeTo=2026-12-01T00:00:00Z"));
        await AssertRefusedAsync(searcher.Client, Url("lamp", "&timeFrom=2026-12-01T05:00:00.0000001%2B05:00&timeTo=2026-12-01T00:00:00Z"), TimeOrder);
        await OkAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMin=10.0000&valueMax=10"));
        await AssertRefusedAsync(searcher.Client, Url("lamp", "&valueUnit=USD&valueMin=10.0001&valueMax=10"), ValueOrder);
    }

    [Fact]
    public async Task T11_49_NoRefusalIsEverAServerError()
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        var logged = _factory.LogCollector.Lines.Count;
        foreach (var name in new[] { "intent", "category", "state", "city", "zip", "valueUnit", "valueMin", "valueMax", "timeFrom", "timeTo" })
        {
            foreach (var value in new[] { "%00", "%FF", "%C0%80", "%ED%A0%80", new string('x', 5000), "%25", "_", "'", "%22", "\\", "%3B--" })
            {
                using var response = await searcher.Client.GetAsync(Url("lamp", "&state=TX&" + name + "=" + value));
                Assert.True((int)response.StatusCode < 500, $"{name}={value}: {(int)response.StatusCode}");
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"{name}={value}: {(int)response.StatusCode}");
            }
        }

        Assert.Empty(ErrorLines(_factory.LogCollector.Lines.Skip(logged)));
    }
}
