using Dealoware.Api.Auth;
using Dealoware.Api.Events;
using Dealoware.Api.Negotiations;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>T30's host: a doorway host with a PostgreSQL database of its own, so its passes send its own events alone.</summary>
public sealed class FullBotMarkHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_full_bot_mark";
}

/// <summary>
/// T30-29 (E7.1, E7.3; docs/specs/2026-12-30__spec__spec__t30-full-bot-mark.md): the full bot's
/// mark. What a participant does through a full bot, with its key or a token made from one, names
/// that bot on its event, for the twelve things listed and no other; the participant's own copy of
/// the message, to the Platform and to their address, has it as <c>fullBotId</c>, right after
/// <c>by</c>, and the other side's copy is, byte for byte, the copy of the same act by hand. What a
/// person does by a participant key or a pass, what an assistant, a background task or the admin
/// console does, has none. And <c>approval-needed</c> names the assistant that asked. Runs on
/// SQLite, and in CI's PostgreSQL job too (.github/workflows/ci.yml), which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class FullBotMarkTests : IClassFixture<FullBotMarkHost>
{
    private readonly FullBotMarkHost _host;

    public FullBotMarkTests(FullBotMarkHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>The twelve, named here and not read from <see cref="EngineEvent.TakesFullBot"/>, the rule under test.</summary>
    private static readonly (string Type, string? Reason)[] Marked =
    [
        ("negotiation-started", null),
        ("offer-placed", null),
        ("offer-countered", null),
        ("offer-accepted", null),
        ("offer-declined", null),
        ("offer-withdrawn", null),
        ("negotiation-closed", "party"),
        ("listing-completed", null),
        ("listing-reopened", null),
        ("listing-removed", null),
        ("approval-answered", null),
        ("deal-feedback", null)
    ];

    /// <summary>Whether the list names it; a reason counts only where the list gives one.</summary>
    private static bool Takes(string type, string? reason)
        => Marked.Any(m => m.Type == type && (m.Reason is null || m.Reason == reason));

    public static TheoryData<string, string?> TheMarked()
    {
        var data = new TheoryData<string, string?>();
        foreach (var (type, reason) in Marked)
            data.Add(type, reason);
        return data;
    }

    // ---- What takes the mark (no database) ----------------------------------------------------

    private static EngineEvent RecordOf(string type, string? reason, string actor) => type switch
    {
        EngineEvent.ParticipantSuspended => EngineEvent.Record(type, DateTimeOffset.UtcNow, EngineEvent.ActorOperator, participantId: Guid.NewGuid(), participantSub: "sub-a"),
        EngineEvent.KnowledgeWaiting => EngineEvent.Record(type, DateTimeOffset.UtcNow, "sub-a", participantId: Guid.NewGuid()),
        _ => EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, negotiationId: Guid.NewGuid(), offerId: Guid.NewGuid(), reason: reason)
    };

    [Fact]
    public void T30_29_OnlyTheTwelve_OfTheAskingBotsOwnParticipant_KeepTheBot()
    {
        var asking = new AskingFullBot("sub-a", Guid.NewGuid());
        string?[] reasons =
        [
            null, EngineEvent.ReasonParty, EngineEvent.ReasonListingRemoved, EngineEvent.ReasonListingCompleted, EngineEvent.ReasonOperator,
            EngineEvent.ReasonPauseLimit, EngineEvent.ReasonApproved, EngineEvent.ReasonRejected
        ];
        foreach (var type in EngineEvent.Types)
        {
            foreach (var reason in reasons)
            {
                Guid? NotedOn(string actor, AskingFullBot? by)
                {
                    var engineEvent = RecordOf(type, reason, actor);
                    engineEvent.NoteFullBot(by);
                    return engineEvent.FullBotId;
                }

                Assert.True((Takes(type, reason) ? asking.BotId : null) == NotedOn("sub-a", asking), $"{type} {reason}");
                Assert.Equal(Takes(type, reason), EngineEvent.TakesFullBot(type, reason));
                Assert.Null(NotedOn("sub-a", null));
                Assert.Null(NotedOn("sub-a", asking with { ParticipantSub = "sub-b" }));
                Assert.Null(NotedOn("sub-a", asking with { ParticipantSub = "SUB-A" }));
                Assert.Null(NotedOn("sub-a", asking with { BotId = Guid.Empty }));
                Assert.Null(NotedOn(EngineEvent.ActorEngine, asking with { ParticipantSub = EngineEvent.ActorEngine }));
                Assert.Null(NotedOn(EngineEvent.ActorOperator, asking with { ParticipantSub = EngineEvent.ActorOperator }));
            }
        }
    }

    [Fact]
    public void T30_29_AnAssistantsMove_NeverNamesAFullBotToo_AndTheWait_NamesTheAssistantThatAsked()
    {
        var assistant = Guid.NewGuid();
        EngineEvent Of(string type, string actor, Guid? bot)
            => EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, negotiationId: Guid.NewGuid(), offerId: Guid.NewGuid(), doorwayBotId: bot);

        var move = Of(EngineEvent.OfferPlaced, "sub-a", assistant);
        move.NoteFullBot(new AskingFullBot("sub-a", Guid.NewGuid()));
        Assert.Equal((assistant, null), (move.DoorwayBotId, move.FullBotId));

        // T64's six and approval-needed, a participant's alone (T64-01 has the six and the others).
        Assert.Equal(assistant, Of(EngineEvent.ApprovalNeeded, "sub-a", assistant).DoorwayBotId);
        Assert.Null(Of(EngineEvent.ApprovalNeeded, "sub-a", null).DoorwayBotId);
        Assert.False(EngineEvent.IsMove(EngineEvent.ApprovalNeeded, null));
        foreach (var (actor, bot) in new[] { (EngineEvent.ActorEngine, assistant), (EngineEvent.ActorOperator, assistant), ("sub-a", Guid.Empty) })
        {
            var refused = Assert.Throws<ArgumentException>(() => Of(EngineEvent.ApprovalNeeded, actor, bot));
            Assert.StartsWith(EngineEvent.TakesNoMarkText, refused.Message, StringComparison.Ordinal);
        }

        Assert.Throws<ArgumentException>(() => Of(EngineEvent.ApprovalAnswered, "sub-a", assistant));
    }

    [Theory]
    [MemberData(nameof(TheMarked))]
    public void T30_29_FullBotId_IsWrittenRightAfterBy_AndOnlyWhereByIsYou(string type, string? reason)
    {
        var bot = Guid.NewGuid();
        var byHand = RecordOf(type, reason, "sub-mover");
        var marked = Unmarked(byHand);
        marked.NoteFullBot(new AskingFullBot("sub-mover", bot));
        Assert.Equal(bot, marked.FullBotId);
        var id = Guid.NewGuid();

        var movers = EventMessages.Build(id, marked, "sub-mover", "sub-other", null);
        var others = EventMessages.Build(id, marked, "sub-other", "sub-mover", null);
        // A recipient for whom the mover is no party reads the engine.
        var strangers = EventMessages.Build(id, marked, "sub-stranger", "sub-other", null);

        Assert.Equal(EventMessages.Build(id, byHand, "sub-mover", "sub-other", null).Replace("\"by\":\"you\"", $"\"by\":\"you\",\"fullBotId\":\"{bot:D}\"", StringComparison.Ordinal), movers);
        Assert.Contains("\"fullBotId\"", movers, StringComparison.Ordinal);
        Assert.Equal(EventMessages.Build(id, byHand, "sub-other", "sub-mover", null), others);
        Assert.Equal(EventMessages.Build(id, byHand, "sub-stranger", "sub-other", null), strangers);
        Assert.DoesNotContain("BotId", others + strangers, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Who is asking ------------------------------------------------------------------------

    [Fact]
    public void T30_29_WhoIsAsking_IsTheCheckedCallersFullBot_AndNoOther()
    {
        var bot = Guid.NewGuid();
        AskingFullBot? Asking(object? caller)
        {
            var context = new DefaultHttpContext();
            if (caller is not null)
                context.Items[CallerCheck.ItemKey] = caller;
            return new AskingFullBotOfRequest(new HttpContextAccessor { HttpContext = context }).Current;
        }

        CheckedCaller Caller(CallerKind kind, Guid? botId, string scope)
            => new("sub-a", Guid.NewGuid(), Guid.NewGuid(), null, null, kind == CallerKind.Key, kind, botId, scope);

        Assert.Equal(new AskingFullBot("sub-a", bot), Asking(Caller(CallerKind.Key, bot, Bot.ScopeFull)));
        Assert.Equal(new AskingFullBot("sub-a", bot), Asking(Caller(CallerKind.Token, bot, Bot.ScopeFull)));

        // An assistant bot, a participant key, its token, a pass, a scope nobody knows.
        Assert.Null(Asking(Caller(CallerKind.Key, bot, Bot.ScopeAssistant)));
        Assert.Null(Asking(Caller(CallerKind.Token, bot, Bot.ScopeAssistant)));
        Assert.Null(Asking(Caller(CallerKind.Key, null, Bot.ScopeFull)));
        Assert.Null(Asking(Caller(CallerKind.Token, null, Bot.ScopeFull)));
        Assert.Null(Asking(Caller(CallerKind.Pass, null, Bot.ScopeFull)));
        Assert.Null(Asking(Caller(CallerKind.Pass, bot, Bot.ScopeFull)));
        Assert.Null(Asking(Caller(CallerKind.Key, bot, "other")));

        // A credential that is not valid, a request not checked, and no request at all.
        Assert.Null(Asking(CallerCheck.NoCaller));
        Assert.Null(Asking(null));
        Assert.Null(new AskingFullBotOfRequest(new HttpContextAccessor { HttpContext = null }).Current);
    }

    [Fact]
    public async Task T30_29_TheLog_AsksForEveryEventStaged_AndTheHostsAnswer_IsTheRequests()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        Assert.IsType<AskingFullBotOfRequest>(scope.ServiceProvider.GetRequiredService<IAskingFullBot>());

        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var asking = new AskingFullBot("sub-owner", Guid.NewGuid());
        var log = new EngineEventLog(db, new Asked(asking));
        EngineEvent Staged(string type, string actor)
        {
            var engineEvent = EngineEvent.Record(type, DateTimeOffset.UtcNow, actor, artifactId: Guid.NewGuid());
            log.Stage(engineEvent);
            return engineEvent;
        }

        // The same removal by the owner through the bot, by the operator, by the engine and by somebody else.
        Assert.Equal(asking.BotId, Staged(EngineEvent.ListingRemoved, "sub-owner").FullBotId);
        Assert.Null(Staged(EngineEvent.ListingRemoved, EngineEvent.ActorOperator).FullBotId);
        Assert.Null(Staged(EngineEvent.ListingRemoved, EngineEvent.ActorEngine).FullBotId);
        Assert.Null(Staged(EngineEvent.ListingRemoved, "sub-other").FullBotId);
        Assert.Null(Staged(EngineEvent.ListingReserved, "sub-owner").FullBotId);
        Assert.Equal(5, db.ChangeTracker.Entries<EngineEvent>().Count());
    }

    private sealed class Asked(AskingFullBot? asking) : IAskingFullBot
    {
        public AskingFullBot? Current => asking;
    }

    // ---- By key and by token, to the messages -------------------------------------------------

    /// <summary>The party acting through its full bot, with the bot's key or a token made from it, and the bot's ID.</summary>
    private async Task<(DoorwayParty Party, Guid FullBot)> ThroughItsFullBotAsync(string role, bool byToken)
    {
        var party = await PartyAsync(_host, role);
        if (byToken)
            party = party with { Person = party.Person with { Client = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, party.Person.ApiKey)) } };
        return (party, await FullBotOfAsync(party.Sub));
    }

    private Task<Guid> FullBotOfAsync(string sub)
        => ReadAsync(_host, db => db.Bots.AsNoTracking()
            .Where(b => b.Scope == Bot.ScopeFull && db.Participants.Any(p => p.Id == b.ParticipantId && p.Sub == sub))
            .Select(b => b.Id).SingleAsync());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T30_29_WhatAFullBotDoes_NamesIt_ToItsOwnParticipantAlone_AndWhatFollows_NamesNone(bool byToken)
    {
        await using var env = CallbackEnvironment.Start(_host, PlatformUrl);
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (owner, ownersBot) = await ThroughItsFullBotAsync("owner", byToken);
        var (buyer, buyersBot) = await ThroughItsFullBotAsync("buyer", byToken);
        var (third, thirdsBot) = await ThroughItsFullBotAsync("third", byToken);
        foreach (var party in new[] { owner, buyer })
        {
            using var client = env.Host.CreateClient();
            client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.Person.ApiKey}");
            await CallbackTestSupport.ProvedAsync(env, client, CallbackTestSupport.UrlFor($"full-{TestIds.Letters(10)}"));
        }

        await QuietAsync(env.Host);

        // The start, a place, a counter, a decline, a withdraw, an accept that cancels an offer,
        // reserves the listing and pauses the third's negotiation; the feedback of both sides; the
        // reopen, which resumes that negotiation; the third's close.
        var listing = await CreateIdAsync(owner.Client);
        var first = await StartIdAsync(buyer.Client, listing);
        var placed = await OfferByHandAsync(buyer, first, 400m);
        var countered = await CreatedIdAsync(CounterAsync(owner.Client, placed, 600m));
        await OkAsync(DeclineAsync(buyer.Client, countered));
        var withdrawn = await OfferByHandAsync(owner, first, 550m);
        await OkAsync(owner.Client.PostAsync($"/offers/{withdrawn}/withdraw", null));
        var paused = await StartIdAsync(third.Client, listing);
        await OfferByHandAsync(owner, paused, 500m);
        var taken = await OfferByHandAsync(owner, first, 520m);
        await OfferByHandAsync(buyer, first, 450m);
        await OkAsync(ListingTestHarness.AcceptAsync(buyer.Client, taken));
        await DealFeedbackSupport.GivenAsync(buyer.Client, first, wentThrough: false, "down");
        await DealFeedbackSupport.GivenAsync(owner.Client, first, wentThrough: true, "up");
        await OkAsync(NegotiationDealHelper.ReopenAsync(owner.Client, listing));
        await OkAsync(CloseAsync(third.Client, paused));

        // On another listing, accepts the buyer's assistant asks for: one rejected, one approved
        // (whose accept is the buyer's own, through the bot too); then the listing completed.
        var second = await CreateIdAsync(owner.Client);
        var asked = await StartIdAsync(buyer.Client, second);
        await CopyAsync(buyer, asked, FreeOriginal);
        var refusedOffer = await OfferByHandAsync(owner, asked, 110m);
        var refused = await WaitsOkAsync(buyer.Assistant, refusedOffer);
        await OkAsync(RejectAsync(buyer.Client, refused));
        await OkAsync(owner.Client.PostAsync($"/offers/{refusedOffer}/withdraw", null));
        var approved = await WaitsOkAsync(buyer.Assistant, await OfferByHandAsync(owner, asked, 100m));
        await OkAsync(ApproveAsync(buyer.Client, approved));
        await OkAsync(NegotiationDealHelper.CompleteAsync(owner.Client, second));

        // A listing removed with a negotiation and an offer open.
        var removed = await CreateIdAsync(owner.Client);
        var ended = await StartIdAsync(buyer.Client, removed);
        await OfferByHandAsync(buyer, ended, 90m);
        await RemoveOkAsync(owner.Client, removed);

        var events = new List<EngineEvent>();
        foreach (var id in new[] { listing, second, removed })
            events.AddRange(await EventTestSupport.EventsOfListingAsync(_host, id));

        // Each of the twelve names the bot of the one who did it; nothing else names any.
        var bots = new Dictionary<string, Guid>(StringComparer.Ordinal) { [owner.Sub] = ownersBot, [buyer.Sub] = buyersBot, [third.Sub] = thirdsBot };
        Assert.Equal(3, bots.Values.Distinct().Count());
        var marked = events.Where(e => e.FullBotId is not null).ToList();
        Assert.Equal(
            Marked.Select(m => m.Type).Order(StringComparer.Ordinal),
            marked.Select(e => e.Type).Distinct().Order(StringComparer.Ordinal));
        Assert.All(events, e => Assert.True(
            e.FullBotId == (Takes(e.Type, e.Reason) ? bots[e.ActorSub!] : null), $"{e.Type} {e.Reason} {e.ActorKind}: {e.FullBotId}"));
        foreach (var follows in new[]
                 {
                     EngineEvent.OfferCancelled, EngineEvent.ListingReserved, EngineEvent.NegotiationPaused, EngineEvent.NegotiationResumed,
                     EngineEvent.Deal, EngineEvent.ParametersNeeded, EngineEvent.ApprovalNeeded, EngineEvent.NegotiationClosed
                 })
            Assert.Contains(events, e => e.Type == follows && e.FullBotId is null);
        Assert.Equal(
            [EngineEvent.ReasonRejected, EngineEvent.ReasonApproved],
            marked.Where(e => e.Type == EngineEvent.ApprovalAnswered).OrderBy(e => e.Sequence).Select(e => e.Reason!).ToArray());
        Assert.Equal(
            [buyersBot, buyersBot],
            marked.Where(e => e.Type == EngineEvent.OfferAccepted).Select(e => e.FullBotId!.Value).ToArray());

        // The two waits name the assistant that asked, and no other event names an assistant.
        Assert.Equal(
            [(EngineEvent.ApprovalNeeded, buyer.BotId), (EngineEvent.ApprovalNeeded, buyer.BotId)],
            events.Where(e => e.DoorwayBotId is not null).Select(e => (e.Type, e.DoorwayBotId!.Value)).ToArray());

        await PassUntilQuietAsync(env);
        var byId = events.ToDictionary(e => e.Id);
        var messages = MessagesOf(env.Receiver).Where(m => byId.ContainsKey(m.EventId)).ToList();
        foreach (var message in messages)
        {
            var engineEvent = byId[message.EventId];
            AssertSigned(env.Host, message);
            var other = engineEvent.NegotiationId is { } negotiation ? await OtherPartyAsync(negotiation, message.Recipient) : null;

            // No copy holds a bot that is not its recipient's.
            foreach (var (sub, bot) in bots.Where(b => b.Key != message.Recipient))
                Assert.DoesNotContain(bot.ToString("D"), message.Request.Body, StringComparison.OrdinalIgnoreCase);
            if (message.Recipient != buyer.Sub)
                Assert.DoesNotContain(buyer.BotId.ToString("D"), message.Request.Body, StringComparison.OrdinalIgnoreCase);

            if (engineEvent.Type == EngineEvent.ApprovalNeeded)
            {
                Assert.Equal((buyer.Sub, EventMessages.ByYou, buyer.BotId), (message.Recipient, message.By, message.Body.GetProperty("botId").GetGuid()));
                Assert.Equal(
                    ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "botId", "negotiationId", "offerId", "amount", "currency"],
                    message.Body.EnumerateObject().Select(p => p.Name).ToArray());
            }

            if (engineEvent.FullBotId is not { } fullBot)
            {
                Assert.DoesNotContain("fullBotId", message.Request.Body, StringComparison.Ordinal);
                continue;
            }

            // The body the same act by hand would have; to the one who did it, the bot beside it.
            var answers = engineEvent.Type == EngineEvent.DealFeedback
                ? await DealFeedbackSupport.AnswersAsync(_host, engineEvent.NegotiationId!.Value, engineEvent.ActorSub!)
                : null;
            var byHand = EventMessages.Build(message.Id, Unmarked(engineEvent), message.Recipient, other, null, answers);
            if (message.Recipient == engineEvent.ActorSub)
            {
                Assert.Equal((EventMessages.ByYou, fullBot, 1), (message.By, message.Body.GetProperty("fullBotId").GetGuid(), message.Body.GetProperty("formatVersion").GetInt32()));
                Assert.Equal("fullBotId", message.Body.EnumerateObject().Select(p => p.Name).ElementAt(8));
                Assert.Equal(byHand.Replace("\"by\":\"you\"", $"\"by\":\"you\",\"fullBotId\":\"{fullBot:D}\"", StringComparison.Ordinal), message.Request.Body);
            }
            else
            {
                Assert.Equal(EventMessages.ByOtherParty, message.By);
                Assert.Equal(byHand, message.Request.Body);
            }
        }

        // Each marked event reached the one who did it, at the Platform and at their address, and
        // the other side where it goes to both.
        foreach (var e in marked.Where(e => e.ActorSub != third.Sub))
        {
            Assert.Equal([false, true], messages.Where(m => m.EventId == e.Id && m.Recipient == e.ActorSub).Select(m => m.ToPlatform).Order().ToArray());
            Assert.Equal(!e.IsListingEvent && !e.IsToItsActorOnly, messages.Any(m => m.EventId == e.Id && m.Recipient != e.ActorSub));
        }

        await ReadAsync(_host, FreeLeaseAsync);
    }

    private async Task<string> OtherPartyAsync(Guid negotiation, string recipient)
    {
        var parties = await NegotiationAsync(_host, negotiation);
        return parties.PartyAParticipantId == recipient ? parties.PartyBParticipantId : parties.PartyAParticipantId;
    }

    // ---- What no full bot does ----------------------------------------------------------------

    [Fact]
    public async Task T30_29_AParticipantKey_ItsToken_APass_AndAnAssistant_LeaveNoFullBot()
    {
        // Two people who each have a full bot, and act without it: with a pass, and a participant key and its token.
        var owner = await PartyAsync(_host, "owner");
        await FullBotOfAsync(owner.Sub);
        using var byPass = _host.CreateDefaultClient(
            new PassSigner(_host, await PlatformTestSupport.IssuePassAsync(_host, owner.Sub, PlatformTestSupport.NewSession())));
        var person = await WithAParticipantKeyAsync();
        await PlatformTestSupport.CreateBotAsync(_host, person.Sub);
        var assistant = PlatformTestSupport.KeyClient(_host, (await PlatformTestSupport.CreateBotAsync(_host, person.Sub, "assistant")).ApiKey);
        using var byToken = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, person.ApiKey));

        var listing = await CreateIdAsync(byPass);
        var negotiation = await StartIdAsync(person.Client, listing);
        var placed = await CreatedIdAsync(PlaceAsync(byToken, negotiation, 90m));
        var countered = await CreatedIdAsync(CounterAsync(byPass, placed, 100m));
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var waiting = await WaitsOkAsync(assistant, countered);
        await OkAsync(ApproveAsync(person.Client, waiting));
        await DealFeedbackSupport.GivenAsync(byPass, negotiation, wentThrough: true, "up");
        await OkAsync(NegotiationDealHelper.ReopenAsync(byPass, listing));
        await RemoveOkAsync(byPass, listing);

        var events = await EventTestSupport.EventsOfListingAsync(_host, listing);
        foreach (var type in new[]
                 {
                     EngineEvent.NegotiationStarted, EngineEvent.OfferPlaced, EngineEvent.OfferCountered, EngineEvent.ApprovalNeeded, EngineEvent.ApprovalAnswered,
                     EngineEvent.OfferAccepted, EngineEvent.DealFeedback, EngineEvent.ListingReopened, EngineEvent.ListingRemoved
                 })
            Assert.Contains(events, e => e.Type == type);
        Assert.All(events, e => Assert.Null(e.FullBotId));
    }

    /// <summary>A participant made by the Platform, whose client signs in with a participant key, no bot's.</summary>
    private async Task<ListingParty> WithAParticipantKeyAsync()
    {
        var (sub, id) = await PlatformTestSupport.CreateParticipantAsync(_host);
        var (credential, key) = ApiKeyCredential.Create(id);
        await ReadAsync(_host, db =>
        {
            db.ApiKeyCredentials.Add(credential);
            return db.SaveChangesAsync();
        });
        return new ListingParty(PlatformTestSupport.KeyClient(_host, key), sub, key);
    }

    [Fact]
    public async Task T30_29_ABackgroundTasksEvent_TheConsoles_AndTheEnginesInABotsOwnRequest_NameNone()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        // A background task: the warning, then the expiry.
        var lapsing = await StartIdAsync(buyer.Client, listing);
        await SetEndsAtAsync(_host, lapsing, DateTimeOffset.UtcNow.AddHours(2));
        await ReadAsync(_host, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        await SetEndsAtAsync(_host, lapsing, DateTimeOffset.UtcNow.AddMinutes(-2));
        await ReadAsync(_host, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));

        // The bot's own request finds a negotiation past its end: the engine expires it.
        var late = await StartIdAsync(buyer.Client, listing);
        await SetEndsAtAsync(_host, late, DateTimeOffset.UtcNow.AddMinutes(-2));
        using (var refused = await PlaceAsync(buyer.Client, late, 50m))
            Assert.False(refused.IsSuccessStatusCode);

        // The console closes a negotiation, with a full bot's key on the same request.
        var closing = await StartIdAsync(buyer.Client, listing);
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        var etag = await NegotiationDealHelper.AdminNegotiationETagAsync(_host, session, closing);
        using (var closed = await ListingTestHarness.AdminSendAsync(
                   _host, HttpMethod.Patch, $"/admin/api/negotiations/{closing}", session, """{"status":"Closed"}""", etag,
                   new Dictionary<string, string> { ["Authorization"] = $"ApiKey {buyer.Person.ApiKey}" }))
            Assert.True(closed.IsSuccessStatusCode, $"{(int)closed.StatusCode} {await closed.Content.ReadAsStringAsync()}");

        var events = await EventTestSupport.EventsOfListingAsync(_host, listing);
        Assert.Equal(
            [
                (EngineEvent.NegotiationExpiring, (Guid?)lapsing, EngineEvent.ActorEngine),
                (EngineEvent.NegotiationExpired, lapsing, EngineEvent.ActorEngine),
                (EngineEvent.NegotiationExpired, late, EngineEvent.ActorEngine),
                (EngineEvent.NegotiationClosed, closing, EngineEvent.ActorOperator)
            ],
            events.Where(e => e.ActorKind != EngineEvent.ActorParticipant).Select(e => (e.Type, e.NegotiationId, e.ActorKind)).ToArray());
        Assert.All(events.Where(e => e.ActorKind != EngineEvent.ActorParticipant), e => Assert.Null(e.FullBotId));
        // The control: the bot's own starts, on the same listing, name it.
        var bot = await FullBotOfAsync(buyer.Sub);
        Assert.Equal([bot, bot, bot], events.Where(e => e.Type == EngineEvent.NegotiationStarted).Select(e => e.FullBotId!.Value).ToArray());
    }

    /// <summary>Passes at the host's time until one finds nothing to expand or send (a pass has a budget, which a slow machine can use up).</summary>
    private async Task PassUntilQuietAsync(CallbackEnvironment env)
    {
        for (var i = 0; i < 20; i++)
        {
            var result = await PassAsync(env.Host, _host.Clock.GetUtcNow());
            Assert.True(result.Held);
            if (result is { Expanded: 0, Sent: 0, Dropped: 0 })
                return;
        }

        Assert.Fail("The passes did not come to rest.");
    }

    /// <summary>The same event as recorded when no full bot asks: every value kept, no mark.</summary>
    private static EngineEvent Unmarked(EngineEvent marked)
    {
        var byHand = EngineEvent.Record(
            marked.Type, marked.CreatedAt, marked.ActorSub!, marked.NegotiationId, marked.OfferId, marked.ArtifactId, marked.Reason,
            marked.ReplacesOfferId, marked.Amount, marked.Currency, marked.EndsAt);
        typeof(EngineEvent).GetProperty(nameof(EngineEvent.Id))!.SetValue(byHand, marked.Id);
        Assert.Null(byHand.FullBotId);
        return byHand;
    }
}
