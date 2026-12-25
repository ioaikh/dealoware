using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Events;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e1 (task document 2.8, 3.4): the repeat stop, three moves of each side (question 5 (a);
/// T22-17, the accept clause T22f's), and the final move of each side after it (T22-38's
/// decline and close). The platform's round limit is left at its default of 20. On the
/// Platform's test host; runs on SQLite, and in the PostgreSQL CI job, which runs this class by
/// its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayRepeatStopTests : IClassFixture<DoorwayRepeatHost>
{
    private readonly DoorwayRepeatHost _host;

    public DoorwayRepeatStopTests(DoorwayRepeatHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private static Task<Guid> CounterByHandAsync(DoorwayParty party, Guid offer, decimal? amount, string? currency = "USD", string? terms = null)
        => ListingTestHarness.CreatedIdAsync(party.Client.PostAsJsonAsync($"/offers/{offer}/counter", new { amount, currency, terms }));

    private static Task<Guid> PlaceByHandAsync(DoorwayParty party, Guid negotiation, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(party.Client, negotiation, amount));

    /// <summary>
    /// Their 85 by hand, our 90 by the buyer's assistant, in turn, twice; their third 85; our third
    /// 90 refused with <c>repeatStop</c>. The owner's third 85, open.
    /// </summary>
    private async Task<(Deal Deal, Guid TheirsOpen)> RepeatedAsync()
    {
        var deal = await DealAsync(_host);
        var theirs = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 85m);
        for (var i = 0; i < 2; i++)
        {
            var ours = await CounterOkAsync(deal.Buyer, theirs, 90m);
            theirs = await CounterByHandAsync(deal.Owner, ours, 85m);
        }

        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(theirs, 90m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);

        // Nothing of the move; the stop row (both sides) and the event only.
        var after = (await RowsAsync(_host, deal.Negotiation)).Split('\n');
        Assert.Equal(before.Split('\n'), after.Where(l => !l.StartsWith("stop ", StringComparison.Ordinal) && !l.Contains(" doorway-stopped ", StringComparison.Ordinal)));
        Assert.Single(after, l => l == "stop both repeat");
        Assert.Single(after, l => l.EndsWith(" doorway-stopped repeat", StringComparison.Ordinal));
        return (deal, theirs);
    }

    /// <summary>Their 85 and our 90 in turn with <paramref name="third"/> in place of their second 85; no stop.</summary>
    private async Task AssertTheRunIsBrokenAsync(Func<DoorwayParty, Guid, Task<Guid>> third)
    {
        var deal = await DealAsync(_host);
        var theirs = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 85m);
        var ours = await CounterOkAsync(deal.Buyer, theirs, 90m);
        theirs = await third(deal.Owner, ours);
        ours = await CounterOkAsync(deal.Buyer, theirs, 90m);
        theirs = await CounterByHandAsync(deal.Owner, ours, 85m);
        await CounterOkAsync(deal.Buyer, theirs, 90m);
        Assert.Empty(await StopsAsync(_host, deal.Negotiation));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
    }

    // ---- T22-17 -------------------------------------------------------------------------------

    [Fact]
    public async Task T22_17_OurThird90_IsRefused_TheStopRecorded_BothOwnersToldOnce()
    {
        var (deal, theirs) = await RepeatedAsync();

        var told = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
        Assert.Equal((EngineEvent.ReasonRepeat, EngineEvent.ActorEngine, (string?)null, EngineEvent.RepeatKey(deal.Negotiation)),
            (told.Reason, told.ActorKind, told.ActorSub, told.DedupeKey));
        foreach (var (recipient, other) in new[] { (deal.Buyer.Sub, deal.Owner.Sub), (deal.Owner.Sub, deal.Buyer.Sub) })
        {
            var body = JsonDocument.Parse(EventMessages.Build(Guid.NewGuid(), told, recipient, other, null)).RootElement;
            Assert.Equal(("doorway-stopped", "engine", "repeat"),
                (body.GetProperty("type").GetString(), body.GetProperty("by").GetString(), body.GetProperty("reason").GetString()));
        }

        // A second try: the same refusal, told no more.
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(theirs, 91m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);
        Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));

        // Both sides' assistants are stopped, each with its final move left; reads allowed.
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));
        Assert.Equal((true, true), await StopReadAsync(deal.Owner, deal.Negotiation));

        // A move by hand is allowed.
        await CounterByHandAsync(deal.Buyer, theirs, 90m);
    }

    [Fact]
    public async Task T22_17_EachSideKeepsItsOwnFinalMove_ThenEveryMoveButAWithdrawIsRefused()
    {
        var (deal, theirs) = await RepeatedAsync();

        // A refused try (an offer the caller made, 404) does not use the final move.
        var ours = await CounterByHandAsync(deal.Buyer, theirs, 92m);
        await AssertNotFoundAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(ours)));
        Assert.Empty(await FinalMovesAsync(_host, deal.Negotiation));

        // The owner's side: its final move, a decline of our offer.
        await MoveOkAsync(deal.Owner.Assistant, "decline_offer", Offer(ours));
        var ownersFinal = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.B, DoorwayFinalMove.Decline, (Guid?)ours, deal.Owner.BotId), (ownersFinal.Side, ownersFinal.Move, ownersFinal.OfferId, ownersFinal.BotId));
        Assert.Equal((true, false), await StopReadAsync(deal.Owner, deal.Negotiation));

        // The buyer's side still has its own.
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 95m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);

        // After the owner's final move: its place, decline and close refused with the last-move text.
        var ownersAgain = await PlaceByHandAsync(deal.Buyer, deal.Negotiation, 93m);
        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Owner.Assistant, "decline_offer", Offer(ownersAgain)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Owner.Assistant, "counter_offer", Counter(ownersAgain, 85m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Owner.Assistant, "close_negotiation", Target(deal.Negotiation)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatMadeText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));

        // The owner's own offer by hand, withdrawn by its assistant: it acts, no final-move row.
        await ListingTestHarness.OkAsync(ListingTestHarness.DeclineAsync(deal.Owner.Client, ownersAgain));
        var ownersByHand = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 86m);
        await MoveOkAsync(deal.Owner.Assistant, "withdraw_offer", Offer(ownersByHand));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));

        // The buyer's final move: a close.
        await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
        var finals = await FinalMovesAsync(_host, deal.Negotiation);
        Assert.Equal([(DoorwaySide.A, DoorwayFinalMove.Close), (DoorwaySide.B, DoorwayFinalMove.Decline)],
            finals.OrderBy(f => f.Side, StringComparer.Ordinal).Select(f => (f.Side, f.Move)).ToArray());
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
    }

    [Fact]
    public async Task T22_17_AmountsAreComparedAsStored_TwoDecimals_OnBothDatabases()
    {
        // 90.001, 90.004 and 90 are each stored as 90.00 on PostgreSQL (decimal(18,2)); SQLite keeps
        // the decimals as sent. The repeat compares every amount as stored, so it acts on both.
        var deal = await DealAsync(_host);
        var theirs = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 85m);
        foreach (var amount in new[] { 90.001m, 90.004m })
        {
            var ours = await CounterOkAsync(deal.Buyer, theirs, amount);
            theirs = await CounterByHandAsync(deal.Owner, ours, 85m);
        }

        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(theirs, 90m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);
        var stop = Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.Both, DoorwayStop.Repeat), (stop.Side, stop.Reason));

        // Half a cent rounds away from zero, as PostgreSQL rounds it: 90.005 is 90.01, not 90.00.
        Assert.False(DoorwayGuard.WouldRepeat(
            [
                new("them", 85m, "USD", DateTimeOffset.UnixEpoch, null), new("us", 90m, "USD", DateTimeOffset.UnixEpoch, null),
                new("them", 85m, "USD", DateTimeOffset.UnixEpoch, null), new("us", 90m, "USD", DateTimeOffset.UnixEpoch, null),
                new("them", 85m, "USD", DateTimeOffset.UnixEpoch, null)
            ],
            "us", 90.005m, "USD"));
    }

    [Fact]
    public async Task T22_17_TheRunIsBroken_ByTheOtherSideMoving_AnotherCurrency_OrAMoveWithNoAmount()
    {
        // One side repeating while the other moves never stops.
        var deal = await DealAsync(_host);
        var theirs = await PlaceByHandAsync(deal.Owner, deal.Negotiation, 85m);
        for (var step = 1; step <= 4; step++)
        {
            var ours = await CounterOkAsync(deal.Buyer, theirs, 90m);
            theirs = await CounterByHandAsync(deal.Owner, ours, 85m + step);
        }

        Assert.Empty(await StopsAsync(_host, deal.Negotiation));

        await AssertTheRunIsBrokenAsync((owner, ours) => CounterByHandAsync(owner, ours, 85m, currency: "EUR"));
        await AssertTheRunIsBrokenAsync((owner, ours) => CounterByHandAsync(owner, ours, null, currency: null, terms: "TEST make me a better offer"));
    }
}
