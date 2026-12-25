using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-16 (S3, task document 2.6): the lease. One holder at a time; a lapsed lease is taken
/// over; on PostgreSQL the times are the database's clock, whatever the engine's clock says; a
/// pass that loses the lease stops at once and records nothing more. Each copy of the engine is
/// a test host with its own holder. In the PostgreSQL job's filter.
/// </summary>
[Collection("WebAppTests")]
public class DeliveryLeasePostgresTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DeliveryLeasePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_16_OneHolderAtATime_WhoKeepsItByRenewing()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var other = env.NewHost();
        await QuietAsync(env.Host);

        Assert.True((await PassAsync(env.Host)).Held);
        Assert.False((await PassAsync(other)).Held);
        Assert.True((await PassAsync(env.Host)).Held);

        var lease = await LeaseAsync();
        Assert.Equal(env.Host.Services.GetRequiredService<DeliveryLease>().Holder, lease.Holder);
        Assert.NotEqual(lease.Holder, other.Services.GetRequiredService<DeliveryLease>().Holder);
        Assert.Equal(TimeSpan.FromMinutes(2), EventDeliveryLease.Lifetime);
    }

    [Fact]
    public async Task T17_16_ALapsedLease_IsTakenOver()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var other = env.NewHost();
        await QuietAsync(env.Host);
        Assert.True((await PassAsync(env.Host)).Held);

        await ReadAsync(_factory, db => db.EventDeliveryLease
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.LapsesAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

        Assert.True((await PassAsync(other)).Held);
        Assert.False((await PassAsync(env.Host)).Held);
        Assert.Equal(other.Services.GetRequiredService<DeliveryLease>().Holder, (await LeaseAsync()).Holder);
    }

    [PostgresOnlyFact]
    public async Task T17_16_OnPostgreSql_TheLeaseRunsOnTheDatabasesClock()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var other = env.NewHost();
        await QuietAsync(env.Host);
        Assert.True((await PassAsync(env.Host)).Held);
        var lease = await LeaseAsync();
        var databaseNow = await ReadAsync(_factory, db => db.Database
            .SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync());
        Assert.InRange(lease.LapsesAt!.Value - databaseNow, TimeSpan.FromMinutes(1.5), TimeSpan.FromMinutes(2.5));

        // Another copy whose clock runs a day ahead cannot take a lease the database says is live.
        Assert.False((await PassAsync(other, DateTimeOffset.UtcNow.AddDays(1))).Held);
        Assert.Equal(lease.Holder, (await LeaseAsync()).Holder);
    }

    [Fact]
    public async Task T17_16_APassThatLosesTheLease_StopsAtOnce_AndRecordsNothingMore()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, address) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var stealing = new StealingSender(
            new PinnedHttpsSender(env.Resolver, new AddressRuleSettings([]), env.Receiver.Hooks),
            () => ReadAsync(_factory, db => db.EventDeliveryLease.ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Holder, "another-copy")
                .SetProperty(l => l.LapsesAt, DateTimeOffset.UtcNow.AddHours(1)))));
        await using var host = env.Host.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IOutboundSender>(stealing)));
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));

        var result = await PassAsync(host);

        Assert.True(result.Held);
        Assert.True(result.LeaseLost);
        Assert.Equal(1, stealing.Calls);
        Assert.Single(MessagesOf(env.Receiver));
        var deliveries = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(address));
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d =>
        {
            Assert.Equal(0, d.AttemptCount);
            Assert.True(d.IsPending);
        });
        foreach (var delivery in deliveries)
            Assert.Empty(await AttemptsOfAsync(_factory, delivery.Id));
        Assert.Equal("another-copy", (await LeaseAsync()).Holder);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T17_10_APassThatLosesTheLeaseInTheMiddleOfExpansion_WritesNoDelivery_AndTheOtherCopyExpandsOnce()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, address) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var other = env.NewHost();
        var otherHolder = other.Services.GetRequiredService<DeliveryLease>().Holder;

        // After the batch is read and before the event's own transaction, the other copy takes the lease.
        var steals = 0;
        var hooks = new EventDeliveryPassTestHooks(_ =>
            Interlocked.Increment(ref steals) == 1
                ? ReadAsync(_factory, db => db.EventDeliveryLease.ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.Holder, otherHolder)
                    .SetProperty(l => l.LapsesAt, DateTimeOffset.UtcNow.AddMinutes(2))))
                : Task.CompletedTask);
        await using var losing = env.Host.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(hooks)));
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation));

        var lost = await PassAsync(losing);

        Assert.True(lost.Held);
        Assert.True(lost.LeaseLost);
        Assert.Equal(0, lost.Expanded);
        Assert.Empty(await DeliveriesOfEventAsync(_factory, started.Id));
        Assert.Null((await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking().SingleAsync(e => e.Id == started.Id))).ExpandedAt);
        Assert.Empty(MessagesOf(env.Receiver));

        var won = await PassAsync(other);

        Assert.True(won.Held);
        Assert.Equal(1, won.Expanded);
        var delivery = Assert.Single(await DeliveriesOfEventAsync(_factory, started.Id));
        Assert.Equal(EventDelivery.CallbackDestination(address), delivery.Destination);
        Assert.Single(MessagesOf(env.Receiver));
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    private Task<EventDeliveryLease> LeaseAsync()
        => ReadAsync(_factory, db => db.EventDeliveryLease.AsNoTracking().SingleAsync());

    /// <summary>Sends through the real sender, and on the first call lets another copy take the lease first.</summary>
    private sealed class StealingSender(IOutboundSender inner, Func<Task> steal) : IOutboundSender
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public async Task<OutboundResult> PostAsync(OutboundCall call, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
                await steal();
            return await inner.PostAsync(call, cancellationToken);
        }

        public Task<AddressRule.Verdict> CheckAsync(string url, CancellationToken cancellationToken)
            => inner.CheckAsync(url, cancellationToken);
    }
}
