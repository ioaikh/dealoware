using System.Net;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e1 (task document 2.5, 2.8, 3.2; question 20 (a)): the doorway's withdraw (T22-39, but the
/// end of a waiting accept, T22f's). Through T15's route and its checks; refused by the guard's
/// rules 1 and 2 only; never a final move, never a round, never in the repeat's run. On the
/// Platform's test host; runs on SQLite, and in the PostgreSQL CI job, which runs this class by
/// its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayWithdrawTests : IClassFixture<DoorwayWithdrawHost>
{
    private readonly DoorwayWithdrawHost _host;

    public DoorwayWithdrawTests(DoorwayWithdrawHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private static Task<Guid> PlaceByHandAsync(DoorwayParty party, Guid negotiation, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(party.Client, negotiation, amount));

    private static Task<Guid> CounterByHandAsync(DoorwayParty party, Guid offer, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.CounterAsync(party.Client, offer, amount));

    [Fact]
    public async Task T22_39_AWithdraw_TakesBackTheSidesOpenOffer_AtOnce_ToldByOfferWithdrawn_ARetryAnswersFromItsReceipt()
    {
        // The copy's values never refuse a withdraw (rules 1 and 2 only).
        var deal = await DealAsync(_host,
            buyersOriginal: """{"name":"TEST priced","strategyBody":"Stay low.","guardrails":{"lowestValue":10,"highestValue":20,"currency":"USD"}}""");
        var offer = await PlaceByHandAsync(deal.Buyer, deal.Negotiation, 5000m);

        string first;
        using (var withdrawn = await KeyedAsync(deal.Buyer.Assistant, "withdraw-1", "withdraw_offer", Offer(offer)))
        {
            var answer = await MovedAsync(withdrawn, "withdraw_offer");
            Assert.Equal((offer, "Withdrawn"), (OfferIdOf(answer), ByName(answer)["status"].Value.GetString()));
            first = await withdrawn.Content.ReadAsStringAsync();
        }

        Assert.Equal(OfferStatus.Withdrawn, (await ListingTestHarness.OfferAsync(_host, offer)).Status);
        Assert.Contains(await HistoryAsync(_host, offer), h => h.Action == OfferHistoryEntry.Withdrawn && h.DoorwayBotId == deal.Buyer.BotId);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferWithdrawn));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
        var rows = await RowsAsync(_host, deal.Negotiation);

        // A retry with the same key: the first answer, nothing added.
        using (var again = await KeyedAsync(deal.Buyer.Assistant, "withdraw-1", "withdraw_offer", Offer(offer)))
        {
            await MovedAsync(again, "withdraw_offer");
            Assert.Equal(first, await again.Content.ReadAsStringAsync());
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));

        // No longer open: the route's 409.
        await AssertMoveRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(offer)),
            HttpStatusCode.Conflict, "Offer is Withdrawn, cannot withdraw");
    }

    [Fact]
    public async Task T22_39_NotTheSidesOffer404_NotOpen409_NoCopyRefused()
    {
        var deal = await DealAsync(_host);
        var owners = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 500m);

        // The other side's offer, and a stranger: 404, no body.
        await AssertNotFoundAsync(InvokeAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(owners)));
        var stranger = await PartyAsync(_host, "stranger");
        await AssertNotFoundAsync(InvokeAsync(stranger.Assistant, "withdraw_offer", Offer(owners)));

        // A negotiation not Open: the route's 409.
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        await AssertMoveRefusedAsync(InvokeAsync(deal.Owner.Assistant, "withdraw_offer", Offer(owners)),
            HttpStatusCode.Conflict, OfferEndpoints.PausedRefusal);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Open);
        Assert.Equal(OfferStatus.Open, (await ListingTestHarness.OfferAsync(_host, owners)).Status);

        // No copy: rule 1.
        var bare = await DealAsync(_host, ownersOriginal: null);
        var bareOffer = await PlaceByHandAsync(bare.Owner, bare.Negotiation, 500m);
        await AssertRefusedAsync(InvokeAsync(bare.Owner.Assistant, "withdraw_offer", Offer(bareOffer)),
            DoorwayRefusals.NoCopyReason, DoorwayRefusals.NoCopyText);
        Assert.Equal(OfferStatus.Open, (await ListingTestHarness.OfferAsync(_host, bareOffer)).Status);
    }

    [Fact]
    public async Task T22_39_AWithdraw_IsNotARound_AndNeverCountsTowardTheRepeat()
    {
        // maxRounds 2: place, withdraw, place, withdraw, then the third place refused.
        var deal = await DealAsync(_host,
            buyersOriginal: """{"name":"TEST two rounds","strategyBody":"Two tries.","guardrails":{"maxRounds":2}}""");
        for (var i = 0; i < 2; i++)
        {
            var placed = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m + i);
            await MoveOkAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(placed));
        }

        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 103m)),
            DoorwayRefusals.RoundsReason, DoorwayRefusals.RoundsText);

        // Their 85, our 90, their 85, our 90 withdrawn, their 85, our 90: still the repeat.
        var run = await DealAsync(_host);
        var theirs = await PlaceByHandAsync(run.Owner, run.Negotiation, 85m);
        var ours = await CounterOkAsync(run.Buyer, theirs, 90m);
        theirs = await CounterByHandAsync(run.Owner, ours, 85m);
        ours = await CounterOkAsync(run.Buyer, theirs, 90m);
        await MoveOkAsync(run.Buyer.Assistant, "withdraw_offer", Offer(ours));
        theirs = await PlaceByHandAsync(run.Owner, run.Negotiation, 85m);
        await AssertRefusedAsync(InvokeAsync(run.Buyer.Assistant, "counter_offer", Counter(theirs, 90m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);

        // After the stop: a withdraw acts, writes no final-move row and leaves finalMoveLeft as it was.
        var byHand = await CounterByHandAsync(run.Buyer, theirs, 95m);
        Assert.Equal((true, true), await StopReadAsync(run.Buyer, run.Negotiation));
        await MoveOkAsync(run.Buyer.Assistant, "withdraw_offer", Offer(byHand));
        Assert.Empty(await FinalMovesAsync(_host, run.Negotiation));
        Assert.Equal((true, true), await StopReadAsync(run.Buyer, run.Negotiation));
    }
}
