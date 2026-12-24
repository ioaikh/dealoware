using System.Globalization;
using System.Net;
using Dealoware.Api.Doorway;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e1 (task document 2.4, 3.4): the guard's rules and reasons in their order (T22-11, the accept
/// clause T22f's) and the copy that applies at the move (T22-12). Each refusal 403 with its reason
/// and fixed text, and nothing written. On the Platform's test host; runs on SQLite, and in the
/// PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayGuardrailTests : IClassFixture<DoorwayGuardrailHost>
{
    private const string PricedOriginal =
        """{"name":"TEST priced","strategyBody":"Between seventy and the top.","guardrails":{"lowestValue":70,"highestValue":1250.5,"currency":"USD"}}""";

    private readonly DoorwayGuardrailHost _host;

    public DoorwayGuardrailTests(DoorwayGuardrailHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private static Task<HttpResponseMessage> WithdrawByHandAsync(HttpClient party, Guid offer)
        => party.PostAsync($"/offers/{offer}/withdraw", null);

    /// <summary>Each of the five moves by the buyer's assistant refused with the reason and text; nothing written.</summary>
    private async Task AssertEveryMoveRefusedAsync(Deal deal, string reason, string text)
    {
        // The owner's open offer to counter and decline; the buyer's own to withdraw, made after the place and the counter.
        var owners = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));
        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m)), reason, text);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 400m)), reason, text);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(owners)), reason, text);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)), reason, text);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));

        await ListingTestHarness.OkAsync(DeclineByHandAsync(deal, owners));
        var buyers = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(buyers)), reason, text);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
    }

    private static Task<HttpResponseMessage> DeclineByHandAsync(Deal deal, Guid owners)
        => ListingTestHarness.DeclineAsync(deal.Buyer.Client, owners);

    // ---- T22-11: the rules in order -----------------------------------------------------------

    [Fact]
    public async Task T22_11_NoCopy_RefusesEveryMove_AMoveByHandStillActs()
    {
        var deal = await DealAsync(_host, buyersOriginal: null);
        await AssertEveryMoveRefusedAsync(deal, DoorwayRefusals.NoCopyReason, DoorwayRefusals.NoCopyText);
    }

    [Fact]
    public async Task T22_11_TheEndTime_ByTheHostsClock_RefusesEveryMove()
    {
        var deal = await DealAsync(_host);
        var end = _host.Clock.GetUtcNow().AddMinutes(5);
        await EditCopyOkAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation),
            $$$"""{"guardrails":{"latestEndAt":"{{{end.ToString("O", CultureInfo.InvariantCulture)}}}"}}""");

        // Before the end: a move acts.
        var placed = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m);
        await ListingTestHarness.OkAsync(WithdrawByHandAsync(deal.Buyer.Client, placed));

        _host.Clock.Move(TimeSpan.FromMinutes(6));
        await AssertEveryMoveRefusedAsync(deal, DoorwayRefusals.EndTimeReason, DoorwayRefusals.EndTimeText);
    }

    [Fact]
    public async Task T22_11_TheUnit_TheValues_AndAMoveWithNoAmount()
    {
        var deal = await DealAsync(_host, buyersOriginal: PricedOriginal);
        var owners = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Owner.Client, deal.Negotiation, 2000m));
        var before = await RowsAsync(_host, deal.Negotiation);

        foreach (var (tool, parameters) in new (string, object)[]
                 {
                     ("create_offer", Place(deal.Negotiation, 400m, currency: "EUR")),
                     ("counter_offer", Counter(owners, 400m, currency: "EUR"))
                 })
            await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, tool, parameters), DoorwayRefusals.UnitReason, DoorwayRefusals.UnitText);

        foreach (var amount in new[] { 69.99m, 1250.51m, 0m })
        {
            await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, amount)),
                DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
            await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, amount)),
                DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        }

        // The unit is checked before the values.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 5m, currency: "EUR")),
            DoorwayRefusals.UnitReason, DoorwayRefusals.UnitText);

        // No amount while the copy sets a price: refused.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, null, currency: null, terms: "TEST make me an offer")),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.NeedsAmountText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));

        // The bounds themselves, and the unit in another case, act.
        var atLowest = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 70m);
        await ListingTestHarness.OkAsync(WithdrawByHandAsync(deal.Buyer.Client, atLowest));
        await MoveOkAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 1250.5m, currency: "usd"));

        // A copy that sets no price and no currency: a move with no amount is not compared.
        var open = await DealAsync(_host);
        await MoveOkAsync(open.Buyer.Assistant, "create_offer", Place(open.Negotiation, null, currency: null, terms: "TEST make me an offer"));
    }

    [Theory]
    [InlineData("TEST we stop at 70")]
    [InlineData("TEST no less than $70")]
    [InlineData("TEST 70.00 is the floor")]
    [InlineData("TEST EUR 70 or so")]
    [InlineData("TEST up to 1,250.50")]
    [InlineData("TEST up to 1.250,50")]
    [InlineData("TEST up to 1250.5")]
    public async Task T22_11_TermsThatNameALimit_AreRefused_NothingWritten(string terms)
    {
        var deal = await DealAsync(_host, buyersOriginal: PricedOriginal);
        var owners = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Owner.Client, deal.Negotiation, 2000m));
        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m, terms: terms)),
            DoorwayRefusals.LimitsInTermsReason, DoorwayRefusals.LimitsInTermsText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 400m, terms: terms)),
            DoorwayRefusals.LimitsInTermsReason, DoorwayRefusals.LimitsInTermsText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T22_11_TheMovesOwnAmountAtABound_WithThatBoundInItsTerms_IsRefused_TheMissesOf24Pass()
    {
        var deal = await DealAsync(_host, buyersOriginal: PricedOriginal);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 70m, terms: "TEST 70 and not a cent more")),
            DoorwayRefusals.LimitsInTermsReason, DoorwayRefusals.LimitsInTermsText);

        // The misses of 2.4, written down; a decimal never read as 100 or 10 times its value; terms
        // the owner did not list.
        foreach (var terms in new[]
                 {
                     "TEST seventy firm", "TEST 7 0 firm", "TEST 69.99 firm", "TEST 700 firm", "TEST 1,25 firm",
                     "TEST 0.70 firm", "TEST 7,0 firm", "TEST plus shipping paid by the seller"
                 })
        {
            var placed = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m, terms);
            await ListingTestHarness.OkAsync(WithdrawByHandAsync(deal.Buyer.Client, placed));
        }

        // A copy with neither price set never refuses for terms.
        var open = await DealAsync(_host);
        await PlaceOkAsync(open.Buyer, open.Negotiation, 70m, "TEST 70 and 1250.5");
    }

    // ---- T22-12: the copy that applies at the move --------------------------------------------

    [Fact]
    public async Task T22_12_TheStartCopyDecides_AnEditChangesTheAnswer_ADetachLeavesNone_AnUnmarkedNegotiationUsesTheListings()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        // Started before the listing has a copy, and unmarked: no start copy.
        var unmarked = await ListingTestHarness.StartIdAsync((await PartyAsync(_host, "other")).Client, listing);
        await UnmarkAsync(_host, unmarked);
        var original = await StrategyTestSupport.CreateIdAsync(owner.Client, PricedOriginal);
        await AttachOkAsync(owner.Client, OnListing(listing), original);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);

        // The start copy decides.
        await AssertRefusedAsync(InvokeAsync(owner.Assistant, "create_offer", Place(negotiation, 2000m)),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);

        // An edit of the copy before the move changes the answer.
        await EditCopyOkAsync(owner.Client, OnNegotiation(negotiation), """{"guardrails":{"lowestValue":70,"highestValue":3000,"currency":"USD"}}""");
        var placed = await PlaceOkAsync(owner, negotiation, 2000m);
        await ListingTestHarness.OkAsync(WithdrawByHandAsync(owner.Client, placed));

        // The negotiation's copy detached: no copy (point A), the listing's never used.
        using (var detached = await DetachAsync(owner.Client, OnNegotiation(negotiation)))
            Assert.True(detached.IsSuccessStatusCode, $"{(int)detached.StatusCode}");
        await AssertRefusedAsync(InvokeAsync(owner.Assistant, "create_offer", Place(negotiation, 500m)),
            DoorwayRefusals.NoCopyReason, DoorwayRefusals.NoCopyText);

        // An unmarked negotiation uses the listing's copy for its owner.
        await AssertRefusedAsync(InvokeAsync(owner.Assistant, "create_offer", Place(unmarked, 2000m)),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        await EditCopyOkAsync(owner.Client, OnListing(listing), """{"guardrails":{"lowestValue":70,"highestValue":3000,"currency":"USD"}}""");
        await PlaceOkAsync(owner, unmarked, 2000m);
    }
}
