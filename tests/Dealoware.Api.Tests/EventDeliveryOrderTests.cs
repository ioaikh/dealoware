using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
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

        // T63f (T63 2.10): each side's platform default copy, its prices not set, adds a
        // parameters-needed after negotiation-started, to that side's owner alone.
        var messages = MessagesOf(env.Receiver);
        Assert.Equal(
            [EngineEvent.NegotiationStarted, EngineEvent.ParametersNeeded, EngineEvent.OfferPlaced, EngineEvent.OfferCountered],
            messages.Where(m => m.Request.Path == "/buyer").Select(m => m.Type));
        var toOwner = Assert.Single(messages, m => m.Request.Path == "/owner");
        Assert.Equal(EngineEvent.NegotiationStarted, toOwner.Type);

        var ownerDeliveries = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(ownerAddress));
        Assert.Equal([1, 0, 0, 0], ownerDeliveries.Select(d => d.AttemptCount));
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
        await NothingNotSetAsync([owner, .. buyers]);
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
    [InlineData("suspended-recipient")]
    public async Task T17_13_BeforeASend_AGoneAddressOrRecipient_DropsTheDelivery(string change)
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var buyer = await RegisterAsync(env.Host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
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
            case "suspended-recipient":
                // Review C3: suspended, the recipient is skipped as a deleted one is.
                await SuspendParticipantAsync(_factory, owner.Sub);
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
        await NothingNotSetAsync(owner, buyer);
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

    // ---- Review B1: a slow or backlogged destination does not hold back the others ----

    [Fact]
    public async Task T17_12_ASlowButSuccessfulDestination_IsStruckAndPaused_AndTheOthersStillGetEverythingInThePass()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, slowAddress) = await WithAddressAsync(env, "owner", "slow");
        var (buyer, fastAddress) = await WithAddressAsync(env, "buyer", "fast");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var sender = new ScriptedSender(RealSender(env))
        {
            Before = call => call.Url.EndsWith("/slow", StringComparison.Ordinal)
                ? Task.Delay(EventDelivery.SlowAnswer + TimeSpan.FromMilliseconds(500))
                : Task.CompletedTask
        };
        await using var host = HostWithSender(env, sender);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await CreatedIdAsync(CounterAsync(buyer.Client, offer, 450m));
        var now = DateTimeOffset.UtcNow;

        var result = await PassAsync(host, now);

        // The fast destination got all three in the one pass; the slow one answered once, in
        // time to count as delivered, but too slowly: its destination is paused on the steps.
        var fast = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(fastAddress));
        Assert.Equal(3, fast.Count);
        Assert.All(fast, d => Assert.NotNull(d.DeliveredAt));
        var slow = await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(slowAddress));
        Assert.Equal(3, slow.Count);
        Assert.NotNull(slow[0].DeliveredAt);
        Assert.All(slow.Skip(1), d => Assert.Equal(0, d.AttemptCount));
        Assert.Single(sender.Urls, u => u.EndsWith("/slow", StringComparison.Ordinal));
        Assert.Equal(4, result.Delivered);
        var paused = (await DestinationAsync(_factory, EventDelivery.CallbackDestination(slowAddress)))!;
        Assert.Equal(1, paused.Failures);
        Assert.NotNull(paused.NextTryAt);
        Assert.True(paused.NextTryAt > now);
        Assert.NotNull(paused.LastStrikeAt);

        // After its pause the rest go out; two fast answers do not yet clear the strike (re-check S1).
        sender.Before = null;
        await PassAsync(host, now + EventDelivery.RetryAfter(1) + TimeSpan.FromSeconds(30));
        Assert.All(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(slowAddress)), d => Assert.NotNull(d.DeliveredAt));
        var after = (await DestinationAsync(_factory, EventDelivery.CallbackDestination(slowAddress)))!;
        Assert.Equal(1, after.Failures);
        Assert.Equal(2, after.FastInARow);
    }

    // ---- Re-check S1: slow and fast answers by turns ----

    [Fact]
    public async Task T17_12_AReceiverThatAnswersSlowlyAndQuicklyByTurns_KeepsItsStrikes_AndOnlyThreeFastInARowClearThem()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, altAddress) = await WithAddressAsync(env, "owner", "alt");
        var listing = await CreateIdAsync(owner.Client, Body());
        var buyers = new List<ListingParty>();
        for (var i = 0; i < 8; i++)
            buyers.Add(await RegisterAsync(env.Host, $"buyer{i}"));
        await NothingNotSetAsync([owner, .. buyers]);
        await QuietAsync(env.Host);
        var destination = EventDelivery.CallbackDestination(altAddress);
        var slowly = new Queue<bool>([true, false, true, false, true]);
        var hooks = new Dealoware.Api.Events.EventDeliveryPassTestHooks(
            ExtraSendTime: d => d.Destination == destination && slowly.TryDequeue(out var slow) && slow
                ? EventDelivery.SlowAnswer + TimeSpan.FromSeconds(1)
                : TimeSpan.Zero);
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender, hooks: hooks);
        foreach (var buyer in buyers)
            await StartIdAsync(buyer.Client, listing);
        var now = DateTimeOffset.UtcNow;

        // Slow: struck once.
        await PassAsync(host, now);
        Assert.Equal(1, (await DestinationAsync(_factory, destination))!.Failures);

        // After the pause: fast, then slow. The fast answer did not clear the strike, so the
        // pause grows to the second step.
        var second = now + EventDelivery.RetryAfter(1) + TimeSpan.FromSeconds(30);
        await PassAsync(host, second);
        var twice = (await DestinationAsync(_factory, destination))!;
        Assert.Equal(2, twice.Failures);
        Assert.Equal(0, twice.FastInARow);
        Assert.True(twice.NextTryAt >= second + EventDelivery.RetryAfter(2));

        // And again: the third step.
        var third = second + EventDelivery.RetryAfter(2) + TimeSpan.FromSeconds(30);
        await PassAsync(host, third);
        var thrice = (await DestinationAsync(_factory, destination))!;
        Assert.Equal(3, thrice.Failures);
        Assert.True(thrice.NextTryAt >= third + EventDelivery.RetryAfter(3));
        Assert.Equal(5, sender.Urls.Count);

        // Three fast answers in a row clear it.
        await PassAsync(host, third + EventDelivery.RetryAfter(3) + TimeSpan.FromSeconds(30));
        var cleared = (await DestinationAsync(_factory, destination))!;
        Assert.Equal(0, cleared.Failures);
        Assert.Null(cleared.NextTryAt);
        Assert.Equal(8, sender.Urls.Count);
        Assert.All(await DeliveriesToAsync(_factory, destination), d => Assert.NotNull(d.DeliveredAt));
    }

    [Fact]
    public async Task T17_12_DestinationsStruckInTheLastHour_GoAfterTheOthers_AndGetAtMost20SecondsAPass()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body());
        var (clean, cleanAddress) = await WithAddressAsync(env, "clean", "clean");
        var struck = new List<(ListingParty Party, Guid Address)>();
        for (var i = 0; i < 3; i++)
            struck.Add(await WithAddressAsync(env, $"struck{i}", $"struck{i}"));
        await NothingNotSetAsync([owner, clean, .. struck.Select(s => s.Party)]);
        await QuietAsync(env.Host);
        var now = DateTimeOffset.UtcNow;
        var struckDestinations = struck.Select(s => EventDelivery.CallbackDestination(s.Address)).ToList();
        var cleanDestination = EventDelivery.CallbackDestination(cleanAddress);

        // Struck half an hour ago, and tried longer ago than the clean one, which a plain
        // last-tried order would send first.
        await ReadAsync(_factory, async db =>
        {
            foreach (var destination in struckDestinations)
                db.DeliveryDestinations.Add(DeliveryDestination.Failed(destination, now.AddMinutes(-30)));
            db.DeliveryDestinations.Add(DeliveryDestination.New(cleanDestination));
            await db.SaveChangesAsync();
            return await db.DeliveryDestinations.Where(x => x.Destination == cleanDestination)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastTriedAt, now.AddMinutes(-1)));
        });
        var hooks = new Dealoware.Api.Events.EventDeliveryPassTestHooks(
            ExtraSendTime: d => struckDestinations.Contains(d.Destination) ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender, hooks: hooks);
        await StartIdAsync(clean.Client, listing);
        foreach (var (party, _) in struck)
            await StartIdAsync(party.Client, listing);

        await PassAsync(host, now);

        Assert.Equal(UrlFor("clean"), sender.Urls[0]);
        Assert.Equal(3, sender.Urls.Count);
        var untried = 0;
        foreach (var destination in struckDestinations)
        {
            var delivery = Assert.Single(await DeliveriesToAsync(_factory, destination));
            if (delivery.AttemptCount == 0)
                untried++;
        }

        Assert.Equal(1, untried);
    }

    [Fact]
    public async Task T17_12_ABackloggedDestination_SendsOneARound_SoAnotherDestinationGoesInTheFirstRound()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, busyAddress) = await WithAddressAsync(env, "owner", "busy");
        var (other, otherAddress) = await WithAddressAsync(env, "other", "other");
        var listing = await CreateIdAsync(owner.Client, Body());
        var buyers = new List<ListingParty>();
        for (var i = 0; i < 6; i++)
            buyers.Add(await RegisterAsync(env.Host, $"buyer{i}"));
        await NothingNotSetAsync([owner, other, .. buyers]);
        await QuietAsync(env.Host);
        var sender = new ScriptedSender(RealSender(env));
        await using var host = HostWithSender(env, sender);

        // Six order groups at the owner's address, all numbered before the other's one event.
        foreach (var buyer in buyers)
            await StartIdAsync(buyer.Client, listing);
        await StartIdAsync(other.Client, listing);

        await PassAsync(host);

        var otherUrl = UrlFor("other");
        Assert.Contains(otherUrl, sender.Urls.Take(2));
        // Seven at the owner's address: the six, and the other's start, which the owner gets too.
        Assert.Equal(7, sender.Urls.Count(u => u == UrlFor("busy")));
        Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(otherAddress)), d => d.DeliveredAt != null);
        Assert.All(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(busyAddress)), d => Assert.NotNull(d.DeliveredAt));
    }

    // ---- Review B4: a fault in a send is a failed try ----

    [Fact]
    public async Task T17_14_AFaultInTheSend_IsRecordedAsAFailedTry_AndThePassGoesOn()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, faultyAddress) = await WithAddressAsync(env, "owner", "faulty");
        var (buyer, goodAddress) = await WithAddressAsync(env, "buyer", "good");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var sender = new ScriptedSender(RealSender(env))
        {
            Before = call => call.Url.EndsWith("/faulty", StringComparison.Ordinal)
                ? throw new InvalidOperationException("a fault in the call")
                : Task.CompletedTask
        };
        await using var host = HostWithSender(env, sender);
        await StartIdAsync(buyer.Client, listing);
        var now = DateTimeOffset.UtcNow;

        var result = await PassAsync(host, now);

        Assert.False(result.LeaseLost);
        Assert.Equal(1, result.Delivered);
        Assert.NotNull(Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(goodAddress))).DeliveredAt);
        var faulty = Assert.Single(await DeliveriesToAsync(_factory, EventDelivery.CallbackDestination(faultyAddress)));
        Assert.Null(faulty.DeliveredAt);
        Assert.Equal(1, faulty.AttemptCount);
        Assert.Equal(DeliveryAttempt.Failed, Assert.Single(await AttemptsOfAsync(_factory, faulty.Id)).Outcome);
        Assert.Equal(1, (await DestinationAsync(_factory, EventDelivery.CallbackDestination(faultyAddress)))!.Failures);
    }

    // ---- Review D5: the pass's logs name the host, never the full address ----

    [Fact]
    public async Task T17_20_ThePassesLogs_NeverHoldTheFullAddress()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner-private-path");
        var (buyer, buyerAddress) = await WithAddressAsync(env, "buyer", "buyer-private-path");
        var listing = await CreateIdAsync(owner.Client, Body());
        await NothingNotSetAsync(owner, buyer);
        await QuietAsync(env.Host);
        var logs = new CollectingLoggerProvider();
        var sender = new ScriptedSender(RealSender(env))
        {
            Answer = call => call.Url.EndsWith("/buyer-private-path", StringComparison.Ordinal)
                ? new OutboundResult(OutboundOutcome.Failed, 500)
                : null
        };
        await using var host = HostWithSender(env, sender, logs);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var now = DateTimeOffset.UtcNow;
        await PassAsync(host, now);
        // A drop too: the buyer's address, whose deliveries failed, removed without the route.
        await ReadAsync(_factory, db => db.CallbackAddresses.Where(c => c.Id == buyerAddress)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CallbackAddress.Removed).SetProperty(c => c.RemovedAt, DateTimeOffset.UtcNow)));
        Assert.Equal(2, (await PassAsync(host, now.AddMinutes(5))).Dropped);

        var lines = logs.Lines.Where(l => l.StartsWith(typeof(Dealoware.Api.Events.EventDeliveryPass).FullName!, StringComparison.Ordinal)).ToList();
        Assert.Contains(lines, l => l.Contains(TestReceiver.Name, StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Failed", StringComparison.Ordinal));
        foreach (var line in lines)
        {
            Assert.DoesNotContain("private-path", line, StringComparison.Ordinal);
            Assert.DoesNotContain("https://", line, StringComparison.Ordinal);
            Assert.DoesNotContain("/events", line, StringComparison.Ordinal);
        }
    }
}
