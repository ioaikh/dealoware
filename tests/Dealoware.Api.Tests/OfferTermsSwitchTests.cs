using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-01 to T61-04 (E3.12, the owner's answers of 25 December 2026, task document 2.2): the switch
/// of the contact check of offer terms, <c>offer-terms-contact-check</c>. On for a missing row, for
/// <c>on</c> and for any bad value, it is today's check, in today's words, at place and counter, by
/// hand and at the doorway; off, the terms are stored and answered as written, and only the length
/// limit and U+0000 are refused. Each write reads it. A strategy's accepted terms follow it, on the
/// original and on the copy; a platform default strategy never does. The doorway's two rules about
/// terms do not change with it, and no term list, chain or service ever reads offer terms. Runs on
/// SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class OfferTermsSwitchTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private const string Key = FieldCheckSetting.OfferTermsContactCheckKey;

    /// <summary>Terms with an email, a link and a phone number, of more than ASCII.</summary>
    private const string WithContact = "Pick-up only \u2014 seller@example.com, www.example.org or 202-555-0143 \u2713";

    private readonly FieldCheckHost _host;

    public OfferTermsSwitchTests(FieldCheckHost host)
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

    // ---- T61-01 --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("on")]
    [InlineData("OFF")]
    [InlineData("off ")]
    [InlineData("false")]
    [InlineData("")]
    public async Task T61_01_Missing_On_OrABadValue_TermsWithAContactDetail_AreRefused_InTodaysWords(string? value)
    {
        if (value is not null)
            await SetAsync(_host, Key, value);
        var deal = await DealAsync(_host);
        var offer = await CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));
        var before = await RowsAsync(_host, deal.Negotiation);

        foreach (var terms in new[] { WithContact, "seller@example.com", "https://example.org/item", "call 555 123 4567 8" })
        {
            await AssertRefusedAsync(await PlaceAsync(deal.Buyer.Client, deal.Negotiation, terms), "Terms cannot contain contact details.");
            await AssertRefusedAsync(await CounterAsync(deal.Buyer.Client, offer, terms), "Terms cannot contain contact details.");
            await AssertMoveRefusedAsync(
                InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 100m, terms: terms)),
                HttpStatusCode.BadRequest, "Terms cannot contain contact details.");
            await AssertMoveRefusedAsync(
                InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(offer, 90m, terms: terms)),
                HttpStatusCode.BadRequest, "Terms cannot contain contact details.");
        }

        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
        await StoredAsSentAsync(await PlaceAsync(deal.Buyer.Client, deal.Negotiation, TermsAsSent), TermsAsSent);
    }

    // ---- T61-02 --------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_02_Off_TheSameTerms_AreStoredAndAnsweredAsWritten_ByHandAndAtTheDoorway()
    {
        await SetAsync(_host, Key, FieldCheckSetting.Off);
        var deal = await DealAsync(_host);

        // By hand: placed by the owner, countered by the buyer; each side reads them as written.
        var placed = await StoredAsSentAsync(await PlaceAsync(deal.Owner.Client, deal.Negotiation, WithContact), WithContact);
        var countered = await StoredAsSentAsync(await CounterAsync(deal.Buyer.Client, placed, WithContact), WithContact);
        foreach (var party in new[] { deal.Owner.Client, deal.Buyer.Client })
        {
            using var read = await party.GetAsync($"/offers/{countered}");
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.IsSuccessStatusCode, $"{(int)read.StatusCode} {text}");
            Assert.Equal(WithContact, JsonDocument.Parse(text).RootElement.GetProperty("terms").GetString());
        }

        // At the doorway, and read there by the other side's assistant.
        var answer = await MoveOkAsync(deal.Owner.Assistant, "counter_offer", Counter(countered, 95m, terms: WithContact));
        Assert.Equal(WithContact, ByName(answer)["terms"].Value.GetString());
        Assert.Equal(WithContact, (await OfferAsync(_host, OfferIdOf(answer))).Terms);
        var negotiation = await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        Assert.Contains(FieldsOf(negotiation), f => f.Class == "OfferTerms" && f.Value.ValueKind == JsonValueKind.String && f.Value.GetString() == WithContact);
    }

    [Fact]
    public async Task T61_02_Off_TheLengthLimitAndTheNulCharacter_AreStillRefused()
    {
        await SetAsync(_host, Key, FieldCheckSetting.Off);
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

    [Fact]
    public async Task T61_02_TheNextWriteAfterAChange_FollowsIt()
    {
        var deal = await DealAsync(_host);
        const string terms = "write to seller@example.com";
        foreach (var (value, refused) in new[] { ("off", false), ("on", true), ("off", false) })
        {
            await SetAsync(_host, Key, value);
            var response = await PlaceAsync(deal.Buyer.Client, deal.Negotiation, terms);
            if (refused)
                await AssertRefusedAsync(response, OfferTerms.ContactDetails);
            else
                await OkAsync(deal.Buyer.Client.PostAsync($"/offers/{await StoredAsSentAsync(response, terms)}/withdraw", null));
        }

        await UnsetAsync(_host, Key);
        await AssertRefusedAsync(await PlaceAsync(deal.Buyer.Client, deal.Negotiation, terms), OfferTerms.ContactDetails);
    }

    /// <summary>The listings' switch is another one: off, it does not loosen the offers' check.</summary>
    [Fact]
    public async Task T61_02_TheListingsSwitch_DoesNotTouchOffers()
    {
        await SetAsync(_host, FieldCheckSetting.ListingContactCheckKey, FieldCheckSetting.Off);
        var deal = await DealAsync(_host);
        await AssertRefusedAsync(await PlaceAsync(deal.Buyer.Client, deal.Negotiation, "seller@example.com"), OfferTerms.ContactDetails);
    }

    // ---- T61-03 --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("off")]
    public async Task T61_03_AStrategysAcceptedTerms_AndItsCopys_FollowTheSwitch(string? value)
    {
        if (value is not null)
            await SetAsync(_host, Key, value);
        var on = value is null;
        const string term = "Write to seller@example.com";
        var guardrails = JsonSerializer.Serialize(new { guardrails = new { acceptedTerms = new[] { term } } });
        var owner = await PartyAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var plain = await StrategyTestSupport.CreateIdAsync(owner.Client, NeutralOriginal);
        await StrategyTestSupport.AttachOkAsync(owner.Client, StrategyTestSupport.OnListing(listing), plain);

        async Task AssertAsync(Task<HttpResponseMessage> sending, HttpStatusCode ok)
        {
            using var response = await sending;
            if (on)
            {
                Assert.Equal([StrategyRules.TermRefused(0, OfferTerms.ContactDetails)], await StrategyTestSupport.FaultsOfAsync(response));
                return;
            }

            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == ok, $"{(int)response.StatusCode} {text}");
            Assert.Contains(term, text, StringComparison.Ordinal);
        }

        // Create, full replace and patch of an original; the edit of a copy.
        var named = JsonSerializer.Serialize(new { name = "TEST terms", strategyBody = "Talk.", guardrails = new { acceptedTerms = new[] { term } } });
        await AssertAsync(StrategyTestSupport.PostAsync(owner.Client, named), HttpStatusCode.Created);
        await AssertAsync(StrategyTestSupport.PutAsync(owner.Client, plain, named), HttpStatusCode.OK);
        await AssertAsync(StrategyTestSupport.PatchAsync(owner.Client, plain, guardrails), HttpStatusCode.OK);
        await AssertAsync(StrategyTestSupport.EditCopyAsync(owner.Client, StrategyTestSupport.OnListing(listing), guardrails), HttpStatusCode.OK);
    }

    [Fact]
    public async Task T61_03_APlatformDefaultStrategy_IsAlwaysChecked()
    {
        await SetAsync(_host, Key, FieldCheckSetting.Off);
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

    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    public async Task T61_04_TheDoorwaysTwoRulesAboutTerms_DoNotChangeWithTheSwitch(string value)
    {
        await SetAsync(_host, Key, value);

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
