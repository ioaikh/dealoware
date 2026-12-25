using System.Net;
using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-14 and T17-24 (task document 2.5): the retry steps, the 24-hour line, give-ups that
/// unblock what waits behind them, every attempt recorded, and a receiver down for an hour
/// that then gets every message, in order, within about 30 minutes. The passes run with a test
/// clock.
/// </summary>
[Collection("WebAppTests")]
public class EventRetryTests
{
    private static readonly ReceiverAnswer Down = new ReceiverAnswer.Status(503);

    private readonly IsolatedWebApplicationFactory _factory;

    public EventRetryTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_14_TheRetrySteps_Are1_2_4_8_16_ThenEvery30Minutes_EachAttemptRecorded()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, address) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        await StartIdAsync(buyer.Client, listing);
        var destination = EventDelivery.CallbackDestination(address);

        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        var expected = new[] { 1, 2, 4, 8, 16, 30, 30, 30 };
        for (var tries = 1; tries <= expected.Length; tries++)
        {
            var delivery = Assert.Single(await DeliveriesToAsync(_factory, destination));
            Assert.Equal(tries, delivery.AttemptCount);
            Assert.Equal(TimeSpan.FromMinutes(expected[tries - 1]), delivery.NextAttemptAt - delivery.LastTriedAt!.Value);

            // Not due a moment before its time.
            await PassAsync(env.Host, delivery.NextAttemptAt.AddSeconds(-5));
            Assert.Equal(tries, (await DeliveriesToAsync(_factory, destination)).Single().AttemptCount);

            now = delivery.NextAttemptAt.AddSeconds(1);
            await PassAsync(env.Host, now);
        }

        var last = Assert.Single(await DeliveriesToAsync(_factory, destination));
        var attempts = await AttemptsOfAsync(_factory, last.Id);
        Assert.Equal(expected.Length + 1, attempts.Count);
        Assert.All(attempts, a =>
        {
            Assert.Equal(DeliveryAttempt.Failed, a.Outcome);
            Assert.Equal(503, a.StatusCode);
        });
        Assert.Equal(expected.Length + 1, MessagesOf(env.Receiver).Count);
        // Every try sent the same message.
        Assert.Single(MessagesOf(env.Receiver).Select(m => m.Request.Body).Distinct());
    }

    [Fact]
    public async Task T17_14_ARefusedAddress_IsRecordedAsRefused_WithNoStatus()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        env.Resolver.Set("moving.receiver.test", IPAddress.Loopback);
        var owner = await RegisterAsync(env.Host, "owner");
        var address = await CallbackTestSupport.ProvedAsync(env, owner.Client, "https://moving.receiver.test/owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        await StartIdAsync(buyer.Client, listing);

        env.Resolver.Set("moving.receiver.test", IPAddress.Parse("10.0.0.7"));
        await PassAsync(env.Host);

        var delivery = Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(address)));
        var attempt = Assert.Single(await AttemptsOfAsync(_factory, delivery.Id));
        Assert.Equal(DeliveryAttempt.Refused, attempt.Outcome);
        Assert.Null(attempt.StatusCode);
        Assert.Empty(MessagesOf(env.Receiver));
    }

    [Fact]
    public async Task T17_14_After24Hours_NoTry_TheWaitingAreGivenUpToo()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, address) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        Assert.Single(MessagesOf(env.Receiver));

        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        var result = await PassAsync(env.Host, now + EventDelivery.TryFor + TimeSpan.FromMinutes(1));

        Assert.Equal(2, result.GaveUp);
        Assert.Equal(0, result.Sent);
        Assert.Single(MessagesOf(env.Receiver));
        var deliveries = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(address));
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d => Assert.NotNull(d.GaveUpAt));
        // The second waited behind the first and was never tried.
        Assert.Equal([1, 0], deliveries.Select(d => d.AttemptCount));
    }

    [Fact]
    public async Task T17_14_AGiveUp_UnblocksTheNextOfItsGroup()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, address) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));

        // The first event is now more than 24 hours old; the second is new.
        var first = Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(address)));
        await ReadAsync(_factory, db => db.EngineEvents.Where(e => e.Id == first.EventId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, now - TimeSpan.FromHours(25))));
        await ReadAsync(_factory, db => db.EventDeliveries.Where(d => d.EventId == first.EventId)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.EventCreatedAt, now - TimeSpan.FromHours(25))));
        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        var result = await PassAsync(env.Host, now.AddMinutes(2));

        Assert.Equal(1, result.GaveUp);
        Assert.Equal(1, result.Delivered);
        var deliveries = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(address));
        Assert.NotNull(deliveries[0].GaveUpAt);
        Assert.NotNull(deliveries[1].DeliveredAt);
        var sent = MessagesOf(env.Receiver);
        Assert.Equal([EngineEvent.NegotiationStarted, EngineEvent.OfferPlaced], sent.Select(m => m.Type));
        Assert.Equal(offer, sent[1].Body.GetProperty("offerId").GetGuid());
    }

    [Fact]
    public async Task T17_24_AReceiverDownForAnHour_GetsEveryMessage_InOrder_Once_WithinAbout30MinutesOfComingBack()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;

        var start = DateTimeOffset.UtcNow;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await CreatedIdAsync(CounterAsync(buyer.Client, offer, 450m));
        var events = (await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation)).Select(e => e.Id).ToList();
        Assert.Equal(3, events.Count);

        // Down for an hour, a pass every 15 seconds.
        var at = start;
        var back = start.AddHours(1);
        for (; at < back; at = at.AddSeconds(15))
            await PassAsync(env.Host, at);
        var triesWhileDown = env.Receiver.Requests.Count(r => r.Body.Contains("dealoware.event", StringComparison.Ordinal));
        // Three destinations (the Platform, two addresses), each tried at most once per step:
        // 0, 1, 3, 7, 15, 31 minutes.
        Assert.InRange(triesWhileDown, 3, 3 * 6);

        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        var answeredFrom = env.Receiver.Requests.Count;
        DateTimeOffset? allIn = null;
        for (; at < back.AddMinutes(45); at = at.AddSeconds(15))
        {
            await PassAsync(env.Host, at);
            var pending = await ReadAsync(_factory, db => db.EventDeliveries.CountAsync(
                d => events.Contains(d.EventId) && d.DeliveredAt == null));
            if (pending == 0)
            {
                allIn = at;
                break;
            }
        }

        Assert.NotNull(allIn);
        Assert.True(allIn.Value - back <= TimeSpan.FromMinutes(31), $"{allIn.Value - back}");

        // Once back: every message once per destination, in order.
        var after = env.Receiver.Requests.Skip(answeredFrom)
            .Select(r => new ReceivedMessage(r, System.Text.Json.JsonDocument.Parse(r.Body).RootElement))
            .Where(m => events.Contains(m.EventId))
            .ToList();
        foreach (var destination in new[] { "platform-owner", "platform-buyer", "/owner", "/buyer" })
        {
            var stream = after
                .Where(m => destination switch
                {
                    "platform-owner" => m.ToPlatform && m.Recipient == owner.Sub,
                    "platform-buyer" => m.ToPlatform && m.Recipient == buyer.Sub,
                    _ => !m.ToPlatform && m.Request.Path == destination
                })
                .ToList();
            Assert.Equal(events, stream.Select(m => m.EventId));
        }
    }
}
