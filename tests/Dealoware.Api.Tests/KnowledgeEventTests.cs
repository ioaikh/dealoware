using Dealoware.Api.Events;
using Dealoware.Api.Knowledge;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-20 (E9.4, E7.1, T47 task document 2.10): <c>knowledge-waiting</c>. Its one form, which
/// <see cref="EngineEvent.Record"/> takes and no other; once per owner and UTC day, however much
/// waits; to the owner alone, naming nothing; not for an addition made at once, a rewrite or a
/// decision; and on its own, once the suggestion has committed: a fault in staging it, or a race
/// lost, leaves the suggestion as it is and reaches nobody. The first of a day told twice at one
/// moment is <see cref="KnowledgeRacePostgresTests"/>'. The suggestions are stored as their domain
/// makes them; those of the assistant's tool are <see cref="DoorwayKnowledgeSuggestTests"/>'. Runs on
/// SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
[Collection("WebAppTests")]
public class KnowledgeEventTests
{
    private static readonly string[] EveryMessagesMembers = ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by"];

    private readonly IsolatedWebApplicationFactory _factory;

    public KnowledgeEventTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- The event's form (no database) ----

    [Fact]
    public void T47_20_TheEvent_NamesItsOwnerAlone_IsToThemOnly_AndHasOneKeyADay()
    {
        var owner = Guid.NewGuid();
        var key = EngineEvent.KnowledgeWaitingKey(owner, new DateOnly(2026, 1, 5));
        Assert.Equal($"knowledge-waiting:{owner:N}:2026-01-05", key);
        Assert.True(key.Length <= EngineEvent.MaxDedupeKeyLength);
        Assert.Contains("knowledge-waiting", EngineEvent.Types);

        var told = EngineEvent.Record(EngineEvent.KnowledgeWaiting, DateTimeOffset.UtcNow, "sub-a", dedupeKey: key, participantId: owner);

        Assert.Equal(("knowledge-waiting", $"p:{owner:D}", key), (told.Type, told.OrderGroup, told.DedupeKey));
        Assert.Equal((EngineEvent.ActorParticipant, "sub-a"), (told.ActorKind, told.ActorSub));
        Assert.True(told.IsToItsActorOnly);
        Assert.True(told.NamesOnlyItsParticipant);
        Assert.False(told.IsListingEvent);
        Assert.False(told.IsToldWhileSuspended);
        Assert.Equal(
            (null, null, null, null, null, null, null),
            (told.NegotiationId, told.ArtifactId, told.OfferId, told.Reason, told.ParticipantSub, told.Amount, told.DoorwayBotId));
    }

    [Fact]
    public void T47_20_Record_TakesTheEventInThatFormAlone()
    {
        var owner = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        foreach (var refused in new Func<EngineEvent>[]
                 {
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a"),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a", participantId: Guid.Empty),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, EngineEvent.ActorEngine, participantId: owner),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, EngineEvent.ActorOperator, participantId: owner),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a", participantId: owner, participantSub: "sub-a"),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a", participantId: owner, reason: "listing"),
                     // Beside a negotiation or a listing it would say what it is about.
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a", negotiationId: Guid.NewGuid()),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a", artifactId: Guid.NewGuid()),
                     () => EngineEvent.Record(EngineEvent.KnowledgeWaiting, now, "sub-a", negotiationId: Guid.NewGuid(), participantId: owner)
                 })
            Assert.StartsWith(EngineEvent.NamesNoTargetText, Assert.Throws<ArgumentException>(refused).Message, StringComparison.Ordinal);
    }

    // ---- Who is told, and when ----

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<(ListingParty Party, Guid Id)> OwnerAsync(string role = "owner")
    {
        var party = await RegisterAsync(_factory, role);
        return (party, await ParticipantIdAsync(_factory, party.Sub));
    }

    private static KnowledgeSuggestion Waits(Guid owner, string lines = "Prefers mornings.", string audience = Private, Guid? negotiation = null)
        => KnowledgeSuggestion.Waits(owner, KnowledgeSubjectKind.Participant, owner, audience, lines, Guid.NewGuid(), negotiation, DateTimeOffset.UtcNow);

    /// <summary>A suggestion stored and its owner told, as at <paramref name="now"/>.</summary>
    private async Task StoreAndTellAsync(KnowledgeSuggestion suggestion, DateTimeOffset now)
    {
        await StoreAsync(_factory, suggestion);
        await using var scope = _factory.Services.CreateAsyncScope();
        await ActivatorUtilities.CreateInstance<KnowledgeWaitingTeller>(scope.ServiceProvider, new FixedClock(now)).TellAsync(suggestion);
    }

    [Fact]
    public async Task T47_20_AnOwner_IsToldOncePerUtcDay_HoweverMuchWaits_EachOwnerTheirOwn()
    {
        var (owner, id) = await OwnerAsync();
        var (other, otherId) = await OwnerAsync("buyer");
        var listing = await CreateIdAsync(owner.Client);
        var late = new DateTimeOffset(2026, 12, 24, 23, 59, 59, TimeSpan.Zero);

        await StoreAndTellAsync(Waits(id), late.AddHours(-23));
        await StoreAndTellAsync(Waits(id, audience: Public), late.AddHours(-1));
        await StoreAndTellAsync(
            KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Listing, listing, Public, "The frame is 54 cm.", Guid.NewGuid(), null, late), late);
        await StoreAndTellAsync(Waits(otherId), late);
        // A second later it is another UTC day, whatever the clock's own zone.
        await StoreAndTellAsync(Waits(id), late.AddSeconds(1).ToOffset(TimeSpan.FromHours(-5)));
        await StoreAndTellAsync(Waits(id), late.AddHours(20));

        var told = await EventsNamingOnlyAsync(_factory, owner.Sub);
        Assert.Equal(
            [$"knowledge-waiting:{id:N}:2026-12-24", $"knowledge-waiting:{id:N}:2026-12-25"],
            told.Select(e => e.DedupeKey!).ToArray());
        Assert.Equal([late.AddHours(-23), late.AddSeconds(1)], told.Select(e => e.CreatedAt).ToArray());
        Assert.All(told, e => Assert.Equal((EngineEvent.KnowledgeWaiting, owner.Sub, $"p:{id:D}"), (e.Type, e.ActorSub, e.OrderGroup)));
        Assert.Equal($"knowledge-waiting:{otherId:N}:2026-12-24", Assert.Single(await EventsNamingOnlyAsync(_factory, other.Sub)).DedupeKey);
    }

    [Fact]
    public async Task T47_20_TheMessage_GoesToTheOwnerAlone_ByYou_AndSaysNothingElse()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var (owner, address) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var id = await ParticipantIdAsync(_factory, owner.Sub);
        await QuietAsync(env.Host);
        var suggestion = await StoreAsync(env.Host, Waits(id, "The other side is in a hurry.", negotiation: negotiation));
        await TellAsync(env.Host, suggestion);

        await PassAsync(env.Host);

        var told = Assert.Single(await EventsNamingOnlyAsync(_factory, owner.Sub));
        var deliveries = await DeliveriesOfEventAsync(_factory, told.Id);
        Assert.All(deliveries, d => Assert.Equal((owner.Sub, $"p:{id:D}"), (d.RecipientSub, d.OrderGroup)));
        Assert.Equal(
            [EventDelivery.CallbackDestination(address), EventDelivery.PlatformDestination],
            deliveries.Select(d => d.Destination).Order(StringComparer.Ordinal));
        var messages = MessagesOf(env.Receiver).Where(m => m.EventId == told.Id).ToList();
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m =>
        {
            Assert.Equal((EngineEvent.KnowledgeWaiting, EventMessages.ByYou, owner.Sub), (m.Type, m.By, m.Recipient));
            Assert.Equal(EveryMessagesMembers, m.Body.EnumerateObject().Select(p => p.Name).ToArray());
            foreach (var unsaid in new[] { negotiation, listing, suggestion.Id, suggestion.BotId })
                Assert.DoesNotContain(unsaid.ToString(), m.Request.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hurry", m.Request.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(buyer.Sub, m.Request.Body, StringComparison.Ordinal);
        });
        Assert.Empty(await EventsNamingOnlyAsync(_factory, buyer.Sub));
        await ReadAsync(_factory, FreeLeaseAsync);
    }

    [Fact]
    public async Task T47_20_NoEvent_ForAnAdditionMadeAtOnce_ARewrite_AnApprovalOrARejection()
    {
        var (owner, id) = await OwnerAsync();
        var added = KnowledgeSuggestion.AddedAtOnce(id, KnowledgeSubjectKind.Participant, id, "Prefers mornings.", Guid.NewGuid(), null, DateTimeOffset.UtcNow);
        await StoreAsync(_factory, added);
        await TellAsync(_factory, added);

        await WriteOkAsync(owner.Client, $"{OwnFiles}/private", "Mine.");
        var (yes, no) = (Waits(id), Waits(id));
        await StoreAsync(_factory, yes, no);
        await OkAsync(owner.Client.PostAsync($"{SuggestionOf(yes.Id)}/approve", null));
        await OkAsync(owner.Client.PostAsync($"{SuggestionOf(no.Id)}/reject", null));
        Assert.Empty(await EventsNamingOnlyAsync(_factory, owner.Sub));

        // The day's event is still there for the next that waits.
        await TellAsync(_factory, await StoreAsync(_factory, Waits(id)));
        Assert.Single(await EventsNamingOnlyAsync(_factory, owner.Sub));
    }

    // ---- On its own, after the suggestion ----

    [Fact]
    public async Task T47_20_AFaultInStaging_IsLoggedByItsType_AndLeavesTheSuggestion_TheNextOneTells()
    {
        var logs = new CollectingLoggerProvider();
        await using var faulty = _factory.WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(s => s.AddScoped<IEngineEventLog, FailingLog>());
            b.ConfigureLogging(l => l.AddProvider(logs));
        });
        var (owner, id) = await OwnerAsync();
        var suggestion = await StoreAsync(faulty, Waits(id));

        await TellAsync(faulty, suggestion);

        Assert.Empty(await EventsNamingOnlyAsync(_factory, owner.Sub));
        Assert.Equal("waiting", (await ReadJsonAsync(owner.Client, SuggestionOf(suggestion.Id))).GetProperty("status").GetString());
        var warning = Assert.Single(logs.Lines, l => l.StartsWith(typeof(KnowledgeWaitingTeller).FullName + "|", StringComparison.Ordinal));
        Assert.Contains("|Warning|", warning, StringComparison.Ordinal);
        Assert.Contains(nameof(TimeoutException), warning, StringComparison.Ordinal);
        Assert.DoesNotContain(FailingLog.Words, warning, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Sub, warning, StringComparison.Ordinal);

        await TellAsync(_factory, await StoreAsync(_factory, Waits(id)));
        Assert.Single(await EventsNamingOnlyAsync(_factory, owner.Sub));
    }

    // The key is not there when it is read, and is when the event is saved.
    [Fact]
    public async Task T47_20_ARaceLostOnTheDaysKey_IsNoFault()
    {
        var logs = new CollectingLoggerProvider();
        await using var racing = _factory.WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(s => s.AddScoped<IEngineEventLog, TwiceStagingLog>());
            b.ConfigureLogging(l => l.AddProvider(logs));
        });
        var (owner, id) = await OwnerAsync();
        var suggestion = await StoreAsync(racing, Waits(id));

        await TellAsync(racing, suggestion);

        Assert.DoesNotContain(logs.Lines, l => l.StartsWith(typeof(KnowledgeWaitingTeller).FullName + "|", StringComparison.Ordinal));
        Assert.Empty(await EventsNamingOnlyAsync(_factory, owner.Sub));
        Assert.Equal(KnowledgeSuggestion.Waiting, (await StoredSuggestionAsync(_factory, suggestion.Id)).Status);
    }

    [Fact]
    public async Task T47_20_TheOwner_IsNeverToldInsideTheSuggestionsTransaction()
    {
        var (owner, id) = await OwnerAsync();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await using var open = await db.Database.BeginTransactionAsync();
            var suggestion = Waits(id);
            db.KnowledgeSuggestions.Add(suggestion);
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<KnowledgeWaitingTeller>().TellAsync(suggestion));
        }

        Assert.Empty(await EventsNamingOnlyAsync(_factory, owner.Sub));
    }

    internal sealed class FailingLog : IEngineEventLog
    {
        public const string Words = "the words of the fault";

        public void Stage(EngineEvent engineEvent) => throw new TimeoutException(Words);
    }

    /// <summary>Stages every event with a twin of the same key, so its save meets the key's unique index.</summary>
    private sealed class TwiceStagingLog(DealowareDbContext db) : IEngineEventLog
    {
        public void Stage(EngineEvent engineEvent)
        {
            var id = Guid.ParseExact(engineEvent.OrderGroup[EngineEvent.ParticipantGroupPrefix.Length..], "D");
            db.EngineEvents.AddRange(engineEvent, EngineEvent.Record(
                engineEvent.Type, engineEvent.CreatedAt, engineEvent.ActorSub!, dedupeKey: engineEvent.DedupeKey, participantId: id));
        }
    }
}
