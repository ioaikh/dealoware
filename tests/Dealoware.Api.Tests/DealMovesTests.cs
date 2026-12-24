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
/// public moves write the history's <c>DoorwayBotId</c> null; a doorway origin writes its bot on
/// the mover's entries and leaves the engine's null; the hooks run at their points, a hook's
/// refusal rolls the move back and is its answer, and the answer builder's answer is what the move
/// answers and T16's receipt stores. Run on both databases (CI's PostgreSQL job names the class).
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
        var countered = await MoveAsync(m => m.CounterAsync(MoveOrigin.Doorway(null, BotA), deal.Buyer.Sub, deal.Offer, 450m, "USD", null, default));
        var counter = OfferIdOf(countered);
        var placed = OfferIdOf(await MoveAsync(m => m.PlaceAsync(MoveOrigin.Doorway(null, BotB), deal.Owner.Sub, deal.Negotiation, 470m, "USD", null, default)));
        await MoveAsync(m => m.WithdrawAsync(MoveOrigin.Doorway(null, BotB), deal.Owner.Sub, placed, default));
        var open = OfferIdOf(await MoveAsync(m => m.PlaceAsync(MoveOrigin.Doorway(null, BotB), deal.Owner.Sub, deal.Negotiation, 460m, "USD", null, default)));
        await MoveAsync(m => m.AcceptAsync(MoveOrigin.Doorway(null, BotB), deal.Owner.Sub, counter, default));
        Assert.Equal(nameof(NegotiationStatus.Paused), await StatusReadAsync(second.Buyer.Client, second.Negotiation));
        await MoveAsync(m => m.CloseAsync(MoveOrigin.Doorway(null, BotC), second.Buyer.Sub, second.Negotiation, default));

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
        var doorway = MoveOrigin.Doorway(null, BotA);
        Assert.True(doorway.IsDoorway);
        Assert.Equal(BotA, doorway.DoorwayBotId);
        Assert.Throws<ArgumentException>(() => MoveOrigin.Doorway(null, Guid.Empty));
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
            var origin = bot is { } id ? MoveOrigin.Doorway(key, id) : MoveOrigin.ByHand(key);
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

    private static DealKey KeyOf(IServiceScope scope, string sub)
        => new(
            sub, $"t22b-{Guid.NewGuid():N}", "InvokeAssistant", string.Empty, new string('0', 64),
            scope.ServiceProvider.GetRequiredService<IRequestReceiptRepository>(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web),
            null);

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
