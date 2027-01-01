using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>T64's host: a doorway host with a PostgreSQL database of its own, so its passes send its own events alone.</summary>
public sealed class DoorwayMoveMarkHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_move_mark";
}

/// <summary>
/// T64-01 to T64-04 (E7.1, E7.2, E7.3, S6; T64 task document 2.2, 2.3, 2.5): the mark on a move
/// made at the assistant doorway. <see cref="EngineEvent.Record"/> takes it for a participant's
/// six moves and, since T30, for the accept that waits, and refuses it for everything else; each of the six moves, by an assistant key and
/// by a token made from it, stores the bot that made it, and the events that follow from a move
/// store none; every move by hand stores none (a participant key, a <c>full</c> bot's key, a
/// pass, the accept an approval makes); the mover's own copy of the message, to the Platform and
/// to the mover's callback address, names the bot as <c>botId</c>, right after <c>by</c>, and the
/// other side's copy is, byte for byte, the copy of the same move by hand. Runs on SQLite, and in
/// CI's PostgreSQL job too (.github/workflows/ci.yml), which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayMoveMarkTests : IClassFixture<DoorwayMoveMarkHost>
{
    private readonly DoorwayMoveMarkHost _host;

    public DoorwayMoveMarkTests(DoorwayMoveMarkHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>The six moves, named here and not read from <see cref="EngineEvent.IsMove"/>, the rule under test.</summary>
    private static readonly (string Type, string? Reason)[] Moves =
    [
        (EngineEvent.OfferPlaced, null),
        (EngineEvent.OfferCountered, null),
        (EngineEvent.OfferAccepted, null),
        (EngineEvent.OfferDeclined, null),
        (EngineEvent.OfferWithdrawn, null),
        (EngineEvent.NegotiationClosed, EngineEvent.ReasonParty)
    ];

    private static readonly string[] Base = ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by"];

    /// <summary>What each move's message held before T64, after <see cref="Base"/>, in order.</summary>
    private static readonly Dictionary<string, string[]> MembersBefore = new(StringComparer.Ordinal)
    {
        [EngineEvent.OfferPlaced] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferCountered] = ["negotiationId", "offerId", "replacesOfferId", "amount", "currency"],
        [EngineEvent.OfferAccepted] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferDeclined] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.OfferWithdrawn] = ["negotiationId", "offerId", "amount", "currency"],
        [EngineEvent.NegotiationClosed] = ["negotiationId", "reason"]
    };

    public static TheoryData<string, string?> TheMoves()
    {
        var data = new TheoryData<string, string?>();
        foreach (var (type, reason) in Moves)
            data.Add(type, reason);
        return data;
    }

    // ---- T64-01: what takes the mark (no database) --------------------------------------------

    [Theory]
    [MemberData(nameof(TheMoves))]
    public void T64_01_Record_KeepsTheMark_OnAParticipantsMove_AndIsNullWithNone(string type, string? reason)
    {
        var bot = Guid.NewGuid();

        Assert.Equal(bot, RecordOf(type, reason, "sub-a", bot).DoorwayBotId);
        Assert.Null(RecordOf(type, reason, "sub-a", null).DoorwayBotId);
        Assert.True(EngineEvent.IsMove(type, reason));
    }

    [Theory]
    [MemberData(nameof(TheMoves))]
    public void T64_01_Record_RefusesTheMark_ForTheEngine_TheOperator_AndAnEmptyId(string type, string? reason)
    {
        AssertTakesNoMark(type, reason, EngineEvent.ActorEngine, Guid.NewGuid());
        AssertTakesNoMark(type, reason, EngineEvent.ActorOperator, Guid.NewGuid());
        AssertTakesNoMark(type, reason, "sub-a", Guid.Empty);
    }

    [Fact]
    public void T64_01_Record_RefusesTheMark_OnEveryOtherType_AndOnACloseThatIsNotAPartys()
    {
        // T30: approval-needed takes it too (FullBotMarkTests), and T67: negotiation-started, below,
        // so they are not among the others.
        // T24's participant-suspended and T47's knowledge-waiting name no negotiation, so each is
        // recorded in its own form below.
        var others = EngineEvent.Types.Except(Moves.Select(m => m.Type)).Except([EngineEvent.ParticipantSuspended, EngineEvent.KnowledgeWaiting, EngineEvent.ApprovalNeeded, EngineEvent.NegotiationStarted]).ToList();
        Assert.Equal(EngineEvent.Types.Count - Moves.Length - 4, others.Count);
        foreach (var type in others)
        {
            foreach (var reason in new[] { null, EngineEvent.ReasonParty })
                AssertTakesNoMark(type, reason, "sub-a", Guid.NewGuid());
        }

        foreach (var reason in new[]
                 {
                     null, EngineEvent.ReasonListingRemoved, EngineEvent.ReasonOperator, EngineEvent.ReasonListingCompleted,
                     EngineEvent.ReasonPauseLimit, "Party"
                 })
            AssertTakesNoMark(EngineEvent.NegotiationClosed, reason, "sub-a", Guid.NewGuid());

        EngineEvent Suspended(Guid? bot) => EngineEvent.Record(
            EngineEvent.ParticipantSuspended, DateTimeOffset.UtcNow, EngineEvent.ActorOperator,
            participantId: Guid.NewGuid(), participantSub: "sub-a", doorwayBotId: bot);
        EngineEvent Waiting(Guid? bot) => EngineEvent.Record(
            EngineEvent.KnowledgeWaiting, DateTimeOffset.UtcNow, "sub-a", participantId: Guid.NewGuid(), doorwayBotId: bot);
        foreach (var record in new Func<Guid?, EngineEvent>[] { Suspended, Waiting })
        {
            var refused = Assert.Throws<ArgumentException>(() => record(Guid.NewGuid()));
            Assert.StartsWith(EngineEvent.TakesNoMarkText, refused.Message, StringComparison.Ordinal);
            Assert.Null(record(null).DoorwayBotId);
        }
    }

    // ---- T67-22: a start's mark (the engine's half) --------------------------------------------

    [Fact]
    public void T67_22_Record_KeepsTheMarkOfAStart_OfAParticipantAlone_AndAStartIsNoMove()
    {
        var bot = Guid.NewGuid();
        Assert.Equal(bot, RecordOf(EngineEvent.NegotiationStarted, null, "sub-a", bot).DoorwayBotId);
        Assert.Null(RecordOf(EngineEvent.NegotiationStarted, null, "sub-a", null).DoorwayBotId);
        Assert.False(EngineEvent.IsMove(EngineEvent.NegotiationStarted, null));
        AssertTakesNoMark(EngineEvent.NegotiationStarted, null, EngineEvent.ActorEngine, bot);
        AssertTakesNoMark(EngineEvent.NegotiationStarted, null, EngineEvent.ActorOperator, bot);
        AssertTakesNoMark(EngineEvent.NegotiationStarted, null, "sub-a", Guid.Empty);
    }

    /// <summary>
    /// The messages of a start by the buyer's assistant and of one by the buyer's own hand (a pass),
    /// delivered to the Platform: the first is marked on the buyer's copy alone; the seller's two
    /// copies are alike but for their IDs and times, and hold neither bot.
    /// </summary>
    [Fact]
    public async Task T67_22_AnAssistantsStart_IsMarkedOnItsOwnersCopyAlone_AndAPersonsStartHasNone()
    {
        await using var env = CallbackEnvironment.Start(_host, PlatformUrl);
        var seller = await PartyAsync(_host, "seller");
        var buyer = await PartyAsync(_host, "buyer");
        var pass = await PlatformTestSupport.IssuePassAsync(_host, buyer.Sub, PlatformTestSupport.NewSession());
        var (byAssistantOn, byHandOn) = (await ListingTestHarness.CreateIdAsync(seller.Client), await ListingTestHarness.CreateIdAsync(seller.Client));
        await QuietAsync(env.Host);

        var byAssistant = await DoorwayStartSupport.StartOkAsync(buyer.Assistant, byAssistantOn);
        Guid byHand;
        using (var response = await PlatformTestSupport.WithPassAsync(_host, pass, HttpMethod.Post, "/negotiations", DoorwayStartSupport.Start(byHandOn)))
            byHand = (await PlatformTestSupport.JsonOf(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PassUntilQuietAsync(env);

        var messages = MessagesOf(env.Receiver).Where(m => m.Type == EngineEvent.NegotiationStarted).ToList();
        async Task<string> CopyToAsync(Guid negotiation, string recipient)
        {
            var started = Assert.Single(await EventsAsync(_host, negotiation, EngineEvent.NegotiationStarted));
            var message = Assert.Single(messages, m => m.EventId == started.Id && m.Recipient == recipient);
            Assert.True(message.ToPlatform);
            AssertSigned(env.Host, message);
            Assert.Equal(EventMessages.Build(message.Id, started, recipient, recipient == seller.Sub ? buyer.Sub : seller.Sub, null), message.Request.Body);
            return message.Request.Body;
        }

        static string[] Members(string body) => JsonDocument.Parse(body).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        var owners = await CopyToAsync(byAssistant, buyer.Sub);
        Assert.Equal([.. Base, "botId", "negotiationId"], Members(owners));
        Assert.Contains($"\"by\":\"you\",\"botId\":\"{buyer.BotId:D}\"", owners, StringComparison.Ordinal);

        var own = await CopyToAsync(byHand, buyer.Sub);
        Assert.Equal([.. Base, "negotiationId"], Members(own));
        Assert.Contains("\"by\":\"you\"", own, StringComparison.Ordinal);

        foreach (var negotiation in new[] { byAssistant, byHand })
        {
            var sellers = await CopyToAsync(negotiation, seller.Sub);
            Assert.Equal([.. Base, "negotiationId"], Members(sellers));
            Assert.Contains("\"by\":\"other-party\"", sellers, StringComparison.Ordinal);
            Assert.DoesNotContain(buyer.BotId.ToString("D"), sellers, StringComparison.OrdinalIgnoreCase);
        }

        await ListingTestHarness.ReadAsync(_host, FreeLeaseAsync);
    }

    private static EngineEvent RecordOf(string type, string? reason, string actor, Guid? bot)
        => EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, negotiationId: Guid.NewGuid(), offerId: Guid.NewGuid(), reason: reason, doorwayBotId: bot);

    private static void AssertTakesNoMark(string type, string? reason, string actor, Guid bot)
    {
        var refused = Assert.Throws<ArgumentException>(() => RecordOf(type, reason, actor, bot));
        Assert.StartsWith(EngineEvent.TakesNoMarkText, refused.Message, StringComparison.Ordinal);
        // The same event with no mark is taken as before.
        Assert.Null(RecordOf(type, reason, actor, null).DoorwayBotId);
    }

    // ---- T64-02: each move at the doorway -----------------------------------------------------

    /// <summary>The party's client at the doorway: its assistant key, or a token made from it.</summary>
    private async Task<HttpClient> AtTheDoorwayAsync(DoorwayParty party, bool byToken)
        => byToken
            ? SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, party.AssistantKey))
            : PlatformTestSupport.KeyClient(_host, party.AssistantKey);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T64_02_EachOfTheSixMoves_AtTheDoorway_StoresItsBot_AndTheEventsThatFollowStoreNone(bool byToken)
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        try
        {
            var deal = await DealAsync(_host, FreeOriginal, FreeOriginal);
            var third = await PartyAsync(_host, "third");
            var pausedOne = await ListingTestHarness.StartIdAsync(third.Client, deal.Listing);
            await CopyAsync(third, pausedOne, FreeOriginal);
            using var owner = await AtTheDoorwayAsync(deal.Owner, byToken);
            using var buyer = await AtTheDoorwayAsync(deal.Buyer, byToken);
            using var other = await AtTheDoorwayAsync(third, byToken);

            // Place, counter, decline, place, withdraw.
            var first = OfferIdOf(await MoveOkAsync(buyer, "create_offer", Place(deal.Negotiation, 400m)));
            var countered = OfferIdOf(await MoveOkAsync(owner, "counter_offer", Counter(first, 600m)));
            await MoveOkAsync(buyer, "decline_offer", Offer(countered));
            var second = OfferIdOf(await MoveOkAsync(owner, "create_offer", Place(deal.Negotiation, 550m)));
            await MoveOkAsync(owner, "withdraw_offer", Offer(second));

            // The accept, which cancels the buyer's own open offer, reserves the listing, pauses
            // the third participant's negotiation (with an offer by hand open in it) and makes the deal.
            await OfferByHandAsync(deal.Owner, pausedOne, 500m);
            var taken = OfferIdOf(await MoveOkAsync(owner, "create_offer", Place(deal.Negotiation, 100m)));
            await MoveOkAsync(buyer, "create_offer", Place(deal.Negotiation, 50m));
            await MoveOkAsync(buyer, "accept_offer", Offer(taken));
            Assert.Equal(NegotiationStatus.Paused, await NegotiationStatusAsync(_host, pausedOne));

            // The close, which cancels that open offer; and a close with no open offer, whose
            // history has no row at all, so its event alone can say who made it.
            await MoveOkAsync(other, "close_negotiation", Target(pausedOne));
            var empty = await DealAsync(_host);
            using (var closer = await AtTheDoorwayAsync(empty.Buyer, byToken))
                await MoveOkAsync(closer, "close_negotiation", Target(empty.Negotiation));

            var events = await EventTestSupport.EventsOfListingAsync(_host, deal.Listing);
            Assert.Equal(
                [
                    (EngineEvent.OfferPlaced, deal.Buyer.Sub, deal.Buyer.BotId),
                    (EngineEvent.OfferCountered, deal.Owner.Sub, deal.Owner.BotId),
                    (EngineEvent.OfferDeclined, deal.Buyer.Sub, deal.Buyer.BotId),
                    (EngineEvent.OfferPlaced, deal.Owner.Sub, deal.Owner.BotId),
                    (EngineEvent.OfferWithdrawn, deal.Owner.Sub, deal.Owner.BotId),
                    (EngineEvent.OfferPlaced, deal.Owner.Sub, deal.Owner.BotId),
                    (EngineEvent.OfferPlaced, deal.Buyer.Sub, deal.Buyer.BotId),
                    (EngineEvent.OfferAccepted, deal.Buyer.Sub, deal.Buyer.BotId),
                    (EngineEvent.NegotiationClosed, third.Sub, third.BotId)
                ],
                events.Where(e => e.DoorwayBotId is not null).Select(e => (e.Type, e.ActorSub!, e.DoorwayBotId!.Value)).ToArray());

            // What followed from the accept and the close, and the owner's one offer by hand.
            var unmarked = events.Where(e => e.DoorwayBotId is null).ToList();
            Assert.Equal(2, unmarked.Count(e => e.Type == EngineEvent.OfferCancelled));
            Assert.Single(unmarked, e => e.Type == EngineEvent.NegotiationPaused);
            Assert.Single(unmarked, e => e.Type == EngineEvent.ListingReserved);
            Assert.Single(unmarked, e => e.Type == EngineEvent.Deal);
            Assert.Equal(pausedOne, Assert.Single(unmarked, e => e.Type == EngineEvent.OfferPlaced).NegotiationId);

            var closed = Assert.Single(await EventsAsync(_host, empty.Negotiation, EngineEvent.NegotiationClosed));
            Assert.Equal((EngineEvent.ReasonParty, empty.Buyer.Sub, (Guid?)empty.Buyer.BotId), (closed.Reason, closed.ActorSub, closed.DoorwayBotId));
            Assert.Equal(0, await ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.CountAsync(h => h.NegotiationId == empty.Negotiation)));
        }
        finally
        {
            await SetEveryAcceptWaitsAsync(_host, on: true);
        }
    }

    [Fact]
    public async Task T64_02_ARepeatByItsRequestKey_AddsNoEvent_SoNoSecondMark()
    {
        var deal = await DealAsync(_host);
        var key = $"t64-{TestIds.Letters(12)}";

        string first;
        using (var placed = await KeyedAsync(deal.Buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 90m)))
        {
            first = await placed.Content.ReadAsStringAsync();
            Assert.True(placed.StatusCode == HttpStatusCode.OK, $"{(int)placed.StatusCode} {first}");
        }

        using (var again = await KeyedAsync(deal.Buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 90m)))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(first, await again.Content.ReadAsStringAsync());
        }

        Assert.Equal(deal.Buyer.BotId, Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferPlaced)).DoorwayBotId);
    }

    // ---- T64-03: by hand ----------------------------------------------------------------------

    [Fact]
    public async Task T64_03_AMoveByHand_StoresNone_AParticipantKey_AFullBotsKey_APass_AndTheAcceptOfAnApproval()
    {
        // A full bot's key (the owner) and a participant key (the buyer): the five moves of a negotiation that is closed.
        var owner = await PartyAsync(_host, "owner");
        var person = await PlatformTestSupport.UnmarkedPartyAsync(_host);
        await PlatformTestSupport.MarkVerifiedAsync(_host, person.Sub);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var byKeys = await ListingTestHarness.StartIdAsync(person.Client, listing);
        var placed = await OfferByHandAsync(owner, byKeys, 100m);
        var countered = await ListingTestHarness.CreatedIdAsync(CounterByHandAsync(person.Client, placed, 90m));
        await ListingTestHarness.OkAsync(owner.Client.PostAsync($"/offers/{countered}/decline", null));
        var own = await ListingTestHarness.CreatedIdAsync(person.Client.PostAsJsonAsync($"/negotiations/{byKeys}/offers", new { amount = 80m, currency = "USD" }));
        await ListingTestHarness.OkAsync(person.Client.PostAsync($"/offers/{own}/withdraw", null));
        await ListingTestHarness.OkAsync(person.Client.PostAsync($"/negotiations/{byKeys}/close", null));

        // A pass (the website's user): a counter and an accept.
        var passed = await DealAsync(_host);
        var pass = await PlatformTestSupport.IssuePassAsync(_host, passed.Buyer.Sub, PlatformTestSupport.NewSession());
        var offered = await OfferByHandAsync(passed.Owner, passed.Negotiation, 100m);
        Guid passCounter;
        using (var response = await PlatformTestSupport.WithPassAsync(_host, pass, HttpMethod.Post, $"/offers/{offered}/counter", new { amount = 95m, currency = "USD" }))
            passCounter = (await PlatformTestSupport.JsonOf(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var better = await ListingTestHarness.CreatedIdAsync(CounterByHandAsync(passed.Owner.Client, passCounter, 97m));
        using (var response = await PlatformTestSupport.WithPassAsync(_host, pass, HttpMethod.Post, $"/offers/{better}/accept"))
            await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);

        // An assistant's accept that waits, then its owner's approval, which makes the accept by hand.
        var (approved, waitingOffer) = await OfferToBuyerAsync(_host);
        var assistants = await PlaceOkAsync(approved.Buyer, approved.Negotiation, 60m);
        var waiting = await WaitsOkAsync(approved.Buyer.Assistant, waitingOffer);
        using (var response = await ApproveAsync(approved.Buyer.Client, waiting))
            await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);

        var byHand = await EventTestSupport.EventsOfNegotiationAsync(_host, byKeys);
        Assert.Equal(
            [EngineEvent.OfferPlaced, EngineEvent.OfferCountered, EngineEvent.OfferDeclined, EngineEvent.OfferPlaced, EngineEvent.OfferWithdrawn, EngineEvent.NegotiationClosed],
            byHand.Where(e => EngineEvent.IsMove(e.Type, e.Reason)).Select(e => e.Type).ToArray());
        Assert.All(byHand, e => Assert.Null(e.DoorwayBotId));

        var byPass = await EventTestSupport.EventsOfNegotiationAsync(_host, passed.Negotiation);
        Assert.Contains(byPass, e => e.Type == EngineEvent.OfferCountered && e.ActorSub == passed.Buyer.Sub);
        Assert.Contains(byPass, e => e.Type == EngineEvent.OfferAccepted && e.ActorSub == passed.Buyer.Sub);
        Assert.All(byPass, e => Assert.Null(e.DoorwayBotId));

        // Of the third negotiation, only the assistant's own offer and, since T30, the wait it
        // asked for are marked: not the answer, nor the accept its owner's approval made.
        var byApproval = await EventTestSupport.EventsOfNegotiationAsync(_host, approved.Negotiation);
        Assert.Equal(
            [(EngineEvent.OfferPlaced, (Guid?)assistants, (Guid?)approved.Buyer.BotId), (EngineEvent.ApprovalNeeded, waitingOffer, approved.Buyer.BotId)],
            byApproval.Where(e => e.DoorwayBotId is not null).Select(e => (e.Type, e.OfferId, e.DoorwayBotId)).ToArray());
        Assert.Single(byApproval, e => e.Type == EngineEvent.ApprovalNeeded);
        Assert.Single(byApproval, e => e.Type == EngineEvent.ApprovalAnswered);
        Assert.Equal(approved.Buyer.Sub, Assert.Single(byApproval, e => e.Type == EngineEvent.OfferAccepted).ActorSub);
    }

    private static Task<HttpResponseMessage> CounterByHandAsync(HttpClient client, Guid offer, decimal amount)
        => client.PostAsJsonAsync($"/offers/{offer}/counter", new { amount, currency = "USD" });

    // ---- T64-04: the two copies ---------------------------------------------------------------

    [Theory]
    [MemberData(nameof(TheMoves))]
    public void T64_04_BotId_IsWrittenRightAfterBy_AndOnlyWhereByIsYou(string type, string? reason)
    {
        var bot = Guid.NewGuid();
        var marked = RecordOf(type, reason, "sub-mover", bot);
        var byHand = Unmarked(marked);
        var id = Guid.NewGuid();

        var movers = EventMessages.Build(id, marked, "sub-mover", "sub-other", null);
        var others = EventMessages.Build(id, marked, "sub-other", "sub-mover", null);
        // A recipient for whom the mover is no party reads the engine.
        var strangers = EventMessages.Build(id, marked, "sub-stranger", "sub-other", null);

        Assert.Equal(EventMessages.Build(id, byHand, "sub-mover", "sub-other", null).Replace("\"by\":\"you\"", $"\"by\":\"you\",\"botId\":\"{bot:D}\"", StringComparison.Ordinal), movers);
        Assert.Contains("\"botId\"", movers, StringComparison.Ordinal);
        Assert.Equal(EventMessages.Build(id, byHand, "sub-other", "sub-mover", null), others);
        Assert.Equal(EventMessages.Build(id, byHand, "sub-stranger", "sub-other", null), strangers);
        Assert.Contains("\"by\":\"engine\"", strangers, StringComparison.Ordinal);
        Assert.DoesNotContain("botId", others + strangers, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T64_04_TheMoversCopy_NamesItsBot_ToThePlatformAndItsCallback_TheOtherSidesCopyIsAsByHand(bool ownerMoves)
    {
        await using var env = CallbackEnvironment.Start(_host, PlatformUrl);
        await SetEveryAcceptWaitsAsync(_host, on: false);
        try
        {
            var deal = await DealAsync(_host, FreeOriginal, FreeOriginal);
            var (mover, other) = ownerMoves ? (deal.Owner, deal.Buyer) : (deal.Buyer, deal.Owner);
            foreach (var party in new[] { mover, other })
            {
                using var client = env.Host.CreateClient();
                client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.Person.ApiKey}");
                await CallbackTestSupport.ProvedAsync(env, client, CallbackTestSupport.UrlFor($"mark-{TestIds.Letters(10)}"));
            }

            var second = await ListingTestHarness.StartIdAsync(deal.Buyer.Client, await ListingTestHarness.CreateIdAsync(deal.Owner.Client));
            await CopyAsync(mover, second, NeutralOriginal);
            await QuietAsync(env.Host);

            // The mover's six moves at the doorway; every move of the other side is by hand.
            var placed = await PlaceOkAsync(mover, deal.Negotiation, 100m);
            await MoveOkAsync(mover.Assistant, "withdraw_offer", Offer(placed));
            var countered = await CounterOkAsync(mover, await OfferByHandAsync(other, deal.Negotiation, 110m), 90m);
            await ListingTestHarness.OkAsync(other.Client.PostAsync($"/offers/{countered}/decline", null));
            await MoveOkAsync(mover.Assistant, "decline_offer", Offer(await OfferByHandAsync(other, deal.Negotiation, 105m)));
            await MoveOkAsync(mover.Assistant, "accept_offer", Offer(await OfferByHandAsync(other, deal.Negotiation, 95m)));
            await MoveOkAsync(mover.Assistant, "close_negotiation", Target(second));

            await PassUntilQuietAsync(env);

            var events = (await EventTestSupport.EventsOfNegotiationAsync(_host, deal.Negotiation))
                .Concat(await EventTestSupport.EventsOfNegotiationAsync(_host, second))
                .ToList();
            var ids = events.Select(e => e.Id).ToHashSet();
            var messages = MessagesOf(env.Receiver).Where(m => ids.Contains(m.EventId)).ToList();
            var marked = events.Where(e => e.DoorwayBotId is not null).ToList();
            Assert.Equal(Moves.Select(m => m.Type).Order(StringComparer.Ordinal), marked.Select(e => e.Type).Order(StringComparer.Ordinal));
            Assert.All(marked, e => Assert.Equal((mover.Sub, (Guid?)mover.BotId), (e.ActorSub!, e.DoorwayBotId)));

            foreach (var move in marked)
            {
                var ofMove = messages.Where(m => m.EventId == move.Id).ToList();
                var byHand = Unmarked(move);

                // The mover's copy: the Platform and the mover's address got the same signed bytes.
                var movers = ofMove.Where(m => m.Recipient == mover.Sub).ToList();
                Assert.Equal([false, true], movers.Select(m => m.ToPlatform).Order().ToArray());
                var body = Assert.Single(movers.Select(m => m.Request.Body).Distinct());
                Assert.Equal(
                    [.. Base, "botId", .. MembersBefore[move.Type]],
                    movers[0].Body.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.Equal((EventMessages.ByYou, mover.BotId, 1), (movers[0].By, movers[0].Body.GetProperty("botId").GetGuid(), movers[0].Body.GetProperty("formatVersion").GetInt32()));
                Assert.Equal(EventMessages.Build(movers[0].Id, byHand, mover.Sub, other.Sub, null), body.Replace($"\"botId\":\"{mover.BotId:D}\",", string.Empty, StringComparison.Ordinal));

                // The other side's copy: the members it had, and the bytes of the same move by hand.
                var others = ofMove.Where(m => m.Recipient == other.Sub).ToList();
                Assert.Equal([false, true], others.Select(m => m.ToPlatform).Order().ToArray());
                Assert.All(others, m =>
                {
                    Assert.Equal(EventMessages.ByOtherParty, m.By);
                    Assert.Equal([.. Base, .. MembersBefore[move.Type]], m.Body.EnumerateObject().Select(p => p.Name).ToArray());
                    Assert.Equal(EventMessages.Build(m.Id, byHand, other.Sub, mover.Sub, null), m.Request.Body);
                });

                Assert.Equal(4, ofMove.Count);
                Assert.All(ofMove, m => AssertSigned(env.Host, m));
            }

            // Of every message of the run, the deal's among them, only the mover's own of the six
            // moves have the member, and none to the other side holds either side's bot.
            Assert.Equal(
                marked.Select(e => e.Id).Order(),
                messages.Where(m => m.Body.TryGetProperty("botId", out _)).Select(m => m.EventId).Distinct().Order());
            var toTheOther = messages.Where(m => m.Recipient == other.Sub).ToList();
            Assert.Contains(toTheOther, m => m.Type == EngineEvent.Deal);
            Assert.All(toTheOther, m =>
            {
                Assert.DoesNotContain(mover.BotId.ToString("D"), m.Request.Body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(other.BotId.ToString("D"), m.Request.Body, StringComparison.OrdinalIgnoreCase);
                // The other side moves with its full bot's key, so its own copies may name that bot (T30).
                Assert.DoesNotContain("\"botId\"", m.Request.Body, StringComparison.OrdinalIgnoreCase);
                Assert.True(m.By == EventMessages.ByYou || !m.Request.Body.Contains("botId", StringComparison.OrdinalIgnoreCase), m.Request.Body);
            });
            await ListingTestHarness.ReadAsync(_host, FreeLeaseAsync);
        }
        finally
        {
            await SetEveryAcceptWaitsAsync(_host, on: true);
        }
    }

    /// <summary>
    /// Passes at the host's time until one finds nothing to expand or send: one pass sends for at
    /// most <see cref="EventDeliveryPass.SendBudget"/>, which a slow machine can use up.
    /// </summary>
    private async Task PassUntilQuietAsync(CallbackEnvironment env)
    {
        for (var i = 0; i < 10; i++)
        {
            var result = await PassAsync(env.Host, _host.Clock.GetUtcNow());
            Assert.True(result.Held);
            if (result is { Expanded: 0, Sent: 0, Dropped: 0 })
                return;
        }

        Assert.Fail("The passes did not come to rest.");
    }

    /// <summary>The same event as a move by hand records it: every value kept, no mark.</summary>
    private static EngineEvent Unmarked(EngineEvent marked)
    {
        var byHand = EngineEvent.Record(
            marked.Type, marked.CreatedAt, marked.ActorSub!, marked.NegotiationId, marked.OfferId, marked.ArtifactId, marked.Reason,
            marked.ReplacesOfferId, marked.Amount, marked.Currency, marked.EndsAt);
        typeof(EngineEvent).GetProperty(nameof(EngineEvent.Id))!.SetValue(byHand, marked.Id);
        Assert.Null(byHand.DoorwayBotId);
        return byHand;
    }
}
