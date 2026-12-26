using System.Net;
using Dealoware.Domain.Platform;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T49-10, T49-11 (E10.1, E10.4, T49 task document 2.3), PostgreSQL: sets of power 4 that meet. A
/// bot's set against its participant's fall, sent at once 50 times and in both orders by force: the
/// bot never ends above its participant, and no answer is a 500. Two first sets of one subject at
/// once make one row. A listing whose owner the operator moves between the set's first read and its
/// hold is 404 with nothing stored, and the next set holds the new owner; a set that meets another
/// one's first row of its subject at the ratings' key is run once more and changes that row. The
/// overlaps are forced: a transaction holds the row the set needs until the set waits on it.
/// </summary>
public class RatingPostgresTests
{
    private const string Why = "Needs PostgreSQL's row locks and unique-index waits.";

    private static object Body(int score, string level) => new { score, level, reasons = new[] { "TEST reason" } };

    private static string ParticipantTarget(string sub) => $"/platform/participants/{sub}/rating";

    private static string BotTarget(Guid bot) => $"/platform/bots/{bot}/rating";

    private static string ListingTarget(Guid listing) => $"/platform/listings/{listing}/rating";

    private static async Task<HttpStatusCode> SetAsync(PlatformTestHost host, string target, int score, string level)
    {
        using var response = await SignedAsync(host, HttpMethod.Put, target, Body(score, level));
        return response.StatusCode;
    }

    private static Task<Rating?> RowAsync(PlatformTestHost host, string kind, Guid subject)
        => host.ReadAsync(db => db.Ratings.AsNoTracking().SingleOrDefaultAsync(r => r.Kind == kind && r.SubjectId == subject));

    // ---- T49-10: a bot's set and its participant's fall ----

    [PostgresOnlyFact(Why)]
    public async Task T49_10_ABotsSet_RacesItsParticipantsFall_50Rounds_TheBotNeverEndsAbove()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = (await CreateBotAsync(host, sub)).BotId;
        var (before, after) = (0, 0);
        for (var round = 0; round < 50; round++)
        {
            Assert.Equal(HttpStatusCode.OK, await SetAsync(host, ParticipantTarget(sub), 990, RatingLevels.Trusted));
            Assert.Equal(HttpStatusCode.OK, await SetAsync(host, BotTarget(bot), 100, RatingLevels.Low));

            // The one sent first changes with the round, so both orders occur.
            var fall = () => SetAsync(host, ParticipantTarget(sub), 10, RatingLevels.Low);
            var rise = () => SetAsync(host, BotTarget(bot), 700, RatingLevels.Trusted);
            var sends = round % 2 == 0 ? new[] { fall(), rise() } : [rise(), fall()];
            var answers = await Task.WhenAll(sends);
            var (fallen, risen) = round % 2 == 0 ? (answers[0], answers[1]) : (answers[1], answers[0]);

            Assert.Equal(HttpStatusCode.OK, fallen);
            Assert.True(risen is HttpStatusCode.OK or HttpStatusCode.Conflict, $"round {round}: {(int)risen}");
            _ = risen == HttpStatusCode.OK ? before++ : after++;
            Assert.Equal(RatingLevels.Low, (await RowAsync(host, Rating.KindParticipant, id))!.Level);
            var row = (await RowAsync(host, Rating.KindBot, bot))!;
            // Taken before the fall, it fell with it and kept its score; sent after it, it was refused.
            Assert.Equal((RatingLevels.Low, risen == HttpStatusCode.OK ? 700 : 100), (row.Level, row.Score));
        }

        Assert.Equal(50, before + after);
    }

    [PostgresOnlyFact(Why)]
    public async Task T49_10_InBothOrders_ByForce_TheBotStandsAtItsParticipantsNewLevel()
    {
        await using var host = new PlatformTestHost();
        foreach (var fallFirst in new[] { true, false })
        {
            var (sub, id) = await CreateParticipantAsync(host);
            var bot = (await CreateBotAsync(host, sub)).BotId;
            Assert.Equal(HttpStatusCode.OK, await SetAsync(host, ParticipantTarget(sub), 990, RatingLevels.Trusted));
            Assert.Equal(HttpStatusCode.OK, await SetAsync(host, BotTarget(bot), 100, RatingLevels.Low));

            // The participant's row held, both sets wait on it, in the order they were sent
            // (PostgreSQL gives a row's lock in the order of the waiting).
            await using var held = await HoldParticipantAsync(host, id);
            var fall = () => SetAsync(host, ParticipantTarget(sub), 10, RatingLevels.Low);
            var rise = () => SetAsync(host, BotTarget(bot), 700, RatingLevels.Trusted);
            var first = fallFirst ? fall() : rise();
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host);
            var second = fallFirst ? rise() : fall();
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host, atLeast: 2);
            await held.Transaction.CommitAsync();
            var answers = await Task.WhenAll(first, second);

            Assert.Equal(
                fallFirst ? [HttpStatusCode.OK, HttpStatusCode.Conflict] : [HttpStatusCode.OK, HttpStatusCode.OK],
                answers);
            var row = (await RowAsync(host, Rating.KindBot, bot))!;
            Assert.Equal((RatingLevels.Low, fallFirst ? 100 : 700), (row.Level, row.Score));
        }
    }

    // ---- T49-11: first sets that meet ----

    [PostgresOnlyFact(Why)]
    public async Task T49_11_TwoFirstSetsOfOneSubject_AtOnce_MakeOneRow_BothAnswered200()
    {
        await using var host = new PlatformTestHost();
        for (var round = 0; round < 5; round++)
        {
            var (sub, id) = await CreateParticipantAsync(host);
            var bot = await CreateBotAsync(host, sub);
            using var client = KeyClient(host, bot.ApiKey);
            var listing = await ListingTestHarness.CreateIdAsync(client);
            foreach (var (kind, subject, target) in new[]
                     {
                         (Rating.KindParticipant, id, ParticipantTarget(sub)),
                         (Rating.KindBot, bot.BotId, BotTarget(bot.BotId)),
                         (Rating.KindListing, listing, ListingTarget(listing)),
                     })
            {
                var answers = await Task.WhenAll(SetAsync(host, target, 301, RatingLevels.New), SetAsync(host, target, 302, RatingLevels.New));

                Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], answers);
                var row = Assert.Single(await host.ReadAsync(db => db.Ratings.AsNoTracking().Where(r => r.SubjectId == subject).ToListAsync()));
                // The second changed the first one's row.
                Assert.Equal((kind, 1u), (row.Kind, row.Version));
                Assert.Contains(row.Score, new[] { 301, 302 });
            }
        }
    }

    [PostgresOnlyFact(Why)]
    public async Task T49_11_AListingMovedBetweenTheFirstReadAndTheHold_Is404_WithNothingStored_AndTheNextSetHoldsTheNewOwner()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var (newSub, newId) = await CreateParticipantAsync(host);
        using var client = KeyClient(host, (await CreateBotAsync(host, sub)).ApiKey);
        var listing = await ListingTestHarness.CreateIdAsync(client);

        // The set finds the listing's owner and waits on the owner's row; the operator's move
        // commits meanwhile.
        var call = Sign(host, HttpMethod.Put, ListingTarget(listing), Body(500, RatingLevels.Known));
        await using (var held = await HoldParticipantAsync(host, id))
        {
            var send = SendAsync(host, call);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host);
            using (var moved = await NegotiationDealHelper.OwnerMoveAsync(host, listing, newSub, await SpeedTestSupport.AdminSessionAsync(host)))
                Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());
            await held.Transaction.CommitAsync();
            using var response = await send;

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }

        Assert.Null(await RowAsync(host, Rating.KindListing, listing));
        var nonce = PlatformSignatureTests.Part(call.Header, "n");
        Assert.Equal(PlatformUse.NotFound, await host.ReadAsync(db => db.PlatformUses.Where(u => u.Nonce == nonce).Select(u => u.Outcome).SingleAsync()));

        // The next set waits on the new owner's row, and on it alone.
        await using (var held = await HoldParticipantAsync(host, id))
            Assert.Equal(HttpStatusCode.OK, await SetAsync(host, ListingTarget(listing), 500, RatingLevels.Known));
        await using (var held = await HoldParticipantAsync(host, newId))
        {
            var send = SetAsync(host, ListingTarget(listing), 501, RatingLevels.Known);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host);
            await held.Transaction.CommitAsync();
            Assert.Equal(HttpStatusCode.OK, await send);
        }

        Assert.Equal(501, (await RowAsync(host, Rating.KindListing, listing))!.Score);
        Assert.Equal(newId, await host.ReadAsync(db => db.PlatformUses.Where(u => u.ArtifactId == listing && u.Outcome == PlatformUse.Done).Select(u => u.ParticipantId).Distinct().SingleAsync()));
    }

    [PostgresOnlyFact(Why)]
    public async Task T49_11_ASetThatMeetsAnothersFirstRowOfItsSubject_IsRunOnceMore_200_WithOneRow()
    {
        await using var host = new PlatformTestHost();
        foreach (var commit in new[] { true, false })
        {
            var (sub, _) = await CreateParticipantAsync(host);
            using var client = KeyClient(host, (await CreateBotAsync(host, sub)).ApiKey);
            var listing = await ListingTestHarness.CreateIdAsync(client);

            // Another set's first row of the listing, written and not yet committed (it holds
            // another participant, as after an owner move): the call sees no row, inserts its own
            // and waits on the key.
            await using var held = await HoldAsync(host, db =>
            {
                db.Ratings.Add(Rating.Create(Rating.KindListing, listing, 111, RatingLevels.Low, ["TEST the other set's"], host.Clock.GetUtcNow()));
                return db.SaveChangesAsync();
            });
            var call = Sign(host, HttpMethod.Put, ListingTarget(listing), Body(500, RatingLevels.Known));
            var send = SendAsync(host, call);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host);
            if (commit)
                await held.Transaction.CommitAsync();
            else
                await held.Transaction.RollbackAsync();
            using var response = await send;

            Assert.False((await JsonOf(response, HttpStatusCode.OK)).GetProperty("repeat").GetBoolean());
            var row = Assert.Single(await host.ReadAsync(db => db.Ratings.AsNoTracking().Where(r => r.SubjectId == listing).ToListAsync()));
            // The other's row changed when it was committed; the call's own first row when it was not.
            Assert.Equal((500, RatingLevels.Known, commit ? 1u : 0u), (row.Score, row.Level, row.Version));
            Assert.Equal(["TEST reason"], row.Reasons);
            var nonce = PlatformSignatureTests.Part(call.Header, "n");
            var use = Assert.Single(await host.ReadAsync(db => db.PlatformUses.AsNoTracking().Where(u => u.Nonce == nonce).ToListAsync()));
            Assert.Equal((PlatformUse.Done, (Guid?)listing), (use.Outcome, use.ArtifactId));
        }
    }

    // ---- helpers ----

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

    private static Task<Held> HoldParticipantAsync(PlatformTestHost host, Guid id)
        => HoldAsync(host, db => db.Participants.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version)));
}
