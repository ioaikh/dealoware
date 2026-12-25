using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22f (task document 2.6, 2.10, 2.11, 2.12, 3.1, 3.2, 3.4): the waiting accepts. The owner's
/// approval runs T13's accept with the row's end in its transaction; the rejection holds the
/// negotiation and keeps the offer open; a waiting accept ends with its offer, a pause leaving it
/// waiting; who may decide; the accept as a stopped side's final move (question 6); the assistant
/// still moving while its accept waits (question 14 (a)); <c>get_negotiation</c>'s
/// <c>waitingAccept</c>; the daily count. On the Platform's test host; runs on SQLite, and in the
/// PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class WaitingAcceptTests : IClassFixture<WaitingAcceptHost>
{
    private const string AssistantKeyRefused = "An assistant key works only at the assistant doorway.";

    private readonly WaitingAcceptHost _host;

    public WaitingAcceptTests(WaitingAcceptHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>A waiting accept of the owner's offer to the buyer, "every accept waits" on.</summary>
    private async Task<(Deal Deal, Guid Offer, Guid Waiting)> WaitingAsync(string? buyersOriginal = FreeOriginal)
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal);
        return (deal, offer, await WaitsOkAsync(deal.Buyer.Assistant, offer));
    }

    private static Task<Guid> CounterByHandAsync(DoorwayParty party, Guid offer, decimal amount)
        => ListingTestHarness.CreatedIdAsync(party.Client.PostAsJsonAsync($"/offers/{offer}/counter", new { amount, currency = "USD" }));

    // ---- T22-20: approve and reject ------------------------------------------------------------

    [Fact]
    public async Task T22_20_Approve_RunsTheAcceptForTheOwner_WithTheContact_RowApproved_TheOwnerTold_AKeyRepeatsIt_AgainIs409()
    {
        var (deal, offer, waiting) = await WaitingAsync();

        string first;
        using (var approved = await ApproveAsync(deal.Buyer.Client, waiting, "approve-1"))
        {
            first = await approved.Content.ReadAsStringAsync();
            Assert.True(approved.StatusCode == HttpStatusCode.OK, $"{(int)approved.StatusCode} {first}");
            var body = JsonDocument.Parse(first).RootElement;
            Assert.Equal(offer, body.GetProperty("id").GetGuid());
            Assert.Equal("Accepted", body.GetProperty("status").GetString());
            // E4.3: the contact the policy releases to the person, as the public accept answers it.
            Assert.Equal(deal.Owner.ContactEmail, body.GetProperty("counterpartyContactEmail").GetString());
        }

        var row = await RowAsync(_host, waiting);
        var fullBot = await _host.ReadAsync(db => db.Bots.AsNoTracking()
            .Where(b => b.ParticipantId == row.ParticipantId && b.Scope == Bot.ScopeFull).Select(b => b.Id).SingleAsync());
        Assert.Equal((WaitingAccept.Approved, WaitingAccept.ViaFull, (Guid?)fullBot), (row.Status, row.DecidedVia, row.DecidedByBotId));
        Assert.NotNull(row.DecidedAt);
        Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));

        var answered = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalAnswered));
        Assert.Equal((EngineEvent.ReasonApproved, deal.Buyer.Sub, offer), (answered.Reason, answered.ActorSub, answered.OfferId));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferAccepted));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.Deal));

        // Point D: the history holds the owner's own accepted entry, with no doorway bot, and no
        // row of the wait.
        var history = await HistoryAsync(_host, offer);
        Assert.Equal([OfferHistoryEntry.Placed, OfferHistoryEntry.Accepted], history.Select(h => h.Action).ToArray());
        Assert.Null(history[1].DoorwayBotId);

        // T16: the same key answers the first approval; a new key finds it no longer waiting.
        var rows = await RowsAsync(_host, deal.Negotiation);
        using (var again = await ApproveAsync(deal.Buyer.Client, waiting, "approve-1"))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(first, await again.Content.ReadAsStringAsync());
        }

        using (var other = await ApproveAsync(deal.Buyer.Client, waiting, "approve-2"))
            await AssertConflictAsync(other, NoLongerWaiting);
        using (var reject = await RejectAsync(deal.Buyer.Client, waiting))
            await AssertConflictAsync(reject, NoLongerWaiting);
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Equal("approved", await StatusOfAsync(deal.Buyer.Client, waiting));
        Assert.DoesNotContain(waiting, await ListWaitingAsync(deal.Buyer.Client));
    }

    [Fact]
    public async Task T22_20_Reject_KeepsTheOfferOpen_TellsTheOwner_AgainChangesNothing_ADoorwayAcceptIsThenRefused_ACounterActs()
    {
        var (deal, offer, waiting) = await WaitingAsync();
        Assert.Contains(waiting, await ListWaitingAsync(deal.Buyer.Client));

        JsonElement rejected;
        using (var reject = await RejectAsync(deal.Buyer.Client, waiting))
            rejected = await PlatformTestSupport.JsonOf(reject, HttpStatusCode.OK);
        Assert.Equal(("rejected", "full"), (rejected.GetProperty("status").GetString(), rejected.GetProperty("decidedVia").GetString()));
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
        var told = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalAnswered));
        Assert.Equal((EngineEvent.ReasonRejected, deal.Buyer.Sub), (told.Reason, told.ActorSub));
        Assert.DoesNotContain(waiting, await ListWaitingAsync(deal.Buyer.Client));

        // Again: 200, nothing changes.
        var rows = await RowsAsync(_host, deal.Negotiation);
        var decidedAt = (await RowAsync(_host, waiting)).DecidedAt;
        using (var again = await RejectAsync(deal.Buyer.Client, waiting))
            Assert.Equal("rejected", (await PlatformTestSupport.JsonOf(again, HttpStatusCode.OK)).GetProperty("status").GetString());
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Equal(decidedAt, (await RowAsync(_host, waiting)).DecidedAt);

        // An approval now: 409, nothing written.
        using (var approve = await ApproveAsync(deal.Buyer.Client, waiting))
            await AssertConflictAsync(approve, NoLongerWaiting);

        // Question 7 (a): a doorway accept of the offer is refused, with no new row; a counter acts.
        await AssertRefusedAsync(AcceptAsync(deal.Buyer, offer), DoorwayAccepts.OwnerRejectedReason, OwnerRejectedText);
        Assert.Single(await RowsOfOfferAsync(_host, offer));
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        await CounterOkAsync(deal.Buyer, offer, 90m);
        Assert.DoesNotContain(await HistoryAsync(_host, offer), h => h.Action == OfferHistoryEntry.Accepted);
    }

    // ---- T22-21 and T22-19: the end with the offer; a pause leaves it waiting --------------------

    [Fact]
    public async Task T22_21_AWaitingAccept_EndsWithItsOffer_ByAWithdraw_ACounterOfItsAssistant_ADecline_OrTheClose()
    {
        var ends = new Func<Deal, Guid, Task>[]
        {
            // The other side's withdrawal (T22-39).
            (deal, offer) => ListingTestHarness.OkAsync(deal.Owner.Client.PostAsync($"/offers/{offer}/withdraw", null)),
            // The side's own assistant still moves (question 14 (a)): its counter, its decline, its close.
            async (deal, offer) => await CounterOkAsync(deal.Buyer, offer, 90m),
            async (deal, offer) => await MoveOkAsync(deal.Buyer.Assistant, "decline_offer", Offer(offer)),
            async (deal, _) => await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)),
            // A decline and a close by hand.
            (deal, offer) => ListingTestHarness.OkAsync(ListingTestHarness.DeclineAsync(deal.Buyer.Client, offer)),
            (deal, _) => ListingTestHarness.OkAsync(ListingTestHarness.CloseAsync(deal.Owner.Client, deal.Negotiation)),
        };

        foreach (var end in ends)
        {
            var (deal, offer, waiting) = await WaitingAsync();
            await end(deal, offer);

            Assert.Equal("ended", await StatusOfAsync(deal.Buyer.Client, waiting));
            Assert.Equal(WaitingAccept.Waiting, (await RowAsync(_host, waiting)).Status);
            Assert.DoesNotContain(waiting, await ListWaitingAsync(deal.Buyer.Client));
            Assert.DoesNotContain(ByName(await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation))).Keys, k => k.StartsWith("waitingAccept.", StringComparison.Ordinal));

            var rows = await RowsAsync(_host, deal.Negotiation);
            using (var approve = await ApproveAsync(deal.Buyer.Client, waiting))
                await AssertConflictAsync(approve, NoLongerWaiting);
            using (var reject = await RejectAsync(deal.Buyer.Client, waiting))
                await AssertConflictAsync(reject, NoLongerWaiting);
            Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
            Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalAnswered));
        }
    }

    [Fact]
    public async Task T22_21_APause_LeavesItWaiting_ItsApprovalMeetsThePausedRefusal_ThenActsAfterTheReopen()
    {
        var (deal, offer, waiting) = await WaitingAsync();

        // Another buyer's deal on the same listing pauses this negotiation.
        var other = await PartyAsync(_host, "other");
        var elsewhere = await ListingTestHarness.StartIdAsync(other.Client, deal.Listing);
        var agreed = await OfferByHandAsync(deal.Owner, elsewhere, 300m);
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(other.Client, agreed));
        Assert.Equal(NegotiationStatus.Paused, await NegotiationStatusAsync(_host, deal.Negotiation));

        Assert.Equal("waiting", await StatusOfAsync(deal.Buyer.Client, waiting));
        Assert.Contains(waiting, await ListWaitingAsync(deal.Buyer.Client));
        using (var paused = await ApproveAsync(deal.Buyer.Client, waiting))
            await AssertConflictAsync(paused, NegotiationDealHelper.PausedRefusal);
        Assert.Equal(WaitingAccept.Waiting, (await RowAsync(_host, waiting)).Status);

        await ListingTestHarness.OkAsync(NegotiationDealHelper.ReopenAsync(deal.Owner.Client, deal.Listing));
        using (var approved = await ApproveAsync(deal.Buyer.Client, waiting))
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(WaitingAccept.Approved, (await RowAsync(_host, waiting)).Status);
        Assert.Equal(OfferStatus.Accepted, await OfferStatusAsync(_host, offer));
    }

    // ---- T22-22: who may decide ----------------------------------------------------------------

    [Fact]
    public async Task T22_22_ThePass_Approves_AsTheOwner_AnAssistantKeyIsRefused_AnotherParticipantGets404()
    {
        var (deal, offer, waiting) = await WaitingAsync();
        var stranger = await PartyAsync(_host, "stranger");

        // An assistant key, on all four routes: T20's gate.
        foreach (var send in new Func<HttpClient, Task<HttpResponseMessage>>[]
                 {
                     c => c.GetAsync("/waiting-accepts"),
                     c => c.GetAsync($"/waiting-accepts/{waiting}"),
                     c => ApproveAsync(c, waiting),
                     c => RejectAsync(c, waiting)
                 })
        {
            using var refused = await send(deal.Buyer.Assistant);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(AssistantKeyRefused, JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString());

            // Another participant: 404 with no body, or an empty list.
            using var foreign = await send(stranger.Client);
            if (foreign.RequestMessage!.RequestUri!.AbsolutePath == "/waiting-accepts")
                Assert.Empty(await ListWaitingAsync(stranger.Client));
            else
                await AssertNotFoundAsync(foreign);
        }

        // The other party of the negotiation sees nothing either.
        using (var owner = await deal.Owner.Client.GetAsync($"/waiting-accepts/{waiting}"))
            await AssertNotFoundAsync(owner);
        Assert.Equal(WaitingAccept.Waiting, (await RowAsync(_host, waiting)).Status);

        // The Platform's pass for the owner: the website's approvals page.
        var pass = await PlatformTestSupport.IssuePassAsync(_host, deal.Buyer.Sub, PlatformTestSupport.NewSession());
        using (var approved = await PlatformTestSupport.WithPassAsync(_host, pass, HttpMethod.Post, $"/waiting-accepts/{waiting}/approve"))
            Assert.True(approved.StatusCode == HttpStatusCode.OK, $"{(int)approved.StatusCode} {await approved.Content.ReadAsStringAsync()}");
        var row = await RowAsync(_host, waiting);
        Assert.Equal((WaitingAccept.Approved, WaitingAccept.ViaPass, (Guid?)null), (row.Status, row.DecidedVia, row.DecidedByBotId));
        Assert.Equal(OfferStatus.Accepted, await OfferStatusAsync(_host, offer));
    }

    [Fact]
    public async Task T22_22_AParticipantKey_AndItsToken_DecideAsTheOwner_OnAHostWithOpenSignUp()
    {
        await using var open = PlatformTestHost.WithoutIdentity();
        foreach (var byToken in new[] { false, true })
        {
            var owner = await SpeedTestSupport.RegisterAsync(open);
            var buyer = await SpeedTestSupport.RegisterAsync(open);
            using var assistant = PlatformTestSupport.KeyClient(open, await PlatformTestSupport.StoredBotKeyAsync(open, buyer.Sub, "assistant"));
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
            var offer = await ListingTestHarness.CreatedIdAsync(owner.Client.PostAsJsonAsync($"/negotiations/{negotiation}/offers", new { amount = 100m, currency = "USD" }));

            // No copy, the setting's row missing: it waits (noStrategy, everyAcceptWaits).
            var waiting = await WaitsOkAsync(assistant, offer);
            using var decider = byToken
                ? SpeedTestSupport.Bearer(open, await SpeedTestSupport.TokenAsync(open, buyer.ApiKey))
                : PlatformTestSupport.KeyClient(open, buyer.ApiKey);
            using (var decided = byToken ? await RejectAsync(decider, waiting) : await ApproveAsync(decider, waiting))
                Assert.True(decided.StatusCode == HttpStatusCode.OK, $"{(int)decided.StatusCode} {await decided.Content.ReadAsStringAsync()}");

            var row = await open.ReadAsync(db => db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == waiting));
            Assert.Equal(
                (byToken ? WaitingAccept.Rejected : WaitingAccept.Approved, WaitingAccept.ViaParticipant, (Guid?)null),
                (row.Status, row.DecidedVia, row.DecidedByBotId));
            Assert.Equal(["everyAcceptWaits", "noStrategy"], WaitingAccept.WordsOf(row.Reasons));
        }
    }

    // ---- T22-38 and T22-20: the accept as a stopped side's final move --------------------------

    /// <summary>The repeat stop (question 5 (a)): the owner's 85 by hand, the buyer's assistant's 90, in turn; the owner's last 85.</summary>
    private async Task<Guid> RepeatStoppedAsync(Deal deal)
    {
        var theirs = await OfferByHandAsync(deal.Owner, deal.Negotiation, 85m);
        for (var i = 0; i < 2; i++)
        {
            var ours = await CounterOkAsync(deal.Buyer, theirs, 90m);
            theirs = await CounterByHandAsync(deal.Owner, ours, 85m);
        }

        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(theirs, 90m)),
            DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatOneLeftText);
        Assert.Equal((true, true), await StopReadAsync(deal.Buyer, deal.Negotiation));
        return theirs;
    }

    [Fact]
    public async Task T22_38_AfterAStop_TheAccept_IsTheFinalMove_AndWaits_EvenWithWaitingOff_ThenEveryMoveButAWithdrawIsRefused_TheOwnersApprovalMakesTheDeal()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var deal = await DealAsync(_host, NeutralOriginal, FreeOriginal);
        var theirs = await RepeatStoppedAsync(deal);

        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, theirs);
        Assert.Equal(["afterStop"], WaitingAccept.WordsOf((await RowAsync(_host, waiting)).Reasons));
        var final = Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((DoorwayFinalMove.Accept, (Guid?)theirs, deal.Buyer.BotId), (final.Move, final.OfferId, final.BotId));
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));

        // The same accept again answers the same waiting accept and uses nothing.
        Assert.Equal(waiting, await WaitsOkAsync(deal.Buyer.Assistant, theirs));
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalNeeded));

        // Every other move of that assistant there: the last-move text.
        var rows = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(theirs)), DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatMadeText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation)), DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatMadeText);
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));

        // The owner's approval makes the deal.
        using (var approved = await ApproveAsync(deal.Buyer.Client, waiting))
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T22_20_ARejectionOfAnAfterStopWait_LeavesTheFinalMoveUsed_TheNextAcceptIsRefusedWithTheLastMoveText()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var deal = await DealAsync(_host, NeutralOriginal, FreeOriginal);
        var theirs = await RepeatStoppedAsync(deal);
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, theirs);
        using (var reject = await RejectAsync(deal.Buyer.Client, waiting))
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

        await AssertRefusedAsync(AcceptAsync(deal.Buyer, theirs), DoorwayRefusals.RepeatStopReason, DoorwayRefusals.RepeatMadeText);
        Assert.Single(await FinalMovesAsync(_host, deal.Negotiation));
        Assert.Equal((true, false), await StopReadAsync(deal.Buyer, deal.Negotiation));

        // The other side's assistant keeps its own final move.
        Assert.Equal((true, true), await StopReadAsync(deal.Owner, deal.Negotiation));
    }

    // ---- T22-03 and T22-15: the read, the count ------------------------------------------------

    [Fact]
    public async Task T22_03_GetNegotiation_ShowsTheCallersOwnWaitingAccept_OnlyWhileItWaits_TheOtherSideNever()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host);
        var before = FieldsOf(await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation))).Select(f => f.Name).ToList();
        Assert.DoesNotContain(before, n => n.StartsWith("waitingAccept.", StringComparison.Ordinal));

        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        var fields = FieldsOf(await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation)));
        var names = fields.Select(f => f.Name).ToList();
        var at = names.IndexOf("offersMore");
        Assert.Equal(["offersMore", "waitingAccept.id", "waitingAccept.offerId", "assistantStopped"], names.Skip(at).Take(4).ToArray());
        var byName = fields.ToDictionary(f => f.Name);
        Assert.Equal((waiting, "DoorwayFacts"), (byName["waitingAccept.id"].Value.GetGuid(), byName["waitingAccept.id"].Class));
        Assert.Equal((offer, "DoorwayFacts"), (byName["waitingAccept.offerId"].Value.GetGuid(), byName["waitingAccept.offerId"].Class));

        // The other side's assistant never sees it.
        var theirs = FieldsOf(await ReadOkAsync(deal.Owner.Assistant, "get_negotiation", Target(deal.Negotiation))).Select(f => f.Name);
        Assert.DoesNotContain(theirs, n => n.StartsWith("waitingAccept.", StringComparison.Ordinal));
        Assert.DoesNotContain(waiting.ToString(), (await ReadOkAsync(deal.Owner.Assistant, "get_negotiation", Target(deal.Negotiation))).GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T22_15_AnAcceptThatWaits_IsCountedByTheSidesDailyLimit_AsEveryCall()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host);
        var side = DoorwayGuard.SideOf(await _host.ReadAsync(db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == deal.Negotiation)), deal.Buyer.Sub);
        var subject = Dealoware.Domain.Speed.SpeedWindow.DoorwayDaySubject(deal.Negotiation, side);
        Task<int> CountAsync() => _host.ReadAsync(async db => await db.SpeedWindows.AsNoTracking()
            .Where(w => w.Subject == subject).SumAsync(w => (int?)w.Count) ?? 0);

        var before = await CountAsync();
        await WaitsOkAsync(deal.Buyer.Assistant, offer);
        Assert.Equal(before + 1, await CountAsync());
        await WaitsOkAsync(deal.Buyer.Assistant, offer);
        Assert.Equal(before + 2, await CountAsync());
    }
}
