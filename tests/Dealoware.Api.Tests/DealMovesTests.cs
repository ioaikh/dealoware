using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Moves;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22b (task document 2.2, "The same code as the public API"; 2.4, "Where it runs"; 2.5; 2.12):
/// the six moves of <see cref="DealMoves"/> and the parts T22b adds under them, none used by a
/// route. The public routes' own answers are pinned, unchanged, by the existing move classes
/// (T22-27: <c>NegotiationDeal…</c>, <c>DealRetryKeyTests</c>, <c>OfferHistory…</c>,
/// <c>Event…</c>, <c>Strategy…</c>). Here: <see cref="INegotiationRepository.HoldAnyStatusAsync"/>
/// holds a negotiation whatever its status, not a soft-deleted one, and changes no value; the
/// public moves write the history's <c>DoorwayBotId</c> null, and every event's (T64-02); a
/// doorway origin writes its bot on the mover's entries and leaves the engine's null, and (T64-02)
/// on each move's own event, never on an event that follows from one; the hooks run at their points, pinned in one
/// list with the moves' repository calls (the guard under the negotiation's hold, the doorway
/// close's <c>HoldAnyStatusAsync</c>, the after-replay hook after T16's replay and never on a
/// repeat, the decision right after <c>AgreeAsync</c>); a hook's refusal rolls the move back and is
/// its answer; the answer builder's answer is what the move answers and T16's receipt stores, and
/// a doorway origin must have one that never hands back the route's answer object. Run on both
/// databases (CI's PostgreSQL job names the class).
/// </summary>
[Collection("WebAppTests")]
public class DealMovesTests
{
    private static readonly Guid BotA = Guid.Parse("a22b0000-0000-4000-8000-00000000000a");
    private static readonly Guid BotB = Guid.Parse("a22b0000-0000-4000-8000-00000000000b");
    private static readonly Guid BotC = Guid.Parse("a22b0000-0000-4000-8000-00000000000c");

    private readonly IsolatedWebApplicationFactory _factory;

    public DealMovesTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- HoldAnyStatusAsync (2.12) ---------------------------------------------------------------

    [Fact]
    public async Task HoldAnyStatus_HoldsTheRowInEveryStatus_LapsedToo_NotASoftDeletedOne_AndChangesNoValue()
    {
        var deal = await DealAsync(_factory);

        foreach (var status in new[] { NegotiationStatus.Open, NegotiationStatus.Paused, NegotiationStatus.Closed, NegotiationStatus.Expired, NegotiationStatus.Agreed })
        {
            await SetNegotiationStatusAsync(_factory, deal.Negotiation, status);
            var before = await RowAsync(deal.Negotiation);
            Assert.Equal(1, await HoldAsync(deal.Negotiation));
            Assert.Equal(before, await RowAsync(deal.Negotiation));
        }

        // Lapsed: the end time passed. ClaimOpenAsync would match nothing; the hold takes it.
        await SetNegotiationStatusAsync(_factory, deal.Negotiation, NegotiationStatus.Open);
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
        Assert.Equal(0, await ReadAsync(_factory, db => new NegotiationRepository(db).ClaimOpenAsync(deal.Negotiation, DateTimeOffset.UtcNow)));
        var lapsed = await RowAsync(deal.Negotiation);
        Assert.Equal(1, await HoldAsync(deal.Negotiation));
        Assert.Equal(lapsed, await RowAsync(deal.Negotiation));

        // Soft-deleted, or no such negotiation: nothing held.
        await SoftDeleteNegotiationAsync(_factory, deal.Negotiation);
        Assert.Equal(0, await HoldAsync(deal.Negotiation));
        Assert.Equal(0, await HoldAsync(Guid.NewGuid()));
    }

    // ---- the history's new column (2.5) ----------------------------------------------------------

    [Fact]
    public async Task ThePublicMoves_WriteTheHistorysDoorwayBotNull()
    {
        var deal = await DealAsync(_factory);
        var second = await AnotherSideAsync(_factory, deal);

        // Counter, decline, place, withdraw, place, accept on the first negotiation; the second is
        // paused by the accept and closed by its buyer, cancelling the owner's offer.
        var counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m));
        await OkAsync(deal.Owner.Client.PostAsync($"/offers/{counter}/decline", null));
        var placed = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 470m));
        await OkAsync(deal.Owner.Client.PostAsync($"/offers/{placed}/withdraw", null));
        var final = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 460m));
        await OkAsync(deal.Buyer.Client.PostAsync($"/offers/{final}/accept", null));
        await OkAsync(second.Buyer.Client.PostAsync($"/negotiations/{second.Negotiation}/close", null));

        var rows = await HistoryAsync(deal.Negotiation, second.Negotiation);
        string[] expected =
        [
            OfferHistoryEntry.Placed, OfferHistoryEntry.Superseded, OfferHistoryEntry.Countered, OfferHistoryEntry.Declined,
            OfferHistoryEntry.Placed, OfferHistoryEntry.Withdrawn, OfferHistoryEntry.Placed, OfferHistoryEntry.Accepted,
            OfferHistoryEntry.Placed, OfferHistoryEntry.Cancelled
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), rows.Select(r => r.Action).Order(StringComparer.Ordinal));
        Assert.All(rows, r => Assert.Null(r.DoorwayBotId));

        // T64-02: nor does any event: the six moves' own, nor those that followed.
        var events = await EventTestSupport.EventsOfListingAsync(_factory, deal.Listing);
        string[] moves =
        [
            EngineEvent.OfferPlaced, EngineEvent.OfferCountered, EngineEvent.OfferDeclined,
            EngineEvent.OfferWithdrawn, EngineEvent.OfferAccepted, EngineEvent.NegotiationClosed
        ];
        Assert.Empty(moves.Except(events.Select(e => e.Type)));
        Assert.All(events, e => Assert.Null(e.DoorwayBotId));
    }

    [Fact]
    public async Task TheDoorwayOrigin_WritesItsBotOnTheMoversEntries_AndTheEngineEntriesStayNull()
    {
        var deal = await DealAsync(_factory);
        var second = await AnotherSideAsync(_factory, deal);

        // The buyer's assistant counters; the owner's places, withdraws and places again, then
        // accepts the counter, which cancels its own open offer by the engine; the accept pauses the
        // second negotiation, whose buyer's assistant closes it (the doorway close's hold, on a
        // Paused negotiation), cancelling the owner's offer there.
        var countered = await MoveAsync(m => m.CounterAsync(Doorway(BotA), deal.Buyer.Sub, deal.Offer, 450m, "USD", null, default));
        var counter = OfferIdOf(countered);
        var placed = OfferIdOf(await MoveAsync(m => m.PlaceAsync(Doorway(BotB), deal.Owner.Sub, deal.Negotiation, 470m, "USD", null, default)));
        await MoveAsync(m => m.WithdrawAsync(Doorway(BotB), deal.Owner.Sub, placed, default));
        var open = OfferIdOf(await MoveAsync(m => m.PlaceAsync(Doorway(BotB), deal.Owner.Sub, deal.Negotiation, 460m, "USD", null, default)));
        await MoveAsync(m => m.AcceptAsync(Doorway(BotB), deal.Owner.Sub, counter, default));
        Assert.Equal(nameof(NegotiationStatus.Paused), await StatusReadAsync(second.Buyer.Client, second.Negotiation));
        await MoveAsync(m => m.CloseAsync(Doorway(BotC), second.Buyer.Sub, second.Negotiation, default));

        var rows = await HistoryAsync(deal.Negotiation, second.Negotiation);
        Guid? BotOf(Guid offer, string action) => Assert.Single(rows, r => r.OfferId == offer && r.Action == action).DoorwayBotId;

        // The setup's own offers were placed by hand.
        Assert.Null(BotOf(deal.Offer, OfferHistoryEntry.Placed));
        Assert.Null(BotOf(second.Offer, OfferHistoryEntry.Placed));
        Assert.Equal(BotA, BotOf(deal.Offer, OfferHistoryEntry.Superseded));
        Assert.Equal(BotA, BotOf(counter, OfferHistoryEntry.Countered));
        Assert.Equal(BotB, BotOf(placed, OfferHistoryEntry.Placed));
        Assert.Equal(BotB, BotOf(placed, OfferHistoryEntry.Withdrawn));
        Assert.Equal(BotB, BotOf(open, OfferHistoryEntry.Placed));
        Assert.Equal(BotB, BotOf(counter, OfferHistoryEntry.Accepted));
        // The engine's cancel of the other open offer at the accept is not the bot's move.
        var engineCancel = Assert.Single(rows, r => r.OfferId == open && r.Action == OfferHistoryEntry.Cancelled);
        Assert.Equal((OfferHistoryEntry.EngineActor, (Guid?)null), (engineCancel.Actor, engineCancel.DoorwayBotId));
        // The close's cancel is the closer's, with the closer's bot.
        var closerCancel = Assert.Single(rows, r => r.OfferId == second.Offer && r.Action == OfferHistoryEntry.Cancelled);
        Assert.Equal((second.Buyer.Sub, (Guid?)BotC), (closerCancel.Actor, closerCancel.DoorwayBotId));

        // T64-02: each move's own event names its bot; what followed from the accept and the close
        // (the cancelled offers, the pause, the reservation, the deal) names none.
        var events = await EventTestSupport.EventsOfListingAsync(_factory, deal.Listing);
        Assert.Equal(
            [
                (EngineEvent.OfferCountered, (Guid?)counter, BotA),
                (EngineEvent.OfferPlaced, (Guid?)placed, BotB),
                (EngineEvent.OfferWithdrawn, (Guid?)placed, BotB),
                (EngineEvent.OfferPlaced, (Guid?)open, BotB),
                (EngineEvent.OfferAccepted, (Guid?)counter, BotB),
                (EngineEvent.NegotiationClosed, (Guid?)null, BotC)
            ],
            events.Where(e => e.DoorwayBotId is not null).Select(e => (e.Type, e.OfferId, e.DoorwayBotId!.Value)).ToArray());
        string[] followed = [EngineEvent.OfferCancelled, EngineEvent.NegotiationPaused, EngineEvent.ListingReserved, EngineEvent.Deal];
        Assert.Empty(followed.Except(events.Where(e => e.DoorwayBotId is null).Select(e => e.Type)));
        Assert.Equal(nameof(NegotiationStatus.Closed), await StatusReadAsync(second.Buyer.Client, second.Negotiation));
    }

    // ---- the hooks (2.2, 2.4, 2.12) --------------------------------------------------------------

    [Fact]
    public async Task TheHooks_RunAtTheirPoints_AndTheAnswerBuildersAnswerIsAnsweredAndStored()
    {
        var deal = await DealAsync(_factory);
        var seen = new List<string>();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var key = KeyOf(scope, deal.Buyer.Sub);
        async Task<string> OfferStatusAsync() => (await db.Offers.AsNoTracking().Where(o => o.Id == deal.Offer).Select(o => o.Status).SingleAsync()).ToString();

        var origin = new OriginBuilder(key, BotA)
        {
            AfterReplay = async (point, _) => { seen.Add($"after-replay {point.Move} {await OfferStatusAsync()}"); return null; },
            Guard = async (point, _) => { seen.Add($"guard {point.Move} {point.Offer!.Id == deal.Offer} {await OfferStatusAsync()}"); return null; },
            FinalMoveWrite = async (point, _) => { seen.Add($"final-move {point.Move} {await OfferStatusAsync()}"); return null; },
            AnswerBuilder = answer =>
            {
                seen.Add($"answer {answer.StatusCode} {answer.OfferId == deal.Offer}");
                return answer with { Answer = new { fields = "doorway" } };
            }
        }.Build();

        var result = await scope.ServiceProvider.GetRequiredService<DealMoves>().DeclineAsync(origin, deal.Buyer.Sub, deal.Offer, default);

        Assert.True(result.TookEffect);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("""{"fields":"doorway"}""", JsonSerializer.Serialize(result.Answer));
        Assert.Equal(
            ["after-replay Decline Open", "guard Decline True Open", "final-move Decline Declined", "answer 200 True"],
            seen);
        var receipt = await ReadAsync(_factory, d => d.RequestReceipts.AsNoTracking().SingleAsync(r => r.CallerSub == deal.Buyer.Sub));
        Assert.Equal((200, """{"fields":"doorway"}""", (Guid?)deal.Offer), (receipt.StatusCode, receipt.Body, receipt.OfferId));
    }

    [Fact]
    public async Task AGuardRefusal_RollsTheMoveBack_KeyClaimIncluded_AndIsTheMovesAnswer()
    {
        var deal = await DealAsync(_factory);
        var before = await SnapshotAsync(_factory, deal.Listing);
        var historyBefore = (await HistoryAsync(deal.Negotiation)).Count;
        var finalMoveCalled = false;
        using var scope = _factory.Services.CreateScope();
        var key = KeyOf(scope, deal.Buyer.Sub);
        var origin = new OriginBuilder(key, BotA)
        {
            Guard = (_, _) => Task.FromResult<MoveResult?>(MoveResult.Refused(403, new { reason = "test" })),
            FinalMoveWrite = (_, _) => { finalMoveCalled = true; return Task.FromResult<MoveResult?>(null); }
        }.Build();

        var result = await scope.ServiceProvider.GetRequiredService<DealMoves>().DeclineAsync(origin, deal.Buyer.Sub, deal.Offer, default);

        Assert.False(result.TookEffect);
        Assert.Equal(403, result.StatusCode);
        Assert.Equal("""{"reason":"test"}""", JsonSerializer.Serialize(result.Answer));
        Assert.False(finalMoveCalled);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(historyBefore, (await HistoryAsync(deal.Negotiation)).Count);
        Assert.Equal(0, await ReadAsync(_factory, d => d.RequestReceipts.CountAsync(r => r.CallerSub == deal.Buyer.Sub)));
        Assert.Equal(0, await ReadAsync(_factory, d => d.EngineEvents.CountAsync(e => e.NegotiationId == deal.Negotiation && e.Type == EngineEvent.OfferDeclined)));
    }

    [Fact]
    public async Task AnAfterReplayRefusal_StopsTheMoveBeforeItsChecksAndWrites()
    {
        var deal = await DealAsync(_factory);
        var guardCalled = false;
        var origin = new OriginBuilder(null, BotA)
        {
            AfterReplay = (_, _) => Task.FromResult<MoveResult?>(MoveResult.Refused(429, null)),
            Guard = (_, _) => { guardCalled = true; return Task.FromResult<MoveResult?>(null); }
        }.Build();

        // The negotiation has lapsed: the route's own check would answer 409 and expire it; the
        // after-replay hook runs first, so nothing is expired.
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
        var lapsed = await SnapshotAsync(_factory, deal.Listing);

        var result = await MoveAsync(m => m.CounterAsync(origin, deal.Buyer.Sub, deal.Offer, 450m, "USD", null, default), expectEffect: false);

        Assert.Equal(429, result.StatusCode);
        Assert.False(guardCalled);
        Assert.Equal(lapsed, await SnapshotAsync(_factory, deal.Listing));
        Assert.StartsWith(nameof(NegotiationStatus.Open) + " ", await RowAsync(deal.Negotiation));
    }

    [Fact]
    public async Task TheHooks_StandAtTheirPointsAmongTheMovesStatements_InPlaceCounterWithdrawDeclineAndClose()
    {
        // Task document 2.4 ("Where it runs"), point L, 2.12: the repository calls and the hooks in
        // one list. The after-replay hook after T16's replay read and before the key's claim; the
        // guard right after the negotiation's hold (ClaimOpenAsync; the doorway close's
        // HoldAnyStatusAsync) and before the move's own writes; the final-move write after them;
        // the answer last. The public close takes no hold.
        var deal = await DealAsync(_factory);
        var second = await AnotherSideAsync(_factory, deal);

        var (countered, seen) = await RecordAsync(deal.Buyer.Sub, BotA, (m, o) => m.CounterAsync(o, deal.Buyer.Sub, deal.Offer, 450m, "USD", null, default));
        Assert.Equal(
            ["receipts.FindAsync", "after-replay Counter", "receipts.ClaimAsync", "negotiations.ClaimOpenAsync", "guard Counter",
             "offers.MoveOpenOfferAsync", "offers.AddAsync", "answer Counter"],
            seen);

        var (placed, placing) = await RecordAsync(deal.Owner.Sub, BotB, (m, o) => m.PlaceAsync(o, deal.Owner.Sub, deal.Negotiation, 470m, "USD", null, default));
        Assert.Equal(
            ["receipts.FindAsync", "after-replay Place", "receipts.ClaimAsync", "negotiations.ClaimOpenAsync", "guard Place",
             "offers.AddAsync", "answer Place"],
            placing);

        var (_, withdrawing) = await RecordAsync(deal.Owner.Sub, BotB, (m, o) => m.WithdrawAsync(o, deal.Owner.Sub, OfferIdOf(placed), default));
        Assert.Equal(
            ["receipts.FindAsync", "after-replay Withdraw", "receipts.ClaimAsync", "negotiations.ClaimOpenAsync", "guard Withdraw",
             "offers.MoveOpenOfferAsync", "answer Withdraw"],
            withdrawing);

        var (_, declining) = await RecordAsync(deal.Owner.Sub, BotB, (m, o) => m.DeclineAsync(o, deal.Owner.Sub, OfferIdOf(countered), default));
        Assert.Equal(
            ["receipts.FindAsync", "after-replay Decline", "receipts.ClaimAsync", "negotiations.ClaimOpenAsync", "guard Decline",
             "offers.MoveOpenOfferAsync", "final-move Decline", "answer Decline"],
            declining);

        var (_, doorwayClose) = await RecordAsync(deal.Buyer.Sub, BotA, (m, o) => m.CloseAsync(o, deal.Buyer.Sub, deal.Negotiation, default));
        Assert.Equal(
            ["receipts.FindAsync", "after-replay Close", "receipts.ClaimAsync", "negotiations.HoldAnyStatusAsync", "guard Close",
             "negotiations.CloseAsync", "offers.CancelOpenOffersOfNegotiationsAsync", "final-move Close", "answer Close"],
            doorwayClose);

        var (_, publicClose) = await RecordAsync(second.Buyer.Sub, null, (m, o) => m.CloseAsync(o, second.Buyer.Sub, second.Negotiation, default));
        Assert.Equal(
            ["receipts.FindAsync", "after-replay Close", "receipts.ClaimAsync", "guard Close",
             "negotiations.CloseAsync", "offers.CancelOpenOffersOfNegotiationsAsync", "final-move Close", "answer Close"],
            publicClose);
    }

    [Fact]
    public async Task TheAcceptsDecisionHook_StandsRightAfterAgree_BeforeTheReservationAndTheOffersMove()
    {
        // Task document 2.6, 2.12: the decision right after AgreeAsync holds the negotiation, with
        // the listing not yet reserved and the offer still Open; the approval's final write after
        // the accept's writes, before its answer.
        var deal = await DealAsync(_factory);

        var (_, seen) = await RecordAsync(deal.Buyer.Sub, BotA, (m, o) => m.AcceptAsync(o, deal.Buyer.Sub, deal.Offer, default));

        Assert.Equal(
            ["receipts.FindAsync", "after-replay Accept", "receipts.ClaimAsync", "negotiations.AgreeAsync", "decision Accept",
             "reservations.HoldAsync", "offers.CancelOpenOffersOfNegotiationsAsync", "offers.MoveOpenOfferAsync",
             "offers.CancelOpenOffersOfNegotiationsAsync", "approval Accept", "answer Accept"],
            seen);
    }

    [Fact]
    public async Task ARepeatedKey_AnswersItsStoredAnswer_WithoutTheAfterReplayHook_AndA404_RunsNoHook()
    {
        // 2.7: the daily counter (the after-replay hook) never counts a repeat. The first decline
        // commits its receipt; the same key again is answered from it, and no hook runs.
        var deal = await DealAsync(_factory);
        var value = $"t22b-{Guid.NewGuid():N}";
        var (first, _) = await RecordAsync(deal.Buyer.Sub, BotA, (m, o) => m.DeclineAsync(o, deal.Buyer.Sub, deal.Offer, default), value);
        Assert.True(first.TookEffect);

        var (repeat, seen) = await RecordAsync(deal.Buyer.Sub, BotA, (m, o) => m.DeclineAsync(o, deal.Buyer.Sub, deal.Offer, default), value);

        Assert.False(repeat.TookEffect);
        Assert.NotNull(repeat.Stored);
        Assert.Equal(200, repeat.StatusCode);
        Assert.Equal(["receipts.FindAsync", "receipts.StillVisibleAsync"], seen);

        // A party who is not the offer's receiver gets 404 before T16's replay and before any hook.
        var (notFound, refused) = await RecordAsync(deal.Owner.Sub, BotB, (m, o) => m.CounterAsync(o, deal.Owner.Sub, deal.Offer, 450m, "USD", null, default));
        Assert.Equal(404, notFound.StatusCode);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task TheAcceptsDecisionHook_RunsAfterAgree_AndItsRefusalRollsTheAcceptBack()
    {
        var deal = await DealAsync(_factory);
        var before = await SnapshotAsync(_factory, deal.Listing);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        string? statusAtDecision = null;
        var origin = new OriginBuilder(null, BotA)
        {
            AcceptDecision = async (point, ct) =>
            {
                statusAtDecision = (await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == point.Negotiation.Id, ct)).Status.ToString();
                return MoveResult.Refused(403, new { reason = "ownerRejected" });
            }
        }.Build();

        var result = await scope.ServiceProvider.GetRequiredService<DealMoves>().AcceptAsync(origin, deal.Buyer.Sub, deal.Offer, default);

        Assert.Equal(403, result.StatusCode);
        Assert.Equal(nameof(NegotiationStatus.Agreed), statusAtDecision);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(nameof(NegotiationStatus.Open), await StatusReadAsync(deal.Buyer.Client, deal.Negotiation));
    }

    [Fact]
    public async Task TheApprovalsFinalWrite_RunsAfterTheAcceptsWrites_InItsTransaction_AndItsRefusalRollsItAllBack()
    {
        var deal = await DealAsync(_factory);
        var before = await SnapshotAsync(_factory, deal.Listing);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        (string Offer, int Grants)? atWrite = null;
        var origin = new OriginBuilder(null, null)
        {
            ApprovalWrite = async (point, ct) =>
            {
                atWrite = (
                    (await db.Offers.AsNoTracking().SingleAsync(o => o.Id == point.Offer!.Id, ct)).Status.ToString(),
                    db.ChangeTracker.Entries().Count(e => e.Entity is AcceptGrant));
                return MoveResult.Conflict("This accept is no longer waiting.");
            }
        }.Build();

        var result = await scope.ServiceProvider.GetRequiredService<DealMoves>().AcceptAsync(origin, deal.Buyer.Sub, deal.Offer, default);

        Assert.Equal((409, "This accept is no longer waiting."), (result.StatusCode, result.Error));
        Assert.Equal((nameof(OfferStatus.Accepted), 2), atWrite);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
    }

    [Fact]
    public void TheOrigins_ByHandHasNoBot_TheDoorwayNamesOne()
    {
        var byHand = MoveOrigin.ByHand(null);
        Assert.False(byHand.IsDoorway);
        Assert.Null(byHand.DoorwayBotId);
        var doorway = Doorway(BotA);
        Assert.True(doorway.IsDoorway);
        Assert.Equal(BotA, doorway.DoorwayBotId);
        Assert.Throws<ArgumentException>(() => MoveOrigin.Doorway(null, Guid.Empty, FieldList));
        // The doorway's answer builder is required: no fallback to the route's answer (2.2).
        Assert.Throws<ArgumentNullException>(() => MoveOrigin.Doorway(null, BotA, null!));
    }

    [Fact]
    public async Task ADoorwayBuilderThatGivesTheRoutesAnswer_IsRefused_AndTheMoveRollsBack_NoReceiptStored()
    {
        // Task document 2.2 and T16's decision 4: a doorway receipt never stores the route's answer
        // object (the other party's sub; for an accept, its contact). A builder that hands it back
        // fails closed, inside the transaction, so nothing of the move is kept.
        var deal = await DealAsync(_factory);
        var before = await SnapshotAsync(_factory, deal.Listing);
        using var scope = _factory.Services.CreateScope();
        var origin = MoveOrigin.Doorway(KeyOf(scope, deal.Buyer.Sub), BotA, static answer => answer);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<DealMoves>().AcceptAsync(origin, deal.Buyer.Sub, deal.Offer, default));

        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Equal(0, await ReadAsync(_factory, d => d.RequestReceipts.CountAsync(r => r.CallerSub == deal.Buyer.Sub)));
        Assert.Equal(nameof(NegotiationStatus.Open), await StatusReadAsync(deal.Buyer.Client, deal.Negotiation));
    }

    // ---- helpers ---------------------------------------------------------------------------------

    /// <summary>An origin with hooks; a null bot is an origin by hand (the approval's, from T22f).</summary>
    private sealed class OriginBuilder(DealKey? key, Guid? bot)
    {
        public Func<MovePoint, CancellationToken, Task<MoveResult?>>? AfterReplay { get; init; }
        public Func<MovePoint, CancellationToken, Task<MoveResult?>>? Guard { get; init; }
        public Func<MovePoint, CancellationToken, Task<MoveResult?>>? FinalMoveWrite { get; init; }
        public Func<MovePoint, CancellationToken, Task<MoveResult?>>? AcceptDecision { get; init; }
        public Func<MovePoint, CancellationToken, Task<MoveResult?>>? ApprovalWrite { get; init; }
        public Func<MoveAnswer, MoveAnswer>? AnswerBuilder { get; init; }

        public MoveOrigin Build()
        {
            var origin = bot is { } id ? MoveOrigin.Doorway(key, id, FieldList) : MoveOrigin.ByHand(key);
            return origin with
            {
                AfterReplay = AfterReplay ?? origin.AfterReplay,
                Guard = Guard ?? origin.Guard,
                FinalMoveWrite = FinalMoveWrite ?? origin.FinalMoveWrite,
                AcceptDecision = AcceptDecision ?? origin.AcceptDecision,
                ApprovalWrite = ApprovalWrite ?? origin.ApprovalWrite,
                AnswerBuilder = AnswerBuilder ?? origin.AnswerBuilder
            };
        }
    }

    /// <summary>A stand-in for the doorway's field list (T22e1): a new object, never the route's.</summary>
    private sealed record FieldListAnswer(Guid? Id);

    private static MoveAnswer FieldList(MoveAnswer answer) => answer with { Answer = new FieldListAnswer(answer.OfferId) };

    private static MoveOrigin Doorway(Guid bot) => MoveOrigin.Doorway(null, bot, FieldList);

    private static DealKey KeyOf(IServiceScope scope, string sub, string? value = null, IRequestReceiptRepository? receipts = null)
        => new(
            sub, value ?? $"t22b-{Guid.NewGuid():N}", "InvokeAssistant", string.Empty, new string('0', 64),
            receipts ?? scope.ServiceProvider.GetRequiredService<IRequestReceiptRepository>(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web),
            null);

    /// <summary>
    /// Runs one keyed move in its own scope, on a <see cref="DealMoves"/> whose negotiation, offer,
    /// reservation and receipt repositories log their writes (and T16's reads) in the same list as
    /// the origin's hooks. A null bot is an origin by hand with the same hooks.
    /// </summary>
    private async Task<(MoveResult Result, List<string> Seen)> RecordAsync(
        string sub, Guid? bot, Func<DealMoves, MoveOrigin, Task<MoveResult>> move, string? keyValue = null)
    {
        var seen = new List<string>();
        using var scope = _factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var moves = ActivatorUtilities.CreateInstance<DealMoves>(
            services,
            DealMovesCallLog<INegotiationRepository>.Wrap(
                services.GetRequiredService<INegotiationRepository>(), "negotiations", seen,
                "ClaimOpenAsync", "HoldAnyStatusAsync", "CloseAsync", "AgreeAsync"),
            DealMovesCallLog<IOfferRepository>.Wrap(
                services.GetRequiredService<IOfferRepository>(), "offers", seen,
                "AddAsync", "MoveOpenOfferAsync", "CancelOpenOffersOfNegotiationsAsync"),
            DealMovesCallLog<IListingReservationRepository>.Wrap(
                services.GetRequiredService<IListingReservationRepository>(), "reservations", seen, "HoldAsync"));
        var receipts = DealMovesCallLog<IRequestReceiptRepository>.Wrap(
            services.GetRequiredService<IRequestReceiptRepository>(), "receipts", seen,
            "FindAsync", "ClaimAsync", "StillVisibleAsync");

        Task<MoveResult?> Hook(string name, MovePoint point)
        {
            seen.Add($"{name} {point.Move}");
            return Task.FromResult<MoveResult?>(null);
        }

        var origin = new OriginBuilder(KeyOf(scope, sub, keyValue, receipts), bot)
        {
            AfterReplay = (point, _) => Hook("after-replay", point),
            Guard = (point, _) => Hook("guard", point),
            FinalMoveWrite = (point, _) => Hook("final-move", point),
            AcceptDecision = (point, _) => Hook("decision", point),
            ApprovalWrite = (point, _) => Hook("approval", point),
            AnswerBuilder = answer =>
            {
                seen.Add($"answer {answer.Point.Move}");
                return bot is null ? answer : FieldList(answer);
            }
        }.Build();

        var result = await move(moves, origin);
        return (result, seen);
    }

    private async Task<MoveResult> MoveAsync(Func<DealMoves, Task<MoveResult>> move, bool expectEffect = true)
    {
        using var scope = _factory.Services.CreateScope();
        var result = await move(scope.ServiceProvider.GetRequiredService<DealMoves>());
        if (expectEffect)
            Assert.True(result.TookEffect, $"{result.StatusCode} {result.Error}");
        return result;
    }

    private static Guid OfferIdOf(MoveResult result)
        => JsonSerializer.SerializeToElement(result.Answer).GetProperty("Id").GetGuid();

    private Task<int> HoldAsync(Guid negotiation)
        => ReadAsync(_factory, db => new NegotiationRepository(db).HoldAnyStatusAsync(negotiation));

    private Task<string> RowAsync(Guid negotiation)
        => ReadAsync(_factory, async db =>
        {
            var n = await db.Negotiations.AsNoTracking().SingleAsync(x => x.Id == negotiation);
            return $"{n.Status} v{n.Version} {n.UpdatedAt?.UtcTicks} e{n.EndsAt?.UtcTicks} p{n.PausedAt?.UtcTicks} d{n.DeletedAt?.UtcTicks}";
        });

    private Task<List<OfferHistoryEntry>> HistoryAsync(params Guid[] negotiations)
        => ReadAsync(_factory, db => db.OfferHistory.AsNoTracking().Where(h => negotiations.Contains(h.NegotiationId)).ToListAsync());

    private static async Task OkAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
    }
}

/// <summary>
/// A pass-through proxy over a repository that logs the named calls, before passing each on, into
/// a list it shares with <see cref="DealMovesTests"/>' hooks (review T22B-1: the hooks' points
/// among the moves' own statements).
/// </summary>
public class DealMovesCallLog<T> : System.Reflection.DispatchProxy
    where T : class
{
    private T _target = null!;
    private string _prefix = string.Empty;
    private List<string> _seen = null!;
    private HashSet<string> _logged = null!;

    public static T Wrap(T target, string prefix, List<string> seen, params string[] logged)
    {
        var proxy = Create<T, DealMovesCallLog<T>>();
        var log = (DealMovesCallLog<T>)(object)proxy;
        log._target = target;
        log._prefix = prefix;
        log._seen = seen;
        log._logged = new HashSet<string>(logged, StringComparer.Ordinal);
        return proxy;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (_logged.Contains(targetMethod.Name))
            _seen.Add($"{_prefix}.{targetMethod.Name}");
        try
        {
            return targetMethod.Invoke(_target, args);
        }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
