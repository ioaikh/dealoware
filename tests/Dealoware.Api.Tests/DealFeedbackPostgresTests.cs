using System.Net;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T49-26 (E10.2, T49 task document 2.5), PostgreSQL: feedback calls that meet. Two calls at once
/// for one side, the same and different, make one row and one event, and answer 201 with 200 or
/// 409; both sides at once make two rows. A call that meets another transaction's row of its side
/// at the table's key answers from that row. No answer is a 500. The overlaps are forced: a
/// transaction holds what the calls need until they wait on it.
/// </summary>
public class DealFeedbackPostgresTests
{
    private const string Why = "Needs PostgreSQL's row locks and unique-index waits.";

    private static async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpClient party, Guid negotiation, bool wentThrough, string thumb)
    {
        using var response = await DealFeedbackSupport.GiveAsync(party, negotiation, wentThrough, thumb);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [PostgresOnlyFact(Why)]
    public async Task T49_26_TwoCallsAtOnce_ForOneSide_TheSameAnswer_OneRow_OneEvent_201And200()
    {
        await using var host = new PlatformTestHost();
        var deal = await DealFeedbackSupport.AgreedAsync(host);

        var answers = await AtOnceAsync(host, deal,
            () => SendAsync(deal.Buyer.Client, deal.Negotiation, true, "up"),
            () => SendAsync(deal.Buyer.Client, deal.Negotiation, true, "up"));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], answers.Select(a => a.Status).Order());
        Assert.Single(answers.Select(a => a.Text).Distinct());
        Assert.Equal(answers[0].Text, await DealFeedbackSupport.OwnAsync(deal.Buyer.Client, deal.Negotiation));
        Assert.Equal("a", Assert.Single(await DealFeedbackSupport.RowsAsync(host, deal.Negotiation)).Side);
        Assert.Single(await DealFeedbackSupport.EventsAsync(host, deal.Negotiation));
    }

    [PostgresOnlyFact(Why)]
    public async Task T49_26_TwoCallsAtOnce_ForOneSide_DifferentAnswers_TheFirstStays_201And409()
    {
        await using var host = new PlatformTestHost();
        var deal = await DealFeedbackSupport.AgreedAsync(host);

        var answers = await AtOnceAsync(host, deal,
            () => SendAsync(deal.Seller.Client, deal.Negotiation, true, "up"),
            () => SendAsync(deal.Seller.Client, deal.Negotiation, false, "down"));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], answers.Select(a => a.Status).Order());
        var kept = answers[0].Status == HttpStatusCode.Created;
        Assert.Contains("Feedback was already given.", answers[kept ? 1 : 0].Text, StringComparison.Ordinal);
        var row = Assert.Single(await DealFeedbackSupport.RowsAsync(host, deal.Negotiation));
        Assert.Equal(("b", kept, kept ? "up" : "down"), (row.Side, row.WentThrough, row.Thumb));
        Assert.Equal(answers[kept ? 0 : 1].Text, await DealFeedbackSupport.OwnAsync(deal.Seller.Client, deal.Negotiation));
        Assert.Single(await DealFeedbackSupport.EventsAsync(host, deal.Negotiation));
    }

    [PostgresOnlyFact(Why)]
    public async Task T49_26_BothSidesAtOnce_TwoRows_TwoEvents_Both201()
    {
        await using var host = new PlatformTestHost();
        var deal = await DealFeedbackSupport.AgreedAsync(host);

        var answers = await AtOnceAsync(host, deal,
            () => SendAsync(deal.Buyer.Client, deal.Negotiation, true, "down"),
            () => SendAsync(deal.Seller.Client, deal.Negotiation, false, "up"));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Created], answers.Select(a => a.Status));
        Assert.Equal(
            [("a", true, "down"), ("b", false, "up")],
            (await DealFeedbackSupport.RowsAsync(host, deal.Negotiation)).Select(f => (f.Side, f.WentThrough, f.Thumb)));
        Assert.Equal(
            new[] { deal.Buyer.Sub, deal.Seller.Sub }.Order(StringComparer.Ordinal),
            (await DealFeedbackSupport.EventsAsync(host, deal.Negotiation)).Select(e => e.ActorSub!).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The key refused all the same: another transaction has written the side's row, without the
    /// hold the engine's own calls take, and has not yet committed. The call sees no row, inserts its
    /// own and waits on the key. Committed, the call answers from the stored row (200 or 409) and
    /// keeps nothing of its own, no event either; rolled back, the call's own row is the first (201).
    /// </summary>
    [PostgresOnlyFact(Why)]
    public async Task T49_26_ACallThatMeetsAnUncommittedRowOfItsSide_AnswersFromWhatIsStored_Never500()
    {
        await using var host = new PlatformTestHost();
        foreach (var (commit, stored, expected) in new[]
                 {
                     (true, "up", HttpStatusCode.OK),
                     (true, "down", HttpStatusCode.Conflict),
                     (false, "up", HttpStatusCode.Created),
                 })
        {
            var deal = await DealFeedbackSupport.AgreedAsync(host);
            await using var held = await HoldAsync(host, db =>
            {
                db.DealFeedbacks.Add(DealFeedback.Create(deal.Negotiation, DealFeedback.SideA, wentThrough: true, stored, host.Clock.GetUtcNow()));
                return db.SaveChangesAsync();
            });

            var send = SendAsync(deal.Buyer.Client, deal.Negotiation, true, "up");
            await WaitUntilARequestWaitsOnARowLockAsync(host);
            if (commit)
                await held.Transaction.CommitAsync();
            else
                await held.Transaction.RollbackAsync();
            var (status, text) = await send;

            Assert.True(status == expected, $"commit {commit}, stored {stored}: {(int)status} {text}");
            var row = Assert.Single(await DealFeedbackSupport.RowsAsync(host, deal.Negotiation));
            Assert.Equal(("a", true, commit ? stored : "up"), (row.Side, row.WentThrough, row.Thumb));
            Assert.Equal(commit ? 0 : 1, (await DealFeedbackSupport.EventsAsync(host, deal.Negotiation)).Count);
        }
    }

    // ---- helpers ----

    /// <summary>Two calls that both wait on the negotiation's row before either goes on.</summary>
    private static async Task<(HttpStatusCode Status, string Text)[]> AtOnceAsync(
        PlatformTestHost host,
        AgreedDeal deal,
        Func<Task<(HttpStatusCode Status, string Text)>> first,
        Func<Task<(HttpStatusCode Status, string Text)>> second)
    {
        await using var held = await HoldAsync(host, db => db.Negotiations
            .Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version)));
        var sends = new[] { first(), second() };
        await WaitUntilARequestWaitsOnARowLockAsync(host, atLeast: 2);
        await held.Transaction.CommitAsync();
        return await Task.WhenAll(sends);
    }

    /// <summary>A transaction that holds a row, not yet committed.</summary>
    private sealed class Held(AsyncServiceScope scope, IDbContextTransaction transaction) : IAsyncDisposable
    {
        public IDbContextTransaction Transaction { get; } = transaction;

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await scope.DisposeAsync();
        }
    }

    private static async Task<Held> HoldAsync(PlatformTestHost host, Func<DealowareDbContext, Task<int>> write)
    {
        var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var transaction = await db.Database.BeginTransactionAsync();
        Assert.Equal(1, await write(db));
        return new Held(scope, transaction);
    }
}
