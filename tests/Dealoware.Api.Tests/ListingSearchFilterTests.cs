using System.Text.Json;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingSearchFilterCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>The T11d tests' shared steps: a listing with the fields the filters read.</summary>
internal static class ListingSearchFilterCalls
{
    /// <summary>
    /// What a listing holds for the filters (T11 spec §7.2). Null is left out of the create:
    /// no category is <c>other</c>; no state, city and ZIP is no structured location.
    /// </summary>
    public sealed record Fields(
        string Intent = "sell",
        string? Category = null,
        string? State = null,
        string? City = null,
        string? Zip = null,
        (decimal Amount, string Unit)[]? Values = null,
        (string Start, string End)[]? Periods = null);

    /// <summary>The fields one listing matched by every filter of <see cref="AllFilters"/> holds.</summary>
    public static Fields Full { get; } = new(
        Intent: "sell", Category: "goods", State: "TX", City: "Austin", Zip: "78701",
        Values: [(50m, "USD")], Periods: [("2027-03-10T00:00:00Z", "2027-03-12T00:00:00Z")]);

    /// <summary>Each filter alone, as the query string adds it, each matched by <see cref="Full"/>.</summary>
    public static readonly IReadOnlyList<string> EachFilter =
    [
        "&intent=sell",
        "&category=goods",
        "&state=TX",
        "&state=TX&city=Austin",
        "&zip=78701",
        "&valueUnit=USD&valueMin=10&valueMax=100",
        "&timeFrom=2027-03-01T00:00:00Z&timeTo=2027-03-31T00:00:00Z",
    ];

    /// <summary>All seven filters together, each matched by <see cref="Full"/>.</summary>
    public static string AllFilters => string.Concat(EachFilter.Where(f => f != "&state=TX"));

    /// <summary>A listing named <paramref name="name"/>, with <paramref name="fields"/>, made through the real create call.</summary>
    public static Task<Guid> CreateWithAsync(HttpClient owner, string name, Fields fields)
    {
        var body = new Dictionary<string, object?>
        {
            ["entities"] = new[] { new { name, description = "A listed item" } },
            ["intent"] = fields.Intent,
        };
        if (fields.Category is not null)
            body["category"] = fields.Category;
        if (fields.State is not null || fields.City is not null || fields.Zip is not null)
        {
            var location = new Dictionary<string, string>();
            if (fields.State is not null)
                location["state"] = fields.State;
            if (fields.City is not null)
                location["city"] = fields.City;
            if (fields.Zip is not null)
                location["zip"] = fields.Zip;
            body["location"] = location;
        }

        if (fields.Values is not null)
            body["values"] = fields.Values.Select(v => new { amount = v.Amount, currency = v.Unit }).ToArray();
        if (fields.Periods is not null)
            body["timePeriods"] = fields.Periods.Select(p => new { start = p.Start, end = p.End }).ToArray();
        return CreateIdAsync(owner, JsonSerializer.Serialize(body));
    }

    /// <summary>The IDs a search finds, in its order; the search must answer 200.</summary>
    public static async Task<List<Guid>> FindAsync(HttpClient client, string word, string filters)
        => Ids(await OkAsync(client, Url(word, filters + "&limit=100")));

    /// <summary>The same IDs, newest first: the order of a search.</summary>
    public static Guid[] NewestFirst(params Guid[] ids) => ids.Reverse().ToArray();
}

/// <summary>
/// T11 spec §7: the filters. Each filter alone with a word (T11-21), a listing that lacks the
/// field (T11-22), filters joined (T11-23), amounts and times compared as numbers and moments
/// (T11-24), and the filter's lists are the create's (T11-25). Every listing is made through the
/// real create call by one participant and searched by another. Runs on SQLite, and in the
/// PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchFilterTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchFilterTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<(ListingParty Owner, ListingParty Searcher, string Word)> PartiesAsync()
        => (await RegisterAsync(_factory, "owner"), await RegisterAsync(_factory, "searcher"), Word());

    // ---- T11-21 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_21_Intent_IsTheWholeIntent_WithoutRegardToCapitalLettersAndOuterSpaces_AndNoWildcard()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var sell = await CreateWithAsync(owner.Client, word, new Fields(Intent: "sell"));
        var spaced = await CreateWithAsync(owner.Client, word, new Fields(Intent: "  Sell "));
        var upper = await CreateWithAsync(owner.Client, word, new Fields(Intent: "SELL"));
        var longer = await CreateWithAsync(owner.Client, word, new Fields(Intent: "sell now"));
        var tabbed = await CreateWithAsync(owner.Client, word, new Fields(Intent: "\tsell"));
        await CreateWithAsync(owner.Client, word, new Fields(Intent: "buy"));

        var sells = NewestFirst(sell, spaced, upper);
        Assert.Equal(sells, await FindAsync(searcher.Client, word, "&intent=sell"));
        Assert.Equal(sells, await FindAsync(searcher.Client, word, "&intent=SELL"));
        Assert.Equal(sells, await FindAsync(searcher.Client, word, "&intent=%20%09sElL%20"));

        // Only the whole intent: a word of it is not enough.
        Assert.Equal(new[] { longer }, await FindAsync(searcher.Client, word, "&intent=Sell%20Now"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&intent=now"));

        // The database removes only ordinary spaces from the stored intent (spec §7.3).
        Assert.DoesNotContain(tabbed, await FindAsync(searcher.Client, word, "&intent=sell"));

        // Wildcards mean themselves.
        Assert.Empty(await FindAsync(searcher.Client, word, "&intent=_ell"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&intent=s%25"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&intent=%25"));
    }

    [Fact]
    public async Task T11_21_Category_IsEachOfTheSixKeys_InAnyCase()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var byKey = new Dictionary<string, Guid>();
        foreach (var key in ListingCategories.All)
            byKey[key] = await CreateWithAsync(owner.Client, word, new Fields(Category: key));
        var unnamed = await CreateWithAsync(owner.Client, word, new Fields());

        foreach (var key in ListingCategories.All)
        {
            var expected = key == ListingCategories.Default ? NewestFirst(byKey[key], unnamed) : [byKey[key]];
            Assert.Equal(expected, await FindAsync(searcher.Client, word, "&category=" + key));
            Assert.Equal(expected, await FindAsync(searcher.Client, word, "&category=" + key.ToUpperInvariant()));
            Assert.Equal(expected, await FindAsync(searcher.Client, word, "&category=%20" + char.ToUpperInvariant(key[0]) + key[1..] + "%20"));
        }
    }

    [Fact]
    public async Task T11_21_State_InAnyCase()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var texas = await CreateWithAsync(owner.Client, word, new Fields(State: "TX"));
        await CreateWithAsync(owner.Client, word, new Fields(State: "CA"));
        await CreateWithAsync(owner.Client, word, new Fields());

        foreach (var state in new[] { "TX", "tx", "Tx", "%20tX%09" })
            Assert.Equal(new[] { texas }, await FindAsync(searcher.Client, word, "&state=" + state));
        Assert.Empty(await FindAsync(searcher.Client, word, "&state=NY"));
    }

    [Fact]
    public async Task T11_21_City_WithoutRegardToCapitalLetters_OnlyWithItsState_AndNoWildcard()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var austin = await CreateWithAsync(owner.Client, word, new Fields(State: "TX", City: "Austin"));
        var upper = await CreateWithAsync(owner.Client, word, new Fields(State: "TX", City: "AUSTIN"));
        await CreateWithAsync(owner.Client, word, new Fields(State: "MN", City: "Austin"));
        await CreateWithAsync(owner.Client, word, new Fields(State: "TX", City: "Dallas"));
        await CreateWithAsync(owner.Client, word, new Fields(State: "TX", City: "Austin Heights"));

        var expected = NewestFirst(austin, upper);
        Assert.Equal(expected, await FindAsync(searcher.Client, word, "&state=TX&city=austin"));
        Assert.Equal(expected, await FindAsync(searcher.Client, word, "&state=tx&city=%20AuStIn%20"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&state=CA&city=Austin"));

        // Wildcards mean themselves.
        Assert.Empty(await FindAsync(searcher.Client, word, "&state=TX&city=%25"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&state=TX&city=Aust_n"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&state=TX&city=Austin%25"));
    }

    [Fact]
    public async Task T11_21_Zip_IsExactlyTheFiveDigits()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var first = await CreateWithAsync(owner.Client, word, new Fields(State: "TX", Zip: "78701"));
        await CreateWithAsync(owner.Client, word, new Fields(State: "TX", Zip: "78702"));

        Assert.Equal(new[] { first }, await FindAsync(searcher.Client, word, "&zip=78701"));
        Assert.Equal(new[] { first }, await FindAsync(searcher.Client, word, "&zip=%2078701%20"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&zip=78703"));
    }

    [Fact]
    public async Task T11_21_ValueRange_BothEndsIncluded_EitherBoundAlone_TheUnitInAnyCase_AndAnotherUnitLeftOut()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var ten = await CreateWithAsync(owner.Client, word, new Fields(Values: [(10m, "USD")]));
        var fifty = await CreateWithAsync(owner.Client, word, new Fields(Values: [(50m, "usd"), (5000m, "EUR")]));
        var hundred = await CreateWithAsync(owner.Client, word, new Fields(Values: [(100m, "USD")]));
        var euros = await CreateWithAsync(owner.Client, word, new Fields(Values: [(50m, "EUR")]));
        var under = await CreateWithAsync(owner.Client, word, new Fields(Values: [(9.9999m, "USD")]));
        var over = await CreateWithAsync(owner.Client, word, new Fields(Values: [(100.0001m, "USD")]));

        Assert.Equal(NewestFirst(ten, fifty, hundred), await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMin=10&valueMax=100"));
        Assert.Equal(NewestFirst(fifty, hundred, over), await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMin=50"));
        Assert.Equal(NewestFirst(ten, fifty, under), await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMax=50"));
        Assert.Equal(NewestFirst(ten, fifty, hundred), await FindAsync(searcher.Client, word, "&valueUnit=%20usd%20&valueMin=10.0000&valueMax=100.0"));

        // A listing with the right amount in another unit is left out; its own unit finds it.
        Assert.Equal(NewestFirst(fifty, euros), await FindAsync(searcher.Client, word, "&valueUnit=eur&valueMin=50&valueMax=5000"));
        Assert.Equal(new[] { euros }, await FindAsync(searcher.Client, word, "&valueUnit=EUR&valueMax=50"));

        // Wildcards mean themselves.
        Assert.Empty(await FindAsync(searcher.Client, word, "&valueUnit=US_&valueMin=0"));
        Assert.Empty(await FindAsync(searcher.Client, word, "&valueUnit=%25&valueMin=0"));
    }

    [Fact]
    public async Task T11_21_TimeWindow_APeriodThatOverlapsIt_EitherBoundAlone_AndTimesWithAnOffset()
    {
        var (owner, searcher, word) = await PartiesAsync();
        const string from = "2027-03-01T00:00:00Z";
        const string to = "2027-03-31T00:00:00Z";
        var before = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-01-01T00:00:00Z", "2027-02-28T23:59:59Z")]));
        var touchesFrom = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-02-01T00:00:00Z", from)]));
        var inside = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-03-10T00:00:00Z", "2027-03-12T00:00:00Z")]));
        var covers = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-02-01T00:00:00Z", "2027-05-01T00:00:00Z")]));
        var touchesTo = await CreateWithAsync(owner.Client, word, new Fields(Periods: [(to, "2027-04-15T00:00:00Z")]));
        var after = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-03-31T00:00:01Z", "2027-06-01T00:00:00Z")]));
        var oneOfTwo = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z"), ("2027-03-15T00:00:00Z", "2027-03-16T00:00:00Z")]));
        // Two periods, one before the window and one after it: neither overlaps, so it is left out.
        var aroundIt = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-01-01T00:00:00Z", "2027-01-02T00:00:00Z"), ("2027-06-01T00:00:00Z", "2027-06-02T00:00:00Z")]));

        var window = NewestFirst(touchesFrom, inside, covers, touchesTo, oneOfTwo);
        Assert.Equal(window, await FindAsync(searcher.Client, word, $"&timeFrom={from}&timeTo={to}"));
        Assert.Equal(NewestFirst(touchesFrom, inside, covers, touchesTo, after, oneOfTwo, aroundIt), await FindAsync(searcher.Client, word, $"&timeFrom={from}"));
        Assert.Equal(NewestFirst(before, touchesFrom, inside, covers, touchesTo, oneOfTwo, aroundIt), await FindAsync(searcher.Client, word, $"&timeTo={to}"));

        // The same window written with offsets.
        Assert.Equal(window, await FindAsync(searcher.Client, word, "&timeFrom=2027-02-28T19:00:00-05:00&timeTo=2027-03-31T09:30:00%2B09:30"));
        Assert.Equal(window, await FindAsync(searcher.Client, word, "&timeFrom=2027-03-01T00:00:00.0000000%2B00:00&timeTo=%202027-03-31T00:00:00.0Z%20"));
    }

    // ---- T11-22 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_22_AListingThatLacksTheField_IsLeftOut()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var bare = await CreateWithAsync(owner.Client, word, new Fields());
        var stateOnly = await CreateWithAsync(owner.Client, word, new Fields(State: "TX"));
        var withCity = await CreateWithAsync(owner.Client, word, new Fields(State: "TX", City: "Austin"));
        var withZip = await CreateWithAsync(owner.Client, word, new Fields(State: "TX", Zip: "78701"));
        var euros = await CreateWithAsync(owner.Client, word, new Fields(Values: [(20m, "EUR")]));
        var dollars = await CreateWithAsync(owner.Client, word, new Fields(Values: [(20m, "USD")]));
        var period = await CreateWithAsync(owner.Client, word, new Fields(Periods: [("2027-03-10T00:00:00Z", "2027-03-12T00:00:00Z")]));

        // Without a filter all are found.
        Assert.Equal(NewestFirst(bare, stateOnly, withCity, withZip, euros, dollars, period), await FindAsync(searcher.Client, word, string.Empty));

        // No structured location; a state with no city; no ZIP.
        Assert.Equal(NewestFirst(stateOnly, withCity, withZip), await FindAsync(searcher.Client, word, "&state=TX"));
        Assert.Equal(new[] { withCity }, await FindAsync(searcher.Client, word, "&state=TX&city=Austin"));
        Assert.Equal(new[] { withZip }, await FindAsync(searcher.Client, word, "&zip=78701"));

        // No value, or no value in the unit.
        Assert.Equal(new[] { dollars }, await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMin=-99999999999999.9999"));
        Assert.Equal(new[] { dollars }, await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMax=99999999999999.9999"));

        // No time period.
        Assert.Equal(new[] { period }, await FindAsync(searcher.Client, word, "&timeFrom=0001-01-01T00:00:00Z"));
        Assert.Equal(new[] { period }, await FindAsync(searcher.Client, word, "&timeTo=9999-12-31T23:59:59.9999999Z"));
    }

    // ---- T11-23 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_23_FiltersJoined_FindOnlyTheListingsThatMeetEveryOne_AndTheWordsToo()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var second = Word();
        var full = await CreateWithAsync(owner.Client, $"{word} {second}", Full);

        // Each misses exactly one of the seven filters, or the second word.
        var misses = new List<Guid>
        {
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { Intent = "buy" }),
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { Category = "services" }),
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { State = "OK", City = "Austin", Zip = "78701" }),
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { City = "Dallas" }),
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { Zip = "78702" }),
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { Values = [(500m, "USD")] }),
            await CreateWithAsync(owner.Client, $"{word} {second}", Full with { Periods = [("2027-05-01T00:00:00Z", "2027-05-02T00:00:00Z")] }),
            await CreateWithAsync(owner.Client, word, Full),
        };

        Assert.Equal(new[] { full }, await FindAsync(searcher.Client, $"{word} {second}", AllFilters));
        Assert.Equal(NewestFirst(full, misses[^1]), await FindAsync(searcher.Client, word, AllFilters));

        // Several pairs.
        Assert.Equal(NewestFirst(full, misses[1], misses[4], misses[6]), await FindAsync(searcher.Client, $"{word} {second}", "&intent=sell&valueUnit=USD&valueMax=100&state=TX&city=AUSTIN"));
        Assert.Equal(NewestFirst(full, misses[0], misses[2], misses[3], misses[5]), await FindAsync(searcher.Client, $"{word} {second}", "&category=goods&zip=78701&timeTo=2027-03-10T00:00:00Z&valueUnit=usd&valueMin=50"));
        Assert.Equal(NewestFirst(full, misses[0], misses[1], misses[5], misses[6]), await FindAsync(searcher.Client, $"{word} {second}", "&state=TX&city=austin&zip=78701"));

        // A state with a ZIP of another state finds nothing.
        Assert.Empty(await FindAsync(searcher.Client, word, "&state=CA&zip=78701"));
    }

    // ---- T11-24 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_24_AmountsAreComparedAsNumbers_AndTimesAsMoments()
    {
        var (owner, searcher, word) = await PartiesAsync();
        await CreateWithAsync(owner.Client, word, new Fields(Values: [(9m, "USD")]));
        var ten = await CreateWithAsync(owner.Client, word, new Fields(Values: [(10m, "USD")]));
        var hundred = await CreateWithAsync(owner.Client, word, new Fields(Values: [(100m, "USD")]));
        Assert.Equal(NewestFirst(ten, hundred), await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMin=10&valueMax=100"));
        Assert.Equal(NewestFirst(ten, hundred), await FindAsync(searcher.Client, word, "&valueUnit=USD&valueMin=0010&valueMax=100.0000"));

        // Below zero, and to the fourth decimal place.
        var other = Word();
        await CreateWithAsync(owner.Client, other, new Fields(Values: [(-10m, "USD")]));
        var minusFive = await CreateWithAsync(owner.Client, other, new Fields(Values: [(-5m, "USD")]));
        var zero = await CreateWithAsync(owner.Client, other, new Fields(Values: [(0m, "USD")]));
        var small = await CreateWithAsync(owner.Client, other, new Fields(Values: [(0.0001m, "USD")]));
        var huge = await CreateWithAsync(owner.Client, other, new Fields(Values: [(99999999999999.9999m, "USD")]));
        var lessHuge = await CreateWithAsync(owner.Client, other, new Fields(Values: [(99999999999999.9998m, "USD")]));
        Assert.Equal(NewestFirst(minusFive, zero, small), await FindAsync(searcher.Client, other, "&valueUnit=USD&valueMin=-5&valueMax=5"));
        Assert.Equal(NewestFirst(minusFive, zero), await FindAsync(searcher.Client, other, "&valueUnit=USD&valueMin=-5.0000&valueMax=-0"));
        Assert.Equal(new[] { small }, await FindAsync(searcher.Client, other, "&valueUnit=USD&valueMin=0.0001&valueMax=0.0001"));
        Assert.Equal(new[] { huge }, await FindAsync(searcher.Client, other, "&valueUnit=USD&valueMin=99999999999999.9999"));
        Assert.Equal(NewestFirst(huge, lessHuge), await FindAsync(searcher.Client, other, "&valueUnit=USD&valueMin=99999999999999.9998"));
        Assert.Equal(new[] { lessHuge }, await FindAsync(searcher.Client, other, "&valueUnit=USD&valueMin=1000&valueMax=99999999999999.9998"));

        // The same moment written in two zones gives the same result; one second apart does not.
        var third = Word();
        var ends = await CreateWithAsync(owner.Client, third, new Fields(Periods: [("2027-01-01T00:00:00Z", "2027-03-01T12:00:00Z")]));
        foreach (var moment in new[] { "2027-03-01T12:00:00Z", "2027-03-01T07:00:00-05:00", "2027-03-02T01:45:00%2B13:45", "2027-03-01T12:00:00.0000000-00:00" })
            Assert.Equal(new[] { ends }, await FindAsync(searcher.Client, third, "&timeFrom=" + moment));
        foreach (var moment in new[] { "2027-03-01T12:00:01Z", "2027-03-01T07:00:01-05:00" })
            Assert.Empty(await FindAsync(searcher.Client, third, "&timeFrom=" + moment));

        // To the 100-nanosecond step, on both databases, though PostgreSQL keeps microseconds: a
        // bound one step past a period's end or before its start leaves it out, and one step on
        // the other side keeps it.
        var fourth = Word();
        var starts = await CreateWithAsync(owner.Client, fourth, new Fields(Periods: [("2027-03-01T12:00:00Z", "2027-03-02T00:00:00Z")]));
        Assert.Empty(await FindAsync(searcher.Client, third, "&timeFrom=2027-03-01T12:00:00.0000001Z"));
        Assert.Empty(await FindAsync(searcher.Client, third, "&timeFrom=2027-03-01T12:00:00.0000009Z"));
        Assert.Equal(new[] { ends }, await FindAsync(searcher.Client, third, "&timeFrom=2027-03-01T11:59:59.9999999Z"));
        Assert.Empty(await FindAsync(searcher.Client, fourth, "&timeTo=2027-03-01T11:59:59.9999999Z"));
        Assert.Empty(await FindAsync(searcher.Client, fourth, "&timeTo=2027-03-01T11:59:59.9999991Z"));
        Assert.Equal(new[] { starts }, await FindAsync(searcher.Client, fourth, "&timeTo=2027-03-01T12:00:00.0000001Z"));
        // The last moment the engine holds, which on PostgreSQL cannot be rounded up.
        Assert.Empty(await FindAsync(searcher.Client, fourth, "&timeFrom=9999-12-31T23:59:59.9999999Z"));
        Assert.Equal(new[] { starts }, await FindAsync(searcher.Client, fourth, "&timeTo=9999-12-31T23:59:59.9999999Z"));

        // A period at the last moment itself, which PostgreSQL's driver keeps as infinity.
        var fifth = Word();
        var last = await CreateWithAsync(owner.Client, fifth, new Fields(Periods: [("9999-12-31T23:59:59.9999999Z", "9999-12-31T23:59:59.9999999Z")]));
        Assert.Equal(new[] { last }, await FindAsync(searcher.Client, fifth, "&timeTo=9999-12-31T23:59:59.9999999Z"));
        Assert.Equal(new[] { last }, await FindAsync(searcher.Client, fifth, "&timeFrom=9999-12-31T23:59:59.9999999Z&timeTo=9999-12-31T23:59:59.9999999Z"));
    }

    // ---- T11-25 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_25_TheFiltersListsAreTheCreatesLists()
    {
        var (owner, searcher, word) = await PartiesAsync();
        var listed = await CreateWithAsync(owner.Client, word, new Fields(Category: "goods", State: "WY"));

        foreach (var key in ListingCategories.All)
            await OkAsync(searcher.Client, Url(word, "&category=" + key));
        Assert.Equal(51, UsStates.Codes.Count);
        foreach (var code in UsStates.Codes)
        {
            var found = await FindAsync(searcher.Client, word, "&state=" + code.ToLowerInvariant());
            Assert.Equal(code == "WY" ? new[] { listed } : [], found);
        }

        await ListingSearchCalls.AssertRefusedAsync(searcher.Client, Url(word, "&state=PR"), ListingSearchFilterReader.StateMessage);
        await ListingSearchCalls.AssertRefusedAsync(searcher.Client, Url(word, "&state=XX"), ListingSearchFilterReader.StateMessage);
        await ListingSearchCalls.AssertRefusedAsync(searcher.Client, Url(word, "&category=furniture"), ListingSearchFilterReader.CategoryMessage);
    }
}
