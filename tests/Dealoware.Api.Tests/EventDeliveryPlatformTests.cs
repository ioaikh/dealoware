using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.CallbackTestSupport;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T25-25 (T25f, the delivery prerequisites before the Platform is switched on; T17 5.4): a copy
/// with the Platform's address off takes and renews no lease while a copy with it set was seen in
/// the last 10 minutes, hands back one it holds, and logs a warning when it leaves something; the
/// Platform's start time is read in each expansion's transaction, so an event recorded at the
/// switch reaches the Platform; a receiver answering just under the 5-second threshold does not
/// delay the Platform's deliveries, an event recorded during a pass reaches the Platform in that
/// pass, and a Platform with a backlog still leaves the callback addresses their turn; each
/// delivery given up writes one Warning line with its destination kind and no address. Runs on
/// SQLite, and in CI's PostgreSQL job too (.github/workflows/ci.yml), where the lease's condition
/// runs on the database's clock.
/// </summary>
[Collection("WebAppTests")]
public class EventDeliveryPlatformTests
{
    private static readonly ReceiverAnswer Down = new ReceiverAnswer.Status(500);

    private readonly IsolatedWebApplicationFactory _factory;

    public EventDeliveryPlatformTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- (1) A copy with the Platform's address off stands aside ----

    [Fact]
    public async Task T25_25_ACopyWithThePlatformOff_TakesAndRenewsNoLease_WhileACopyWithItOnWasSeenInTheLast10Minutes_AndLogsAWarning()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var logs = new CollectingLoggerProvider();
        await using var offBase = TestReceiver.HostWith(_factory, env.Resolver, env.Receiver, platformUrl: null);
        await using var off = offBase.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var offHolder = off.Services.GetRequiredService<DeliveryLease>().Holder;
        var onHolder = env.Host.Services.GetRequiredService<DeliveryLease>().Holder;
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        await ReadAsync(_factory, db => SetPlatformFromAsync(db, null));

        // The copy with the address set runs a pass: the start time is set and the copy is seen.
        Assert.True((await PassAsync(env.Host)).Held);
        Assert.NotNull(await PlatformFromAsync(_factory));
        await ReadAsync(_factory, FreeLeaseAsync);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));

        // A free lease: the copy with the address off does not take it.
        var refused = await PassAsync(off);

        Assert.False(refused.Held);
        var lease = await LeaseAsync();
        Assert.Null(lease.Holder);
        Assert.Null((await EventAsync(started.Id)).ExpandedAt);
        Assert.Empty(await DeliveriesOfEventAsync(_factory, started.Id));
        var warning = Assert.Single(WarningsOf(logs));
        Assert.Contains(EventDeliveryPass.StandingAsideMessageStart, warning, StringComparison.Ordinal);
        AssertNoAddress(warning);

        // A lease it already holds, live: it does not renew it, and hands it back.
        var lapses = DateTimeOffset.UtcNow.AddSeconds(30);
        await ReadAsync(_factory, db => db.EventDeliveryLease.ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Holder, offHolder)
            .SetProperty(l => l.LapsesAt, lapses)));
        logs.Clear();

        Assert.False((await PassAsync(off)).Held);
        lease = await LeaseAsync();
        Assert.Null(lease.Holder);
        Assert.Null(lease.LapsesAt);
        Assert.Single(WarningsOf(logs));
        Assert.Null((await EventAsync(started.Id)).ExpandedAt);

        // So the copy with the address set takes it at its next pass, without waiting for it to
        // lapse, and expands the event, with its Platform delivery, and sends it.
        Assert.True((await PassAsync(env.Host)).Held);
        Assert.Equal(onHolder, (await LeaseAsync()).Holder);
        var deliveries = await DeliveriesOfEventAsync(_factory, started.Id);
        Assert.Contains(deliveries, d => d.Destination == EventDelivery.PlatformDestination);
        Assert.Contains(deliveries, d => d.Destination == EventDelivery.CallbackDestination(ownerAddress));
        Assert.All(deliveries, d => Assert.NotNull(d.DeliveredAt));
        Assert.Contains(MessagesOf(env.Receiver), m => m.ToPlatform && m.EventId == started.Id);

        // Nothing left to it: the copy with the address off still stands aside, and writes no line.
        logs.Clear();
        Assert.False((await PassAsync(off)).Held);
        Assert.Equal(onHolder, (await LeaseAsync()).Holder);
        Assert.Empty(WarningsOf(logs));
        await ReadAsync(_factory, FreeLeaseAsync);

        // No copy with the address set seen for more than 10 minutes: the copy with it off takes
        // the lease again, with no warning.
        await ReadAsync(_factory, db => SetPlatformSeenAsync(db, DateTimeOffset.UtcNow - EventDeliveryLease.PlatformCopySeenWithin - TimeSpan.FromMinutes(1)));
        logs.Clear();
        Assert.True((await PassAsync(off)).Held);
        Assert.Equal(offHolder, (await LeaseAsync()).Holder);
        Assert.Empty(WarningsOf(logs));
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T25_25_ACopyWithThePlatformOff_StopsInTheMiddleOfAPassWhenACopyWithItOnIsFirstSeen_AndAnEventRecordedAtTheSwitchReachesThePlatform()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        // The switch-on has not happened: no copy with the address set has run a pass.
        await ReadAsync(_factory, db => SetPlatformFromAsync(db, null));
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var before = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));
        await Task.Delay(50);

        // The copy with the address off holds the lease and has read its batch. Before it expands
        // the first event, the first copy with the address set runs a pass (it is refused the
        // lease, but sets the start time and is seen), and an offer is placed: an event recorded
        // at the switch, after the start time.
        Guid? offer = null;
        DeliveryPassResult? onAtTheSwitch = null;
        var switched = 0;
        var hooks = new EventDeliveryPassTestHooks(async _ =>
        {
            if (Interlocked.Increment(ref switched) != 1)
                return;
            onAtTheSwitch = await PassAsync(env.Host);
            await Task.Delay(50);
            offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        });
        var logs = new CollectingLoggerProvider();
        await using var offBase = TestReceiver.HostWith(_factory, env.Resolver, env.Receiver, platformUrl: null);
        await using var off = offBase.WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(s => s.AddSingleton(hooks));
            b.ConfigureLogging(l => l.AddProvider(logs));
        });

        var stopped = await PassAsync(off);

        // Its next renewal, in the event's own transaction, is refused: it expands nothing more.
        Assert.True(stopped.Held);
        Assert.True(stopped.LeaseLost);
        Assert.Equal(0, stopped.Expanded);
        Assert.False(onAtTheSwitch!.Held);
        Assert.NotNull(offer);
        var from = await PlatformFromAsync(_factory);
        Assert.NotNull(from);
        Assert.True(from > before.CreatedAt);
        var atTheSwitch = (await EventsOfNegotiationAsync(_factory, negotiation)).Single(e => e.OfferId == offer);
        Assert.True(atTheSwitch.CreatedAt >= from);
        Assert.Null((await EventAsync(before.Id)).ExpandedAt);
        Assert.Null((await EventAsync(atTheSwitch.Id)).ExpandedAt);
        Assert.Contains(WarningsOf(logs), l => l.Contains(EventDeliveryPass.StandingAsideMessageStart, StringComparison.Ordinal));

        // The copy with the address set, once the lease lapses: the event recorded at the switch
        // goes to the Platform; the one recorded before it does not.
        await ReadAsync(_factory, FreeLeaseAsync);
        Assert.True((await PassAsync(env.Host)).Held);

        Assert.DoesNotContain(await DeliveriesOfEventAsync(_factory, before.Id), d => d.Destination == EventDelivery.PlatformDestination);
        Assert.Contains(await DeliveriesOfEventAsync(_factory, atTheSwitch.Id), d => d.Destination == EventDelivery.PlatformDestination);
        var toPlatform = MessagesOf(env.Receiver).Where(m => m.ToPlatform).ToList();
        Assert.Equal(2, toPlatform.Count);
        Assert.All(toPlatform, m => Assert.Equal(atTheSwitch.Id, m.EventId));
        Assert.Equal(
            [before.Id, atTheSwitch.Id],
            MessagesOf(env.Receiver).Where(m => m.Request.Path == "/owner").Select(m => m.EventId));
        Assert.All(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(ownerAddress)), d => Assert.NotNull(d.DeliveredAt));
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [PostgresOnlyFact("The off copy's condition is on PostgreSQL's clock (now()); on SQLite, used in tests only, the engine's clock is used.")]
    public async Task T25_25_OnPostgreSql_TheOffCopysConditionRunsOnTheDatabasesClock()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var logs = new CollectingLoggerProvider();
        await using var offBase = TestReceiver.HostWith(_factory, env.Resolver, env.Receiver, platformUrl: null);
        await using var off = offBase.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var owner = await RegisterAsync(env.Host, "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        Assert.True((await PassAsync(env.Host)).Held);
        await ReadAsync(_factory, FreeLeaseAsync);
        await StartIdAsync(buyer.Client, listing);

        // A copy with the address off whose clock runs a day ahead still sees the copy with it
        // set as seen just now, by the database's clock, both in the lease's condition and in
        // the check that writes the warning.
        Assert.False((await PassAsync(off, DateTimeOffset.UtcNow.AddDays(1))).Held);
        Assert.Null((await LeaseAsync()).Holder);
        Assert.Contains(EventDeliveryPass.StandingAsideMessageStart, Assert.Single(WarningsOf(logs)), StringComparison.Ordinal);
    }

    // ---- (2) The start time read in each expansion's transaction ----

    [Fact]
    public async Task T25_25_ACopyWithThePlatformOn_ReadsTheStartTimeInEachEventsTransaction_NotAtTheStartOfThePass()
    {
        // The start time is set once and never moves, so in a real run the two readings agree.
        // The test moves it by hand between the pass's start and the second event's transaction,
        // to show which reading the expansion uses.
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var owner = await RegisterAsync(env.Host, "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var events = await EventsOfNegotiationAsync(_factory, negotiation);
        var first = events.Single(e => e.Type == EngineEvent.NegotiationStarted);
        var second = events.Single(e => e.OfferId == offer);
        var hooks = new EventDeliveryPassTestHooks(e => e.Id == second.Id
            ? ReadAsync(_factory, db => SetPlatformFromAsync(db, second.CreatedAt.AddSeconds(1)))
            : Task.CompletedTask);
        await using var host = env.Host.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(hooks)));

        Assert.True((await PassAsync(host)).Held);

        Assert.Contains(await DeliveriesOfEventAsync(_factory, first.Id), d => d.Destination == EventDelivery.PlatformDestination);
        Assert.DoesNotContain(await DeliveriesOfEventAsync(_factory, second.Id), d => d.Destination == EventDelivery.PlatformDestination);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    // ---- (3) The Platform's own place, first in each round ----

    [Fact]
    public async Task T25_25_AReceiverAnsweringIn4Point9Seconds_DoesNotDelayThePlatformsDeliveries()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, slowAddress) = await WithAddressAsync(env, "owner", "slow");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var slowDestination = EventDelivery.CallbackDestination(slowAddress);
        var justUnder = EventDelivery.SlowAnswer - TimeSpan.FromMilliseconds(100);
        var hooks = new EventDeliveryPassTestHooks(
            ExtraSendTime: d => d.Destination == slowDestination ? justUnder : TimeSpan.Zero);
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender, hooks: hooks);

        // Four events of one negotiation: four messages to the slow receiver (the owner's), and
        // eight to the Platform (both parties'), all in one order group.
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var placed = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var countered = await CreatedIdAsync(CounterAsync(buyer.Client, placed, 450m));
        await CreatedIdAsync(CounterAsync(owner.Client, countered, 480m));

        var result = await PassAsync(host);

        // Every Platform message went out before the slow receiver's first: none waited behind it.
        Assert.False(result.LeaseLost);
        var urls = sender.Urls;
        Assert.Equal(12, urls.Count);
        Assert.Equal(Enumerable.Repeat(PlatformUrl, 8), urls.Take(8));
        Assert.Equal(Enumerable.Repeat(UrlFor("slow"), 4), urls.Skip(8));
        // This test's own Platform deliveries: the database is shared, and earlier tests leave
        // theirs behind (dropped, not deleted).
        var ids = (await EventsOfNegotiationAsync(_factory, negotiation)).Select(e => e.Id).ToHashSet();
        var platform = (await DeliveriesToAsync(_factory, EventDelivery.PlatformDestination)).Where(d => ids.Contains(d.EventId)).ToList();
        Assert.Equal(8, platform.Count);
        Assert.All(platform, d => Assert.NotNull(d.DeliveredAt));
        var toPlatform = MessagesOf(env.Receiver).Where(m => m.ToPlatform).ToList();
        Assert.Equal(
            [EngineEvent.NegotiationStarted, EngineEvent.NegotiationStarted, EngineEvent.OfferPlaced, EngineEvent.OfferPlaced,
             EngineEvent.OfferCountered, EngineEvent.OfferCountered, EngineEvent.OfferCountered, EngineEvent.OfferCountered],
            toPlatform.Select(m => m.Type));

        // The slow receiver answered just under the threshold: no strike, everything delivered.
        Assert.All(await DeliveriesToAsync(_factory, slowDestination), d => Assert.NotNull(d.DeliveredAt));
        var slow = (await DestinationAsync(_factory, slowDestination))!;
        Assert.Equal(0, slow.Failures);
        Assert.Null(slow.LastStrikeAt);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T25_25_ThePlatformGoesFirst_EvenWhenItWasTriedLast_AndWhenAStrikeInTheLastHourWouldPutAnotherDestinationLast()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var now = DateTimeOffset.UtcNow;
        var ownerDestination = EventDelivery.CallbackDestination(ownerAddress);

        // The Platform struck half an hour ago (its pause over) and tried a minute ago; the
        // owner's address never tried. A plain round would send the owner's first.
        await ReadAsync(_factory, async db =>
        {
            if (!await db.DeliveryDestinations.AnyAsync(x => x.Destination == EventDelivery.PlatformDestination))
            {
                db.DeliveryDestinations.Add(DeliveryDestination.New(EventDelivery.PlatformDestination));
                await db.SaveChangesAsync();
            }

            return await db.DeliveryDestinations.Where(x => x.Destination == EventDelivery.PlatformDestination)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.LastTriedAt, now.AddMinutes(-1))
                    .SetProperty(x => x.LastStrikeAt, now.AddMinutes(-30)));
        });
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender);
        await StartIdAsync(buyer.Client, listing);

        await PassAsync(host, now);

        Assert.Equal([PlatformUrl, PlatformUrl, UrlFor("owner")], sender.Urls);
        Assert.NotNull(Assert.Single(await DeliveriesToAsync(_factory, ownerDestination)).DeliveredAt);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T25_25_ADeadPlatform_IsTriedOnceInItsPlace_AndTheCallbackAddressesStillGoInThatPass()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = r => r.Host == PlatformHost ? Down : ReceiverAnswer.Ok;
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));
        var now = DateTimeOffset.UtcNow;

        var result = await PassAsync(host, now);

        // Two messages for the Platform (both parties'), one for the owner's address: the Platform
        // is tried once, fails, and is done with for the pass; the owner's address still goes.
        Assert.False(result.LeaseLost);
        Assert.Equal([PlatformUrl, UrlFor("owner")], sender.Urls);
        var deliveries = await DeliveriesOfEventAsync(_factory, started.Id);
        var toPlatform = deliveries.Where(d => d.Destination == EventDelivery.PlatformDestination).ToList();
        Assert.Equal(2, toPlatform.Count);
        Assert.Equal(1, toPlatform.Sum(d => d.AttemptCount));
        Assert.All(toPlatform, d => Assert.Null(d.DeliveredAt));
        Assert.NotNull(Assert.Single(deliveries, d => d.Destination == EventDelivery.CallbackDestination(ownerAddress)).DeliveredAt);
        var platform = (await DestinationAsync(_factory, EventDelivery.PlatformDestination))!;
        Assert.Equal(1, platform.Failures);
        Assert.True(platform.NextTryAt > now);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T25_25_AnEventRecordedDuringAPass_ReachesThePlatformInThatPass_AfterOneSendOfASlowReceiver()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "slow-1");
        await ProvedAsync(env, owner.Client, UrlFor("slow-2"));
        await ProvedAsync(env, owner.Client, UrlFor("slow-3"));
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        // Every callback address answers in 3 seconds: under the slow threshold, so none is
        // struck, and more than the time after which the Platform's place comes again.
        var hooks = new EventDeliveryPassTestHooks(
            ExtraSendTime: d => d.CallbackId is null ? TimeSpan.Zero : TimeSpan.FromSeconds(3));
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender, hooks: hooks);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));

        // During the first send to a callback address, the owner places an offer: an event
        // recorded in the middle of the pass.
        Guid? offer = null;
        var placing = 0;
        sender.Before = async call =>
        {
            if (call.Url != PlatformUrl && Interlocked.Increment(ref placing) == 1)
                offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        };

        var result = await PassAsync(host);

        // Both events expanded in the one pass. The Platform's two messages of the new event went
        // right after that first send, before the slow addresses' other two of the first event.
        Assert.False(result.LeaseLost);
        Assert.Equal(2, result.Expanded);
        Assert.NotNull(offer);
        var placed = (await EventsOfNegotiationAsync(_factory, negotiation)).Single(e => e.OfferId == offer);
        var order = MessagesOf(env.Receiver).Select(m => (m.ToPlatform, m.EventId)).ToList();
        Assert.Equal(
            [
                (true, started.Id), (true, started.Id), (false, started.Id),
                (true, placed.Id), (true, placed.Id),
                (false, started.Id), (false, started.Id),
                (false, placed.Id), (false, placed.Id), (false, placed.Id)
            ],
            order);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T25_25_APlatformWithABacklog_LeavesTheCallbackAddressesTheirTurnInEachRound()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        // The Platform answers in 3 seconds: under the slow threshold, so it is never struck.
        var hooks = new EventDeliveryPassTestHooks(
            ExtraSendTime: d => d.CallbackId is null ? TimeSpan.FromSeconds(3) : TimeSpan.Zero);
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender, hooks: hooks);

        // Four events: eight messages for the Platform, four for the owner's address.
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var placed = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var countered = await CreatedIdAsync(CounterAsync(buyer.Client, placed, 450m));
        await CreatedIdAsync(CounterAsync(owner.Client, countered, 480m));

        var result = await PassAsync(host);

        // The Platform's place ends once it has spent twice the others' time since its last place,
        // and at least 4 seconds: two of its 3-second sends; then the owner's address has its turn.
        Assert.False(result.LeaseLost);
        var owners = UrlFor("owner");
        Assert.Equal(
            [PlatformUrl, PlatformUrl, owners, PlatformUrl, PlatformUrl, owners, PlatformUrl, PlatformUrl, owners, PlatformUrl, PlatformUrl, owners],
            sender.Urls);
        Assert.All(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(ownerAddress)), d => Assert.NotNull(d.DeliveredAt));
        var platform = (await DestinationAsync(_factory, EventDelivery.PlatformDestination))!;
        Assert.Equal(0, platform.Failures);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    // ---- (4) One Warning line for each delivery given up ----

    [Fact]
    public async Task T25_25_AGivenUpDelivery_WritesOneWarningLine_WithItsKindAndEvent_AndNoAddress()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner-private-path");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var logs = new CollectingLoggerProvider();
        await using var host = HostWithSender(env, RealSender(env), logs);
        env.Receiver.Answer = _ => Down;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));
        var now = DateTimeOffset.UtcNow;
        await PassAsync(host, now);
        var deliveries = await DeliveriesOfEventAsync(_factory, started.Id);
        Assert.Equal(3, deliveries.Count);
        logs.Clear();

        var result = await PassAsync(host, now + EventDelivery.TryFor + TimeSpan.FromMinutes(1));

        Assert.Equal(3, result.GaveUp);
        var lines = WarningsOf(logs);
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.Contains("|" + EventDeliveryPass.GivenUpMessageStart, l, StringComparison.Ordinal));
        foreach (var delivery in deliveries)
        {
            var line = Assert.Single(lines, l => l.Contains(delivery.Id.ToString(), StringComparison.Ordinal));
            var kind = delivery.CallbackId is null ? "platform" : "callback";
            Assert.Contains("|" + EventDeliveryPass.GivenUpMessageStart + kind + ",", line, StringComparison.Ordinal);
            Assert.Contains(started.Id.ToString(), line, StringComparison.Ordinal);
            AssertNoAddress(line);
        }

        Assert.Equal(2, lines.Count(l => l.Contains("|" + EventDeliveryPass.GivenUpMessageStart + "platform,", StringComparison.Ordinal)));
        Assert.All(await DeliveriesOfEventAsync(_factory, started.Id), d => Assert.NotNull(d.GaveUpAt));

        // Nothing more to give up: no further line.
        logs.Clear();
        Assert.Equal(0, (await PassAsync(host, now + EventDelivery.TryFor + TimeSpan.FromMinutes(2))).GaveUp);
        Assert.Empty(WarningsOf(logs));
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    // ---- Review: a delivery to the Platform dropped because the address is off ----

    [Fact]
    public async Task T25f_ACopyWithThePlatformOff_DropsThePlatformsWaitingDeliveries_WithOneWarningLineEach()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var owner = await RegisterAsync(env.Host, "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        env.Receiver.Answer = _ => Down;
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var started = Assert.Single(await EventsOfNegotiationAsync(_factory, negotiation));
        var now = DateTimeOffset.UtcNow;
        Assert.True((await PassAsync(env.Host, now)).Held);
        await ReadAsync(_factory, FreeLeaseAsync);

        // The address removed, or the release rolled back: no copy with it set seen for more than
        // 10 minutes, and the Platform's pause over.
        var logs = new CollectingLoggerProvider();
        await using var offBase = TestReceiver.HostWith(_factory, env.Resolver, env.Receiver, platformUrl: null);
        await using var off = offBase.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        await ReadAsync(_factory, db => SetPlatformSeenAsync(db, DateTimeOffset.UtcNow - EventDeliveryLease.PlatformCopySeenWithin - TimeSpan.FromMinutes(1)));

        var result = await PassAsync(off, now + EventDeliveryLease.PlatformCopySeenWithin + TimeSpan.FromMinutes(1));

        Assert.True(result.Held);
        Assert.Equal(2, result.Dropped);
        var lines = WarningsOf(logs);
        Assert.Equal(2, lines.Count);
        foreach (var delivery in await DeliveriesOfEventAsync(_factory, started.Id))
        {
            Assert.NotNull(delivery.DroppedAt);
            var line = Assert.Single(lines, l => l.Contains(delivery.Id.ToString(), StringComparison.Ordinal));
            Assert.Contains("|" + EventDeliveryPass.PlatformDroppedMessageStart, line, StringComparison.Ordinal);
            Assert.Contains(started.Id.ToString(), line, StringComparison.Ordinal);
            AssertNoAddress(line);
        }

        await ReadAsync(_factory, FreeLeaseAsync);
    }

    // ---- Helpers ----

    private Task<EventDeliveryLease> LeaseAsync()
        => ReadAsync(_factory, db => db.EventDeliveryLease.AsNoTracking().SingleAsync());

    private Task<EngineEvent> EventAsync(Guid id)
        => ReadAsync(_factory, db => db.EngineEvents.AsNoTracking().SingleAsync(e => e.Id == id));

    /// <summary>The delivery pass's Warning lines.</summary>
    private static List<string> WarningsOf(CollectingLoggerProvider logs)
        => logs.Lines
            .Where(l => l.StartsWith(typeof(EventDeliveryPass).FullName + "|Warning|", StringComparison.Ordinal))
            .ToList();

    private static void AssertNoAddress(string line)
    {
        Assert.DoesNotContain("https://", line, StringComparison.Ordinal);
        Assert.DoesNotContain(TestReceiver.Name, line, StringComparison.Ordinal);
        Assert.DoesNotContain("private-path", line, StringComparison.Ordinal);
        Assert.DoesNotContain("/events", line, StringComparison.Ordinal);
    }
}
