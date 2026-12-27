using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-24 (T22e2; T22 task document 2.10): the doorway-stopped events of the daily and the safety
/// limits go to their actor's owner alone; the daily one names its negotiation and its side's
/// owner, and when its actor is not a party it goes to no one, the fault logged with the event's
/// ID (failing closed); the safety one names only its participant, its order group <c>p:</c>
/// and the participant's ID, and its message carries neither a negotiation nor a listing;
/// <see cref="EngineEvent.Record"/> takes that event and still refuses every other one naming
/// neither a negotiation nor a listing, but T24's participant-suspended and T47's knowledge-waiting
/// (<see cref="KnowledgeEventTests"/>), each in its own form alone; the round-limit stop still goes to both parties; and no
/// example or rule of the contract folder changes (section 6, rule 5). Runs on SQLite, and in
/// CI's PostgreSQL job too (.github/workflows/ci.yml).
/// </summary>
[Collection("WebAppTests")]
public class DoorwayEventTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DoorwayEventTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- Record's guard (no database) ----

    [Theory]
    [InlineData(EngineEvent.DoorwayStopped, EngineEvent.ReasonDailyLimit)]
    [InlineData(EngineEvent.DoorwayStopped, "round-limit")]
    [InlineData(EngineEvent.DoorwayStopped, "repeat")]
    [InlineData(EngineEvent.DoorwayStopped, null)]
    [InlineData(EngineEvent.OfferPlaced, EngineEvent.ReasonSafetyLimit)]
    [InlineData(EngineEvent.NegotiationStarted, null)]
    [InlineData(EngineEvent.ParametersNeeded, EngineEvent.ReasonPlatformDefault)]
    [InlineData(EngineEvent.DealFeedback, null)]
    [InlineData(EngineEvent.ParticipantSuspended, null)]
    [InlineData(EngineEvent.KnowledgeWaiting, EngineEvent.ReasonSafetyLimit)]
    [InlineData(EngineEvent.KnowledgeWaiting, "")]
    public void T22_24_Record_RefusesEveryOtherEventNamingNeitherANegotiationNorAListing(string type, string? reason)
    {
        var participant = Guid.NewGuid();

        var withParticipant = Assert.Throws<ArgumentException>(() =>
            EngineEvent.Record(type, DateTimeOffset.UtcNow, "sub-a", reason: reason, participantId: participant));
        var without = Assert.Throws<ArgumentException>(() =>
            EngineEvent.Record(type, DateTimeOffset.UtcNow, "sub-a", reason: reason));

        Assert.StartsWith(EngineEvent.NamesNoTargetText, withParticipant.Message, StringComparison.Ordinal);
        Assert.StartsWith(EngineEvent.NamesNoTargetText, without.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T22_24_Record_RefusesTheSafetyStop_WithNoParticipant_AnEmptyOne_OrAnActorNotAParticipant()
    {
        var participant = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-a", reason: EngineEvent.ReasonSafetyLimit));
        Assert.Throws<ArgumentException>(() => EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-a", reason: EngineEvent.ReasonSafetyLimit, participantId: Guid.Empty));
        Assert.Throws<ArgumentException>(() => EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, EngineEvent.ActorEngine, reason: EngineEvent.ReasonSafetyLimit, participantId: participant));
        Assert.Throws<ArgumentException>(() => EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, EngineEvent.ActorOperator, reason: EngineEvent.ReasonSafetyLimit, participantId: participant));
    }

    [Fact]
    public void T22_24_Record_TakesAParticipantsIdForTheSafetyStopAlone_NeverBesideANegotiationOrAListing()
    {
        var participant = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-a",
            negotiationId: Guid.NewGuid(), reason: EngineEvent.ReasonDailyLimit, participantId: participant));
        Assert.Throws<ArgumentException>(() => EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-a",
            artifactId: Guid.NewGuid(), reason: EngineEvent.ReasonSafetyLimit, participantId: participant));
    }

    [Fact]
    public void T22_24_TheSafetyStop_IsInItsParticipantsOrderGroup_AndIsNeitherANegotiationsNorAListingsEvent()
    {
        var participant = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 24);

        var stop = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-a",
            reason: EngineEvent.ReasonSafetyLimit,
            dedupeKey: EngineEvent.SafetyLimitKey(participant, day),
            participantId: participant);

        Assert.Equal(EngineEvent.ParticipantGroupPrefix + participant.ToString("D"), stop.OrderGroup);
        Assert.True(stop.OrderGroup.Length <= EventDelivery.MaxOrderGroupLength);
        Assert.Equal(EngineEvent.ActorParticipant, stop.ActorKind);
        Assert.Equal("sub-a", stop.ActorSub);
        Assert.Null(stop.NegotiationId);
        Assert.Null(stop.ArtifactId);
        Assert.False(stop.IsListingEvent);
        Assert.True(stop.NamesOnlyItsParticipant);
        Assert.True(stop.IsToItsActorOnly);
        Assert.Equal($"safety-limit:{participant:N}:2026-12-24", stop.DedupeKey);
    }

    [Fact]
    public void T22_24_TheDailyStop_IsInItsNegotiationsOrderGroup_ToItsActorOnly_AndTheOtherStopsAreNot()
    {
        var negotiation = Guid.NewGuid();
        var day = new DateOnly(2026, 1, 5);

        var daily = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-b",
            negotiationId: negotiation, reason: EngineEvent.ReasonDailyLimit,
            dedupeKey: EngineEvent.DailyLimitKey(negotiation, "b", day));
        var round = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, "sub-b", negotiationId: negotiation, reason: "round-limit");
        var repeat = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, EngineEvent.ActorEngine, negotiationId: negotiation, reason: "repeat");

        Assert.Equal("n:" + negotiation.ToString("D"), daily.OrderGroup);
        Assert.Equal($"daily-limit:{negotiation:N}:b:2026-01-05", daily.DedupeKey);
        Assert.True(daily.IsToItsActorOnly);
        Assert.False(daily.NamesOnlyItsParticipant);
        Assert.False(round.IsToItsActorOnly);
        Assert.False(repeat.IsToItsActorOnly);
    }

    // ---- Delivery (one owner only, failing closed) ----

    [Fact]
    public async Task T22_24_TheDailyStop_GoesToItsSidesOwnerAlone_ByYou()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, buyerAddress) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await QuietAsync(env.Host);
        var stop = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, buyer.Sub,
            negotiationId: negotiation, reason: EngineEvent.ReasonDailyLimit,
            dedupeKey: EngineEvent.DailyLimitKey(negotiation, "b", DateOnly.FromDateTime(DateTime.UtcNow)));
        await StageAsync(stop);

        await PassAsync(env.Host);

        var deliveries = await DeliveriesOfEventAsync(_factory, stop.Id);
        Assert.All(deliveries, d => Assert.Equal(buyer.Sub, d.RecipientSub));
        Assert.Equal(
            [EventDelivery.CallbackDestination(buyerAddress), EventDelivery.PlatformDestination],
            deliveries.Select(d => d.Destination).Order(StringComparer.Ordinal));
        Assert.All(deliveries, d => Assert.Equal("n:" + negotiation.ToString("D"), d.OrderGroup));
        var messages = MessagesOf(env.Receiver).Where(m => m.EventId == stop.Id).ToList();
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m =>
        {
            Assert.Equal(EngineEvent.DoorwayStopped, m.Type);
            Assert.Equal("you", m.By);
            Assert.Equal(negotiation, m.Negotiation);
            Assert.Equal(EngineEvent.ReasonDailyLimit, m.Body.GetProperty("reason").GetString());
            Assert.DoesNotContain(owner.Sub, m.Body.GetRawText(), StringComparison.Ordinal);
        });
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T22_24_ADailyStopWhoseActorIsNotAParty_GoesToNoOne_AndTheFaultIsLoggedWithTheEventsId()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var logs = new CollectingLoggerProvider();
        await using var logged = env.Host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var (stranger, _) = await WithAddressAsync(env, "buyer", "stranger");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await QuietAsync(env.Host);
        var stop = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, stranger.Sub,
            negotiationId: negotiation, reason: EngineEvent.ReasonDailyLimit);
        await StageAsync(stop);

        await PassAsync(logged);

        Assert.Empty(await DeliveriesOfEventAsync(_factory, stop.Id));
        Assert.DoesNotContain(MessagesOf(env.Receiver), m => m.EventId == stop.Id);
        var warning = Assert.Single(WarningsOf(logs), l => l.Contains(EventDeliveryPass.NoOwnerMessageStart, StringComparison.Ordinal));
        Assert.Contains(stop.Id.ToString(), warning, StringComparison.Ordinal);
        Assert.DoesNotContain(stranger.Sub, warning, StringComparison.Ordinal);
        Assert.DoesNotContain(buyer.Sub, warning, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Sub, warning, StringComparison.Ordinal);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T22_24_TheSafetyStop_GoesToItsParticipantAlone_InItsOrderGroup_NamingNoNegotiationAndNoListing()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await StartIdAsync(buyer.Client, listing);
        await QuietAsync(env.Host);
        var participant = await DoorwayLimitSupport.ParticipantIdAsync(_factory, owner.Sub);
        var stop = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, owner.Sub,
            reason: EngineEvent.ReasonSafetyLimit,
            dedupeKey: EngineEvent.SafetyLimitKey(participant, DateOnly.FromDateTime(DateTime.UtcNow)),
            participantId: participant);
        await StageAsync(stop);

        await PassAsync(env.Host);

        var deliveries = await DeliveriesOfEventAsync(_factory, stop.Id);
        Assert.All(deliveries, d => Assert.Equal(owner.Sub, d.RecipientSub));
        Assert.Equal(
            [EventDelivery.CallbackDestination(ownerAddress), EventDelivery.PlatformDestination],
            deliveries.Select(d => d.Destination).Order(StringComparer.Ordinal));
        Assert.All(deliveries, d => Assert.Equal("p:" + participant.ToString("D"), d.OrderGroup));
        var messages = MessagesOf(env.Receiver).Where(m => m.EventId == stop.Id).ToList();
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m =>
        {
            Assert.Equal(EngineEvent.DoorwayStopped, m.Type);
            Assert.Equal("you", m.By);
            Assert.Null(m.Negotiation);
            Assert.False(m.Body.TryGetProperty("listingId", out _));
            Assert.Equal(EngineEvent.ReasonSafetyLimit, m.Body.GetProperty("reason").GetString());
            Assert.DoesNotContain(buyer.Sub, m.Body.GetRawText(), StringComparison.Ordinal);
        });
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    /// <summary>
    /// Review T22E2-SEC-2: no code records a stop told to its actor alone that names only a
    /// listing, but <see cref="EngineEvent.Record"/> would take one; the one-owner rule still holds
    /// for it: to the listing's owner only when the owner is its actor, otherwise to no one, logged.
    /// </summary>
    [Fact]
    public async Task T22_24_AStopToItsActorAlone_NamingOnlyAListing_GoesToTheOwnerOnlyWhenTheOwnerIsItsActor()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var logs = new CollectingLoggerProvider();
        await using var logged = env.Host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await QuietAsync(env.Host);
        var notTheOwners = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, buyer.Sub, artifactId: listing, reason: EngineEvent.ReasonDailyLimit);
        var theOwners = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, owner.Sub, artifactId: listing, reason: EngineEvent.ReasonDailyLimit);
        Assert.True(notTheOwners.IsToItsActorOnly);
        await StageAsync(notTheOwners);
        await StageAsync(theOwners);

        await PassAsync(logged);

        Assert.Empty(await DeliveriesOfEventAsync(_factory, notTheOwners.Id));
        Assert.DoesNotContain(MessagesOf(env.Receiver), m => m.EventId == notTheOwners.Id);
        var warning = Assert.Single(WarningsOf(logs), l => l.Contains(EventDeliveryPass.NoOwnerMessageStart, StringComparison.Ordinal));
        Assert.Contains(notTheOwners.Id.ToString(), warning, StringComparison.Ordinal);
        Assert.DoesNotContain(buyer.Sub, warning, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Sub, warning, StringComparison.Ordinal);
        var delivered = await DeliveriesOfEventAsync(_factory, theOwners.Id);
        Assert.NotEmpty(delivered);
        Assert.All(delivered, d => Assert.Equal(owner.Sub, d.RecipientSub));
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T22_24_TheRoundLimitStop_StillGoesToBothParties()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        await QuietAsync(env.Host);
        var stop = EngineEvent.Record(
            EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, buyer.Sub, negotiationId: negotiation, reason: "round-limit");
        await StageAsync(stop);

        await PassAsync(env.Host);

        var recipients = (await DeliveriesOfEventAsync(_factory, stop.Id)).Select(d => d.RecipientSub).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(new[] { owner.Sub, buyer.Sub }.Order(StringComparer.Ordinal), recipients);
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    // ---- The contract folder (section 6, rule 5) ----

    [Fact]
    public void T22_24_TheContractFolder_IsAsBuilt_OneExamplePerType_AndTheDoorwayStoppedExampleStillTheRepeatStop()
    {
        Assert.Equal(EngineEvent.Types.Count, PlatformContract.Names("messages").Count);
        var example = PlatformContract.Json(Path.Combine("messages", "18-doorway-stopped.json"));
        using var body = JsonDocument.Parse(example.GetProperty("body").GetString()!);
        Assert.Equal(EngineEvent.DoorwayStopped, body.RootElement.GetProperty("type").GetString());
        Assert.Equal("repeat", body.RootElement.GetProperty("reason").GetString());
        Assert.True(body.RootElement.TryGetProperty("negotiationId", out _));
    }

    private Task StageAsync(EngineEvent engineEvent) => ReadAsync(_factory, db =>
    {
        db.EngineEvents.Add(engineEvent);
        return db.SaveChangesAsync();
    });

    private static List<string> WarningsOf(CollectingLoggerProvider logs)
        => logs.Lines
            .Where(l => l.StartsWith(typeof(EventDeliveryPass).FullName + "|Warning|", StringComparison.Ordinal))
            .ToList();
}
