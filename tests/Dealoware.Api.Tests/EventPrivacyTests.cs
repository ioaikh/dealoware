using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using static Dealoware.Api.Tests.DeliveryTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-08 (E7.3, task document 2.3, question 5): what a message holds. Run over a scenario that
/// writes every event type, both recipients of each, to the Platform and to callback addresses:
/// no message before the deal holds another party's sub, display name, email or callback
/// address, nor any text a user wrote; no message holds an email but the deal's; each type holds
/// only its fields; <c>by</c> is right per recipient, <c>engine</c> for a sub that is not a party.
/// </summary>
[Collection("WebAppTests")]
public class EventPrivacyTests
{
    private static readonly string[] Base = ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by"];

    private static readonly Dictionary<string, string[]> Fields = new()
    {
        [EngineEvent.NegotiationStarted] = ["negotiationId"],
        [EngineEvent.OfferPlaced] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferCountered] = ["negotiationId", "offerId", "replacesOfferId", "amount", "currency"],
        [EngineEvent.OfferAccepted] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferDeclined] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferWithdrawn] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferCancelled] = ["negotiationId", "offerId", "reason", "amount", "currency"],
        [EngineEvent.NegotiationClosed] = ["negotiationId", "reason"],
        [EngineEvent.NegotiationExpired] = ["negotiationId"],
        [EngineEvent.NegotiationExpiring] = ["negotiationId", "endsAt"],
        [EngineEvent.NegotiationPaused] = ["negotiationId"],
        [EngineEvent.NegotiationResumed] = ["negotiationId"],
        [EngineEvent.ListingReserved] = ["listingId"],
        [EngineEvent.ListingCompleted] = ["listingId"],
        [EngineEvent.ListingReopened] = ["listingId"],
        [EngineEvent.ListingRemoved] = ["listingId"],
        [EngineEvent.Deal] = ["negotiationId", "offerId", "deal", "dealSignature", "dealKeyId"],
        // T22e1 (task document 2.10): the stop of a side's assistant, by the round limit or the repeat.
        [EngineEvent.DoorwayStopped] = ["negotiationId", "reason"],
        // T22f (task document 2.10): a waiting accept, and the owner's answer to it.
        [EngineEvent.ApprovalNeeded] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.ApprovalAnswered] = ["negotiationId", "offerId", "reason"],
        // T63f (T63 2.10): a default copy made with a parameter not set: its reason, no value.
        [EngineEvent.ParametersNeeded] = ["negotiationId", "reason"],
        // T49 (T49 2.6): a side's feedback after a deal, with the giver's own two answers.
        [EngineEvent.DealFeedback] = ["negotiationId", "listingId", "wentThrough", "thumb"]
    };

    private readonly IsolatedWebApplicationFactory _factory;

    public EventPrivacyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void T17_08_EveryTypeOfTheDocument_HasItsFields()
    {
        Assert.Equal(EngineEvent.Types.Order(), Fields.Keys.Order());
    }

    [Theory]
    [InlineData(EngineEvent.OfferDeclined)]
    [InlineData(EngineEvent.OfferWithdrawn)]
    [InlineData(EngineEvent.OfferCancelled)]
    public void T17_08_AnOfferWithNoAmount_SendsNeitherAmountNorCurrency(string type)
    {
        var negotiation = Guid.NewGuid();
        var withNone = EngineEvent.Record(type, DateTimeOffset.UtcNow, EngineEvent.ActorEngine, negotiationId: negotiation, offerId: Guid.NewGuid());
        var withAmount = EngineEvent.Record(
            type, DateTimeOffset.UtcNow, EngineEvent.ActorEngine, negotiationId: negotiation, offerId: Guid.NewGuid(),
            amount: 12.5m, currency: "EUR");

        var none = JsonDocument.Parse(EventMessages.Build(Guid.NewGuid(), withNone, "sub-a", "sub-b", null)).RootElement;
        var some = JsonDocument.Parse(EventMessages.Build(Guid.NewGuid(), withAmount, "sub-a", "sub-b", null)).RootElement;

        Assert.False(none.TryGetProperty("amount", out _));
        Assert.False(none.TryGetProperty("currency", out _));
        Assert.Equal(12.5m, some.GetProperty("amount").GetDecimal());
        Assert.Equal("EUR", some.GetProperty("currency").GetString());
    }

    [Fact]
    public async Task T17_08_NoMessage_HoldsAnotherPartysIdentity_OrUserText_AndByIsRightPerRecipient()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var scenario = await EventScenario.RunAsync(env);
        await PassAsync(env.Host);

        var mine = scenario.Everyone.Select(p => p.Sub).ToHashSet(StringComparer.Ordinal);
        var events = await scenario.EventsAsync(env);
        var eventIds = events.Select(e => e.Id).ToHashSet();
        var messages = MessagesOf(env.Receiver).Where(m => eventIds.Contains(m.EventId)).ToList();
        Assert.Equal(EngineEvent.Types.Order(), messages.Select(m => m.Type).Distinct().Order());

        foreach (var message in messages)
        {
            var text = message.Request.Body;
            Assert.Contains(message.Recipient, mine);
            var names = message.Body.EnumerateObject().Select(p => p.Name).ToList();
            Assert.Equal(Base, names.Take(Base.Length));
            Assert.All(names.Skip(Base.Length), n => Assert.Contains(n, Fields[message.Type]));

            // Never: a callback address, a login email, a display name, text a user wrote.
            foreach (var party in scenario.Everyone)
            {
                Assert.DoesNotContain(party.CallbackPath, text, StringComparison.Ordinal);
                Assert.DoesNotContain(party.LoginEmail, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(party.DisplayName, text, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(TestReceiver.Name, text, StringComparison.Ordinal);

            // The deal carries the parties, their contact emails, the listing copy and the terms (2.8).
            if (message.Type == EngineEvent.Deal)
                continue;

            Assert.DoesNotContain("only the owner wrote this", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Net 30", text, StringComparison.Ordinal);

            // Before the deal: no other party's sub, and no email at all.
            foreach (var other in scenario.Everyone.Where(p => p.Sub != message.Recipient))
                Assert.DoesNotContain(other.Sub, text, StringComparison.Ordinal);
            Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        }

        AssertBy(scenario, events, messages);
        AssertTheDeal(scenario, messages);
    }

    private static void AssertBy(EventScenario s, List<EngineEvent> events, List<ReceivedMessage> messages)
    {
        string ByOf(EngineEvent e, ScenarioParty recipient)
        {
            var found = messages.Where(m => m.EventId == e.Id && m.Recipient == recipient.Sub).Select(m => m.By).Distinct().ToList();
            return Assert.Single(found);
        }

        var owner = s.Owner;
        var first = s.Buyers[0];
        var second = s.Buyers[1];
        var third = s.Buyers[2];

        // The owner's first offer: the owner moved.
        var placed = events.First(e => e.Type == EngineEvent.OfferPlaced);
        Assert.Equal(EventMessages.ByYou, ByOf(placed, owner));
        Assert.Equal(EventMessages.ByOtherParty, ByOf(placed, first));

        // The first buyer's accept pauses the second buyer's negotiation: for both of its
        // parties the first buyer is not a party, so the engine moved.
        var paused = events.Single(e => e.Type == EngineEvent.NegotiationPaused);
        Assert.Equal(s.Negotiations[1], paused.NegotiationId);
        Assert.Equal(EventMessages.ByEngine, ByOf(paused, owner));
        Assert.Equal(EventMessages.ByEngine, ByOf(paused, second));

        // The expiry of a lapsed negotiation: the engine.
        var expired = events.Single(e => e.Type == EngineEvent.NegotiationExpired);
        Assert.Equal(EventMessages.ByEngine, ByOf(expired, third));

        // The accept itself.
        var accepted = events.Single(e => e.Type == EngineEvent.OfferAccepted && e.NegotiationId == s.Negotiations[0]);
        Assert.Equal(EventMessages.ByYou, ByOf(accepted, first));
        Assert.Equal(EventMessages.ByOtherParty, ByOf(accepted, owner));

        // The resume, by the owner's reopen.
        var resumed = events.Single(e => e.Type == EngineEvent.NegotiationResumed);
        Assert.Equal(EventMessages.ByOtherParty, ByOf(resumed, second));
        Assert.Equal(EventMessages.ByYou, ByOf(resumed, owner));

        // A listing event goes to the owner only: by the owner's own moves, or, for the
        // reservation, by the buyer's accept, which for a listing event is the engine.
        foreach (var listingEvent in events.Where(e => e.IsListingEvent))
        {
            Assert.All(messages.Where(m => m.EventId == listingEvent.Id), m => Assert.Equal(owner.Sub, m.Recipient));
            Assert.Equal(
                listingEvent.Type == EngineEvent.ListingReserved ? EventMessages.ByEngine : EventMessages.ByYou,
                ByOf(listingEvent, owner));
        }

        // T22e1: the doorway's repeat stop, told to both parties, by the engine, with its reason.
        var stopped = events.Single(e => e.Type == EngineEvent.DoorwayStopped);
        Assert.Equal(s.Negotiations[5], stopped.NegotiationId);
        Assert.Equal(EventMessages.ByEngine, ByOf(stopped, owner));
        Assert.Equal(EventMessages.ByEngine, ByOf(stopped, third));
        Assert.All(messages.Where(m => m.EventId == stopped.Id), m => Assert.Equal(EngineEvent.ReasonRepeat, m.Body.GetProperty("reason").GetString()));

        // T63f (T63 2.10, 4.3): parameters-needed, one for each side of each start that gave the
        // side a platform default copy (its prices not set), to that side's owner alone, by
        // "you", with its reason: never to the other party of the negotiation.
        var needed = events.Where(e => e.Type == EngineEvent.ParametersNeeded).ToList();
        foreach (var negotiation in s.Negotiations)
        {
            var ofThis = needed.Where(e => e.NegotiationId == negotiation).ToList();
            Assert.Equal(2, ofThis.Count);
            Assert.Contains(ofThis, e => e.ActorSub == owner.Sub);
        }

        foreach (var e in needed)
        {
            var told = messages.Where(m => m.EventId == e.Id).ToList();
            Assert.Equal(2, told.Count);
            Assert.Equal(1, told.Count(m => m.ToPlatform));
            Assert.All(told, m =>
            {
                Assert.Equal(e.ActorSub, m.Recipient);
                Assert.Equal(EventMessages.ByYou, m.By);
                Assert.Equal(EngineEvent.ReasonPlatformDefault, m.Body.GetProperty("reason").GetString());
            });
        }

        // T49-27 (T49 2.6): deal-feedback, one for each side of the deal on the second listing, both
        // expanded in one pass: to its giver alone (its callback and the Platform for it), by
        // "you", with that giver's own answers and nothing of the other's.
        var given = events.Where(e => e.Type == EngineEvent.DealFeedback).ToList();
        Assert.Equal(new[] { owner.Sub, s.Buyers[3].Sub }.Order(StringComparer.Ordinal), given.Select(e => e.ActorSub!).Order(StringComparer.Ordinal));
        foreach (var e in given)
        {
            var (giver, other) = e.ActorSub == owner.Sub ? (owner, s.Buyers[3]) : (s.Buyers[3], owner);
            var told = messages.Where(m => m.EventId == e.Id).ToList();
            Assert.Equal(2, told.Count);
            Assert.Single(told, m => m.ToPlatform);
            Assert.Single(told, m => !m.ToPlatform && m.Request.Path == giver.CallbackPath);
            Assert.All(told, m =>
            {
                Assert.Equal(giver.Sub, m.Recipient);
                Assert.Equal(EventMessages.ByYou, m.By);
                Assert.Equal([.. Base, .. Fields[EngineEvent.DealFeedback]], m.Body.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.Equal(s.Negotiations[4], m.Body.GetProperty("negotiationId").GetGuid());
                Assert.Equal(s.Second, m.Body.GetProperty("listingId").GetGuid());
                Assert.Equal(giver == owner, m.Body.GetProperty("wentThrough").GetBoolean());
                Assert.Equal(giver == owner ? "up" : "down", m.Body.GetProperty("thumb").GetString());
                Assert.DoesNotContain(other.Sub, m.Request.Body, StringComparison.Ordinal);
            });
        }

        // The warning, with its end time.
        var expiring = events.Single(e => e.Type == EngineEvent.NegotiationExpiring);
        var warned = messages.First(m => m.EventId == expiring.Id);
        Assert.Equal(EventMessages.ByEngine, warned.By);
        Assert.True(warned.Body.TryGetProperty("endsAt", out _));

        // An offer's amount and currency.
        var placedMessage = messages.First(m => m.EventId == placed.Id);
        Assert.Equal(500m, placedMessage.Body.GetProperty("amount").GetDecimal());
        Assert.Equal("USD", placedMessage.Body.GetProperty("currency").GetString());

        // Review A2 (question 5): every offer message carries them, the declined, withdrawn and
        // cancelled included; every offer of the scenario has an amount.
        string[] offerTypes =
        [
            EngineEvent.OfferPlaced, EngineEvent.OfferCountered, EngineEvent.OfferAccepted,
            EngineEvent.OfferDeclined, EngineEvent.OfferWithdrawn, EngineEvent.OfferCancelled
        ];
        var offerMessages = messages.Where(m => offerTypes.Contains(m.Type)).ToList();
        Assert.Equal(offerTypes.Order(), offerMessages.Select(m => m.Type).Distinct().Order());
        Assert.All(offerMessages, m =>
        {
            Assert.True(m.Body.GetProperty("amount").GetDecimal() > 0, m.Type);
            Assert.Equal("USD", m.Body.GetProperty("currency").GetString());
        });
        var declined = messages.First(m => m.Type == EngineEvent.OfferDeclined);
        Assert.Equal(450m, declined.Body.GetProperty("amount").GetDecimal());
    }

    private static void AssertTheDeal(EventScenario s, List<ReceivedMessage> messages)
    {
        var deals = messages.Where(m => m.Type == EngineEvent.Deal && m.Negotiation == s.Negotiations[0]).ToList();
        Assert.Equal(
            new[] { s.Owner.Sub, s.Buyers[0].Sub }.Order(),
            deals.Select(m => m.Recipient).Distinct().Order());
        foreach (var message in deals)
        {
            var deal = JsonDocument.Parse(message.Body.GetProperty("deal").GetString()!).RootElement;
            Assert.Equal(DealRecord.Kind, deal.GetProperty("kind").GetString());
            Assert.Equal(s.Buyers[0].ContactEmail, deal.GetProperty("partyA").GetProperty("contactEmail").GetString());
            Assert.Equal(s.Owner.ContactEmail, deal.GetProperty("partyB").GetProperty("contactEmail").GetString());
        }
    }
}
