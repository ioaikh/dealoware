using System.Globalization;
using System.Net;
using Dealoware.Api.Doorway;
using Microsoft.EntityFrameworkCore;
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

    private const string CurrencyOnlyOriginal =
        """{"name":"TEST in dollars","strategyBody":"Dollars only.","guardrails":{"currency":"USD"}}""";

    private readonly DoorwayGuardrailHost _host;

    public DoorwayGuardrailTests(DoorwayGuardrailHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private static Task<HttpResponseMessage> WithdrawByHandAsync(HttpClient party, Guid offer)
        => party.PostAsync($"/offers/{offer}/withdraw", null);

    /// <summary>Each of the five moves by the buyer's assistant refused with the reason and text; nothing written.</summary>
    private Task AssertEveryMoveRefusedAsync(Deal deal, string reason, string text)
        => AssertEveryMoveRefusedAsync(deal.Buyer, deal.Owner, deal.Negotiation, reason, text);

    /// <summary>Each of the five moves by <paramref name="mover"/>'s assistant refused with the reason and text; nothing written.</summary>
    private async Task AssertEveryMoveRefusedAsync(DoorwayParty mover, DoorwayParty other, Guid negotiation, string reason, string text)
    {
        // The other party's open offer to counter and decline; the mover's own to withdraw, made after the place and the counter.
        var others = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(other.Client, negotiation, 500m));
        var before = await RowsAsync(_host, negotiation);
        await AssertRefusedAsync(InvokeAsync(mover.Assistant, "create_offer", Place(negotiation, 400m)), reason, text);
        await AssertRefusedAsync(InvokeAsync(mover.Assistant, "counter_offer", Counter(others, 400m)), reason, text);
        await AssertRefusedAsync(InvokeAsync(mover.Assistant, "decline_offer", Offer(others)), reason, text);
        await AssertRefusedAsync(InvokeAsync(mover.Assistant, "close_negotiation", Target(negotiation)), reason, text);
        Assert.Equal(before, await RowsAsync(_host, negotiation));

        await ListingTestHarness.OkAsync(ListingTestHarness.DeclineAsync(mover.Client, others));
        var movers = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(mover.Client, negotiation, 450m));
        before = await RowsAsync(_host, negotiation);
        await AssertRefusedAsync(InvokeAsync(mover.Assistant, "withdraw_offer", Offer(movers)), reason, text);
        Assert.Equal(before, await RowsAsync(_host, negotiation));
    }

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
    public async Task T22_11_TheEndOfACopyHoldingADuration_IsTheNegotiationsStartPlusIt()
    {
        // An unmarked negotiation: the owner's side uses the listing's copy, the only copy that
        // keeps a duration (a negotiation's copy turns it into an end time at the start).
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        await UnmarkAsync(_host, negotiation);
        var original = await StrategyTestSupport.CreateIdAsync(owner.Client, NeutralOriginal);
        const int Minutes = 600;
        await AttachOkAsync(owner.Client, OnListing(listing), original,
            new { endsAfterMinutes = Minutes, noLimit = new[] { "lowestValue", "highestValue" } });

        var started = await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiation).Select(n => n.CreatedAt).SingleAsync());
        var end = Dealoware.Domain.Strategies.StrategyRules.EndOf(started, Minutes);

        // A minute before the start plus the duration: a move acts.
        _host.Clock.Move(end.AddMinutes(-1) - _host.Clock.GetUtcNow());
        var placed = await PlaceOkAsync(owner, negotiation, 400m);
        await ListingTestHarness.OkAsync(WithdrawByHandAsync(owner.Client, placed));

        // Past it: every move refused, the withdraw too.
        _host.Clock.Move(TimeSpan.FromMinutes(2));
        await AssertEveryMoveRefusedAsync(owner, buyer, negotiation, DoorwayRefusals.EndTimeReason, DoorwayRefusals.EndTimeText);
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

        // No amount while the copy sets a price: refused, a place and a counter.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, null, currency: null, terms: "TEST make me an offer")),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.NeedsAmountText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, null, currency: null, terms: "TEST make me an offer")),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.NeedsAmountText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));

        // A copy that sets only a currency: a move with no amount is refused too.
        var inDollars = await DealAsync(_host, buyersOriginal: CurrencyOnlyOriginal);
        var ownersInDollars = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(inDollars.Owner.Client, inDollars.Negotiation, 500m));
        await AssertRefusedAsync(InvokeAsync(inDollars.Buyer.Assistant, "create_offer", Place(inDollars.Negotiation, null, currency: null, terms: "TEST make me an offer")),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.NeedsAmountText);
        await AssertRefusedAsync(InvokeAsync(inDollars.Buyer.Assistant, "counter_offer", Counter(ownersInDollars, null, currency: null, terms: "TEST make me an offer")),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.NeedsAmountText);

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
    [InlineData("TEST no less than \uFF17\uFF10")]
    [InlineData("TEST no less than \u0667\u0660")]
    // Decimal digits outside the Basic Multilingual Plane, each a surrogate pair (T22 close): the
    // mathematical bold 7 and 0 (U+1D7D5, U+1D7CE), alone, beside an ASCII digit, and in 1,250.5.
    [InlineData("TEST no less than \U0001D7D5\U0001D7CE")]
    [InlineData("TEST no less than 7\U0001D7CE")]
    [InlineData("TEST up to 1,25\U0001D7CE.\U0001D7D3")]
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
                     "TEST 0.70 firm", "TEST 7,0 firm", "TEST plus shipping paid by the seller", "TEST 7\u200B0 firm"
                 })
        {
            var placed = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m, terms);
            await ListingTestHarness.OkAsync(WithdrawByHandAsync(deal.Buyer.Client, placed));
        }

        // A copy with neither price set never refuses for terms.
        var open = await DealAsync(_host);
        await PlaceOkAsync(open.Buyer, open.Negotiation, 70m, "TEST 70 and 1250.5");
    }

    /// <summary>
    /// T22 close: the limits check reads every Unicode decimal digit (category Nd) by its value, a
    /// digit outside the Basic Multilingual Plane (a surrogate pair) too, and a lone surrogate is no
    /// digit and never a fault. The doorway refuses a lone surrogate in a text member before the
    /// guard (T22d), so this is checked on <see cref="Dealoware.Domain.Doorway.LimitsInTerms"/> itself.
    /// </summary>
    [Fact]
    public void T22_11_EveryDecimalDigit_IsReadByItsValue_ALoneSurrogateIsNoDigit()
    {
        const string boldSeven = "\U0001D7D5", boldZero = "\U0001D7CE", boldFive = "\U0001D7D3";

        // Surrogate-pair digits are read, alone and mixed with ASCII and other scripts' digits.
        Assert.Equal(["70"], Dealoware.Domain.Doorway.LimitsInTerms.Tokens($"TEST {boldSeven}{boldZero} firm"));
        Assert.Equal(["70", "1,250.5"], Dealoware.Domain.Doorway.LimitsInTerms.Tokens($"{boldSeven}0 and 1,25{boldZero}.{boldFive}"));
        Assert.Equal(["70"], Dealoware.Domain.Doorway.LimitsInTerms.Tokens($"\uFF17{boldZero}"));
        Assert.True(Dealoware.Domain.Doorway.LimitsInTerms.Names($"$ {boldSeven}{boldZero}", 70m, null));
        Assert.True(Dealoware.Domain.Doorway.LimitsInTerms.Names($"7{boldZero}.00", 70m, null));
        Assert.True(Dealoware.Domain.Doorway.LimitsInTerms.Names($"1.25{boldZero},{boldFive}", null, 1250.5m));
        Assert.False(Dealoware.Domain.Doorway.LimitsInTerms.Names($"{boldSeven}{boldZero}{boldZero}", 70m, null));
        Assert.False(Dealoware.Domain.Doorway.LimitsInTerms.Names($"{boldSeven} {boldZero}", 70m, null));

        // A lone surrogate is no digit: it splits a run, and nothing throws. The cases: a high
        // alone, a low alone, two highs, two lows, and a reversed pair (a low before a high).
        foreach (var lone in new[] { "\uD835", "\uDFD5", "\uD835\uD835", "\uDFCE\uDFD5", "\uDFD5\uD835" })
        {
            Assert.Empty(Dealoware.Domain.Doorway.LimitsInTerms.Tokens(lone));
            Assert.False(Dealoware.Domain.Doorway.LimitsInTerms.Names(lone, 70m, 1250.5m));
            Assert.False(Dealoware.Domain.Doorway.LimitsInTerms.Names($"7{lone}0", 70m, null));
            Assert.Equal(["7", "0"], Dealoware.Domain.Doorway.LimitsInTerms.Tokens($"7{lone}0"));
            Assert.True(Dealoware.Domain.Doorway.LimitsInTerms.Names($"70{lone}", 70m, null));
            Assert.True(Dealoware.Domain.Doorway.LimitsInTerms.Names($"{lone}70", 70m, null));
        }

        // A high surrogate at the very end, after a pair digit, and a pair cut in half.
        Assert.True(Dealoware.Domain.Doorway.LimitsInTerms.Names($"7{boldZero}\uD835", 70m, null));
        Assert.False(Dealoware.Domain.Doorway.LimitsInTerms.Names($"7{boldZero[0]}", 70m, null));
    }

    // ---- T22-11: the order of the rules (2.4; 3.4 names the first that fails) -----------------

    [Fact]
    public async Task T22_11_TheEndTime_IsJudgedBeforeTheUnit()
    {
        var deal = await DealAsync(_host, buyersOriginal: PricedOriginal);
        var end = _host.Clock.GetUtcNow().AddMinutes(5);
        await EditCopyOkAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation),
            $$$"""{"guardrails":{"latestEndAt":"{{{end.ToString("O", CultureInfo.InvariantCulture)}}}"}}""");
        _host.Clock.Move(TimeSpan.FromMinutes(6));
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 5m, currency: "EUR", terms: "TEST 70")),
            DoorwayRefusals.EndTimeReason, DoorwayRefusals.EndTimeText);
    }

    [Fact]
    public async Task T22_11_TheValues_AreJudgedBeforeTheTerms_AndTheTermsBeforeTheRounds()
    {
        var deal = await DealAsync(_host, buyersOriginal:
            """{"name":"TEST priced, one round","strategyBody":"One try.","guardrails":{"lowestValue":70,"highestValue":1250.5,"currency":"USD","maxRounds":1}}""");

        // An amount outside the values with terms that name a limit: the values first.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 2000m, terms: "TEST 70")),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);

        // The one round made; terms that name a limit: the terms before the rounds.
        var placed = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m);
        await ListingTestHarness.OkAsync(WithdrawByHandAsync(deal.Buyer.Client, placed));
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m, terms: "TEST 70")),
            DoorwayRefusals.LimitsInTermsReason, DoorwayRefusals.LimitsInTermsText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m)),
            DoorwayRefusals.RoundsReason, DoorwayRefusals.RoundsText);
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

        // The negotiation's copy detached: T63f (T63-13, task document 2.12) the side gets its
        // default, a platform default copy with its prices not set; the listing's never used.
        using (var detached = await DetachAsync(owner.Client, OnNegotiation(negotiation)))
            Assert.True(detached.IsSuccessStatusCode, $"{(int)detached.StatusCode}");
        await AssertRefusedAsync(InvokeAsync(owner.Assistant, "create_offer", Place(negotiation, 500m)),
            DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);

        // No copy at all, written to the store as the previous release's detach left it: no copy
        // (point A, the fallback T63 keeps), the listing's never used.
        await StrategyTestSupport.WithoutDefaultCopiesAsync(_host, negotiation);
        await AssertRefusedAsync(InvokeAsync(owner.Assistant, "create_offer", Place(negotiation, 500m)),
            DoorwayRefusals.NoCopyReason, DoorwayRefusals.NoCopyText);

        // An unmarked negotiation uses the listing's copy for its owner.
        await AssertRefusedAsync(InvokeAsync(owner.Assistant, "create_offer", Place(unmarked, 2000m)),
            DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        await EditCopyOkAsync(owner.Client, OnListing(listing), """{"guardrails":{"lowestValue":70,"highestValue":3000,"currency":"USD"}}""");
        await PlaceOkAsync(owner, unmarked, 2000m);
    }
}
