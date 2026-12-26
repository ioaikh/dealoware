using System.Text.Json;
using Dealoware.Domain.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-17 to T24-19 (E7.1, task document 3.6): <c>participant-suspended</c>, one for each suspension, to
/// the suspended person alone, at the Platform and at their proved callback address, signed, with no
/// reason's text; none for a reinstatement. It and the operator's removal of a listing are the only two
/// events a suspended recipient gets, at the making of the deliveries and again before each send;
/// everything else to them is dropped, not held, and the other party's go out. Runs on both databases;
/// in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionEventTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public SuspensionEventTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private static readonly ReceiverAnswer Down = new ReceiverAnswer.Status(503);

    /// <summary>An owner and a buyer, each with a proved address, the owner's listing, the buyer's negotiation and the owner's offer; nothing left to send.</summary>
    private sealed record Scene(ListingParty Owner, Guid OwnerAddress, ListingParty Buyer, Guid BuyerAddress, Guid Listing, Guid Negotiation, Guid Offer);

    private static async Task<Scene> SceneAsync(CallbackEnvironment env)
    {
        var (owner, ownerAddress) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, buyerAddress) = await WithAddressAsync(env, "buyer", "buyer");
        await NothingNotSetAsync(owner, buyer);
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await QuietAsync(env.Host);
        return new Scene(owner, ownerAddress, buyer, buyerAddress, listing, negotiation, offer);
    }

    /// <summary>The operator's removal of a listing as the reports queue will stage it: <c>listing-removed</c>, by the operator.</summary>
    private Task RemovedByTheOperatorAsync(Guid listing)
        => ReadAsync(_factory, db =>
        {
            db.EngineEvents.Add(EngineEvent.Record(EngineEvent.ListingRemoved, DateTimeOffset.UtcNow, EngineEvent.ActorOperator, artifactId: listing));
            return db.SaveChangesAsync();
        });

    private static List<ReceivedMessage> To(CallbackEnvironment env, string sub)
        => MessagesOf(env.Receiver).Where(m => m.Recipient == sub).ToList();

    // ---- T24-17: participant-suspended ----------------------------------------------------------

    [Fact]
    public async Task T24_17_EachSuspension_SendsOneMessage_ToThePersonAlone_AtThePlatformAndTheirAddress_Signed_WithNoReason()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var s = await SceneAsync(env);

        for (var round = 1; round <= 2; round++)
        {
            await SuspendAsync(env.Host, s.Owner.Sub);
            await EventEndToEndTests.PassUntilQuietAsync(env);

            Assert.Equal(round, (await EventsAsync(_factory, s.Owner.Sub)).Count);
            var messages = MessagesOf(env.Receiver);
            Assert.Equal(2 * round, messages.Count);
            var latest = messages.Skip(2 * (round - 1)).ToList();
            Assert.Single(latest, m => m.ToPlatform);
            Assert.Single(latest, m => m.Request.Path == "/owner");
            Assert.All(latest, m =>
            {
                Assert.Equal((EngineEvent.ParticipantSuspended, s.Owner.Sub, EngineEvent.ActorOperator), (m.Type, m.Recipient, m.By));
                // Its members: nothing of a negotiation, a listing or a reason.
                Assert.Equal(
                    ["by", "eventId", "formatVersion", "id", "kind", "recipient", "time", "type"],
                    m.Body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
                Assert.DoesNotContain(Reason, m.Request.Body, StringComparison.Ordinal);
                AssertSigned(env.Host, m);
            });
            Assert.Single(latest.Select(m => m.EventId).Distinct());

            // The reinstatement: no event, no message.
            var events = await ReadAsync(_factory, db => db.EngineEvents.CountAsync());
            await ReinstateAsync(env.Host, s.Owner.Sub);
            Assert.Equal(events, await ReadAsync(_factory, db => db.EngineEvents.CountAsync()));
            await EventEndToEndTests.PassUntilQuietAsync(env);
            Assert.Equal(2 * round, MessagesOf(env.Receiver).Count);
        }

        // In order of their own: the group of the participant, by ID.
        var id = (await RowAsync(_factory, s.Owner.Sub)).Id;
        Assert.All(await EventsAsync(_factory, s.Owner.Sub), e => Assert.Equal($"p:{id:D}", e.OrderGroup));
    }

    /// <summary>
    /// The operator removes a listing just before its owner's suspension, or just after it: the owner's
    /// address and the Platform get both messages, each made and sent while the owner is suspended. The
    /// owner's own removal just before their suspension is dropped as everything else.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T24_17_TheOperatorsRemovalOfAListing_JustBeforeOrAfterTheSuspension_ReachesItsOwner(bool removedFirst)
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var s = await SceneAsync(env);
        var own = await CreateIdAsync(s.Owner.Client, ListingTestHarness.Body("Removed by its owner"));
        await RemoveOkAsync(s.Owner.Client, own);
        if (removedFirst)
            await RemovedByTheOperatorAsync(s.Listing);
        await SuspendAsync(env.Host, s.Owner.Sub);
        if (!removedFirst)
            await RemovedByTheOperatorAsync(s.Listing);

        await EventEndToEndTests.PassUntilQuietAsync(env);

        var messages = To(env, s.Owner.Sub);
        foreach (var there in new[] { messages.Where(m => m.ToPlatform), messages.Where(m => m.Request.Path == "/owner") })
        {
            Assert.Equal(
                new[] { EngineEvent.ListingRemoved, EngineEvent.ParticipantSuspended }.Order(),
                there.Select(m => m.Type).Order());
            var removed = Assert.Single(there, m => m.Type == EngineEvent.ListingRemoved);
            Assert.Equal((EngineEvent.ActorOperator, s.Listing), (removed.By, removed.Body.GetProperty("listingId").GetGuid()));
        }

        Assert.Equal(4, messages.Count);
        Assert.Empty(To(env, s.Buyer.Sub));
        Assert.All(messages, m => AssertSigned(env.Host, m));
    }

    // ---- T24-18: everything else ----------------------------------------------------------------

    /// <summary>The first check, at the making of the deliveries: every move of the other party during the suspension.</summary>
    [Fact]
    public async Task T24_18_EventsMadeDuringTheSuspension_GoToTheOtherPartyOnly_AndAreNotHeldForAfterIt()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var s = await SceneAsync(env);
        await SuspendAsync(env.Host, s.Owner.Sub);
        var counter = await CreatedIdAsync(CounterAsync(s.Buyer.Client, s.Offer, 450m));
        await OkAsync(s.Buyer.Client.PostAsync($"/offers/{counter}/withdraw", null));
        await OkAsync(CloseAsync(s.Buyer.Client, s.Negotiation));

        await EventEndToEndTests.PassUntilQuietAsync(env);

        Assert.Equal([EngineEvent.ParticipantSuspended], To(env, s.Owner.Sub).Select(m => m.Type).Distinct());
        var events = await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.NegotiationId == s.Negotiation && e.Sequence > db.EngineEvents.Where(x => x.OfferId == s.Offer).Min(x => x.Sequence))
            .OrderBy(e => e.Sequence).Select(e => e.Type).ToListAsync());
        Assert.Equal([EngineEvent.OfferCountered, EngineEvent.OfferWithdrawn, EngineEvent.NegotiationClosed], events);
        foreach (var there in new[] { To(env, s.Buyer.Sub).Where(m => m.ToPlatform), To(env, s.Buyer.Sub).Where(m => m.Request.Path == "/buyer") })
            Assert.Equal(events, there.Select(m => m.Type));

        // Dropped, not held: the reinstatement sends none of them, and the next event arrives.
        var sent = MessagesOf(env.Receiver).Count;
        await ReinstateAsync(env.Host, s.Owner.Sub);
        await EventEndToEndTests.PassUntilQuietAsync(env);
        Assert.Equal(sent, MessagesOf(env.Receiver).Count);
        var again = await StartIdAsync(s.Buyer.Client, s.Listing);
        await EventEndToEndTests.PassUntilQuietAsync(env);
        Assert.Equal(2, To(env, s.Owner.Sub).Count(m => m.Type == EngineEvent.NegotiationStarted && m.Negotiation == again));
    }

    /// <summary>
    /// The second check, before each send: messages made before the suspension and not yet delivered. The
    /// person's are dropped, but the operator's removal of their listing; the other party's go out.
    /// </summary>
    [Fact]
    public async Task T24_18_MessagesWaitingAtTheSuspension_AreDropped_ButTheOperatorsRemoval_AndTheOtherPartysGoOut()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var s = await SceneAsync(env);
        env.Receiver.Answer = _ => Down;
        var counter = await CreatedIdAsync(CounterAsync(s.Buyer.Client, s.Offer, 450m));
        await RemovedByTheOperatorAsync(s.Listing);
        var now = DateTimeOffset.UtcNow;
        await PassAsync(env.Host, now);
        var countered = await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking().SingleAsync(e => e.OfferId == counter));
        var made = await DeliveriesOfEventAsync(_factory, countered.Id);
        Assert.Equal(4, made.Count);
        Assert.All(made, d => Assert.True(d.DeliveredAt is null && d.DroppedAt is null));
        var tried = MessagesOf(env.Receiver).Count;

        await SuspendAsync(env.Host, s.Owner.Sub);
        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        for (var i = 1; i <= 4; i++)
            await PassAsync(env.Host, now.AddMinutes(10 * i));

        var after = await DeliveriesOfEventAsync(_factory, countered.Id);
        Assert.All(after.Where(d => d.RecipientSub == s.Owner.Sub), d => Assert.True(d.DroppedAt is not null && d.DeliveredAt is null));
        Assert.All(after.Where(d => d.RecipientSub == s.Buyer.Sub), d => Assert.True(d.DeliveredAt is not null && d.DroppedAt is null));
        var got = MessagesOf(env.Receiver).Skip(tried).ToList();
        foreach (var there in new[] { got.Where(m => m.ToPlatform), got.Where(m => !m.ToPlatform) })
        {
            Assert.Equal(
                new[] { EngineEvent.ListingRemoved, EngineEvent.ParticipantSuspended }.Order(),
                there.Where(m => m.Recipient == s.Owner.Sub).Select(m => m.Type).Order());
            Assert.Equal([EngineEvent.OfferCountered], there.Where(m => m.Recipient == s.Buyer.Sub).Select(m => m.Type));
        }
    }

    /// <summary>A removed participant gets nothing, the message of their own suspension included, at both checks.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T24_18_ADeletedPerson_GetsNothing_NotTheirSuspensionEither(bool beforeTheDeliveriesAreMade)
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var s = await SceneAsync(env);
        await RemovedByTheOperatorAsync(s.Listing);
        await SuspendAsync(env.Host, s.Owner.Sub);
        var now = DateTimeOffset.UtcNow;
        if (!beforeTheDeliveriesAreMade)
        {
            env.Receiver.Answer = _ => Down;
            await PassAsync(env.Host, now);
        }

        await DeleteParticipantAsync(_factory, s.Owner.Sub);
        env.Receiver.Answer = _ => ReceiverAnswer.Ok;
        var tried = env.Receiver.Requests.Count;
        await PassAsync(env.Host, now.AddMinutes(10));

        Assert.Equal(tried, env.Receiver.Requests.Count);
        var suspended = Assert.Single(await EventsAsync(_factory, s.Owner.Sub));
        var deliveries = await DeliveriesOfEventAsync(_factory, suspended.Id);
        Assert.Equal(beforeTheDeliveriesAreMade ? 0 : 2, deliveries.Count);
        Assert.All(deliveries, d => Assert.True(d.DroppedAt is not null && d.DeliveredAt is null));
    }

    // ---- T24-19: the type -----------------------------------------------------------------------

    /// <summary>The type stands in the engine's list, in the contract's folder, and nowhere twice.</summary>
    [Fact]
    public void T24_19_TheType_IsInTheListsTiedToTheTypes()
    {
        Assert.Equal("participant-suspended", EngineEvent.ParticipantSuspended);
        Assert.Single(EngineEvent.Types, EngineEvent.ParticipantSuspended);
        Assert.Equal(EngineEvent.Types.Count, EngineEvent.Types.Distinct().Count());
        var example = Assert.Single(PlatformContractExamples.Messages, m => m.Type == EngineEvent.ParticipantSuspended);
        Assert.Equal("23-participant-suspended", example.Name);
        Assert.Equal(EngineEvent.Types.Order(), PlatformContractExamples.Messages.Select(m => m.Type).Distinct().Order());
    }

    [Fact]
    public void T24_19_OnlyTheseTwo_AreToldWhileSuspended()
    {
        var target = Guid.NewGuid();
        foreach (var type in EngineEvent.Types)
        {
            foreach (var actor in new[] { EngineEvent.ActorOperator, EngineEvent.ActorEngine, "participant:t24-actor" })
            {
                if (type == EngineEvent.ParticipantSuspended && actor != EngineEvent.ActorOperator)
                    continue;
                // T47: its actor is the owner alone.
                if (type == EngineEvent.KnowledgeWaiting && actor is EngineEvent.ActorOperator or EngineEvent.ActorEngine)
                    continue;
                var recorded = type == EngineEvent.ParticipantSuspended
                    ? EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, participantId: target, participantSub: "participant:t24-person")
                    : type == EngineEvent.KnowledgeWaiting
                    ? EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, participantId: target)
                    : type.StartsWith("listing-", StringComparison.Ordinal)
                        ? EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, artifactId: target)
                        : EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, negotiationId: target);
                Assert.Equal(
                    type == EngineEvent.ParticipantSuspended || (type == EngineEvent.ListingRemoved && actor == EngineEvent.ActorOperator),
                    recorded.IsToldWhileSuspended);
            }
        }
    }

    /// <summary>
    /// The guard of the record: with no negotiation and no listing, only the operator's, with the
    /// participant's ID and sub, and no reason; beside a negotiation or a listing never; and a sub is
    /// given for no other type.
    /// </summary>
    [Fact]
    public void T24_19_TheRecord_IsTakenFromTheOperatorAlone_WithTheParticipant_AndNothingElse()
    {
        var id = Guid.NewGuid();
        const string sub = "participant:t24-person";
        var now = DateTimeOffset.UtcNow;
        var taken = EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, participantId: id, participantSub: sub);
        Assert.Equal((EngineEvent.ActorOperator, null, sub, null, null, null, $"p:{id:D}"),
            (taken.ActorKind, taken.ActorSub, taken.ParticipantSub, taken.NegotiationId, taken.ArtifactId, taken.Reason, taken.OrderGroup));
        Assert.True(taken.NamesOnlyItsParticipant);

        foreach (var refused in new Func<EngineEvent>[]
                 {
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, participantId: id),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, participantId: id, participantSub: " "),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, participantId: Guid.Empty, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorEngine, participantId: id, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, sub, participantId: id, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, reason: EngineEvent.ReasonSafetyLimit, participantId: id, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, negotiationId: Guid.NewGuid()),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, negotiationId: Guid.NewGuid(), participantId: id, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator, artifactId: Guid.NewGuid(), participantId: id, participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.ListingRemoved, now, EngineEvent.ActorOperator, artifactId: Guid.NewGuid(), participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.OfferPlaced, now, sub, negotiationId: Guid.NewGuid(), participantSub: sub),
                     () => EngineEvent.Record(EngineEvent.DoorwayStopped, now, sub, reason: EngineEvent.ReasonSafetyLimit, participantId: id, participantSub: sub),
                 })
            Assert.StartsWith(EngineEvent.NamesNoTargetText, Assert.Throws<ArgumentException>(refused).Message, StringComparison.Ordinal);
    }
}
