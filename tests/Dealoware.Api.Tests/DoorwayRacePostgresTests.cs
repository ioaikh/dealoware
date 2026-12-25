using System.Net;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayRaceHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_races";
}

/// <summary>
/// T22e1 (task document 2.12; T22-23, the moves' races, and T22-10's lost race for the key's
/// claim): doorway moves at the same moment on PostgreSQL, whose row locks put them in a line.
/// Each race has a form with the order forced (the first request's transaction holds the
/// negotiation's row when the second starts, and the second is seen to wait on it) and, where the
/// order decides the outcome, a form sent together several times over. The accept's races are
/// T22f's; the daily count's T22e2's. The platform's round limit is set through the console, so
/// the class has a PostgreSQL database of its own; the PostgreSQL CI job runs it by its name. The
/// accept's races are in DoorwayRacePostgresTests.Accepts.cs.
/// </summary>
[Collection("WebAppTests")]
public partial class DoorwayRacePostgresTests : IClassFixture<DoorwayRaceHost>
{
    private const int Rounds = 4;

    private readonly DoorwayRaceHost _host;

    public DoorwayRacePostgresTests(DoorwayRaceHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>
    /// The engine with each request's transactions hooked: <paramref name="hook"/> runs with the
    /// transaction's number in the request (1, 2, ...), before its writes and after them (before
    /// its commit, only when it would commit).
    /// </summary>
    private WebApplicationFactory<Program> Hooked(Func<int, bool, Task> hook)
        => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedUnitOfWork(new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), hook));
        }));

    private static HttpClient Assistant(WebApplicationFactory<Program> host, DoorwayParty party)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.AssistantKey}");
        return client;
    }

    private sealed class HookedUnitOfWork(IEngineUnitOfWork inner, Func<int, bool, Task> hook) : IEngineUnitOfWork
    {
        private int _calls;

        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _calls);
            return inner.ExecuteAsync(
                async ct =>
                {
                    await hook(call, false);
                    var write = await writeAsync(ct);
                    if (write)
                        await hook(call, true);
                    return write;
                },
                cancellationToken);
        }
    }

    private Task WaitsOnTheRowAsync() => ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_host);

    private static Task<Guid> PlaceByHandAsync(DoorwayParty party, Guid negotiation, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(party.Client, negotiation, amount));

    private static Task<Guid> CounterByHandAsync(DoorwayParty party, Guid offer, decimal amount)
        => ListingTestHarness.CreatedIdAsync(ListingTestHarness.CounterAsync(party.Client, offer, amount));

    private static async Task<(HttpStatusCode Status, string Body)> AnswerOf(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<int> DoorwayRoundsAsync(Guid negotiation, string sub)
        => await ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.CountAsync(h => h.NegotiationId == negotiation && h.Actor == sub
            && h.DoorwayBotId != null && (h.Action == OfferHistoryEntry.Placed || h.Action == OfferHistoryEntry.Countered)));

    /// <summary>The buyer's assistant at the platform's limit of one round: its place, and the owner's counter by hand, open.</summary>
    private async Task<(Deal Deal, Guid OwnersOpen)> AtTheLimitAsync()
    {
        await SetRoundLimitAsync(_host, 1);
        var deal = await DealAsync(_host);
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        return (deal, await CounterByHandAsync(deal.Owner, first, 300m));
    }

    /// <summary>The buyer's assistant stopped by the platform's limit of one round; the owner's counter by hand, open.</summary>
    private async Task<(Deal Deal, Guid OwnersOpen)> StoppedAsync()
    {
        var (deal, owners) = await AtTheLimitAsync();
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 120m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        return (deal, owners);
    }

    // ---- Two places at the last allowed round ---------------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_TwoMovesAtTheLastAllowedRound_NeverOnePast()
    {
        for (var round = 0; round < Rounds; round++)
        {
            await SetRoundLimitAsync(_host, 2);
            var deal = await DealAsync(_host);
            var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
            var owners = await CounterByHandAsync(deal.Owner, first, 300m);

            // A place and a counter of the side's assistant together, at its second and last round.
            var answers = await Task.WhenAll(
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 110m))),
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 120m))));
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
            Assert.Equal(2, await DoorwayRoundsAsync(deal.Negotiation, deal.Buyer.Sub));
        }
    }

    [PostgresOnlyFact]
    public async Task T22_23_TwoMovesAtTheLastAllowedRound_TheSecondWaits_ThenCountsTheFirstsRound()
    {
        // The order forced: the counter at the side's last allowed round holds the negotiation's
        // row after its writes; the place starts then and waits on the row. Its guard reads the
        // rounds under the hold, so it counts the counter's round: refused platformLimit (a guard
        // that read them before the hold would let it reach the open-offer slot, a 400).
        await SetRoundLimitAsync(_host, 2);
        var deal = await DealAsync(_host);
        var first = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 100m);
        var owners = await CounterByHandAsync(deal.Owner, first, 300m);
        Task<(HttpStatusCode Status, string Body)>? place = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && written && place is null)
            {
                place = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 110m)));
                await WaitsOnTheRowAsync();
                Assert.False(place.IsCompleted);
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        await MoveOkAsync(client, "counter_offer", Counter(owners, 120m));
        Assert.NotNull(place);
        var (status, body) = await place;
        Assert.True(status == HttpStatusCode.Forbidden, body);
        var refusal = JsonDocument.Parse(body).RootElement;
        Assert.Equal((DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText),
            (refusal.GetProperty("reason").GetString(), refusal.GetProperty("errorMessage").GetString()));

        Assert.Equal(2, await DoorwayRoundsAsync(deal.Negotiation, deal.Buyer.Sub));
        var stop = Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayStop.RoundLimit), (stop.Side, stop.Reason));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
    }

    // ---- The repeat against the other side's place ----------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_TheMoveThatMakesTheRepeat_AgainstTheOtherSidesPlace_NeverTheRepeat_TheStopAtMostOnce()
    {
        await SetRoundLimitAsync(_host, 20);
        for (var round = 0; round < Rounds; round++)
        {
            // Their 85 by their assistant, our 90 by ours, in turn; their last 85 withdrawn (which
            // does not break the run), so both may place.
            var deal = await DealAsync(_host);
            var theirs = await PlaceOkAsync(deal.Owner, deal.Negotiation, 85m);
            for (var i = 0; i < 2; i++)
            {
                var ours = await CounterOkAsync(deal.Buyer, theirs, 90m);
                theirs = await CounterOkAsync(deal.Owner, ours, 85m);
            }

            await MoveOkAsync(deal.Owner.Assistant, "withdraw_offer", Offer(theirs));

            var answers = await Task.WhenAll(
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 90m))),
                AnswerOf(InvokeAsync(deal.Owner.Assistant, "create_offer", Place(deal.Negotiation, 87m))));
            var (ours90, theirs87) = (answers[0], answers[1]);

            var history = (await ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.AsNoTracking()
                    .Where(h => h.NegotiationId == deal.Negotiation && h.Action == OfferHistoryEntry.Placed).ToListAsync()))
                .OrderBy(h => h.CreatedAt).ToList();
            var stops = await StopsAsync(_host, deal.Negotiation);
            Assert.True(stops.Count <= 1);
            Assert.True((await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped)).Count <= 1);

            if (ours90.Status == HttpStatusCode.OK)
            {
                // Never the repeat taking effect: our 90 met their 87, which broke the run.
                Assert.Equal(HttpStatusCode.OK, theirs87.Status);
                Assert.Empty(stops);
                var their87 = history.Single(h => h.Amount == 87m);
                var our90 = history.Last(h => h.Amount == 90m);
                Assert.True(their87.CreatedAt <= our90.CreatedAt);
            }
            else
            {
                // Judged first: refused, the stop recorded once; their 87 either took effect
                // before the record, or met the stop.
                Assert.Equal(HttpStatusCode.Forbidden, ours90.Status);
                Assert.Equal(DoorwayRefusals.RepeatStopReason, JsonDocument.Parse(ours90.Body).RootElement.GetProperty("reason").GetString());
                Assert.Single(stops);
                Assert.True(theirs87.Status == HttpStatusCode.OK
                            || JsonDocument.Parse(theirs87.Body).RootElement.GetProperty("reason").GetString() == DoorwayRefusals.RepeatStopReason,
                    theirs87.Body);
            }
        }
    }

    // ---- A doorway close against a place --------------------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_TheCloseAgainstAPlace_ThePlaceFirst_TheCloseWaits_ThenCancelsItsOffer()
    {
        await SetRoundLimitAsync(_host, 20);
        var deal = await DealAsync(_host);
        Task<(HttpStatusCode, string)>? close = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && written && close is null)
            {
                close = AnswerOf(InvokeAsync(deal.Owner.Assistant, "close_negotiation", Target(deal.Negotiation)));
                await WaitsOnTheRowAsync();
                Assert.False(close.IsCompleted);
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        var placed = OfferIdOf(await MoveOkAsync(client, "create_offer", Place(deal.Negotiation, 400m)));
        Assert.NotNull(close);
        var (status, body) = await close;
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await ListingTestHarness.OfferAsync(_host, placed)).Status);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferCancelled));
    }

    [PostgresOnlyFact]
    public async Task T22_23_TheCloseAgainstAPlace_TheCloseFirst_ThePlaceWaits_ThenMeetsAClosedNegotiation409()
    {
        await SetRoundLimitAsync(_host, 20);
        var deal = await DealAsync(_host);
        Task<(HttpStatusCode Status, string Body)>? place = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && written && place is null)
            {
                place = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m)));
                await WaitsOnTheRowAsync();
                Assert.False(place.IsCompleted);
            }
        });

        using var client = Assistant(hooked, deal.Owner);
        await MoveOkAsync(client, "close_negotiation", Target(deal.Negotiation));
        Assert.NotNull(place);
        var (status, body) = await place;
        Assert.True(status == HttpStatusCode.Conflict, body);
        Assert.Equal("MOVE_REFUSED", JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString());
        Assert.Empty(await NegotiationDealHelper.OffersOfNegotiationAsync(_host, deal.Negotiation));
    }

    // ---- A doorway close against the stop's record (point L) ------------------------------------

    [PostgresOnlyFact]
    public async Task T22_23_TheCloseAgainstTheStopsRecord_TheRecordFirst_TheCloseIsTheFinalMove()
    {
        var (deal, owners) = await AtTheLimitAsync();
        Task<(HttpStatusCode, string)>? close = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            // The place's own transaction rolls back at the guard; the second is the stop's record.
            if (call == 2 && written && close is null)
            {
                close = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)));
                await WaitsOnTheRowAsync();
                Assert.False(close.IsCompleted);
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        await AssertRefusedAsync(InvokeAsync(client, "counter_offer", Counter(owners, 120m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        Assert.NotNull(close);
        var (status, body) = await close;
        Assert.True(status == HttpStatusCode.OK, body);

        // The close's guard read after its hold: it met the stop, and is the side's final move.
        Assert.Single(await StopsAsync(_host, deal.Negotiation));
        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwaySide.A, DoorwayFinalMove.Close), (final.Side, final.Move));
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
    }

    [PostgresOnlyFact]
    public async Task T22_23_TheCloseAgainstTheStopsRecord_TheCloseFirst_NoFinalMoveRow_TheRecordStillAddsTheStop()
    {
        var (deal, owners) = await AtTheLimitAsync();
        var closed = false;
        await using var hooked = Hooked(async (call, written) =>
        {
            // Before the stop's record writes: the close acts first, and commits.
            if (call == 2 && !written && !closed)
            {
                closed = true;
                await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation));
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        await AssertRefusedAsync(InvokeAsync(client, "counter_offer", Counter(owners, 120m)),
            DoorwayRefusals.PlatformLimitReason, DoorwayRefusals.PlatformLimitOneLeftText);
        Assert.True(closed);

        Assert.Empty(await FinalMovesAsync(_host, deal.Negotiation));
        var stop = Assert.Single(await StopsAsync(_host, deal.Negotiation));
        Assert.Equal(DoorwayStop.RoundLimit, stop.Reason);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
    }

    // ---- Two final moves of one stopped side: a close against a decline -------------------------

    [PostgresOnlyFact]
    public async Task T22_23_ACloseAgainstADecline_TheDeclineFirst_TheCloseIsRefusedWithTheLastMoveText()
    {
        var (deal, owners) = await StoppedAsync();
        Task<(HttpStatusCode, string)>? close = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && written && close is null)
            {
                close = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)));
                await WaitsOnTheRowAsync();
                Assert.False(close.IsCompleted);
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        await MoveOkAsync(client, "decline_offer", Offer(owners));
        Assert.NotNull(close);
        var (status, body) = await close;
        Assert.True(status == HttpStatusCode.Forbidden, body);
        var refusal = JsonDocument.Parse(body).RootElement;
        Assert.Equal(DoorwayRefusals.PlatformLimitMadeText, refusal.GetProperty("errorMessage").GetString());

        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal(DoorwayFinalMove.Decline, final.Move);
        Assert.Equal(NegotiationStatus.Open, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
    }

    [PostgresOnlyFact]
    public async Task T22_23_ACloseAgainstADecline_TheCloseFirst_TheDeclineMeetsAClosedNegotiation409()
    {
        var (deal, owners) = await StoppedAsync();
        Task<(HttpStatusCode, string)>? decline = null;
        await using var hooked = Hooked(async (call, written) =>
        {
            if (call == 1 && written && decline is null)
            {
                decline = AnswerOf(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(owners)));
                await WaitsOnTheRowAsync();
                Assert.False(decline.IsCompleted);
            }
        });

        using var client = Assistant(hooked, deal.Buyer);
        await MoveOkAsync(client, "close_negotiation", Target(deal.Negotiation));
        Assert.NotNull(decline);
        var (status, body) = await decline;
        Assert.True(status == HttpStatusCode.Conflict, body);
        Assert.Equal("MOVE_REFUSED", JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString());

        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal(DoorwayFinalMove.Close, final.Move);
    }

    [PostgresOnlyFact]
    public async Task T22_23_ACloseAndADeclineTogether_OneActs_OneFinalMoveRow()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, owners) = await StoppedAsync();
            var answers = await Task.WhenAll(
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(owners))),
                AnswerOf(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation))));
            Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
            var other = Assert.Single(answers, a => a.Status != HttpStatusCode.OK);
            var refusal = JsonDocument.Parse(other.Body).RootElement;
            Assert.True(
                (other.Status == HttpStatusCode.Forbidden && refusal.GetProperty("errorMessage").GetString() == DoorwayRefusals.PlatformLimitMadeText)
                || (other.Status == HttpStatusCode.Conflict && refusal.GetProperty("errorCode").GetString() == "MOVE_REFUSED"),
                $"{(int)other.Status} {other.Body}");
            Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        }
    }

    // ---- T22-10: a lost race for the key's claim ------------------------------------------------

    [PostgresOnlyFact]
    public async Task T22_10_TwoKeyedTwinsTogether_BothAnswerTheFirst_OneOffer()
    {
        await SetRoundLimitAsync(_host, 20);
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_host);
            var answers = await Task.WhenAll(
                AnswerOf(KeyedAsync(deal.Buyer.Assistant, "race-twin", "create_offer", Place(deal.Negotiation, 400m))),
                AnswerOf(KeyedAsync(deal.Buyer.Assistant, "race-twin", "create_offer", Place(deal.Negotiation, 400m))));
            Assert.All(answers, a => Assert.True(a.Status == HttpStatusCode.OK, a.Body));
            Assert.Equal(answers[0].Body, answers[1].Body);
            Assert.Single(await NegotiationDealHelper.OffersOfNegotiationAsync(_host, deal.Negotiation));
        }
    }
}
