using System.Net;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §3 and §4 (E1.1, E1.4): a listing's status, kind, category and
/// structured location, through the real create, read, list and search
/// calls. T10-01, T10-02, T10-03, T10-06 and T10-07. Statuses that no T10a
/// call reaches (Paused, Held, Reserved, Completed) are set directly in the
/// database; pause, resume and removal through their calls come with T10c.
/// </summary>
[Collection("WebAppTests")]
public class ListingStatusTests
{
    private const string StateMessage = "Location state must be the two-letter code of a US state or DC.";
    private const string StateRequiredMessage = "Location state is required when a city or ZIP is given.";
    private const string CityMessage = "Location city must be at most 100 characters.";
    private const string ZipMessage = "Location ZIP must be 5 digits.";
    private const string KindMessage = "Kind must be single or repeatable.";
    private const string CategoryMessage = "Category must be one of: goods, vehicles, property, services, rentals, other.";

    private readonly IsolatedWebApplicationFactory _factory;

    public ListingStatusTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T10-01: a create body of the previous release ---------------------------------

    [Fact]
    public async Task T10_01_APreviousReleaseBody_Is201_ActiveSingleOther_NoLocation_VersionZero_WithETag()
    {
        var owner = await RegisterAsync(_factory, "owner");

        using var response = await PostJsonAsync(owner.Client, "/artifacts", PreviousReleaseBody);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("\"0\"", response.Headers.ETag?.Tag);
        Assert.False(response.Headers.ETag!.IsWeak);
        var body = await JsonAsync(response);

        // The new fields, with their defaults.
        Assert.Equal("Active", body.GetProperty("status").GetString());
        Assert.Equal("single", body.GetProperty("kind").GetString());
        Assert.Equal("other", body.GetProperty("category").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("location").ValueKind);
        Assert.Equal(JsonValueKind.Number, body.GetProperty("version").ValueKind);
        Assert.Equal(0u, body.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Number, body.GetProperty("contentVersion").ValueKind);
        Assert.Equal(0u, body.GetProperty("contentVersion").GetUInt32());

        // Every field the previous release answered, with its name, type and value.
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal(owner.Sub, body.GetProperty("ownerParticipantId").GetString());
        Assert.Equal("sell", body.GetProperty("intent").GetString());
        var entity = Assert.Single(body.GetProperty("entities").EnumerateArray());
        Assert.NotEqual(Guid.Empty, entity.GetProperty("id").GetGuid());
        Assert.Equal("Road bike", entity.GetProperty("name").GetString());
        Assert.Equal("A steel frame, 56 cm", entity.GetProperty("description").GetString());
        var property = Assert.Single(entity.GetProperty("properties").EnumerateArray());
        Assert.NotEqual(Guid.Empty, property.GetProperty("id").GetGuid());
        Assert.Equal("color", property.GetProperty("name").GetString());
        Assert.Equal("string", property.GetProperty("type").GetString());
        Assert.Equal("green", property.GetProperty("value").GetString());
        Assert.Equal(["Serviced in May", "New tyres"], entity.GetProperty("facts").EnumerateArray().Select(f => f.GetString()).ToArray());
        var value = Assert.Single(body.GetProperty("values").EnumerateArray());
        Assert.NotEqual(Guid.Empty, value.GetProperty("id").GetGuid());
        Assert.Equal(450.25m, value.GetProperty("amount").GetDecimal());
        Assert.Equal("USD", value.GetProperty("currency").GetString());
        Assert.Equal(["Austin", "near the river"], body.GetProperty("locations").EnumerateArray().Select(l => l.GetString()).ToArray());
        var period = Assert.Single(body.GetProperty("timePeriods").EnumerateArray());
        Assert.NotEqual(Guid.Empty, period.GetProperty("id").GetGuid());
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), period.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero), period.GetProperty("end").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.String, body.GetProperty("createdAt").ValueKind);

        // Nothing renamed: the previous release's names are all still there, beside the added ones.
        var names = body.EnumerateObject().Select(p => p.Name).ToHashSet();
        foreach (var name in new[] { "id", "ownerParticipantId", "entities", "intent", "values", "locations", "timePeriods", "createdAt" })
        {
            Assert.Contains(name, names);
        }

        // The row, as stored.
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Active, row.StoredStatus);
        Assert.Equal(ListingKind.Single, row.Kind);
        Assert.Equal("other", row.Category);
        Assert.Null(row.LocationState);
        Assert.Null(row.LocationCity);
        Assert.Null(row.LocationZip);
        Assert.Equal(0u, row.Version);
        Assert.Equal(0u, row.ContentVersion);
    }

    // ---- T10-02: kind, category and location --------------------------------------------

    [Fact]
    public async Task T10_02_KindCategoryAndLocation_AreReadWithoutRegardToCase_AndStoredNormalized()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var body = await CreateAsync(owner.Client, Body(extra: """
            "kind": "Repeatable",
            "category": "VEHICLES",
            "location": { "state": "tx", "city": " Austin ", "zip": "78701" },
            "locations": [ "South Congress", "Austin, TX" ]
            """));

        AssertLocation(body, "TX", "Austin", "78701");
        Assert.Equal("repeatable", body.GetProperty("kind").GetString());
        Assert.Equal("vehicles", body.GetProperty("category").GetString());
        Assert.Equal(["South Congress", "Austin, TX"], body.GetProperty("locations").EnumerateArray().Select(l => l.GetString()).ToArray());

        var id = body.GetProperty("id").GetGuid();
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingKind.Repeatable, row.Kind);
        Assert.Equal("vehicles", row.Category);
        Assert.Equal("TX", row.LocationState);
        Assert.Equal("Austin", row.LocationCity);
        Assert.Equal("78701", row.LocationZip);

        // The owner's read gives the same.
        using var read = await owner.Client.GetAsync($"/artifacts/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var again = await JsonAsync(read);
        AssertLocation(again, "TX", "Austin", "78701");
        Assert.Equal("repeatable", again.GetProperty("kind").GetString());
        Assert.Equal("vehicles", again.GetProperty("category").GetString());
    }

    [Theory]
    [InlineData("goods")]
    [InlineData("Vehicles")]
    [InlineData("PROPERTY")]
    [InlineData("services")]
    [InlineData("rentals")]
    [InlineData("Other")]
    public async Task T10_02_EachOfTheSixCategories_IsAccepted_AndAnsweredLowerCase(string category)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var body = await CreateAsync(owner.Client, Body(extra: $"\"category\": \"{category}\", \"kind\": \"SINGLE\""));

        Assert.Equal(category.ToLowerInvariant(), body.GetProperty("category").GetString());
        Assert.Equal("single", body.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task T10_02_AStateAlone_IsALocation_WithCityAndZipNull()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var body = await CreateAsync(owner.Client, Body(extra: """ "location": { "state": "dc" } """));

        AssertLocation(body, "DC", null, null);
        var row = await ListingAsync(_factory, body.GetProperty("id").GetGuid());
        Assert.Equal("DC", row.LocationState);
        Assert.Null(row.LocationCity);
        Assert.Null(row.LocationZip);
    }

    [Theory]
    [InlineData("""{ }""")]
    [InlineData("""{ "state": null, "city": null, "zip": null }""")]
    [InlineData("""{ "state": "", "city": "", "zip": "" }""")]
    [InlineData("""{ "state": "  ", "city": " ", "zip": "\t" }""")]
    [InlineData("null")]
    public async Task T10_02_ALocationWithEveryPartLeftOutOrEmpty_IsNoLocation(string location)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var body = await CreateAsync(owner.Client, Body(extra: $"\"location\": {location}"));

        Assert.Equal(JsonValueKind.Null, body.GetProperty("location").ValueKind);
        var row = await ListingAsync(_factory, body.GetProperty("id").GetGuid());
        Assert.Null(row.LocationState);
        Assert.Null(row.LocationCity);
        Assert.Null(row.LocationZip);
    }

    // ---- T10-03: the refusals of spec §3.5 -------------------------------------------------

    [Theory]
    [InlineData(""" "kind": "bundle" """, KindMessage)]
    [InlineData(""" "kind": "singles" """, KindMessage)]
    [InlineData(""" "kind": "ſingle" """, KindMessage)]
    [InlineData(""" "category": "toys" """, CategoryMessage)]
    [InlineData(""" "category": " goods" """, CategoryMessage)]
    [InlineData(""" "location": { "state": "PR" } """, StateMessage)]
    [InlineData(""" "location": { "state": "XX" } """, StateMessage)]
    [InlineData(""" "location": { "state": "Tex" } """, StateMessage)]
    [InlineData(""" "location": { "state": "ＴＸ" } """, StateMessage)]
    [InlineData(""" "location": { "city": "Austin" } """, StateRequiredMessage)]
    [InlineData(""" "location": { "zip": "78701" } """, StateRequiredMessage)]
    [InlineData(""" "location": { "state": "", "city": "Austin", "zip": "78701" } """, StateRequiredMessage)]
    [InlineData(""" "location": { "state": "TX", "zip": "7870" } """, ZipMessage)]
    [InlineData(""" "location": { "state": "TX", "zip": "78701-1234" } """, ZipMessage)]
    [InlineData(""" "location": { "state": "TX", "zip": "7870a" } """, ZipMessage)]
    [InlineData(""" "location": { "state": "TX", "zip": "７８７０１" } """, ZipMessage)]
    [InlineData(""" "location": { "state": "TX", "zip": " 78701" } """, ZipMessage)]
    public async Task T10_03_EachRefusal_Is400WithItsMessage_AndNothingIsStored(string extra, string message)
    {
        var owner = await RegisterAsync(_factory, "owner");

        using var response = await PostJsonAsync(owner.Client, "/artifacts", Body(extra: extra));

        await AssertRefusedAsync(response, message);
        await AssertNothingStoredAsync(owner);
    }

    [Fact]
    public async Task T10_03_ACityOf101Characters_IsRefused_And100AfterTrimming_IsAccepted()
    {
        var owner = await RegisterAsync(_factory, "owner");

        using var tooLong = await PostJsonAsync(
            owner.Client, "/artifacts", Body(extra: $"\"location\": {{ \"state\": \"TX\", \"city\": \"{new string('c', 101)}\" }}"));
        await AssertRefusedAsync(tooLong, CityMessage);
        await AssertNothingStoredAsync(owner);

        var city = new string('c', 100);
        var body = await CreateAsync(owner.Client, Body(extra: $"\"location\": {{ \"state\": \"TX\", \"city\": \"  {city}  \" }}"));
        AssertLocation(body, "TX", city, null);
    }

    [Fact]
    public async Task T10_03_SeveralRefusals_AreAllListed()
    {
        var owner = await RegisterAsync(_factory, "owner");

        using var response = await PostJsonAsync(owner.Client, "/artifacts", Body(extra: """
            "kind": "lots", "category": "toys", "location": { "state": "ZZ", "zip": "1" }
            """));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = ErrorsOf(await JsonAsync(response));
        Assert.Contains(KindMessage, errors);
        Assert.Contains(CategoryMessage, errors);
        Assert.Contains(StateMessage, errors);
        Assert.Contains(ZipMessage, errors);
        await AssertNothingStoredAsync(owner);
    }

    [Fact]
    public async Task T10_03_EmptyStrings_CountAsLeftOut()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var body = await CreateAsync(owner.Client, Body(extra: """
            "kind": "", "category": "  ", "location": { "state": "", "city": "", "zip": "" }
            """));

        Assert.Equal("single", body.GetProperty("kind").GetString());
        Assert.Equal("other", body.GetProperty("category").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("location").ValueKind);
    }

    // ---- T10-06: search shows Active listings only -------------------------------------

    [Fact]
    public async Task T10_06_Search_OverOneListingInEachStatus_ReturnsOnlyTheActiveOne()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = $"lamp{Guid.NewGuid():N}";
        var ids = new Dictionary<ListingStatus, Guid>();
        foreach (var status in Enum.GetValues<ListingStatus>())
        {
            ids[status] = await CreateIdAsync(owner.Client, Body(name: $"Brass {word} {status}"));
        }

        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Held, ListingStatus.Reserved, ListingStatus.Completed })
        {
            await SetStatusAsync(_factory, ids[status], status);
        }

        await SetRemovedAsync(_factory, ids[ListingStatus.Removed]);

        var found = await SearchAsync(searcher, word);
        Assert.Equal([ids[ListingStatus.Active]], found);

        // Back to Active (the resume of T10c, set here in the database), the paused one is found again.
        await SetStatusAsync(_factory, ids[ListingStatus.Paused], ListingStatus.Active);
        Assert.Equal(
            new[] { ids[ListingStatus.Active], ids[ListingStatus.Paused] }.Order().ToArray(),
            (await SearchAsync(searcher, word)).Order().ToArray());
    }

    [Fact]
    public async Task T10_06_TheSearchAnswer_KeepsItsFields()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = $"kayak{Guid.NewGuid():N}";
        await CreateAsync(owner.Client, Body(name: $"Sea {word}", extra: """
            "kind": "repeatable", "category": "goods", "location": { "state": "WA", "city": "Seattle", "zip": "98101" }
            """));

        using var response = await searcher.Client.GetAsync($"/search/artifacts?q={word}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = Assert.Single((await JsonAsync(response)).GetProperty("results").EnumerateArray());
        Assert.Equal(
            new[] { "createdAt", "entities", "id", "intent", "locations", "timePeriods", "values" },
            result.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    // ---- T10-07: the owner's read and list show the status --------------------------------

    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_07_TheOwnersReadAndList_ShowTheStatus_AndTheReadCarriesTheVersionInETag(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, status);
        await ReadAsync(_factory, db => db.Artifacts
            .Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, 3u)));

        using var read = await owner.Client.GetAsync($"/artifacts/{id}");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"3\"", read.Headers.ETag?.Tag);
        var body = await JsonAsync(read);
        Assert.Equal(status.ToString(), body.GetProperty("status").GetString());
        Assert.Equal(3u, body.GetProperty("version").GetUInt32());

        using var list = await owner.Client.GetAsync("/artifacts");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var item = Assert.Single((await JsonAsync(list)).EnumerateArray());
        Assert.Equal(id, item.GetProperty("id").GetGuid());
        Assert.Equal(status.ToString(), item.GetProperty("status").GetString());
    }

    [Fact]
    public async Task T10_07_ANewListing_ReadsAsActive_WithETagZero()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);

        using var read = await owner.Client.GetAsync($"/artifacts/{id}");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"0\"", read.Headers.ETag?.Tag);
        Assert.Equal("Active", (await JsonAsync(read)).GetProperty("status").GetString());
    }

    // The soft delete that exists today (the admin's), with the T10 status kept in its column.
    [Fact]
    public async Task T10_07_ASoftDeletedListing_Is404ToItsOwner_AndItsStatusColumnIsKept()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, ListingStatus.Paused);
        await ReadAsync(_factory, async db =>
        {
            var listing = await db.Artifacts.SingleAsync(a => a.Id == id);
            Assert.True(listing.SoftDelete(DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        });

        using var read = await owner.Client.GetAsync($"/artifacts/{id}");

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(ListingStatus.Removed, row.Status);
        Assert.NotNull(row.DeletedAt);
    }

    // ---- helpers ------------------------------------------------------------------------

    private static void AssertLocation(JsonElement body, string state, string? city, string? zip)
    {
        var location = body.GetProperty("location");
        Assert.Equal(JsonValueKind.Object, location.ValueKind);
        Assert.Equal(state, location.GetProperty("state").GetString());
        AssertNullableString(city, location.GetProperty("city"));
        AssertNullableString(zip, location.GetProperty("zip"));
        Assert.Equal(["city", "state", "zip"], location.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    private static void AssertNullableString(string? expected, JsonElement actual)
    {
        if (expected is null)
            Assert.Equal(JsonValueKind.Null, actual.ValueKind);
        else
            Assert.Equal(expected, actual.GetString());
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string message)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        Assert.Equal([message], ErrorsOf(JsonDocument.Parse(text).RootElement));
    }

    private static string?[] ErrorsOf(JsonElement problem)
        => problem.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToArray();

    private async Task AssertNothingStoredAsync(ListingParty owner)
    {
        using var list = await owner.Client.GetAsync("/artifacts");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Empty((await JsonAsync(list)).EnumerateArray());
        Assert.Equal(0, await ReadAsync(_factory, db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == owner.Sub)));
    }

    private static async Task<Guid[]> SearchAsync(ListingParty searcher, string word)
    {
        using var response = await searcher.Client.GetAsync($"/search/artifacts?q={word}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("id").GetGuid())
            .ToArray();
    }
}
