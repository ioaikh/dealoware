using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.CallbackTestSupport;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-12 and T17-13 (task document 2.5): order per order group and destination, fairness
/// across destinations, the pause per destination across passes, and the checks before each
/// send.
/// </summary>
[Collection("WebAppTests")]
public class EventDeliveryOrderTests
{
    private static readonly ReceiverAnswer Down = new ReceiverAnswer.Status(500);

    private readonly IsolatedWebApplicationFactory _factory;

    public EventDeliveryOrderTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_12_OneFailingAddress_DoesNotHoldBackTheOtherParty_AndItsOwnGroupWaits()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        env.Receiver.Answer = r => r.Path == "/owner" ? Down : ReceiverAnswer.Ok;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await CreatedIdAsync(CounterAsync(buyer.Client, offer, 450m));

        await PassAsync(env.Host);

        var messages = MessagesOf(env.Receiver);
        Assert.Equal(
            [EngineEvent.NegotiationStarted, EngineEvent.OfferPlaced, EngineEvent.OfferCountered],
            messages.Where(m => m.Request.Path == "/buyer").Select(m => m.Type));
        var toOwner = Assert.Single(messages, m => m.Request.Path == "/owner");
        Assert.Equal(EngineEvent.NegotiationStarted, toOwner.Type);

        var ownerDeliveries = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(ownerAddress));
        Assert.Equal([1, 0, 0], ownerDeliveries.Select(d => d.AttemptCount));
        Assert.All(ownerDeliveries, d => Assert.True(d.IsPending));
    }

    [Fact]
    public async Task T17_12_ADeadDestination_IsTriedOncePerPass_AndTheOthersStillGo()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var buyers = new List<ListingParty>();
        for (var i = 0; i < 3; i++)
            buyers.Add((await WithAddressAsync(env, $"buyer{i}", $"buyer{i}")).Party);
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        env.Receiver.Answer = r => r.Path == "/owner" ? Down : ReceiverAnswer.Ok;
        foreach (var buyer in buyers)
            await StartIdAsync(buyer.Client, listing);

        var result = await PassAsync(env.Host);

        var messages = MessagesOf(env.Receiver);
        Assert.Single(messages, m => m.Request.Path == "/owner");
        for (var i = 0; i < 3; i++)
            Assert.Single(messages, m => m.Request.Path == $"/buyer{i}");
        Assert.Equal(4, result.Sent);
        Assert.Equal(3, result.Delivered);
    }

    [Fact]
    public async Task T17_12_ADeadDestination_WaitsForItsOwnNextTryTime_OnTheSteps_AndASuccessResetsIt()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyers = new List<ListingParty>();
        for (var i = 0; i < 3; i++)
            buyers.Add(await RegisterAsync(env.Host, $"buyer{i}"));
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        foreach (var buyer in buyers)
            await StartIdAsync(buyer.Client, listing);
        var destination = EventDelivery.CallbackDestination(ownerAddress);

        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        Assert.Single(MessagesOf(env.Receiver));
        var expected = new[] { 1, 2, 4, 8, 16, 30, 30 };
        for (var step = 0; step < expected.Length; step++)
        {
            var paused = (await DestinationAsync(_factory, destination))!;
            Assert.Equal(step + 1, paused.Failures);
            var last = (await DeliveriesToAsync(_factory, destination)).Max(d => d.LastTriedAt)!.Value;
            Assert.Equal(TimeSpan.FromMinutes(expected[step]), paused.NextTryAt!.Value - last);

            // Not before its time, though deliveries of other groups are due.
            await PassAsync(env.Host, paused.NextTryAt.Value.AddSeconds(-5));
            Assert.Equal(step + 1, MessagesOf(env.Receiver).Count);

            now = paused.NextTryAt.Value.AddSeconds(1);
            await PassAsync(env.Host, now);
            Assert.Equal(step + 2, MessagesOf(env.Receiver).Count);
        }

        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        for (var i = 0; i < 4 && (await DeliveriesToAsync(_factory, destination)).Any(d => d.IsPending); i++)
        {
            now = now.AddMinutes(31);
            await PassAsync(env.Host, now);
        }

        Assert.All(await DeliveriesToAsync(_factory, destination), d => Assert.NotNull(d.DeliveredAt));
        var reset = (await DestinationAsync(_factory, destination))!;
        Assert.Equal(0, reset.Failures);
        Assert.Null(reset.NextTryAt);
    }

    [Fact]
    public async Task T17_12_ListingEvents_AreInOrderPerListing()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await QuietAsync(env.Host);
        var failReserved = true;
        env.Receiver.Answer = r => failReserved && r.Path == "/owner" && r.Body.Contains(EngineEvent.ListingReserved, StringComparison.Ordinal)
            ? Down
            : ReceiverAnswer.Ok;

        await OkAsync(AcceptAsync(buyer.Client, offer));
        await OkAsync(ReopenAsync(owner.Client, listing));
        await RemoveOkAsync(owner.Client, listing);
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);

        // The reservation failed: the later listing events waited.
        Assert.DoesNotContain(MessagesOf(env.Receiver), m => m.Request.Path == "/owner" && m.Body.TryGetProperty("listingId", out _)
                                                             && m.Type != EngineEvent.ListingReserved);

        failReserved = false;
        await PassAsync(env.Host, now.AddMinutes(2));

        var listingMessages = MessagesOf(env.Receiver)
            .Where(m => m.Request.Path == "/owner" && m.Body.TryGetProperty("listingId", out _))
            .Select(m => m.Type)
            .ToList();
        Assert.Equal(
            [EngineEvent.ListingReserved, EngineEvent.ListingReserved, EngineEvent.ListingReopened, EngineEvent.ListingRemoved],
            listingMessages);
    }

    [Theory]
    [InlineData("unproved")]
    [InlineData("removed")]
    [InlineData("deleted-recipient")]
    public async Task T17_13_BeforeASend_AGoneAddressOrRecipient_DropsTheDelivery(string change)
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        await StartIdAsync(buyer.Client, listing);
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        var sent = env.Receiver.Requests.Count;

        switch (change)
        {
            case "unproved":
                await ReadAsync(_factory, db => db.CallbackAddresses.Where(c => c.Id == ownerAddress)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CallbackAddress.Pending)));
                break;
            case "removed":
                // Marked removed without the route, so the delivery is still pending at the send.
                await ReadAsync(_factory, db => db.CallbackAddresses.Where(c => c.Id == ownerAddress)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(c => c.Status, CallbackAddress.Removed)
                        .SetProperty(c => c.RemovedAt, DateTimeOffset.UtcNow)));
                break;
            case "deleted-recipient":
                await DeleteParticipantAsync(_factory, owner.Sub);
                break;
        }

        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        var result = await PassAsync(env.Host, now.AddMinutes(5));

        Assert.Equal(sent, env.Receiver.Requests.Count);
        Assert.Equal(1, result.Dropped);
        var delivery = Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(ownerAddress)));
        Assert.NotNull(delivery.DroppedAt);
        Assert.Null(delivery.DeliveredAt);
        Assert.Single(await AttemptsOfAsync(_factory, delivery.Id));
    }

    [Fact]
    public async Task T17_13_TheRemoveRoute_DropsTheAddressesPendingDeliveries()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);

        using (var removed = await RemoveCallbackAsync(owner.Client, ownerAddress))
            Assert.Equal(System.Net.HttpStatusCode.NoContent, removed.StatusCode);

        var deliveries = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(ownerAddress));
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d => Assert.NotNull(d.DroppedAt));
        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        var sent = env.Receiver.Requests.Count;
        await PassAsync(env.Host, now.AddMinutes(5));
        Assert.Equal(sent, env.Receiver.Requests.Count);
    }
}
