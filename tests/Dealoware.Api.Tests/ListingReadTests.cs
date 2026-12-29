using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PhotoTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T28-19 (E2.1, E3.10): the reads a website's pages need: one listing of somebody else, the
/// caller's own listings in short, and the listing and the standing of each negotiation: who may read
/// what, the one 404 of everything else, and that no answer names a listing's owner. CI runs them on
/// both databases by their name.
/// </summary>
[Collection("WebAppTests")]
public class ListingReadTests(PhotoHost host) : IClassFixture<PhotoHost>
{
    private static readonly string[] ListingMembers =
        ["id", "entities", "intent", "values", "locations", "timePeriods", "createdAt", "cover", "photoCount", "photos", "canNegotiate", "negotiationId"];

    private static readonly string[] SummaryMembers =
        ["id", "name", "status", "onHold", "intent", "values", "cover", "photoCount", "createdAt"];

    private static string PathOf(Guid listing) => $"/search/artifacts/{listing}";

    private static async Task<JsonElement> ReadOkAsync(HttpClient caller, string path)
    {
        using var response = await caller.GetAsync(path);
        return await AnswerAsync(HttpStatusCode.OK, response);
    }

    /// <summary>The one 404 of everything the caller may not see: no body, and the same headers.</summary>
    private static async Task<string> NotFoundAsync(HttpClient caller, Guid listing)
    {
        using var response = await caller.GetAsync(PathOf(listing));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        return string.Join('|', response.Headers.Concat(response.Content.Headers).Select(h => h.Key).Order(StringComparer.Ordinal));
    }

    private static (bool CanNegotiate, Guid? Negotiation) StandOf(JsonElement read)
        => (read.GetProperty("canNegotiate").GetBoolean(),
            read.GetProperty("negotiationId") is { ValueKind: JsonValueKind.String } id ? id.GetGuid() : null);

    // ---- One listing of somebody else ----

    [Fact]
    public async Task T28_19_WhoMayReadOneListing_InEachStatus_OnHold_AndRemoved_AndTheRestIsOne404()
    {
        var owner = await RegisterAsync(host, "owner");
        var party = await RegisterAsync(host, "party");
        var stranger = await RegisterAsync(host, "stranger");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(party.Client, listing);
        var unknown = await NotFoundAsync(stranger.Client, Guid.NewGuid());

        Assert.Equal((true, negotiation), StandOf(await ReadOkAsync(party.Client, PathOf(listing))));
        Assert.Equal((true, null), StandOf(await ReadOkAsync(stranger.Client, PathOf(listing))));
        Assert.Equal(unknown, await NotFoundAsync(owner.Client, listing));

        // Not on offer: its party reads it, and nobody else; the answer has no status and no reason.
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Reserved, ListingStatus.Completed })
        {
            await SetStatusAsync(host, listing, status);
            var read = await ReadOkAsync(party.Client, PathOf(listing));
            Assert.Equal(ListingMembers, read.EnumerateObject().Select(p => p.Name));
            Assert.Equal((false, negotiation), StandOf(read));
            Assert.Equal(unknown, await NotFoundAsync(stranger.Client, listing));
            Assert.Equal(unknown, await NotFoundAsync(owner.Client, listing));
        }

        await SetStatusAsync(host, listing, ListingStatus.Held);
        foreach (var caller in new[] { party, stranger, owner })
            Assert.Equal(unknown, await NotFoundAsync(caller.Client, listing));

        // A closed negotiation leaves the read, and is no longer the one to go on with.
        await SetStatusAsync(host, listing, ListingStatus.Active);
        await OkAsync(CloseAsync(party.Client, negotiation));
        Assert.Equal((true, null), StandOf(await ReadOkAsync(party.Client, PathOf(listing))));
        await SetStatusAsync(host, listing, ListingStatus.Paused);
        Assert.Equal((false, null), StandOf(await ReadOkAsync(party.Client, PathOf(listing))));

        await SetRemovedAsync(host, listing);
        foreach (var caller in new[] { party, stranger, owner })
            Assert.Equal(unknown, await NotFoundAsync(caller.Client, listing));

        using var nobody = host.CreateClient();
        using var unsigned = await nobody.GetAsync(PathOf(listing));
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
    }

    /// <summary>A Paused listing with an open hold keeps its status, and is on hold all the same.</summary>
    [Fact]
    public async Task T28_19_AnOpenHoldOnAPausedListing_HidesItFromItsParty_UntilItsRelease()
    {
        var owner = await RegisterAsync(host, "owner");
        var party = await RegisterAsync(host, "party");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(party.Client, listing);
        await PauseOkAsync(owner.Client, listing);
        await HoldByEditAsync(host, owner.Client, listing);
        Assert.Equal(ListingStatus.Paused, (await ListingAsync(host, listing)).StoredStatus);

        await NotFoundAsync(party.Client, listing);
        var item = await SummaryAsync(owner.Client, listing);
        Assert.Equal(("Paused", true), (item.GetProperty("status").GetString(), item.GetProperty("onHold").GetBoolean()));
        Assert.Equal(("(null)", false), NameAndMine(await ReadOkAsync(party.Client, $"/negotiations/{negotiation}")));
        Assert.Equal(("Listing item", true), NameAndMine(await ReadOkAsync(owner.Client, $"/negotiations/{negotiation}")));

        await ReleaseOkAsync(host, listing);
        Assert.Equal((false, negotiation), StandOf(await ReadOkAsync(party.Client, PathOf(listing))));
        Assert.False((await SummaryAsync(owner.Client, listing)).GetProperty("onHold").GetBoolean());
    }

    /// <summary>The search's rule holds for one listing too: a suspended owner's is no longer on offer.</summary>
    [Fact]
    public async Task T28_19_ASuspendedOwnersListing_Is404ForAStranger_AsInTheSearch()
    {
        var owner = await RegisterAsync(host, "owner");
        var party = await RegisterAsync(host, "party");
        var stranger = await RegisterAsync(host, "stranger");
        var listing = await CreateIdAsync(owner.Client);
        await StartIdAsync(party.Client, listing);
        await SuspensionTestSupport.SuspendAsync(host, owner.Sub);

        await NotFoundAsync(stranger.Client, listing);
        Assert.False((await ReadOkAsync(party.Client, PathOf(listing))).GetProperty("canNegotiate").GetBoolean());
    }

    [Fact]
    public async Task T28_19_ANegotiationPastItsEndTime_IsNotTheOneToGoOnWith()
    {
        var owner = await RegisterAsync(host, "owner");
        var party = await RegisterAsync(host, "party");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(party.Client, listing);
        Assert.Equal((true, negotiation), StandOf(await ReadOkAsync(party.Client, PathOf(listing))));

        await SetEndsAtAsync(host, negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

        Assert.Equal((true, null), StandOf(await ReadOkAsync(party.Client, PathOf(listing))));
    }

    /// <summary>
    /// The first nine members are the search result's own, the photos the list's own; a party sees
    /// photos only while a search would show the listing. No answer names the owner.
    /// </summary>
    [Fact]
    public async Task T28_19_OneListing_IsTheSearchsResult_WithItsPhotos_AndNeverItsOwner()
    {
        var owner = await RegisterAsync(host, "owner");
        var party = await RegisterAsync(host, "party");
        var word = "reads" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word, extra: """
            "values": [ { "amount": 450.25, "currency": "USD" } ], "locations": [ "Austin" ],
            "timePeriods": [ { "start": "2027-01-01T00:00:00+00:00", "end": "2027-02-01T00:00:00+00:00" } ]
            """));
        await StartIdAsync(party.Client, listing);
        Guid[] photos = [await AddAsync(host, owner.Client, listing), await AddAsync(host, owner.Client, listing)];

        var read = await ReadOkAsync(party.Client, PathOf(listing));
        var found = Assert.Single(
            (await ReadOkAsync(party.Client, $"/search/artifacts?q={word}")).GetProperty("results").EnumerateArray().ToArray(),
            r => r.GetProperty("id").GetGuid() == listing);

        Assert.Equal(ListingMembers, read.EnumerateObject().Select(p => p.Name));
        Assert.Equal(ListingMembers[..9], found.EnumerateObject().Select(p => p.Name));
        foreach (var member in ListingMembers[..9].Where(m => m != "cover"))
            Assert.Equal(found.GetProperty(member).GetRawText(), read.GetProperty(member).GetRawText());
        Assert.Equal(photos, read.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("photoId").GetGuid()));
        Assert.Equal(
            (await ListAsync(party.Client, listing)).Select(MembersOf),
            read.GetProperty("photos").EnumerateArray().Select(MembersOf));
        Assert.Equal(read.GetProperty("photos")[0].GetProperty("small").GetProperty("url").GetString(), read.GetProperty("cover").GetString());
        await AssertNoOwnerAsync(owner, read);

        await PauseOkAsync(owner.Client, listing);
        read = await ReadOkAsync(party.Client, PathOf(listing));
        Assert.Empty(read.GetProperty("photos").EnumerateArray());
        Assert.Equal((JsonValueKind.Null, 0), (read.GetProperty("cover").ValueKind, read.GetProperty("photoCount").GetInt32()));
        Assert.Equal(word, read.GetProperty("entities")[0].GetProperty("name").GetString());
        await AssertNoOwnerAsync(owner, read);

        static string MembersOf(JsonElement photo)
            => string.Join(',', photo.EnumerateObject().Select(p => p.Name)) + photo.GetProperty("photoId") + photo.GetProperty("cover")
               + photo.GetProperty("large").GetProperty("width") + photo.GetProperty("small").GetProperty("width");
    }

    private async Task AssertNoOwnerAsync(ListingParty owner, JsonElement answer)
    {
        var row = await host.ReadAsync(db => db.Participants.AsNoTracking().SingleAsync(p => p.Sub == owner.Sub));
        var text = answer.GetRawText();
        foreach (var secret in new[] { owner.Sub, row.Id.ToString("D"), row.Id.ToString("N"), row.DisplayName })
        {
            Assert.False(string.IsNullOrEmpty(secret));
            Assert.DoesNotContain(secret!, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("owner", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("participant", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("status", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T28_19_WhenNoAddressCanBeSigned_EachRead_StillAnswers_AndSaysThereArePhotos()
    {
        await using var engine = new PhotoHost();
        var owner = await RegisterAsync(engine, "owner");
        var party = await RegisterAsync(engine, "party");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(party.Client, listing);
        await AddAsync(engine, owner.Client, listing);
        engine.Store.Before = (call, _, _) => call == HookedPhotoStore.Sign ? Task.FromException(Down()) : Task.CompletedTask;

        var read = await ReadOkAsync(party.Client, PathOf(listing));
        Assert.Equal(
            (JsonValueKind.Null, JsonValueKind.Null, 1),
            (read.GetProperty("photos").ValueKind, read.GetProperty("cover").ValueKind, read.GetProperty("photoCount").GetInt32()));
        var item = await SummaryAsync(owner.Client, listing);
        Assert.Equal((JsonValueKind.Null, 1), (item.GetProperty("cover").ValueKind, item.GetProperty("photoCount").GetInt32()));
        Assert.Equal(JsonValueKind.Null, (await ReadOkAsync(party.Client, $"/negotiations/{negotiation}")).GetProperty("listing").GetProperty("cover").ValueKind);
    }

    /// <summary>It reads one row by its ID, so it uses up none of the caller's searches.</summary>
    [Fact]
    public async Task T28_19_OneListing_IsNotCountedAsASearch()
    {
        await using var engine = new PhotoHost();
        var owner = await RegisterAsync(engine, "owner");
        var reader = await RegisterAsync(engine, "reader");
        var listing = await CreateIdAsync(owner.Client);

        await ReadOkAsync(reader.Client, PathOf(listing));
        Assert.Empty(await SpeedTestSupport.CountersAsync(engine, SpeedWindow.SearchesKind));

        await ReadOkAsync(reader.Client, "/search/artifacts?q=item");
        Assert.Single(await SpeedTestSupport.CountersAsync(engine, SpeedWindow.SearchesKind));
    }

    // ---- The caller's own listings in short ----

    /// <summary>The caller's one listing of that ID among its first page.</summary>
    private static async Task<JsonElement> SummaryAsync(HttpClient owner, Guid listing)
        => Assert.Single(
            (await ReadOkAsync(owner, "/artifacts/summaries")).GetProperty("items").EnumerateArray().ToArray(),
            l => l.GetProperty("id").GetGuid() == listing);

    [Fact]
    public async Task T28_19_TheShortList_IsTheCallersOwn_InPages_NewestFirst_WithoutTheRemoved()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        await CreateIdAsync(other.Client);
        var empty = await ReadOkAsync(owner.Client, "/artifacts/summaries");
        Assert.Equal(["items", "nextCursor"], empty.EnumerateObject().Select(p => p.Name));
        Assert.Equal((0, JsonValueKind.Null), (empty.GetProperty("items").GetArrayLength(), empty.GetProperty("nextCursor").ValueKind));

        var made = new List<Guid>();
        for (var i = 0; i < 26; i++)
            made.Add(await CreateIdAsync(owner.Client, Body($"Item {i:00}")));
        var removed = made[24];
        await SetRemovedAsync(host, removed);
        var expected = Enumerable.Reverse(made).Where(id => id != removed).ToList();
        await CreateIdAsync(owner.Client, Body("Newest"));

        // 25 when the call names no limit: 26 are left.
        var first = await ReadOkAsync(owner.Client, "/artifacts/summaries");
        Assert.Equal(25, first.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.String, first.GetProperty("nextCursor").ValueKind);

        var all = new List<Guid>();
        var pages = 0;
        for (var path = "/artifacts/summaries?limit=10"; path is not null; pages++)
        {
            var page = await ReadOkAsync(owner.Client, path);
            Assert.All(page.GetProperty("items").EnumerateArray(), l => Assert.Equal(SummaryMembers, l.EnumerateObject().Select(p => p.Name)));
            all.AddRange(page.GetProperty("items").EnumerateArray().Select(l => l.GetProperty("id").GetGuid()));
            path = page.GetProperty("nextCursor").GetString() is { } next ? $"/artifacts/summaries?limit=10&cursor={Uri.EscapeDataString(next)}" : null;
        }

        Assert.Equal(3, pages);
        Assert.Equal(expected, all.Skip(1));
        Assert.Equal((await ReadOkAsync(owner.Client, "/artifacts")).GetArrayLength(), all.Count);

        foreach (var (query, error) in new[]
                 {
                     ("limit=0", "limit must be from 1 to 100."), ("limit=101", "limit must be from 1 to 100."),
                     ("limit=x", "limit must be from 1 to 100."), ("cursor=not-a-cursor", "The cursor is not valid.")
                 })
        {
            using var refused = await owner.Client.GetAsync($"/artifacts/summaries?{query}");
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.BadRequest, error);
        }

        using var nobody = host.CreateClient();
        using var unsigned = await nobody.GetAsync("/artifacts/summaries");
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
    }

    [Fact]
    public async Task T28_19_AShortListing_HasItsName_StatusPriceAndCover()
    {
        var owner = await RegisterAsync(host, "owner");
        // Several parts: the first in the alphabet, whatever their order and their case.
        var listing = await CreateIdAsync(owner.Client, """
            {
              "entities": [ { "name": "wheel", "description": "w" }, { "name": "Zebra", "description": "z" }, { "name": "anvil", "description": "a" }, { "name": "Bell", "description": "b" } ],
              "intent": "sell",
              "values": [ { "amount": 12.5, "currency": "USD" } ]
            }
            """);
        await AddAsync(host, owner.Client, listing);

        var item = await SummaryAsync(owner.Client, listing);
        Assert.Equal(
            ("anvil", "Active", false, "sell", 1),
            (item.GetProperty("name").GetString(), item.GetProperty("status").GetString(), item.GetProperty("onHold").GetBoolean(),
                item.GetProperty("intent").GetString(), item.GetProperty("photoCount").GetInt32()));
        Assert.NotEmpty(host.Store.Files.Open(item.GetProperty("cover").GetString()!)!);
        var price = Assert.Single(item.GetProperty("values").EnumerateArray());
        Assert.Equal((12.5m, "USD"), (price.GetProperty("amount").GetDecimal(), price.GetProperty("currency").GetString()));

        // Its owner sees its photos in every status, and that it is on hold.
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Reserved, ListingStatus.Completed, ListingStatus.Held })
        {
            await SetStatusAsync(host, listing, status);
            item = await SummaryAsync(owner.Client, listing);
            Assert.Equal((status.ToString(), status == ListingStatus.Held), (item.GetProperty("status").GetString(), item.GetProperty("onHold").GetBoolean()));
            Assert.Equal((JsonValueKind.String, 1), (item.GetProperty("cover").ValueKind, item.GetProperty("photoCount").GetInt32()));
        }
    }

    [Theory]
    [InlineData("anvil", "wheel", "anvil", "Bell")]
    [InlineData("Anvil", "anvil", "Anvil")]
    [InlineData("Bell", "Bell")]
    public void T28_19_AListingsName_IsTheFirstInTheAlphabet(string expected, params string[] parts)
    {
        Assert.Equal(expected, ListingName.Of(parts));
        Assert.Equal(expected, ListingName.Of(parts.Reverse()));
    }

    // ---- The listing and the standing of a negotiation ----

    private static (string Name, bool Mine) NameAndMine(JsonElement negotiation)
    {
        var listing = negotiation.GetProperty("listing");
        Assert.Equal(["name", "cover", "mine"], listing.EnumerateObject().Select(p => p.Name));
        return (listing.GetProperty("name").GetString() ?? "(null)", listing.GetProperty("mine").GetBoolean());
    }

    /// <summary>The standing as <c>mine/theirs/agreed</c>, each its amount and currency, or a dash.</summary>
    private static string StandingOf(JsonElement negotiation)
    {
        var standing = negotiation.GetProperty("standing");
        Assert.Equal(["myOpenOffer", "theirOpenOffer", "agreed"], standing.EnumerateObject().Select(p => p.Name));
        return string.Join('/', standing.EnumerateObject().Select(p =>
        {
            if (p.Value.ValueKind == JsonValueKind.Null)
                return "-";
            Assert.Equal(["amount", "currency"], p.Value.EnumerateObject().Select(m => m.Name));
            return p.Value.GetProperty("amount").ValueKind == JsonValueKind.Null
                ? "terms"
                : $"{p.Value.GetProperty("amount").GetDecimal():0.##} {p.Value.GetProperty("currency").GetString()}";
        }));
    }

    /// <summary>One negotiation as its party reads it alone and in the list, which agree on both new members.</summary>
    private static async Task<JsonElement> BothReadsAsync(ListingParty party, Guid negotiation)
    {
        var one = await ReadOkAsync(party.Client, $"/negotiations/{negotiation}");
        var listed = Assert.Single(
            (await ReadOkAsync(party.Client, "/negotiations")).GetProperty("items").EnumerateArray().ToArray(),
            n => n.GetProperty("id").GetGuid() == negotiation);
        Assert.Equal(NameAndMine(one), NameAndMine(listed));
        Assert.Equal(one.GetProperty("listing").GetProperty("cover").ValueKind, listed.GetProperty("listing").GetProperty("cover").ValueKind);
        Assert.Equal(StandingOf(one), StandingOf(listed));
        // The offers themselves stay in the one read, as before, where there are any.
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("offers").ValueKind);
        return one;
    }

    [Fact]
    public async Task T28_19_ANegotiation_NamesItsListing_AndWhereItStands_ForEachSide()
    {
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body("Blue kayak"));
        await AddAsync(host, owner.Client, listing);

        // The start's answer is as it was.
        using var started = await StartAsync(buyer.Client, listing);
        var start = await AnswerAsync(HttpStatusCode.Created, started);
        var negotiation = start.GetProperty("id").GetGuid();
        AssertNoneOfTheTwo(start);

        async Task AssertAsync(string ownersStanding, string buyersStanding, string buyersName = "Blue kayak", bool buyersCover = true, string ownersName = "Blue kayak", bool ownersCover = true)
        {
            var (owners, buyers) = (await BothReadsAsync(owner, negotiation), await BothReadsAsync(buyer, negotiation));
            Assert.Equal((ownersStanding, buyersStanding), (StandingOf(owners), StandingOf(buyers)));
            Assert.Equal(((ownersName, true), (buyersName, false)), (NameAndMine(owners), NameAndMine(buyers)));
            Assert.Equal((ownersCover, buyersCover), (HasCover(owners), HasCover(buyers)));
        }

        static bool HasCover(JsonElement n) => n.GetProperty("listing").GetProperty("cover").ValueKind == JsonValueKind.String;

        await AssertAsync("-/-/-", "-/-/-");
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 1100m));
        await AssertAsync("1100 USD/-/-", "-/1100 USD/-");
        var second = await CreatedIdAsync(buyer.Client.PostAsJsonAsync($"/negotiations/{negotiation}/offers", new { terms = "Collected in person" }));
        await AssertAsync("1100 USD/terms/-", "terms/1100 USD/-");
        await OkAsync(buyer.Client.PostAsync($"/offers/{second}/withdraw", null));
        await AssertAsync("1100 USD/-/-", "-/1100 USD/-");

        // Paused by its owner: the name stays for the party, the cover does not (T23's rule).
        await PauseOkAsync(owner.Client, listing);
        await AssertAsync("1100 USD/-/-", "-/1100 USD/-", buyersCover: false);
        await ResumeOkAsync(owner.Client, listing);

        // The deal: the accepted offer, and none open.
        await OkAsync(AcceptAsync(buyer.Client, offer));
        await AssertAsync("-/-/1100 USD", "-/-/1100 USD", buyersCover: false);

        await SetStatusAsync(host, listing, ListingStatus.Held);
        await AssertAsync("-/-/1100 USD", "-/-/1100 USD", buyersName: "(null)", buyersCover: false);

        // Removed: neither side sees it any more, and each still knows whose it was.
        await SetRemovedAsync(host, listing);
        await AssertAsync("-/-/1100 USD", "-/-/1100 USD", buyersName: "(null)", buyersCover: false, ownersName: "(null)", ownersCover: false);
    }

    [Fact]
    public async Task T28_19_NoOtherAnswerOfANegotiation_HasTheTwo()
    {
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);

        using var closed = await CloseAsync(buyer.Client, negotiation);

        AssertNoneOfTheTwo(await AnswerAsync(HttpStatusCode.OK, closed));
        Assert.Equal("-/-/-", StandingOf(await BothReadsAsync(owner, negotiation)));
    }

    private static void AssertNoneOfTheTwo(JsonElement answer)
    {
        Assert.False(answer.TryGetProperty("listing", out _));
        Assert.False(answer.TryGetProperty("standing", out _));
    }

    /// <summary>A page of the list costs the same number of statements, whatever its size.</summary>
    [Fact]
    public async Task T28_19_ThePageOfNegotiations_ReadsItsListingsAndOffers_ByAFixedNumberOfStatements()
    {
        await using var engine = new PhotoHost();
        var owner = await RegisterAsync(engine, "owner");
        var buyer = await RegisterAsync(engine, "buyer");
        async Task<int> StatementsAsync()
        {
            engine.Commands.Start();
            await ReadOkAsync(buyer.Client, "/negotiations");
            return engine.Commands.Stop().Count(t => t.Contains("\"Artifacts\"", StringComparison.Ordinal) || t.Contains("\"Offers\"", StringComparison.Ordinal)
                                                    || t.Contains("\"SubjectEntities\"", StringComparison.Ordinal) || t.Contains("\"ListingPhotos\"", StringComparison.Ordinal));
        }

        async Task OneMoreAsync()
        {
            var listing = await CreateIdAsync(owner.Client);
            await AddAsync(engine, owner.Client, listing);
            await CreatedIdAsync(PlaceAsync(owner.Client, await StartIdAsync(buyer.Client, listing), 10m));
        }

        await OneMoreAsync();
        var ofOne = await StatementsAsync();
        await OneMoreAsync();
        await OneMoreAsync();

        Assert.InRange(ofOne, 4, 6);
        Assert.Equal(ofOne, await StatementsAsync());
    }

    // ---- An assistant key ----

    [Fact]
    public async Task T28_19_AnAssistantKey_IsRefusedAtEachRead_AndAPassIsTaken()
    {
        await using var engine = new PlatformTestHost();
        var owner = await PlatformTestSupport.PlatformPartyAsync(engine);
        var buyer = await PlatformTestSupport.PlatformPartyAsync(engine);
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        using var assistant = PlatformTestSupport.KeyClient(engine, (await PlatformTestSupport.CreateBotAsync(engine, buyer.Sub, "assistant")).ApiKey);
        var pass = await PlatformTestSupport.IssuePassAsync(engine, buyer.Sub, PlatformTestSupport.NewSession());

        foreach (var path in new[] { PathOf(listing), "/artifacts/summaries", $"/negotiations/{negotiation}", "/negotiations" })
        {
            using var refused = await assistant.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            using var taken = await PlatformTestSupport.WithPassAsync(engine, pass, HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        }
    }
}
