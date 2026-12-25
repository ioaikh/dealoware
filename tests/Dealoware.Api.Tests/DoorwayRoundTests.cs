using System.Net;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Events;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;
using Waits = Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e1 (task document 2.5, 3.4): the rounds. T22-13 (the strategy's <c>maxRounds</c>), T22-14
/// (the platform's round limit, per side, with its stop row and <c>doorway-stopped</c>), T22-38
/// (the final move after the round limit: a decline, a close; the accept, T22f's tests below), and
/// T22-10's keyed <c>platformLimit</c> refusal that finds its committed twin. T22f adds the accept
/// under the round limit: never a round (T22-13), the final move that waits (T22-38), and refused
/// with the last-move text once that move is used (T22-14). The platform's limit is set
/// through the console at the start of each test, so the class has a PostgreSQL database of its
/// own; runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayRoundTests : IClassFixture<DoorwayRoundHost>
{
    private readonly DoorwayRoundHost _host;

    public DoorwayRoundTests(DoorwayRoundHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private static Task<Guid> CounterByHandAsync(DoorwayParty party, Guid offer, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.CounterAsync(party.Client, offer, amount));

    private static Task<Guid> PlaceByHandAsync(DoorwayParty party, Guid negotiation, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(party.Client, negotiation, amount));

    /// <summary>
    /// The buyer's assistant at the platform's limit of two rounds, refused once: a place, the
    /// owner's counter by hand, a counter, the owner's counter by hand, and the third refused. The
    /// owner's last counter, open.
    /// </summary>
    private async Task<(Deal Deal, Guid OwnersOpen)> StoppedAsync()
    {
        await SetRoundLimitAsync(_host, 2);
        var deal = await DealAsync(_host);
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        var owners = await CounterByHandAsync(deal.Owner, first, 300m);
        var second = await CounterOkAsync(deal.Buyer, owners, 110m);
        var ownersOpen = await CounterByHandAsync(deal.Owner, second, 290m);
        Assert.Equal((false, false), await StopReadAsync(deal.Buyer, deal.Negotiation));

        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersOpen, 120m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        // The move changed nothing; its refusal's record added the stop row and the event only.
        var after = (await RowsAsync(_host, deal.Negotiation)).Split('\n');
        Assert.Equal(before.Split('\n'), after.Where(l => !l.StartsWith("stop ", StringComparison.Ordinal) && !l.Contains(" doorway-stopped ", StringComparison.Ordinal)));
        Assert.Single(after, l => l == "stop a round-limit");
        Assert.Single(after, l => l.EndsWith(" doorway-stopped round-limit", StringComparison.Ordinal));
        return (deal, ownersOpen);
    }

    // ---- T22-13: the strategy's limit on rounds -----------------------------------------------

    [Fact]
    public async Task T22_13_EachSidesDoorwayPlacesAndCounters_AreCounted_MaxRoundsRefusesTheNext_AndTellsNoOne()
    {
        await SetRoundLimitAsync(_host, 20);
        var deal = await DealAsync(_host,
            buyersOriginal: """{"name":"TEST two rounds","strategyBody":"Two tries.","guardrails":{"maxRounds":2}}""");

        // Round 1: the buyer's assistant places; the owner's assistant counters (the other side, not counted).
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        var owners = await CounterOkAsync(deal.Owner, first, 300m);
        // A counter by hand is not counted.
        var byHand = await CounterByHandAsync(deal.Buyer, owners, 120m);
        var ownersAgain = await CounterOkAsync(deal.Owner, byHand, 290m);
        // A decline by the buyer's assistant is not counted either.
        await MoveOkAsync(deal.Buyer.Assistant, "decline_offer", Offer(ownersAgain));
        // Round 2.
        await PlaceOkAsync(deal.Buyer, deal.Negotiation, 130m);
        var ownersThird = await CounterOkAsync(deal.Owner, (await NegotiationDealHelper.OffersOfNegotiationAsync(_host, deal.Negotiation))
            .Single(o => o.Status == OfferStatus.Open && o.FromParticipantId == deal.Buyer.Sub).Id, 280m);

        // The third is refused with rounds; nothing written; no stop, no event.
        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersThird, 140m)),
            DoorwayRefusals.RoundsReason, DoorwayRefusals.RoundsText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
        Assert.Empty(await StopsAsync(_host, deal.Negotiation));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));

        // A move by hand is never limited; a decline and a close still act past it (S05).
        var buyersByHand = await CounterByHandAsync(deal.Buyer, ownersThird, 150m);
        var ownersFourth = await CounterOkAsync(deal.Owner, buyersByHand, 270m);
        await MoveOkAsync(deal.Buyer.Assistant, "decline_offer", Offer(ownersFourth));
        await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Empty(await FinalMovesAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T22_13_ALowerMaxRoundsOnANewCopy_StopsAtOnce()
    {
        await SetRoundLimitAsync(_host, 20);
        var deal = await DealAsync(_host,
            buyersOriginal: """{"name":"TEST five rounds","strategyBody":"Five tries.","guardrails":{"maxRounds":5}}""");
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        var owners = await CounterByHandAsync(deal.Owner, first, 300m);
        var second = await CounterOkAsync(deal.Buyer, owners, 110m);
        var ownersOpen = await CounterByHandAsync(deal.Owner, second, 290m);

        // A new copy with a lower limit than the two rounds made (S14).
        await CopyAsync(deal.Buyer, deal.Negotiation, """{"name":"TEST one round","strategyBody":"One try.","guardrails":{"maxRounds":1}}""");
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersOpen, 120m)),
            DoorwayRefusals.RoundsReason, DoorwayRefusals.RoundsText);
    }

    // ---- T22-14: the platform's round limit ---------------------------------------------------

    [Fact]
    public async Task T22_14_ThePlatformsLimit_RefusesPerSide_RecordsTheStop_TellsBothOwnersOnce()
    {
        var (deal, ownersOpen) = await StoppedAsync();

        var stop = Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayStop.RoundLimit), (stop.Side, stop.Reason));
        var told = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
        Assert.Equal((EngineEvent.ReasonRoundLimit, deal.Buyer.Sub, EngineEvent.RoundLimitKey(deal.Negotiation, DoorwaySide.A)),
            (told.Reason, told.ActorSub, told.DedupeKey));

        // Its message: you to the stopped side's owner, other-party to the other; the reason; no sub.
        foreach (var (recipient, other, by) in new[] { (deal.Buyer.Sub, deal.Owner.Sub, "you"), (deal.Owner.Sub, deal.Buyer.Sub, "other-party") })
        {
            var message = EventMessages.Build(Guid.NewGuid(), told, recipient, other, null);
            var body = JsonDocument.Parse(message).RootElement;
            Assert.Equal(("doorway-stopped", by, "round-limit", deal.Negotiation),
                (body.GetProperty("type").GetString(), body.GetProperty("by").GetString(), body.GetProperty("reason").GetString(), body.GetProperty("negotiationId").GetGuid()));
            Assert.DoesNotContain(other, message, StringComparison.Ordinal);
        }

        // A second refused try: the same text, no second stop or event.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 125m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersOpen, 125m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));

        // The reads are allowed: stopped, the final move left.
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));

        // The other side's assistant is not affected.
        Assert.Equal((false, false), await StopReadAsync(deal.Owner, deal.Negotiation));
        await MoveOkAsync(deal.Owner.Assistant, "withdraw_offer", Offer(ownersOpen));
        var ownersNew = await PlaceOkAsync(deal.Owner, deal.Negotiation, 280m);

        // A move by hand is never limited.
        var byHand = await CounterByHandAsync(deal.Buyer, ownersNew, 130m);
        Assert.Equal(OfferStatus.Open, (await ListingTestHarness.OfferAsync(_host, byHand)).Status);
    }

    // ---- T22-38: the final move after the round limit -----------------------------------------

    [Fact]
    public async Task T22_38_AfterTheRoundLimit_ADeclineIsTheOneFinalMove_ThenEveryMoveButAWithdrawIsRefused()
    {
        var (deal, ownersOpen) = await StoppedAsync();
        var mark = (await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped)).Count;

        // A refused try does not use the final move: an offer no longer open (its route's 409).
        await MoveOkAsync(deal.Owner.Assistant, "withdraw_offer", Offer(ownersOpen));
        await AssertMoveRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(ownersOpen)),
            HttpStatusCode.Conflict, "Offer is Withdrawn, cannot decline");
        Assert.Empty(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));

        // The final move: a decline, with a key; it acts at once, told by offer-declined only.
        var owners = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 270m);
        string first;
        using (var declined = await KeyedAsync(deal.Buyer.Assistant, "final-1", "decline_offer", Offer(owners)))
        {
            await MovedAsync(declined, "decline_offer");
            first = await declined.Content.ReadAsStringAsync();
        }

        Assert.Equal(OfferStatus.Declined, (await ListingTestHarness.OfferAsync(_host, owners)).Status);
        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayFinalMove.Decline, (Guid?)owners, deal.Buyer.BotId), (final.Side, final.Move, final.OfferId, final.BotId));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferDeclined));
        Assert.Equal(mark, (await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped)).Count);

        // A retry with the same key answers from its receipt and adds no row.
        using (var again = await KeyedAsync(deal.Buyer.Assistant, "final-1", "decline_offer", Offer(owners)))
        {
            await MovedAsync(again, "decline_offer");
            Assert.Equal(first, await again.Content.ReadAsStringAsync());
        }

        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));

        // After it: place, counter, decline and close refused with the last-move text.
        var ownersNext = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 260m);
        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 130m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersNext, 130m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(ownersNext)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));

        // A move by hand still acts, and the withdraw of it by the assistant (T22-39).
        var byHand = await CounterByHandAsync(deal.Buyer, ownersNext, 140m);
        await MoveOkAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(byHand));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));

        // The other side's assistant keeps its moves.
        await MoveOkAsync(deal.Owner.Assistant, "close_negotiation", Target(deal.Negotiation));
    }

    [Fact]
    public async Task T22_38_AfterTheRoundLimit_ACloseIsTheOneFinalMove_ToldByItsOwnEvents()
    {
        var (deal, ownersOpen) = await StoppedAsync();

        await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await ListingTestHarness.OfferAsync(_host, ownersOpen)).Status);
        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayFinalMove.Close, (Guid?)null, deal.Buyer.BotId), (final.Side, final.Move, final.OfferId, final.BotId));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.NegotiationClosed));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferCancelled));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
    }

    [Fact]
    public async Task T22_38_TheRoundLimitFirstReached_AfterTheSidesFinalMoveUnderTheRepeat_SaysTheLastMoveIsMade()
    {
        await SetRoundLimitAsync(_host, 2);
        var deal = await DealAsync(_host);

        // The buyer's assistant makes its two rounds at 90; the owner answers 85 by hand; the
        // buyer's third 90 by hand.
        var owners = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 85m);
        var ours = await CounterOkAsync(deal.Buyer, owners, 90m);
        owners = await CounterByHandAsync(deal.Owner, ours, 85m);
        ours = await CounterOkAsync(deal.Buyer, owners, 90m);
        owners = await CounterByHandAsync(deal.Owner, ours, 85m);
        var buyersByHand = await CounterByHandAsync(deal.Buyer, owners, 90m);

        // The owner's assistant would make the repeat: refused, the stop of both sides recorded.
        await AssertRefusedAsync(InvokeAsync(deal.Owner.Assistant, "counter_offer", Counter(buyersByHand, 85m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);

        // The buyer's side uses its one final move under the repeat: a decline.
        var ownersPlaced = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 84m);
        await ListingTestHarness.OkAsync(deal.Buyer.Client.PostAsync($"/offers/{buyersByHand}/withdraw", null));
        await MoveOkAsync(deal.Buyer.Assistant, "decline_offer", Offer(ownersPlaced));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));

        // Its next counter first reaches the round limit (rule 7 before rule 8): refused with the
        // text that says the last move is made; the round-limit stop and its event still recorded.
        var ownersNext = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 83m);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersNext, 95m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        var stops = await StopsAsync(_host, deal.Negotiation);
        Assert.Equal([(DoorwaySide.A, DoorwayStop.RoundLimit), (DoorwaySide.Both, DoorwayStop.Repeat)],
            stops.OrderBy(s => s.Side, StringComparer.Ordinal).Select(s => (s.Side, s.Reason)).ToArray());
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped), e => e.Reason == EngineEvent.ReasonRoundLimit);
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));
    }

    // ---- T22-11: the order of rules 6, 7 and 8 ------------------------------------------------

    [Fact]
    public async Task T22_11_TheStrategysRounds_AreJudgedBeforeThePlatformsLimit_NoStopRecorded()
    {
        await SetRoundLimitAsync(_host, 1);
        var deal = await DealAsync(_host,
            buyersOriginal: """{"name":"TEST one round","strategyBody":"One try.","guardrails":{"maxRounds":1}}""");
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        var owners = await CounterByHandAsync(deal.Owner, first, 300m);

        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 120m)),
            DoorwayRefusals.RoundsReason, DoorwayRefusals.RoundsText);
        Assert.Empty(await StopsAsync(_host, deal.Negotiation));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
    }

    [Fact]
    public async Task T22_11_ThePlatformsLimit_IsJudgedBeforeTheRepeat_OnlyTheRoundLimitStopRecorded()
    {
        await SetRoundLimitAsync(_host, 2);
        var deal = await DealAsync(_host);
        var owners = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 85m);
        for (var i = 0; i < 2; i++)
        {
            var ours = await CounterOkAsync(deal.Buyer, owners, 90m);
            owners = await CounterByHandAsync(deal.Owner, ours, 85m);
        }

        // The buyer's third 90 would make the repeat, and its rounds are at the limit.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 90m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        var stop = Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayStop.RoundLimit), (stop.Side, stop.Reason));
    }

    // ---- T22f: the accept under the round limit (T22-13, T22-14, T22-38) ----------------------

    [Fact]
    public async Task T22_38_AfterTheRoundLimit_TheAccept_IsTheFinalMove_AndWaits_WithWaitingOff_ItsKeyedRetryAddsNothing_RefusedAcceptsLeaveItUnused_ThenOnlyAWithdrawActs()
    {
        await SetRoundLimitAsync(_host, 2);
        await Waits.SetEveryAcceptWaitsAsync(_host, on: true);
        var deal = await DealAsync(_host, buyersOriginal: Waits.PricedOriginal);

        // Round 1, then the owner's 300 by hand. An accept of it waits ("every accept waits") and
        // the owner rejects it. T22-13: an accept is never a round, so the counter after it is
        // round 2 and acts at the limit of two.
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        var owners = await CounterByHandAsync(deal.Owner, first, 300m);
        var early = await WaitsOkAsync(deal.Buyer.Assistant, owners);
        using (var reject = await Waits.RejectAsync(deal.Buyer.Client, early))
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        var second = await CounterOkAsync(deal.Buyer, owners, 110m);
        var ownersOpen = await CounterByHandAsync(deal.Owner, second, 290m);

        // The owner's 290 waits too, and is rejected; then the third round is refused: the stop.
        var rejected = await WaitsOkAsync(deal.Buyer.Assistant, ownersOpen);
        using (var reject = await Waits.RejectAsync(deal.Buyer.Client, rejected))
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(ownersOpen, 120m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));
        await Waits.SetEveryAcceptWaitsAsync(_host, on: false);

        // Accepts refused after the stop leave the final move unused: the owner's rejection, and an
        // offer outside the values.
        await AssertRefusedAsync(Waits.AcceptAsync(deal.Buyer, ownersOpen), DoorwayAccepts.OwnerRejectedReason, DoorwayAccepts.OwnerRejectedText);
        await ListingTestHarness.OkAsync(deal.Owner.Client.PostAsync($"/offers/{ownersOpen}/withdraw", null));
        var outside = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 2000m);
        await AssertRefusedAsync(Waits.AcceptAsync(deal.Buyer, outside), DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        Assert.Empty(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));
        Assert.Equal(2, await ListingTestHarness.ReadAsync(_host, db => db.WaitingAccepts.CountAsync(w => w.NegotiationId == deal.Negotiation)));

        // The final move: an accept of an offer with no terms waits for afterStop alone, the setting
        // off and the copy asking no one. Its row, the side's final-move row; finalMoveLeft false.
        await ListingTestHarness.OkAsync(deal.Owner.Client.PostAsync($"/offers/{outside}/withdraw", null));
        var last = await Waits.OfferByHandAsync(deal.Owner, deal.Negotiation, 280m);
        string firstText;
        Guid waiting;
        using (var waits = await KeyedAsync(deal.Buyer.Assistant, "final-accept", "accept_offer", Offer(last)))
        {
            waiting = await WaitsAsync(waits, last);
            firstText = await waits.Content.ReadAsStringAsync();
        }

        Assert.Equal(["afterStop"], WaitingAccept.WordsOf((await Waits.RowAsync(_host, waiting)).Reasons));
        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayFinalMove.Accept, (Guid?)last, deal.Buyer.BotId), (final.Side, final.Move, final.OfferId, final.BotId));
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));

        // A retry with the same key answers from its receipt and adds no row.
        var rows = await RowsAsync(_host, deal.Negotiation);
        using (var again = await KeyedAsync(deal.Buyer.Assistant, "final-accept", "accept_offer", Offer(last)))
        {
            Assert.Equal(waiting, await WaitsAsync(again, last));
            Assert.Equal(firstText, await again.Content.ReadAsStringAsync());
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Single(await Waits.RowsOfOfferAsync(_host, last));

        // After it: place, counter, decline and close refused with the last-move text.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 130m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(last, 130m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(last)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));

        // A withdraw still acts (T22-19): the side's own offer, placed by hand, withdrawn by its
        // assistant; the wait still waiting.
        var byHand = await PlaceByHandAsync(deal.Buyer, deal.Negotiation, 140m);
        await MoveOkAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(byHand));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal("waiting", await Waits.StatusOfAsync(deal.Buyer.Client, waiting));

        // The owner's approval makes the deal.
        using (var approved = await Waits.ApproveAsync(deal.Buyer.Client, waiting))
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(NegotiationStatus.Agreed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
    }

    [Fact]
    public async Task T22_14_AfterTheAcceptsFinalMove_UnderTheRoundLimit_ItsWaitRejected_TheNextAcceptIsRefusedWithTheLastMoveText()
    {
        await Waits.SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, ownersOpen) = await StoppedAsync();

        // The buyer's copy asks its owner (the neutral original), the owner's counter by hand has
        // terms the copy does not list; the wait is also the final move.
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, ownersOpen);
        Assert.Equal(["strategyAsksOwner", "termsNotListed", "afterStop"], WaitingAccept.WordsOf((await Waits.RowAsync(_host, waiting)).Reasons));
        using (var reject = await Waits.RejectAsync(deal.Buyer.Client, waiting))
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

        var rows = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(Waits.AcceptAsync(deal.Buyer, ownersOpen), DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitMadeText);
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));
    }

    // ---- T22-10: a keyed platformLimit refusal with a committed twin --------------------------

    [Fact]
    public async Task T22_10_AKeyedPlatformLimitRefusal_WhoseKeyFindsACommittedTwin_AnswersTheTwin_NoStopNoEvent()
    {
        await SetRoundLimitAsync(_host, 1);
        var deal = await DealAsync(_host);
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        await CounterByHandAsync(deal.Owner, first, 300m);

        // The first is refused at the limit of one, and held before it looks for its twin.
        _host.Barrier.Arm(KeyBarrier.HoldAtSecondReceiptRead);
        var held = KeyedAsync(deal.Buyer.Assistant, "twin-limit", "create_offer", Place(deal.Negotiation, 150m));
        try
        {
            await _host.Barrier.Reached.WaitAsync(TimeSpan.FromSeconds(30));

            // Meanwhile the limit is raised, and the twin under the same key takes effect.
            await SetRoundLimitAsync(_host, 20);
            string twinText;
            using (var twin = await KeyedAsync(deal.Buyer.Assistant, "twin-limit", "create_offer", Place(deal.Negotiation, 150m)))
            {
                await MovedAsync(twin, "create_offer");
                twinText = await twin.Content.ReadAsStringAsync();
            }

            _host.Barrier.Release();
            using var answer = await held;
            await MovedAsync(answer, "create_offer");
            Assert.Equal(twinText, await answer.Content.ReadAsStringAsync());
        }
        finally
        {
            _host.Barrier.Release();
        }

        Assert.Empty(await StopsAsync(_host, deal.Negotiation));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
    }
}
