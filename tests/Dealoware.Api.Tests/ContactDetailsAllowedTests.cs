using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Api.Doorway;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-80 (E1.8, E3.12, the owner's decision of 28 December 2026): what a user writes may hold contact
/// details. The terms of an offer and of a counter, by hand and at the doorway, and a strategy's
/// accepted terms, on the original and on the copy, are stored and answered as written; the two
/// switches an engine before T23 had are read by nothing. A listing's texts are
/// <see cref="ListingFieldCheckTests"/>', the intent of a start <see cref="NegotiationStartFieldCheckTests"/>',
/// public knowledge <see cref="KnowledgePublicCheckTests"/>' and <see cref="KnowledgeSuggestionTests"/>'.
/// <para>
/// What stays of T61-02 to T61-04: only the length limit and U+0000 are refused in terms; a platform
/// default strategy never holds a contact detail; the doorway's two rules about terms; no term list,
/// chain or service ever reads offer terms. Runs on SQLite, and in the PostgreSQL CI job, which runs
/// this class by its name.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class ContactDetailsAllowedTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    /// <summary>Terms with an email, a link and a phone number, of more than ASCII.</summary>
    private const string WithContact = "Pick-up only \u2014 seller@example.com, www.example.org or 202-555-0143 \u2713";

    /// <summary>An email address, a phone number, a link, and the three together.</summary>
    public static TheoryData<string> Contacts => new()
    {
        "Write to seller@example.com", "call 202-555-0143", "https://example.org/item", WithContact,
    };

    private readonly FieldCheckHost _host;

    public ContactDetailsAllowedTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    private static Task<HttpResponseMessage> PlaceAsync(HttpClient party, Guid negotiation, string terms)
        => party.PostAsJsonAsync($"/negotiations/{negotiation}/offers", new { amount = 100m, currency = "USD", terms });

    private static Task<HttpResponseMessage> CounterAsync(HttpClient party, Guid offer, string terms)
        => party.PostAsJsonAsync($"/offers/{offer}/counter", new { amount = 90m, currency = "USD", terms });

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string sentence)
    {
        using (response)
            await AssertInvalidAsync(response, "errors", sentence);
    }

    /// <summary>The stored terms of the offer a 201 answers, and the answer's.</summary>
    private async Task<Guid> StoredAsSentAsync(HttpResponseMessage response, string terms)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal(terms, body.GetProperty("terms").GetString());
            var id = body.GetProperty("id").GetGuid();
            Assert.Equal(terms, (await OfferAsync(_host, id)).Terms);
            return id;
        }
    }

    // ---- T23-80: the terms of an offer and of a counter ----------------------------------------------

    [Theory]
    [MemberData(nameof(Contacts))]
    public async Task T23_80_TermsWithAContactDetail_AreStoredAndAnsweredAsWritten_ByHandAndAtTheDoorway(string terms)
    {
        var deal = await DealAsync(_host);

        // By hand: placed by the owner, countered by the buyer; each side reads them as written.
        var placed = await StoredAsSentAsync(await PlaceAsync(deal.Owner.Client, deal.Negotiation, terms), terms);
        var countered = await StoredAsSentAsync(await CounterAsync(deal.Buyer.Client, placed, terms), terms);
        foreach (var party in new[] { deal.Owner.Client, deal.Buyer.Client })
        {
            using var read = await party.GetAsync($"/offers/{countered}");
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.IsSuccessStatusCode, $"{(int)read.StatusCode} {text}");
            Assert.Equal(terms, JsonDocument.Parse(text).RootElement.GetProperty("terms").GetString());
        }

        // At the doorway: a counter and a new offer, read there by the other side's assistant.
        var answer = await MoveOkAsync(deal.Owner.Assistant, "counter_offer", Counter(countered, 95m, terms: terms));
        await AssertAtTheDoorwayAsync(answer);
        await MoveOkAsync(deal.Owner.Assistant, "withdraw_offer", DoorwayMoveSupport.Offer(OfferIdOf(answer)));
        await AssertAtTheDoorwayAsync(await MoveOkAsync(deal.Owner.Assistant, "create_offer", Place(deal.Negotiation, 96m, terms: terms)));

        async Task AssertAtTheDoorwayAsync(JsonElement moved)
        {
            Assert.Equal(terms, ByName(moved)["terms"].Value.GetString());
            Assert.Equal(terms, (await OfferAsync(_host, OfferIdOf(moved))).Terms);
            var negotiation = await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
            Assert.Contains(FieldsOf(negotiation), f => f.Class == "OfferTerms" && f.Value.ValueKind == JsonValueKind.String && f.Value.GetString() == terms);
        }
    }

    [Fact]
    public async Task T61_02_TheLengthLimitAndTheNulCharacter_AreStillRefused()
    {
        var deal = await DealAsync(_host);
        var offer = await CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));

        foreach (var (terms, sentence) in new[]
                 {
                     (new string('x', OfferTerms.MaxLength) + " a@example.com", OfferTerms.TooLong),
                     ("a@example.com\0", OfferTerms.HasNul),
                 })
        {
            await AssertRefusedAsync(await PlaceAsync(deal.Buyer.Client, deal.Negotiation, terms), sentence);
            await AssertRefusedAsync(await CounterAsync(deal.Buyer.Client, offer, terms), sentence);
        }
    }

    // ---- T23-80: a strategy's accepted terms ----------------------------------------------------------

    [Theory]
    [MemberData(nameof(Contacts))]
    public async Task T23_80_AStrategysAcceptedTerms_AndItsCopys_MayHoldAContactDetail(string term)
    {
        var guardrails = JsonSerializer.Serialize(new { guardrails = new { acceptedTerms = new[] { term } } });
        var owner = await PartyAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var plain = await StrategyTestSupport.CreateIdAsync(owner.Client, NeutralOriginal);
        await StrategyTestSupport.AttachOkAsync(owner.Client, StrategyTestSupport.OnListing(listing), plain);

        async Task AssertStoredAsync(Task<HttpResponseMessage> sending, HttpStatusCode ok)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == ok, $"{(int)response.StatusCode} {text}");
            using var answer = JsonDocument.Parse(text);
            var strategy = answer.RootElement;
            // The edit of a copy answers it with what it is attached to.
            if (!strategy.TryGetProperty("guardrails", out _))
                strategy = StrategyTestSupport.CopyIn(strategy);
            Assert.Equal([term], strategy.GetProperty("guardrails").GetProperty("acceptedTerms").EnumerateArray().Select(t => t.GetString()));
        }

        // Create, full replace and patch of an original; the edit of a copy.
        var named = JsonSerializer.Serialize(new { name = "TEST terms", strategyBody = "Talk.", guardrails = new { acceptedTerms = new[] { term } } });
        await AssertStoredAsync(StrategyTestSupport.PostAsync(owner.Client, named), HttpStatusCode.Created);
        await AssertStoredAsync(StrategyTestSupport.PutAsync(owner.Client, plain, named), HttpStatusCode.OK);
        await AssertStoredAsync(StrategyTestSupport.PatchAsync(owner.Client, plain, guardrails), HttpStatusCode.OK);
        await AssertStoredAsync(StrategyTestSupport.EditCopyAsync(owner.Client, StrategyTestSupport.OnListing(listing), guardrails), HttpStatusCode.OK);
    }

    // ---- T23-80: the two switches there were -----------------------------------------------------------

    /// <summary>
    /// The rows of the two switches, as an engine before T23 left them: whatever they say, no write is
    /// refused, the console has neither of them, and the rows stay as they were for that engine.
    /// </summary>
    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    [InlineData("zyxwvalue")]
    public async Task T23_80_ARowOfAnOldSwitch_IsReadByNothing_AndStaysAsItWas(string value)
    {
        foreach (var (key, id) in OldContactSwitches)
            await SetAsync(_host, key, value, id);

        var deal = await DealAsync(_host);
        await StoredAsSentAsync(await PlaceAsync(deal.Buyer.Client, deal.Negotiation, WithContact), WithContact);
        Assert.Equal("Active", (await CreateAsync(deal.Owner.Client, Body("Write to seller@example.com"))).GetProperty("status").GetString());

        var session = await AdminSessionAsync(_host);
        using var settings = await AdminSendAsync(_host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        var page = await settings.Content.ReadAsStringAsync();
        Assert.Contains(FieldCheckSetting.JevKey, page, StringComparison.Ordinal);
        foreach (var (key, id) in OldContactSwitches)
        {
            Assert.DoesNotContain(key, FieldCheckSetting.Keys);
            Assert.DoesNotContain(key, page, StringComparison.Ordinal);
            var path = AdminEngineSettingsEndpoints.FieldCheckPaths[FieldCheckSetting.JevKey].Replace(FieldCheckSetting.JevKey, key, StringComparison.Ordinal);
            using (var read = await AdminSendAsync(_host, HttpMethod.Get, path, session))
                Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
            var row = await ReadAsync(_host, db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key));
            Assert.Equal((id, value, 1u), (row.Id, row.Value, row.Version));
        }
    }

    // ---- T61-03 --------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_03_APlatformDefaultStrategy_IsAlwaysChecked()
    {
        var session = await AdminSessionAsync(_host);
        foreach (var (body, field) in new[]
                 {
                     (JsonSerializer.Serialize(new { type = "rental", name = "A draft", strategyBody = "Ask first.", guardrails = new { endsAfterMinutes = 1_440, acceptedTerms = new[] { "seller@example.com" } } }), "acceptedTerms"),
                     (JsonSerializer.Serialize(new { type = "rental", name = "See www.example.com", strategyBody = "Ask first.", guardrails = new { endsAfterMinutes = 1_440 } }), "name"),
                     (JsonSerializer.Serialize(new { type = "rental", name = "A draft", strategyBody = "Call 202-555-0143.", guardrails = new { endsAfterMinutes = 1_440 } }), "strategyBody"),
                 })
        {
            using var response = await AdminSendAsync(_host, HttpMethod.Post, "/admin/api/platform-defaults", session, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
            Assert.Equal([field], JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject().Select(p => p.Name));
        }
    }

    // ---- T61-04 --------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_04_TheDoorwaysTwoRulesAboutTerms_AreAsTheyWere()
    {
        // limitsInTerms: the side's own lowest price named in its assistant's terms.
        var priced = await DealAsync(_host, buyersOriginal: WaitingAcceptSupport.PricedOriginal);
        await DoorwayMoveSupport.AssertRefusedAsync(
            InvokeAsync(priced.Buyer.Assistant, "create_offer", Place(priced.Negotiation, 400m, terms: "TEST no less than $70")),
            DoorwayRefusals.LimitsInTermsReason, DoorwayRefusals.LimitsInTermsText);

        // termsNotListed: the accept of terms the copy does not list waits; of a listed one it does not.
        await WaitingAcceptSupport.SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, offer) = await WaitingAcceptSupport.OfferToBuyerAsync(_host, terms: "Pick-up only, and delivery to another town");
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        var read = await WaitingAcceptSupport.ReadWaitingAsync(deal.Buyer.Client, waiting);
        Assert.Equal(["termsNotListed"], read.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));

        var (listed, listedOffer) = await WaitingAcceptSupport.OfferToBuyerAsync(_host, terms: "Pick-up only");
        using var accepted = await WaitingAcceptSupport.AcceptAsync(listed.Buyer, listedOffer);
        await WaitingAcceptSupport.AcceptedAsync(accepted);
    }

    /// <summary>
    /// A refused word on every kind and chains that refuse everything: no listing and no start would
    /// pass, and offers do not notice, by hand and at the doorway.
    /// </summary>
    [Fact]
    public async Task T61_04_NoListAndNoChain_EverReadsOfferTerms()
    {
        var deal = await DealAsync(_host);
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "whatsapp");
        foreach (var kind in FieldKinds.All)
            await SetChainAsync(_host, kind, FieldCheckEndRules.Refuse, Step(FieldCheckAdapters.AlwaysDeny));

        const string terms = "WhatsApp me when it suits";
        var placed = await StoredAsSentAsync(await PlaceAsync(deal.Owner.Client, deal.Negotiation, terms), terms);
        var countered = await StoredAsSentAsync(await CounterAsync(deal.Buyer.Client, placed, terms), terms);
        await MoveOkAsync(deal.Owner.Assistant, "counter_offer", Counter(countered, 95m, terms: terms));

        using var refused = await PostJsonAsync(deal.Owner.Client, "/artifacts", Body());
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }
}
