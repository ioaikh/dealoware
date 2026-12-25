using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-10 (task document 2.4): expansion stays single. Two passes at once on two copies, and a
/// copy that lost its lease, write each delivery once and send each message once; the unique
/// index refuses a second delivery of one message to one destination. In the PostgreSQL job's
/// filter.
/// </summary>
[Collection("WebAppTests")]
public class EventDeliveryPostgresTests
{
    private const int Rounds = 5;

    private readonly IsolatedWebApplicationFactory _factory;

    public EventDeliveryPostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [PostgresOnlyFact]
    public async Task T17_10_TwoPassesAtOnce_WriteAndSendEachDeliveryOnce()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var copies = new[] { env.Host, env.NewHost(), env.NewHost() };
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        await NothingNotSetAsync(owner, buyer);
        for (var round = 0; round < Rounds; round++)
        {
            var listing = await CreateIdAsync(owner.Client, Body());
            await QuietAsync(env.Host);
            var negotiation = await StartIdAsync(buyer.Client, listing);
            var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
            await CreatedIdAsync(CounterAsync(buyer.Client, offer, 450m));
            var events = await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation);

            var results = await Task.WhenAll(copies.Select(c => PassAsync(c)));

            Assert.Equal(events.Count, results.Sum(r => r.Expanded));
            await AssertOnceAsync(env, events);
            await ReadAsync(_factory, FreeLeaseAsync);
        }
    }

    [Fact]
    public async Task T17_10_ACopyThatLostItsLease_WritesNothing_AndTheOtherExpandsOnce()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var other = env.NewHost();
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        Assert.True((await PassAsync(env.Host)).Held);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var events = await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation);

        // The first copy's lease lapses and the other takes it over.
        await ReadAsync(_factory, db => db.EventDeliveryLease
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.LapsesAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        var taken = await PassAsync(other);
        var lost = await PassAsync(env.Host);

        Assert.Equal(events.Count, taken.Expanded);
        Assert.Equal(DeliveryPassResult.NotHeld, lost);
        await AssertOnceAsync(env, events);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T17_10_TheUniqueIndex_RefusesASecondDeliveryOfOneMessageToOneDestination()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var owner = await RegisterAsync(env.Host, "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        env.Receiver.Answer = _ => new ReceiverAnswer.Status(500);
        await PassAsync(env.Host);
        var started = Assert.Single(await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation));
        var first = (await DeliveriesOfEventAsync(_factory, started.Id)).First(d => d.RecipientSub == owner.Sub);

        var error = await Assert.ThrowsAnyAsync<DbUpdateException>(() => ReadAsync(_factory, async db =>
        {
            db.EventDeliveries.Add(EventDelivery.Create(Guid.NewGuid(), started, owner.Sub, null, "{}", "x", "test-run", DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        }));
        Assert.True(DatabaseErrors.IsUniqueViolation(error));
        Assert.Equal(EventDelivery.PlatformDestination, first.Destination);
    }

    /// <summary>One delivery per event, recipient and destination; each message received once per destination.</summary>
    private async Task AssertOnceAsync(CallbackEnvironment env, List<EngineEvent> events)
    {
        var ids = events.Select(e => e.Id).ToList();
        var deliveries = await ReadAsync(_factory, db => db.EventDeliveries.AsNoTracking()
            .Where(d => ids.Contains(d.EventId)).ToListAsync());
        // Two recipients, each with the Platform and one address.
        Assert.Equal(events.Count * 4, deliveries.Count);
        Assert.Equal(deliveries.Count, deliveries.Select(d => (d.EventId, d.RecipientSub, d.Destination)).Distinct().Count());
        Assert.Equal(events.Count * 2, deliveries.Select(d => d.MessageId).Distinct().Count());
        Assert.All(deliveries, d => Assert.NotNull(d.DeliveredAt));

        var received = MessagesOf(env.Receiver).Where(m => ids.Contains(m.EventId)).ToList();
        Assert.Equal(deliveries.Count, received.Count);
        Assert.Equal(received.Count, received.Select(m => (m.Id, m.ToPlatform, m.Request.Path)).Distinct().Count());
    }
}
