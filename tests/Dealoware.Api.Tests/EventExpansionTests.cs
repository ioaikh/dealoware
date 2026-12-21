using System.Net;
using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.CallbackTestSupport;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-09 and T17-11 (task document 2.4): expansion. Per recipient, one message, to the
/// Platform (when its address is set) and to each callback address that is proved and not
/// removed; none to a pending or removed address, none for a deleted recipient. With the
/// Platform's address empty, no Platform deliveries. The start-up check of the Platform's
/// address is in <see cref="EventStartupTests"/>.
/// </summary>
[Collection("WebAppTests")]
public class EventExpansionTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public EventExpansionTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_09_EachRecipient_GetsOneMessage_ToThePlatform_AndToEachProvedAddress()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, ownerFirst) = await WithAddressAsync(env, "owner", "owner-1");
        var ownerSecond = await ProvedAsync(env, owner.Client, UrlFor("owner-2"));
        await AddedAsync(owner.Client, UrlFor("owner-pending"));
        var removed = await ProvedAsync(env, owner.Client, UrlFor("owner-removed"));
        using (var gone = await RemoveCallbackAsync(owner.Client, removed))
            Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        var (buyer, buyerAddress) = await WithAddressAsync(env, "buyer", "buyer-1");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);

        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));
        var result = await PassAsync(env.Host);

        Assert.True(result.Held);
        Assert.Equal(1, result.Expanded);
        Assert.NotNull((await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking().SingleAsync(e => e.Id == started.Id))).ExpandedAt);
        var deliveries = await DeliveriesOfEventAsync(_factory, started.Id);
        Assert.Equal(
            new[]
            {
                (owner.Sub, EventDelivery.PlatformDestination),
                (owner.Sub, EventDelivery.CallbackDestination(ownerFirst)),
                (owner.Sub, EventDelivery.CallbackDestination(ownerSecond)),
                (buyer.Sub, EventDelivery.PlatformDestination),
                (buyer.Sub, EventDelivery.CallbackDestination(buyerAddress))
            }.OrderBy(x => x.Item1).ThenBy(x => x.Item2),
            deliveries.Select(d => (d.RecipientSub, d.Destination)).OrderBy(x => x.Item1).ThenBy(x => x.Item2));

        // One message per recipient: one ID, one body and one signature for all its destinations.
        foreach (var recipient in deliveries.GroupBy(d => d.RecipientSub))
        {
            Assert.Single(recipient.Select(d => d.MessageId).Distinct());
            Assert.Single(recipient.Select(d => d.Body).Distinct());
            Assert.Single(recipient.Select(d => d.Signature).Distinct());
        }

        Assert.NotEqual(deliveries.First(d => d.RecipientSub == owner.Sub).MessageId, deliveries.First(d => d.RecipientSub == buyer.Sub).MessageId);
        Assert.All(deliveries, d =>
        {
            Assert.Equal($"n:{negotiation:D}", d.OrderGroup);
            Assert.Equal(started.Sequence, d.EventSequence);
        });

        // And each was sent once: the Platform got both recipients' messages.
        var messages = MessagesOf(env.Receiver);
        Assert.Equal(5, messages.Count);
        Assert.Equal(2, messages.Count(m => m.ToPlatform));
        Assert.Equal(new[] { owner.Sub, buyer.Sub }.Order(), messages.Where(m => m.ToPlatform).Select(m => m.Recipient).Order());
        Assert.Equal(["/owner-1", "/owner-2"], messages.Where(m => m.Recipient == owner.Sub && !m.ToPlatform).Select(m => m.Request.Path).Order());
        Assert.Equal(["/buyer-1"], messages.Where(m => m.Recipient == buyer.Sub && !m.ToPlatform).Select(m => m.Request.Path));
        Assert.All(messages, m => AssertSigned(env.Host, m));
    }

    [Fact]
    public async Task T17_09_ADeletedRecipient_GetsNone()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await QuietAsync(env.Host);
        await OkAsync(CloseAsync(owner.Client, negotiation));
        await DeleteParticipantAsync(_factory, buyer.Sub);

        await PassAsync(env.Host);

        var closed = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation), e => e.Type == EngineEvent.NegotiationClosed);
        var deliveries = await DeliveriesOfEventAsync(_factory, closed.Id);
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d => Assert.Equal(owner.Sub, d.RecipientSub));
        Assert.DoesNotContain(MessagesOf(env.Receiver), m => m.Recipient == buyer.Sub);
    }

    [Fact]
    public async Task T17_09_AnEventWithNoDestination_GetsNoDelivery_AndStillCountsAsHandled()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var loner = await RegisterAsync(env.Host, "loner");
        var listing = await CreateIdAsync(loner.Client, Body());
        await QuietAsync(env.Host);
        await RemoveOkAsync(loner.Client, listing);
        var events = await EventsOfListingAsync(_factory, listing);
        Assert.NotEmpty(events);

        var result = await PassAsync(env.Host);

        Assert.Equal(events.Count, result.Expanded);
        foreach (var e in events)
        {
            Assert.Empty(await DeliveriesOfEventAsync(_factory, e.Id));
            Assert.NotNull((await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking().SingleAsync(x => x.Id == e.Id))).ExpandedAt);
        }

        Assert.Empty(MessagesOf(env.Receiver));
    }

    [Fact]
    public async Task T17_11_WithThePlatformOff_NoPlatformDeliveries()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);

        var negotiation = await StartIdAsync(buyer.Client, listing);
        await PassAsync(env.Host);

        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));
        var delivery = Assert.Single(await DeliveriesOfEventAsync(_factory, started.Id));
        Assert.Equal(EventDelivery.CallbackDestination(ownerAddress), delivery.Destination);
        Assert.Equal(0, await ReadAsync(_factory, db => db.EventDeliveries.CountAsync(d => d.EventId == started.Id && d.Destination == EventDelivery.PlatformDestination)));
        Assert.DoesNotContain(MessagesOf(env.Receiver), m => m.ToPlatform);
    }

    [Fact]
    public async Task T17_11_TheStart_LooksUpNoName_ForThePlatformsAddress()
    {
        var resolver = new TestHostResolver();
        await using var host = TestReceiver.HostWith(_factory, resolver, null, "https://nowhere.invalid/events");

        using var keys = await host.CreateClient().GetAsync("/events/keys");

        Assert.Equal(System.Net.HttpStatusCode.OK, keys.StatusCode);
        Assert.Equal(0, resolver.LookupsOf("nowhere.invalid"));
        Assert.Equal("nowhere.invalid", host.Services.GetRequiredService<Dealoware.Api.Events.EventDeliverySettings>().PlatformHost);
    }

    [Fact]
    public async Task T17_09_AnAddressProvedAfterTheExpansion_GetsOnlyLaterEvents()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await PassAsync(env.Host);

        var address = await ProvedAsync(env, owner.Client, UrlFor("late"));
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 300m));
        await PassAsync(env.Host);

        var messages = MessagesOf(env.Receiver);
        var placed = Assert.Single(messages);
        Assert.Equal(EngineEvent.OfferPlaced, placed.Type);
        Assert.Equal(offer, placed.Body.GetProperty("offerId").GetGuid());
        Assert.Equal(EventDelivery.CallbackDestination(address), Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(address))).Destination);
    }
}
