using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// PostgreSQL cannot hold the character U+0000 in text, neither stored nor as a query parameter,
/// so a request text holding it that reached the database was a 500. Each such field is refused
/// first, with its route's usual 400 (or the answer the route gives any key or ID of no one), and
/// nothing is stored. On both databases: the PostgreSQL CI job runs this class by name, which is
/// where the 500 was. The free-text locations and facts are stored as JSON, where it is escaped:
/// they keep it. A lone UTF-16 surrogate (strategy name and body, <c>callerIntent</c>) is no 500;
/// what is stored is written to the test's output.
/// </summary>
[Collection("WebAppTests")]
public class TextNulTests
{
    private const string Nul = "a\0b";
    private const string AdminGenericDeny = """{"error":"BadRequest"}""";

    private readonly IsolatedWebApplicationFactory _factory;
    private readonly ITestOutputHelper _output;

    public TextNulTests(IsolatedWebApplicationFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    private Task<ListingParty> PartyAsync(string role) => RegisterAsync(_factory, role);

    private static string[] ErrorsOf(JsonElement body) =>
        body.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static async Task<JsonElement> BadRequestAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string CodePoints(string? text) => text is null
        ? "(null)"
        : string.Join(" ", text.Select(c => "U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture)));

    // ---- Listings: create and edit ----------------------------------------------------------------

    private static string ListingWithNul() => JsonSerializer.Serialize(new
    {
        entities = new[]
        {
            new
            {
                name = Nul,
                description = Nul,
                properties = new[] { new { name = Nul, type = Nul, value = Nul } },
            },
        },
        intent = "sell\0",
        values = new[] { new { amount = 10m, currency = "US\0" } },
        location = new { state = "TX", city = Nul },
    });

    private static readonly string[] ListingFaults =
    [
        StoredText.NulFault("Entities[0]: Name"),
        StoredText.NulFault("Entities[0]: Description"),
        StoredText.NulFault("Entities[0].Properties[0]: Name"),
        StoredText.NulFault("Entities[0].Properties[0]: Type"),
        StoredText.NulFault("Entities[0].Properties[0]: Value"),
        StoredText.NulFault("Intent"),
        StoredText.NulFault("Values[0]: Currency"),
        StoredText.NulFault("Location city"),
    ];

    [Fact]
    public async Task Listing_CreateAndEdit_WithU0000_InEachStoredText_Are400_EveryFaultListed_NothingStored()
    {
        var owner = await PartyAsync("nul-listing");

        using (var create = await PostJsonAsync(owner.Client, "/artifacts", ListingWithNul()))
            Assert.Equal(ListingFaults, ErrorsOf(await BadRequestAsync(create)));
        Assert.Equal(0, await ReadAsync(_factory, db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == owner.Sub)));

        var id = await CreateIdAsync(owner.Client);
        using (var edit = await EditAsync(owner.Client, id, ListingWithNul(), Tag(0)))
            Assert.Equal(ListingFaults, ErrorsOf(await BadRequestAsync(edit)));
        var stored = await ListingWithContentAsync(_factory, id);
        Assert.Equal(0u, stored.Version);
        Assert.Equal("sell", stored.Intent);
        Assert.Equal("Listing item", Assert.Single(stored.Entities).Name);
    }

    [Fact]
    public async Task Listing_LocationsAndFacts_AreStoredAsJson_SoU0000IsKept_NotRefused()
    {
        var owner = await PartyAsync("nul-json");
        var created = await CreateAsync(owner.Client, JsonSerializer.Serialize(new
        {
            entities = new[] { new { name = "Item", facts = new[] { Nul } } },
            intent = "sell",
            locations = new[] { Nul },
        }));

        var stored = await ListingWithContentAsync(_factory, created.GetProperty("id").GetGuid());
        Assert.Equal([Nul], stored.Locations);
        Assert.Equal([Nul], Assert.Single(stored.Entities).Facts);
    }

    // ---- Offers and counters ---------------------------------------------------------------------

    [Fact]
    public async Task Offer_PlaceAndCounter_WithU0000_InCurrencyOrTerms_Are400_NothingStored()
    {
        var owner = await PartyAsync("nul-seller");
        var buyer = await PartyAsync("nul-buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);

        using (var place = await buyer.Client.PostAsJsonAsync($"/negotiations/{negotiation}/offers", new { amount = 5m, currency = "U\0D", terms = Nul }))
            Assert.Equal([StoredText.NulFault("Currency"), OfferTerms.HasNul], ErrorsOf(await BadRequestAsync(place)));
        Assert.Equal(0, await ReadAsync(_factory, db => db.Offers.CountAsync(o => o.NegotiationId == negotiation)));

        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 5m));
        using (var counter = await owner.Client.PostAsJsonAsync($"/offers/{offer}/counter", new { amount = 6m, currency = "USD", terms = Nul }))
            Assert.Equal([OfferTerms.HasNul], ErrorsOf(await BadRequestAsync(counter)));
        Assert.Equal(1, await ReadAsync(_factory, db => db.Offers.CountAsync(o => o.NegotiationId == negotiation)));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, offer)).Status);
    }

    [Fact]
    public async Task Strategy_AcceptedTerm_WithU0000_IsStoredAsJson_SoItIsKept_NotRefused()
    {
        var owner = await PartyAsync("nul-strategy");
        using var create = await PostJsonAsync(owner.Client, "/strategies", JsonSerializer.Serialize(new
        {
            name = "TEST strategy",
            strategyBody = "Open at the asking price.",
            guardrails = new { acceptedTerms = new[] { Nul } },
        }));

        var text = await create.Content.ReadAsStringAsync();
        Assert.True(create.StatusCode == HttpStatusCode.Created, $"expected 201, got {(int)create.StatusCode}: {text}");
        var id = JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
        using var read = await owner.Client.GetAsync($"/strategies/{id}");
        var body = JsonDocument.Parse(await read.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal([Nul], body.GetProperty("guardrails").GetProperty("acceptedTerms").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    // ---- Profile, register, keys and token IDs -------------------------------------------------

    [Theory]
    [InlineData("displayName")]
    [InlineData("loginEmail")]
    [InlineData("contactEmail")]
    public async Task Profile_Patch_WithU0000_Is400_ProblemDetails_NothingChanged(string field)
    {
        var party = await PartyAsync("nul-profile");
        var before = await ReadAsync(_factory, db => db.Participants.AsNoTracking().SingleAsync(p => p.Sub == party.Sub));

        using var patch = await party.Client.PatchAsync("/profile", new StringContent(
            JsonSerializer.Serialize(new Dictionary<string, string> { [field] = "x\0@example.com" }), Encoding.UTF8, "application/json"));

        Assert.Equal(StoredText.NulFault(field), (await BadRequestAsync(patch)).GetProperty("title").GetString());
        var after = await ReadAsync(_factory, db => db.Participants.AsNoTracking().SingleAsync(p => p.Sub == party.Sub));
        Assert.Equal((before.DisplayName, before.LoginEmail, before.ContactEmail), (after.DisplayName, after.LoginEmail, after.ContactEmail));
    }

    [Fact]
    public async Task Register_DisplayName_WithU0000_Is400_ProblemDetails_NoParticipantMade()
    {
        var count = await ReadAsync(_factory, db => db.Participants.CountAsync());
        using var register = await _factory.CreateClient().PostAsJsonAsync("/auth/register", new { displayName = Nul });

        Assert.Equal(StoredText.NulFault("displayName"), (await BadRequestAsync(register)).GetProperty("title").GetString());
        Assert.Equal(count, await ReadAsync(_factory, db => db.Participants.CountAsync()));
    }

    [Fact]
    public async Task Token_And_Revoke_AKeyOrTokenIdHoldingU0000_IsAnsweredAsAKeyOrIdOfNoOne()
    {
        var party = await PartyAsync("nul-keys");
        const string key = "dlw_ab\0c_secret";

        using (var token = await _factory.CreateClient().PostAsJsonAsync("/auth/token", new { apiKey = key }))
            Assert.Equal(HttpStatusCode.Unauthorized, token.StatusCode);

        using (var revokeKey = await party.Client.PostAsJsonAsync("/auth/revoke", new { apiKey = key }))
            Assert.Equal("Invalid API key format", (await BadRequestAsync(revokeKey)).GetProperty("title").GetString());

        // U+0000 only in the secret: the prefix is looked up as before, the key does not match,
        // so the answers are the ones they were (the secret never reaches the database).
        var parts = party.ApiKey.Split('_');
        var secretOnly = $"{parts[0]}_{parts[1]}_x\0{string.Join("_", parts.Skip(2))}";
        using (var token = await _factory.CreateClient().PostAsJsonAsync("/auth/token", new { apiKey = secretOnly }))
            Assert.Equal(HttpStatusCode.Unauthorized, token.StatusCode);
        using (var revokeSecret = await party.Client.PostAsJsonAsync("/auth/revoke", new { apiKey = secretOnly }))
            Assert.Equal("API key not found or already revoked", (await BadRequestAsync(revokeSecret)).GetProperty("title").GetString());

        var revoked = await ReadAsync(_factory, db => db.RevokedTokens.CountAsync());
        using (var revokeToken = await party.Client.PostAsJsonAsync("/auth/revoke", new { tokenJti = Nul }))
            Assert.Equal(HttpStatusCode.NoContent, revokeToken.StatusCode);
        Assert.Equal(revoked, await ReadAsync(_factory, db => db.RevokedTokens.CountAsync()));

        // The caller's key still works: nothing was revoked.
        using var profile = await party.Client.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    // ---- Platform -------------------------------------------------------------------------------

    [Fact]
    public async Task Platform_ParticipantDisplayName_AndPassParticipant_WithU0000_Are400_NothingStored()
    {
        await using var host = new PlatformTestHost();
        var platformRef = PlatformTestSupport.NewRef();

        using (var create = await PlatformTestSupport.SignedAsync(host, HttpMethod.Post, "/platform/participants",
                   new { platformRef, contactEmail = PlatformTestSupport.NewEmail(), displayName = Nul }))
        {
            var body = await BadRequestAsync(create);
            Assert.Equal([StoredText.NulFault("displayName")],
                body.GetProperty("errors").GetProperty("displayName").EnumerateArray().Select(e => e.GetString()).ToArray());
        }

        Assert.Equal(0, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == platformRef)));

        var passes = await host.ReadAsync(db => db.PlatformPasses.CountAsync());
        using (var pass = await PlatformTestSupport.SignedAsync(host, HttpMethod.Post, "/platform/passes",
                   new { participant = Nul, session = PlatformTestSupport.NewSession() }))
        {
            var body = await BadRequestAsync(pass);
            Assert.Equal([StoredText.NulFault("participant")],
                body.GetProperty("errors").GetProperty("participant").EnumerateArray().Select(e => e.GetString()).ToArray());
        }

        Assert.Equal(passes, await host.ReadAsync(db => db.PlatformPasses.CountAsync()));

        var session = await SpeedTestSupport.AdminSessionAsync(host);
        using var uses = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, "/admin/api/platform-uses?participant=a%00b", session);
        Assert.Equal(HttpStatusCode.BadRequest, uses.StatusCode);
        Assert.Equal(AdminGenericDeny, await uses.Content.ReadAsStringAsync());
    }

    // ---- Admin console --------------------------------------------------------------------------

    private static async Task<IReadOnlyDictionary<string, string>> AdminFieldsAsync(HttpResponseMessage response)
    {
        var body = await BadRequestAsync(response);
        Assert.Equal(AdminDeny.GenericBadRequest, body.GetProperty("error").GetString());
        return body.GetProperty("fields").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    [Fact]
    public async Task Admin_Edits_WithU0000_Are400_WithTheFieldMessage_OrAsAnUnknownOwner_NothingChanged()
    {
        var owner = await PartyAsync("nul-admin");
        var listing = await CreateIdAsync(owner.Client);
        var participantId = await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == owner.Sub).Select(p => p.Id).SingleAsync());
        var session = await AdminSessionAsync(_factory);
        var listingTag = await AdminETagAsync(_factory, session, listing);

        using (var name = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
                   JsonSerializer.Serialize(new { name = Nul, description = Nul }), listingTag))
        {
            var fields = await AdminFieldsAsync(name);
            Assert.Equal(AdminEditCopy.NameHasNul, fields["name"]);
            Assert.Equal(AdminEditCopy.DescriptionHasNul, fields["description"]);
        }

        using (var move = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
                   JsonSerializer.Serialize(new { ownerParticipantId = Nul }), listingTag))
        {
            Assert.Equal(HttpStatusCode.BadRequest, move.StatusCode);
            Assert.Equal(AdminGenericDeny, await move.Content.ReadAsStringAsync());
        }

        var stored = await ListingWithContentAsync(_factory, listing);
        Assert.Equal(owner.Sub, stored.OwnerParticipantId);
        Assert.Equal("Listing item", Assert.Single(stored.Entities).Name);
        Assert.Equal(listingTag, await AdminETagAsync(_factory, session, listing));

        string participantTag;
        using (var read = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/participants/{participantId}", session))
            participantTag = Assert.Single(read.Headers.GetValues("ETag"));
        using (var rename = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/participants/{participantId}", session,
                   JsonSerializer.Serialize(new { displayName = Nul }), participantTag))
            Assert.Equal(AdminEditCopy.DisplayNameHasNul, (await AdminFieldsAsync(rename))["displayName"]);
        Assert.StartsWith("nul-admin-", await ReadAsync(_factory, db => db.Participants.Where(p => p.Id == participantId).Select(p => p.DisplayName).SingleAsync()));
    }

    [Theory]
    [InlineData("/admin/api/participants?q=a%00b")]
    [InlineData("/admin/api/participants?participant=a%00b")]
    [InlineData("/admin/api/artifacts?q=a%00b")]
    [InlineData("/admin/api/negotiations?participant=a%00b")]
    [InlineData("/admin/api/offers?q=a%00b")]
    [InlineData("/admin/api/audit?actorEmail=a%00b")]
    [InlineData("/admin/api/audit?entityType=a%00b")]
    [InlineData("/admin/api/audit?reasonClass=a%00b")]
    [InlineData("/admin/api/audit?q=a%00b")]
    public async Task Admin_ListFilters_WithU0000_Are400(string path)
    {
        var session = await AdminSessionAsync(_factory);
        using var response = await AdminSendAsync(_factory, HttpMethod.Get, path, session);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AdminGenericDeny, await response.Content.ReadAsStringAsync());
    }

    // ---- A callback address: the stored form is escaped ----------------------------------------

    [Fact]
    public void CallbackAddress_U0000InThePathOrQuery_IsEscapedInTheStoredForm()
    {
        var form = AddressRule.CheckForm("https://example.com/a\0b?c=\0", []);

        Assert.Equal(AddressRule.Verdict.Allowed, form.Verdict);
        Assert.Equal("https://example.com/a%00b?c=%00", form.Url!.AbsoluteUri);
    }

    // ---- Lone surrogates: no 500 --------------------------------------------------------------

    /// <summary>
    /// A lone surrogate sent as a JSON escape cannot be read as a .NET string: the body is refused
    /// with 400 when it is bound, before any check of the route or the database, on both databases.
    /// </summary>
    [Theory]
    [InlineData("""{"name":"a\ud800b","strategyBody":"c"}""")]
    [InlineData("""{"name":"a","strategyBody":"c\udc00d"}""")]
    public async Task LoneSurrogate_InStrategyNameOrBody_Is400_NothingStored(string json)
    {
        var owner = await PartyAsync("surrogate-strategy");
        using var create = await PostJsonAsync(owner.Client, "/strategies", json);
        _output.WriteLine($"POST /strategies {json}: {(int)create.StatusCode}");

        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Equal(0, await ReadAsync(_factory, db => db.Strategies.CountAsync(s => s.OwnerParticipantId == owner.Sub)));
    }

    [Fact]
    public async Task LoneSurrogate_InCallerIntent_Is400_NothingStored()
    {
        var owner = await PartyAsync("surrogate-seller");
        var buyer = await PartyAsync("surrogate-buyer");
        var listing = await CreateIdAsync(owner.Client);

        using var start = await PostJsonAsync(buyer.Client, "/negotiations", $$"""{"artifactId":"{{listing}}","callerIntent":"buy\ud800"}""");
        _output.WriteLine($"POST /negotiations: {(int)start.StatusCode}");

        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    /// <summary>
    /// The admin edit reads its body itself. A lone surrogate parsed, then reading it threw: a 500
    /// (shown by this test before the fix). It is now refused as a body that cannot be read, the
    /// edit API's generic 400, and nothing changes.
    /// </summary>
    [Fact]
    public async Task LoneSurrogate_InAnAdminEdit_Is400_AsABodyThatCannotBeRead_NothingChanged()
    {
        var owner = await PartyAsync("surrogate-admin");
        var listing = await CreateIdAsync(owner.Client);
        var participantId = await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == owner.Sub).Select(p => p.Id).SingleAsync());
        var session = await AdminSessionAsync(_factory);
        var listingTag = await AdminETagAsync(_factory, session, listing);

        foreach (var json in new[]
                 {
                     """{"name":"a\ud800b"}""",
                     """{"description":"\udc00"}""",
                     """{"ownerParticipantId":"\ud800"}""",
                     """{"\ud800":"x"}""",
                 })
        {
            using var edit = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session, json, listingTag);
            var text = await edit.Content.ReadAsStringAsync();
            _output.WriteLine($"PATCH artifact {json}: {(int)edit.StatusCode} {text}");
            Assert.Equal(HttpStatusCode.BadRequest, edit.StatusCode);
            Assert.Equal(AdminGenericDeny, text);
        }

        Assert.Equal(listingTag, await AdminETagAsync(_factory, session, listing));

        string participantTag;
        using (var read = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/participants/{participantId}", session))
            participantTag = Assert.Single(read.Headers.GetValues("ETag"));
        using var rename = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/participants/{participantId}", session,
            """{"displayName":"a\ud800"}""", participantTag);
        Assert.Equal(HttpStatusCode.BadRequest, rename.StatusCode);
        Assert.Equal(AdminGenericDeny, await rename.Content.ReadAsStringAsync());
        Assert.StartsWith("surrogate-admin-", await ReadAsync(_factory, db => db.Participants.Where(p => p.Id == participantId).Select(p => p.DisplayName).SingleAsync()));
    }
}
