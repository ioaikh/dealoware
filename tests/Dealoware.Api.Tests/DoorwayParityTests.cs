using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e1 (task document 2.2; T22-26; the accept's parity T22f's): for each move, the same
/// request on the public route and through the doorway, with no copy rule in the way, gives the
/// same rows (the offers, the open-offer slots, the history and the events but their
/// <c>DoorwayBotId</c>, the receipt but its stored answer), and the same refusal text for each of the route's
/// own refusals. Two negotiations made alike, one moved by hand and one by the assistants; their
/// rows compared with each party named by its side and each offer by its order. T64-07: the one
/// difference between the events is the mark, the mover's bot on each move at the doorway and
/// null on every other event and by hand (<see cref="AssertTheMarksAsync"/>). T67: the start's parity with its route is
/// <see cref="DoorwayStartTests"/>', the list's <see cref="DoorwayListTests"/>'. Runs on SQLite.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayParityTests : IClassFixture<DoorwayParityHost>
{
    private readonly DoorwayParityHost _host;

    public DoorwayParityTests(DoorwayParityHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>One move, by hand or through the doorway: the answer.</summary>
    private delegate Task<HttpResponseMessage> Move(Deal deal, IReadOnlyList<Guid> offers, bool byDoorway, string key);

    private static Task<HttpResponseMessage> Send(HttpClient client, string path, object? body, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PlaceMove(DoorwayParty party, Deal deal, bool byDoorway, string key, decimal amount, string? terms = null)
        => byDoorway
            ? KeyedAsync(party.Assistant, key, "create_offer", Place(deal.Negotiation, amount, terms: terms))
            : Send(party.Client, $"/negotiations/{deal.Negotiation}/offers", new { amount, currency = "USD", terms }, key);

    private static Task<HttpResponseMessage> CounterMove(DoorwayParty party, Guid offer, bool byDoorway, string key, decimal amount)
        => byDoorway
            ? KeyedAsync(party.Assistant, key, "counter_offer", Counter(offer, amount))
            : Send(party.Client, $"/offers/{offer}/counter", new { amount, currency = "USD", terms = (string?)null }, key);

    private static Task<HttpResponseMessage> OfferMove(DoorwayParty party, string tool, string route, Guid offer, bool byDoorway, string key)
        => byDoorway
            ? KeyedAsync(party.Assistant, key, tool, Offer(offer))
            : Send(party.Client, $"/offers/{offer}/{route}", null, key);

    private static Task<HttpResponseMessage> CloseMove(DoorwayParty party, Deal deal, bool byDoorway, string key)
        => byDoorway
            ? KeyedAsync(party.Assistant, key, "close_negotiation", Target(deal.Negotiation))
            : Send(party.Client, $"/negotiations/{deal.Negotiation}/close", null, key);

    /// <summary>The negotiation's rows, each party by its side and each offer by its order.</summary>
    private Task<string> ShapeAsync(Deal deal)
        => ListingTestHarness.ReadAsync(_host, async db =>
        {
            var offers = (await db.Offers.AsNoTracking().Where(o => o.NegotiationId == deal.Negotiation).ToListAsync())
                .OrderBy(o => o.CreatedAt).ThenBy(o => o.Id).ToList();
            var order = offers.Select((o, i) => (o.Id, i)).ToDictionary(p => p.Id, p => $"offer{p.i}");
            string Who(string? sub) => sub == deal.Owner.Sub ? "owner" : sub == deal.Buyer.Sub ? "buyer" : sub ?? "none";
            string Which(Guid? id) => id is { } known && order.TryGetValue(known, out var name) ? name : id is null ? "none" : "other";

            var lines = new List<string> { $"negotiation {await db.Negotiations.AsNoTracking().Where(n => n.Id == deal.Negotiation).Select(n => n.Status).SingleAsync()}" };
            lines.AddRange(offers.Select(o => $"offer {Which(o.Id)} {Who(o.FromParticipantId)} {o.Status} {o.Amount} {o.Currency} {o.Terms}"));
            lines.AddRange((await db.OfferOpenSlots.AsNoTracking().Where(s => s.NegotiationId == deal.Negotiation).ToListAsync())
                .OrderBy(s => order.GetValueOrDefault(s.OfferId), StringComparer.Ordinal)
                .Select(s => $"slot {Which(s.OfferId)} {Who(s.FromParticipantId)} {(s.ReleasedAt is null ? "held" : "released")}"));
            lines.AddRange((await db.OfferHistory.AsNoTracking().Where(h => h.NegotiationId == deal.Negotiation).ToListAsync())
                .OrderBy(h => h.CreatedAt).ThenBy(h => h.Action, StringComparer.Ordinal)
                .Select(h => $"history {Which(h.OfferId)} {h.Action} {Who(h.Actor)} {h.Amount} {h.Currency}"));
            lines.AddRange((await db.EngineEvents.AsNoTracking().Where(e => e.NegotiationId == deal.Negotiation).ToListAsync())
                .OrderBy(e => e.Sequence)
                .Select(e => $"event {e.Type} {Which(e.OfferId)} {Which(e.ReplacesOfferId)} {Who(e.ActorSub)} {e.ActorKind} {e.Reason} {e.Amount} {e.Currency}"));
            lines.AddRange((await db.RequestReceipts.AsNoTracking().Where(r => r.NegotiationId == deal.Negotiation).ToListAsync())
                .OrderBy(r => r.CreatedAt)
                .Select(r => $"receipt {Who(r.CallerSub)} {r.Key} {Which(r.OfferId)}"));
            return string.Join("\n", lines);
        });

    /// <summary>
    /// T64-07: of two negotiations moved alike, no event of the one moved by hand names a bot, and
    /// in the one moved at the doorway each move's own event names its mover's assistant bot, and
    /// no other event does. The moves are the types given, in order.
    /// </summary>
    private async Task AssertTheMarksAsync(Deal byHand, Deal byDoorway, params string[] moves)
    {
        Assert.All(await EventTestSupport.EventsOfNegotiationAsync(_host, byHand.Negotiation), e => Assert.Null(e.DoorwayBotId));

        var marked = (await EventTestSupport.EventsOfNegotiationAsync(_host, byDoorway.Negotiation)).Where(e => e.DoorwayBotId is not null).ToList();
        Assert.Equal(moves, marked.Select(e => e.Type).ToArray());
        Assert.All(marked, e => Assert.Equal(e.ActorSub == byDoorway.Owner.Sub ? byDoorway.Owner.BotId : byDoorway.Buyer.BotId, e.DoorwayBotId));
    }

    /// <summary>The text of a refusal: the doorway's <c>errorMessage</c>, or the route's <c>error</c> or its <c>errors</c> joined.</summary>
    private static async Task<(HttpStatusCode Status, string Text)> RefusalAsync(HttpResponseMessage response, bool byDoorway)
    {
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        if (byDoorway)
        {
            Assert.Equal("MOVE_REFUSED", body.GetProperty("errorCode").GetString());
            return (response.StatusCode, body.GetProperty("errorMessage").GetString()!);
        }

        return body.TryGetProperty("error", out var error)
            ? (response.StatusCode, error.GetString()!)
            : (response.StatusCode, string.Join(" ", body.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(e => e.GetString())));
    }

    /// <summary>The moves of one negotiation, every one keyed: the answer of each, by status (and the refusal's text).</summary>
    private async Task<List<string>> PlayAsync(Deal deal, bool byDoorway)
    {
        var results = new List<string>();
        var offers = new List<Guid>();

        async Task Step(string name, Task<HttpResponseMessage> sending, bool tookEffect)
        {
            using var response = await sending;
            if (tookEffect)
            {
                Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
                var id = byDoorway ? (ByName(body).TryGetValue("offerId", out var f) ? f.Value.GetGuid() : (Guid?)null)
                    : body.TryGetProperty("id", out var i) && body.TryGetProperty("amount", out _) ? i.GetGuid() : null;
                if (id is { } offer && !offers.Contains(offer))
                    offers.Add(offer);
                results.Add($"{name} took effect");
            }
            else
            {
                var (status, text) = await RefusalAsync(response, byDoorway);
                results.Add($"{name} {(int)status} {text}");
            }
        }

        var k = 0;
        string Key() => $"parity-{++k}";

        await Step("place", PlaceMove(deal.Buyer, deal, byDoorway, Key(), 400m, "TEST collected on a weekday"), true);
        await Step("second open offer", PlaceMove(deal.Buyer, deal, byDoorway, Key(), 410m), false);
        await Step("terms too long", PlaceMove(deal.Owner, deal, byDoorway, Key(), 410m, new string('t', 2001)), false);
        await Step("counter", CounterMove(deal.Owner, offers[0], byDoorway, Key(), 600m), true);
        await Step("counter of a superseded offer", CounterMove(deal.Owner, offers[0], byDoorway, Key(), 590m), false);
        await Step("decline", OfferMove(deal.Buyer, "decline_offer", "decline", offers[1], byDoorway, Key()), true);
        await Step("decline again", OfferMove(deal.Buyer, "decline_offer", "decline", offers[1], byDoorway, Key()), false);
        // T23: contact details are allowed in the terms, by the route and through the doorway alike.
        await Step("place again, terms with a link", PlaceMove(deal.Owner, deal, byDoorway, Key(), 550m, "TEST see www.example.org"), true);
        await Step("withdraw", OfferMove(deal.Owner, "withdraw_offer", "withdraw", offers[2], byDoorway, Key()), true);
        await Step("withdraw again", OfferMove(deal.Owner, "withdraw_offer", "withdraw", offers[2], byDoorway, Key()), false);
        await Step("place a third", PlaceMove(deal.Buyer, deal, byDoorway, Key(), 450m), true);

        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        await Step("place while paused", PlaceMove(deal.Owner, deal, byDoorway, Key(), 500m), false);
        await Step("decline while paused", OfferMove(deal.Owner, "decline_offer", "decline", offers[3], byDoorway, Key()), false);
        await Step("withdraw while paused", OfferMove(deal.Buyer, "withdraw_offer", "withdraw", offers[3], byDoorway, Key()), false);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Open);

        await Step("close", CloseMove(deal.Owner, deal, byDoorway, Key()), true);
        await Step("close again", CloseMove(deal.Buyer, deal, byDoorway, Key()), false);
        await Step("place when closed", PlaceMove(deal.Buyer, deal, byDoorway, Key(), 450m), false);
        return results;
    }

    /// <summary>
    /// T22f: the accept's moves of one negotiation, every one keyed; the buyer's copy never asks
    /// its owner and "every accept waits" is off, so no copy rule is in the way.
    /// </summary>
    private async Task<List<string>> PlayAcceptAsync(Deal deal, bool byDoorway)
    {
        var results = new List<string>();
        Guid? offer = null;

        async Task Step(string name, Task<HttpResponseMessage> sending, bool tookEffect)
        {
            using var response = await sending;
            if (tookEffect)
            {
                Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
                if (byDoorway)
                    Assert.Equal("done", body.GetProperty("outcome").GetString());
                offer ??= byDoorway ? ByName(body)["offerId"].Value.GetGuid() : body.GetProperty("id").GetGuid();
                results.Add($"{name} took effect");
            }
            else if (response.StatusCode == HttpStatusCode.NotFound && (await response.Content.ReadAsStringAsync()).Length == 0)
            {
                // A 404 with no body, on the route and at the doorway alike.
                results.Add($"{name} 404");
            }
            else
            {
                var (status, text) = await RefusalAsync(response, byDoorway);
                results.Add($"{name} {(int)status} {text}");
            }
        }

        var k = 0;
        string Key() => $"parity-accept-{++k}";

        await Step("place", PlaceMove(deal.Owner, deal, byDoorway, Key(), 400m), true);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        await Step("accept while paused", OfferMove(deal.Buyer, "accept_offer", "accept", offer!.Value, byDoorway, Key()), false);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Open);
        await Step("accept of one's own offer", OfferMove(deal.Owner, "accept_offer", "accept", offer.Value, byDoorway, Key()), false);
        await Step("accept", OfferMove(deal.Buyer, "accept_offer", "accept", offer.Value, byDoorway, Key()), true);
        await Step("accept again", OfferMove(deal.Buyer, "accept_offer", "accept", offer.Value, byDoorway, Key()), false);
        return results;
    }

    [Fact]
    public async Task T22_26_TheAccept_ByTheRouteAndThroughTheDoorway_GivesTheSameRows_AndTheSameRefusalTexts()
    {
        await WaitingAcceptSupport.SetEveryAcceptWaitsAsync(_host, false);
        try
        {
            var byHand = await DealAsync(_host, NeutralOriginal, WaitingAcceptSupport.FreeOriginal);
            var byDoorway = await DealAsync(_host, NeutralOriginal, WaitingAcceptSupport.FreeOriginal);

            var handResults = await PlayAcceptAsync(byHand, byDoorway: false);
            var doorwayResults = await PlayAcceptAsync(byDoorway, byDoorway: true);

            Assert.Equal(handResults, doorwayResults);
            Assert.Equal(await ShapeAsync(byHand), await ShapeAsync(byDoorway));
            Assert.Equal(NegotiationStatus.Agreed, await WaitingAcceptSupport.NegotiationStatusAsync(_host, byDoorway.Negotiation));
            Assert.Empty(await ListingTestHarness.ReadAsync(_host, db => db.WaitingAccepts.AsNoTracking()
                .Where(w => w.NegotiationId == byDoorway.Negotiation).ToListAsync()));

            // Only the doorway's accepted entry names the buyer's assistant bot.
            var accepted = await ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.AsNoTracking()
                .Where(h => (h.NegotiationId == byDoorway.Negotiation || h.NegotiationId == byHand.Negotiation) && h.Action == OfferHistoryEntry.Accepted)
                .Select(h => new { h.NegotiationId, h.DoorwayBotId })
                .ToListAsync());
            Assert.Null(Assert.Single(accepted, a => a.NegotiationId == byHand.Negotiation).DoorwayBotId);
            Assert.Equal(byDoorway.Buyer.BotId, Assert.Single(accepted, a => a.NegotiationId == byDoorway.Negotiation).DoorwayBotId);
            await AssertTheMarksAsync(byHand, byDoorway, EngineEvent.OfferPlaced, EngineEvent.OfferAccepted);
        }
        finally
        {
            await WaitingAcceptSupport.SetEveryAcceptWaitsAsync(_host, true);
        }
    }

    [Fact]
    public async Task T22_26_EachMove_ByTheRouteAndThroughTheDoorway_GivesTheSameRows_AndTheSameRefusalTexts()
    {
        var byHand = await DealAsync(_host);
        var byDoorway = await DealAsync(_host);

        var handResults = await PlayAsync(byHand, byDoorway: false);
        var doorwayResults = await PlayAsync(byDoorway, byDoorway: true);

        Assert.Equal(handResults, doorwayResults);
        Assert.Equal(await ShapeAsync(byHand), await ShapeAsync(byDoorway));

        // Only the doorway's history names its bots.
        var bots = await ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.AsNoTracking()
            .Where(h => h.NegotiationId == byDoorway.Negotiation || h.NegotiationId == byHand.Negotiation)
            .Select(h => new { h.NegotiationId, h.Actor, h.DoorwayBotId })
            .ToListAsync());
        Assert.All(bots.Where(b => b.NegotiationId == byHand.Negotiation), b => Assert.Null(b.DoorwayBotId));
        Assert.All(bots.Where(b => b.NegotiationId == byDoorway.Negotiation && b.Actor != "engine"),
            b => Assert.Equal(b.Actor == byDoorway.Owner.Sub ? byDoorway.Owner.BotId : byDoorway.Buyer.BotId, b.DoorwayBotId));
        await AssertTheMarksAsync(
            byHand, byDoorway,
            EngineEvent.OfferPlaced, EngineEvent.OfferCountered, EngineEvent.OfferDeclined, EngineEvent.OfferPlaced,
            EngineEvent.OfferWithdrawn, EngineEvent.OfferPlaced, EngineEvent.NegotiationClosed);
    }
}
