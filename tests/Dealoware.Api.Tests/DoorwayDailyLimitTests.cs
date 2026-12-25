using System.Net;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using static Dealoware.Api.Tests.DoorwayLimitSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e2 (task document 2.7, 2.10, 2.12, 3.4; E5.7, question 3 (a)): the daily call limit at the
/// doorway. T22-15 but the waiting accepts (T22f): a side's assistant's reads, moves and refused
/// moves on one negotiation counted; its moves by hand not counted; the call past the limit 429
/// <c>dailyLimit</c> with <c>Retry-After</c> to the next UTC midnight; the other side and another
/// negotiation not affected; that side's owner only told, once a day, also when the operator lowers
/// the limit below the day's count; a call that is 404 not counted there; the next day allowed
/// again (the row's window start moved back one day). And T22-23's daily count at its last call:
/// two calls at once, one refused and one event (2.12), proved on PostgreSQL in CI's job, which
/// runs this class by its name. Every limit is set through the console; each test waits away from
/// a UTC midnight so its day stays one.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayDailyLimitTests : IClassFixture<DoorwayDailyHost>, IDisposable
{
    private readonly DoorwayDailyHost _host;

    public DoorwayDailyLimitTests(DoorwayDailyHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    public void Dispose() => ResetSearch(_host);

    private Task<List<EngineEvent>> DailyStopsAsync(Guid negotiation)
        => EventsAsync(_host, negotiation, EngineEvent.DoorwayStopped);

    [Fact]
    public async Task T22_15_ASidesReadsMovesAndRefusedMoves_AreCounted_TheCallPastTheLimitIs429_UntilTheNextUtcMidnight()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 5, safety: 1_000);
        var deal = await DealAsync(_host);
        var buyer = deal.Buyer;

        // The owner's moves by hand are not counted, on either side.
        var ownersOffer = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));
        Assert.Equal(0, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.B));
        Assert.Equal(0, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));

        // Reads, a move by its negotiation, a move by its offer's negotiation, a refused move.
        await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        await ReadOkAsync(buyer.Assistant, "get_strategy", Target(deal.Negotiation));
        var placed = await PlaceOkAsync(buyer, deal.Negotiation, 300m);
        // One open offer per side: the route's own refusal, counted.
        using (var second = await InvokeAsync(buyer.Assistant, "create_offer", Place(deal.Negotiation, 310m)))
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        await MoveOkAsync(buyer.Assistant, "withdraw_offer", Offer(placed));
        Assert.Equal(5, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
        var rows = await RowsAsync(_host, deal.Negotiation);

        // The sixth call, a counter of the owner's offer: 429 dailyLimit, nothing of the move written.
        using (var refused = await InvokeAsync(buyer.Assistant, "counter_offer", Counter(ownersOffer, 400m)))
            await AssertDailyLimitedAsync(_host, refused);
        using (var read = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(deal.Negotiation)))
            await AssertDailyLimitedAsync(_host, read);
        Assert.Equal(7, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
        var after = await RowsAsync(_host, deal.Negotiation);
        // Only the stop event is new (told to the side's owner, below).
        Assert.Equal(rows.Split('\n').Length + 1, after.Split('\n').Length);
        Assert.Contains(" doorway-stopped daily-limit", after, StringComparison.Ordinal);

        // The other side's assistant is not affected, nor the buyer's in another negotiation.
        await ReadOkAsync(deal.Owner.Assistant, "get_negotiation", Target(deal.Negotiation));
        await MoveOkAsync(deal.Owner.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Equal(2, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.B));
        var otherListing = await ListingTestHarness.CreateIdAsync(deal.Owner.Client);
        var otherNegotiation = await ListingTestHarness.StartIdAsync(buyer.Client, otherListing);
        await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(otherNegotiation));
        Assert.Equal(1, await DailyCountAsync(_host, otherNegotiation, DoorwaySide.A));
    }

    [Fact]
    public async Task T22_15_ACallThatIs404_IsNotCountedThere_AndARepeatFromItsReceiptIsNotCountedAgain()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);
        var others = await DealAsync(_host);
        var othersOffer = await CreatedIdAsync(PlaceAsync(others.Owner.Client, others.Negotiation, 500m));

        // Not a party: 404, and no daily row for that negotiation, on either side.
        foreach (var (tool, parameters) in new (string, object)[]
                 {
                     ("get_negotiation", Target(others.Negotiation)),
                     ("get_strategy", Target(others.Negotiation)),
                     ("create_offer", Place(others.Negotiation, 10m)),
                     ("close_negotiation", Target(others.Negotiation)),
                     ("counter_offer", Counter(othersOffer, 10m)),
                     ("decline_offer", Offer(othersOffer)),
                     ("withdraw_offer", Offer(othersOffer))
                 })
        {
            using var hidden = await InvokeAsync(deal.Buyer.Assistant, tool, parameters);
            await DoorwayTestSupport.AssertNotFoundAsync(hidden);
        }

        Assert.False(await AnyDailyRowAsync(_host, others.Negotiation));

        // A keyed place, then its repeat: the repeat is answered from its receipt, before the
        // daily counter.
        var key = "daily-" + TestIds.Letters(12);
        using (var first = await KeyedAsync(deal.Buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 40m)))
            await MovedAsync(first, "create_offer");
        Assert.Equal(1, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
        using (var again = await KeyedAsync(deal.Buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 40m)))
            await MovedAsync(again, "create_offer");
        Assert.Equal(1, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
    }

    [Fact]
    public async Task T22_15_ThatSidesOwnerOnly_IsTold_OnceADay_AlsoWhenTheOperatorLowersTheLimitBelowTheDaysCount()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 10, safety: 1_000);
        var deal = await DealAsync(_host);
        for (var i = 0; i < 3; i++)
            await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        Assert.Empty(await DailyStopsAsync(deal.Negotiation));

        // The operator lowers the limit below the day's count: the next call is refused, and told.
        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, 2);
        using (var refused = await InvokeAsync(deal.Buyer.Assistant, "get_strategy", Target(deal.Negotiation)))
            await AssertDailyLimitedAsync(_host, refused);
        var stop = Assert.Single(await DailyStopsAsync(deal.Negotiation));
        Assert.Equal(EngineEvent.ReasonDailyLimit, stop.Reason);
        Assert.Equal(EngineEvent.ActorParticipant, stop.ActorKind);
        Assert.Equal(deal.Buyer.Sub, stop.ActorSub);
        Assert.Equal($"n:{deal.Negotiation:D}", stop.OrderGroup);
        Assert.True(stop.IsToItsActorOnly);
        var day = DateOnly.FromDateTime((await DatabaseNowAsync(_host)).UtcDateTime);
        Assert.Equal(EngineEvent.DailyLimitKey(deal.Negotiation, DoorwaySide.A, day), stop.DedupeKey);
        Assert.Equal($"daily-limit:{deal.Negotiation:N}:a:{day:yyyy-MM-dd}", stop.DedupeKey);

        // A refused call again, a refused move included: told once.
        using (var again = await InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 20m)))
            await AssertDailyLimitedAsync(_host, again);
        Assert.Single(await DailyStopsAsync(deal.Negotiation));

        // Raised after the stop, the calls pass; lowered again the same day, refused, not told twice.
        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, 50);
        await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, 3);
        using (var lowered = await InvokeAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation)))
            await AssertDailyLimitedAsync(_host, lowered);
        Assert.Single(await DailyStopsAsync(deal.Negotiation));

        // The other side's own stop is its own, by its own key.
        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, 1);
        await ReadOkAsync(deal.Owner.Assistant, "get_negotiation", Target(deal.Negotiation));
        using (var owners = await InvokeAsync(deal.Owner.Assistant, "get_negotiation", Target(deal.Negotiation)))
            await AssertDailyLimitedAsync(_host, owners);
        var stops = await DailyStopsAsync(deal.Negotiation);
        Assert.Equal(2, stops.Count);
        Assert.Equal(deal.Owner.Sub, stops[1].ActorSub);
        Assert.Equal(EngineEvent.DailyLimitKey(deal.Negotiation, DoorwaySide.B, day), stops[1].DedupeKey);
        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, AssistantSetting.DailyCallLimitDefault);
    }

    [Fact]
    public async Task T22_15_TheNextDay_TheSidesCallsAreAllowedAgain()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 1, safety: 1_000);
        var deal = await DealAsync(_host);
        await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        using (var refused = await InvokeAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation)))
            await AssertDailyLimitedAsync(_host, refused);

        var subject = SpeedWindow.DoorwayDaySubject(deal.Negotiation, DoorwaySide.A);
        await SpeedTestSupport.MoveWindowsBackAsync(_host, w => w.Kind == SpeedWindow.DoorwayDayKind && w.Subject == subject, TimeSpan.FromDays(1));

        await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        Assert.Equal(1, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, AssistantSetting.DailyCallLimitDefault);
    }

    // ---- T22-23: the daily count at its last call -----------------------------------------------

    [Fact]
    public async Task T22_23_TheDailyCountAtItsLastCall_TwoCallsAtOnce_OneRefused_AndOneEvent()
    {
        await AwayFromMidnightAsync(_host);
        const int limit = 3;
        await SetLimitsAsync(_host, daily: limit, safety: 1_000);
        for (var round = 0; round < 4; round++)
        {
            var deal = await DealAsync(_host);
            for (var i = 0; i < limit - 1; i++)
                await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));

            // A read and a move sent together at the last allowed call; then a third behind them.
            var sent = await Task.WhenAll(
                InvokeAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation)),
                InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 50m + round)));
            try
            {
                var statuses = sent.Select(r => r.StatusCode).ToList();
                Assert.Single(statuses, s => s == HttpStatusCode.TooManyRequests);
                Assert.Single(statuses, s => s == HttpStatusCode.OK);
                await AssertDailyLimitedAsync(_host, sent.Single(r => r.StatusCode == HttpStatusCode.TooManyRequests));
            }
            finally
            {
                foreach (var response in sent)
                    response.Dispose();
            }

            using (var later = await InvokeAsync(deal.Buyer.Assistant, "get_strategy", Target(deal.Negotiation)))
                await AssertDailyLimitedAsync(_host, later);
            Assert.Equal(limit + 2, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
            var stop = Assert.Single(await DailyStopsAsync(deal.Negotiation));
            Assert.Equal(EngineEvent.ReasonDailyLimit, stop.Reason);
        }

        await SetLimitAsync(_host, AssistantSetting.DailyCallLimitKey, AssistantSetting.DailyCallLimitDefault);
    }
}
