using System.Data.Common;
using System.Net;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §4.3, §5 and §13 (E3.13): one reservation holding an item at a time, the accept as
/// one database step, and two accepts on one single item at once. T13-09 to T13-12; T13-11 on
/// PostgreSQL only, the others on both databases.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealOneAtATimeTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealOneAtATimeTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T13-09: the database's rule --------------------------------------------------------

    [Fact]
    public async Task T13_09_ASecondHoldingReservation_IsRefusedByTheDatabase_ReleasedRowsAreNotLimited()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);

        // Released rows: any number of them beside one holding row.
        for (var i = 0; i < 2; i++)
        {
            var released = await HoldAsync(deal.Listing, deal.Negotiation, deal.Offer);
            await ReadAsync(_factory, db => db.ListingReservations.Where(r => r.Id == released)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReleasedAt, DateTimeOffset.UtcNow)));
        }

        await HoldAsync(deal.Listing, deal.Negotiation, deal.Offer);

        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => HoldAsync(deal.Listing, other.Negotiation, other.Offer));
        Assert.True(Dealoware.Infrastructure.Persistence.DatabaseErrors.IsUniqueViolation(refused), refused.ToString());

        var rows = await ReservationsAsync(_factory, deal.Listing);
        Assert.Equal(3, rows.Count);
        Assert.Single(rows, r => r.ReleasedAt is null);
    }

    [Fact]
    public async Task T13_09_AnAcceptWhoseReservationMeetsTheIndex_409Row5_NothingOfItSaved()
    {
        var deal = await DealAsync(_factory);
        var holder = await AnotherSideAsync(_factory, deal);
        var before = await SnapshotAsync(_factory, deal.Listing);
        var hook = new BeforeInsertInto(
            ListingReservation.TableName,
            $"INSERT INTO \"ListingReservations\" (\"Id\", \"ArtifactId\", \"NegotiationId\", \"OfferId\", \"Reason\", \"ReservedAt\", \"ReleasedAt\") "
            + $"VALUES ('{G(Guid.NewGuid())}', '{G(deal.Listing)}', '{G(holder.Negotiation)}', '{G(holder.Offer)}', 0, '2026-12-03T10:00:00.0000000Z', NULL)");
        await using var host = WithInterceptor(hook);
        using var buyer = ClientOf(host, deal.Buyer);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        Assert.Equal(1, hook.Ran);
        await AssertRefusedAsync(accept, AgreedElsewhere);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
    }

    [Fact]
    public async Task T13_09_AUniqueViolationOfAnotherIndex_TheContactGrants_IsNotCaught_500_NothingOfItSaved()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        var before = await SnapshotAsync(_factory, deal.Listing);
        var hook = new BeforeInsertInto(
            "AcceptGrants",
            "INSERT INTO \"AcceptGrants\" (\"Id\", \"OfferId\", \"NegotiationId\", \"GrantorSub\", \"GranteeSub\", \"CreatedAt\") "
            + $"VALUES ('{G(Guid.NewGuid())}', '{G(deal.Offer)}', '{G(deal.Negotiation)}', '{deal.Buyer.Sub}', '{deal.Owner.Sub}', '2026-12-03T10:00:00.0000000Z')");
        await using var host = WithInterceptor(hook);
        using var buyer = ClientOf(host, deal.Buyer);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        Assert.Equal(1, hook.Ran);
        Assert.Equal(HttpStatusCode.InternalServerError, accept.StatusCode);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
    }

    // ---- T13-10: one database step ---------------------------------------------------------

    [Fact]
    public async Task T13_10_AFaultAtTheCommit_AfterEveryStatement_LeavesEverythingAsItWas_InTheOrderOfSection43()
    {
        var deal = await DealAsync(_factory);
        var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        var other = await AnotherSideAsync(_factory, deal);
        var lapsedBuyer = await RegisterAsync(_factory, "lapsed");
        var lapsed = await StartEndingAsync(lapsedBuyer.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(1));
        await CreatedIdAsync(PlaceAsync(deal.Owner.Client, lapsed, 200m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var before = await SnapshotAsync(_factory, deal.Listing);
        var fault = new FaultAtTheAcceptsCommit();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<Dealoware.Infrastructure.Persistence.DealowareDbContext>(o => o.AddInterceptors(fault))));
        using var buyer = ClientOf(host, deal.Buyer);

        _factory.CommandCounter.Reset();
        using var accept = await AcceptAsync(buyer, deal.Offer);
        var statements = _factory.CommandCounter.Statements;

        Assert.Equal(1, fault.Ran);
        Assert.Equal(HttpStatusCode.InternalServerError, accept.StatusCode);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, other.Negotiation)).Status);
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, buyersOwn)).Status);

        // The order of section 4.3, read from the statements sent.
        var claim = Index(statements, s => Regex.IsMatch(s, "^UPDATE \"Artifacts\" AS "));
        Assert.True(claim >= 0, "No claim of the listing row:\n" + string.Join("\n---\n", statements));
        Assert.DoesNotContain(statements.Take(claim), IsWrite);
        var agree = Index(statements, s => s.StartsWith("UPDATE \"Negotiations\"", StringComparison.Ordinal), after: claim);
        var listingSave = Index(statements, s => s.Contains("UPDATE \"Artifacts\" SET", StringComparison.Ordinal), after: claim);
        var reservation = Index(statements, s => s.Contains("INSERT INTO \"ListingReservations\"", StringComparison.Ordinal), after: claim);
        var pause = Index(statements, s => s.StartsWith("UPDATE \"Negotiations\"", StringComparison.Ordinal), after: reservation);
        var offerWrite = Index(statements, s => s.StartsWith("UPDATE \"Offers\"", StringComparison.Ordinal), after: pause);
        var grants = Index(statements, s => s.Contains("INSERT INTO \"AcceptGrants\"", StringComparison.Ordinal), after: claim);
        Assert.True(agree > claim, $"agree {agree}, claim {claim}");
        Assert.True(listingSave > agree, $"listing save {listingSave}, agree {agree}");
        Assert.True(reservation >= listingSave, $"reservation {reservation}, listing save {listingSave}");
        Assert.True(pause > reservation, $"pause {pause}, reservation {reservation}");
        Assert.True(offerWrite > pause, $"offer write {offerWrite}, pause {pause}");
        Assert.True(grants > offerWrite, $"grants {grants}, offer write {offerWrite}");

        // The two grants are the last writes, saved with the move's offer history entries (T16,
        // E3.7: the lapsed negotiation's offer and the buyer's own cancelled, the offer accepted),
        // its events and the signed deal (T17): nothing but those inserts from the first grant on.
        // Npgsql may send the inserts in one command, so the writes are counted within each
        // command text.
        var writesFromTheGrants = statements.Skip(grants).SelectMany(WritesIn).ToList();
        Assert.Equal(2, writesFromTheGrants.Count(w => w.StartsWith("INSERT INTO \"AcceptGrants\"", StringComparison.Ordinal)));
        Assert.Equal(3, writesFromTheGrants.Count(w => w.StartsWith("INSERT INTO \"OfferHistory\"", StringComparison.Ordinal)));
        Assert.Equal(1, writesFromTheGrants.Count(w => w.StartsWith("INSERT INTO \"DealRecords\"", StringComparison.Ordinal)));
        Assert.Contains(writesFromTheGrants, w => w.StartsWith("INSERT INTO \"EngineEvents\"", StringComparison.Ordinal));
        string[] saved = ["INSERT INTO \"AcceptGrants\"", "INSERT INTO \"OfferHistory\"", "INSERT INTO \"DealRecords\"", "INSERT INTO \"EngineEvents\""];
        Assert.All(writesFromTheGrants, w => Assert.True(saved.Any(t => w.StartsWith(t, StringComparison.Ordinal)), w));

        // The entries rolled back with the move: only the places' entries are there.
        Assert.All(
            await ReadAsync(_factory, db => db.OfferHistory.Where(e => e.NegotiationId == deal.Negotiation || e.NegotiationId == lapsed).Select(e => e.Action).ToListAsync()),
            a => Assert.Equal(OfferHistoryEntry.Placed, a));
    }

    // ---- Review: a lapsed negotiation soft-deleted before its expiry is never written ----------

    [Fact]
    public async Task T13_10_ALapsedNegotiationSoftDeletedBeforeTheAcceptExpiresIt_IsNotWritten_ItsOfferStaysOpen()
    {
        var deal = await DealAsync(_factory);
        var lapsedBuyer = await RegisterAsync(_factory, "lapsed");
        var lapsed = await StartEndingAsync(lapsedBuyer.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(1));
        var lapsedOffer = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, lapsed, 200m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var offerVersion = (await OfferAsync(_factory, lapsedOffer)).Version;
        var negotiationVersion = (await NegotiationAsync(_factory, lapsed)).Version;

        // The operator's soft delete lands after the accept read the lapsed ones, before it expires them.
        var hook = new BeforeFirst(
            text => text.StartsWith("UPDATE \"Negotiations\"", StringComparison.Ordinal)
                    && Regex.IsMatch(text, "\"EndsAt\" <= "),
            $"UPDATE \"Negotiations\" SET \"DeletedAt\" = '2026-12-03T10:00:00.0000000Z' WHERE \"Id\" = '{G(lapsed)}'");
        await using var host = WithInterceptor(hook);
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.Equal(1, hook.Ran);
        var negotiation = await NegotiationAsync(_factory, lapsed);
        Assert.NotNull(negotiation.DeletedAt);
        Assert.Equal(NegotiationStatus.Open, negotiation.Status);
        Assert.Equal(negotiationVersion, negotiation.Version);
        var offer = await OfferAsync(_factory, lapsedOffer);
        Assert.Equal(OfferStatus.Open, offer.Status);
        Assert.Equal(offerVersion, offer.Version);
    }

    // ---- T13-11: two accepts at once, on PostgreSQL ------------------------------------------

    [PostgresOnlyFact]
    public async Task T13_11_PostgresParallel_TwoAcceptsInTwoNegotiationsOfOneSingleItem_OneWins_TheOtherIsTold()
    {
        for (var round = 0; round < 20; round++)
        {
            var deal = await DealAsync(_factory);
            var other = await AnotherSideAsync(_factory, deal);

            var first = AcceptAsync(deal.Buyer.Client, deal.Offer);
            var second = AcceptAsync(other.Buyer.Client, other.Offer);
            using var a = await first;
            using var b = await second;

            var outcomes = new[] { (Response: a, Side: deal.First), (Response: b, Side: other) };
            var winner = Assert.Single(outcomes, o => o.Response.StatusCode == HttpStatusCode.OK);
            var loser = Assert.Single(outcomes, o => o.Response.StatusCode != HttpStatusCode.OK);
            var loserResponse = loser.Response;

            // The loser read its negotiation before the winner committed (row 5), or after it,
            // as Paused (row 3): either way it is told the item was agreed elsewhere.
            var text = await loserResponse.Content.ReadAsStringAsync();
            Assert.True(loserResponse.StatusCode == HttpStatusCode.Conflict, $"round {round}: {(int)loserResponse.StatusCode} {text}");
            var message = System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("error").GetString();
            Assert.True(message is AgreedElsewhere or PausedRefusal, $"round {round}: {text}");

            await AssertOneDealAsync(deal.Listing, winner.Side, loser.Side);
        }
    }

    [PostgresOnlyFact]
    public async Task T13_11_PostgresLive_TheSecondWaitsOnTheListingRowWhileTheFirstHoldsIt_ThenRow5()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            second = AcceptAsync(other.Buyer.Client, other.Offer);
            await WaitUntilARequestWaitsAtAsync(_factory, ListingRowClaim);
            Assert.False(second.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.NotNull(second);
        using (var refused = await second)
            await AssertRefusedAsync(refused, AgreedElsewhere);
        await AssertOneDealAsync(deal.Listing, deal.First, other);
    }

    // ---- T13-12: the same, by hooks, on both databases --------------------------------------

    [Fact]
    public async Task T13_12_TheSecondAcceptPassesItsPreChecks_TheFirstCommits_ThenTheSecond409Row5_NothingOfItSaved()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var landed = 0;
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
        {
            landed++;
            await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        });
        using var secondBuyer = ClientOf(host, other.Buyer);
        var otherOfferBefore = RowOf(await OfferAsync(_factory, other.Offer));

        using var second = await AcceptAsync(secondBuyer, other.Offer);

        Assert.Equal(1, landed);
        await AssertRefusedAsync(second, AgreedElsewhere);
        await AssertOneDealAsync(deal.Listing, deal.First, other);
        Assert.Equal(otherOfferBefore, RowOf(await OfferAsync(_factory, other.Offer)));
    }

    // ---- Support ----

    /// <summary>One holding reservation, for the winner; one Agreed, one Paused; grants for the winner only.</summary>
    private async Task AssertOneDealAsync(Guid listing, Side winner, Side loser)
    {
        var reservation = Assert.Single(await ReservationsAsync(_factory, listing));
        Assert.Null(reservation.ReleasedAt);
        Assert.Equal(winner.Negotiation, reservation.NegotiationId);
        Assert.Equal(winner.Offer, reservation.OfferId);
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, listing)).StoredStatus);
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, winner.Negotiation)).Status);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, loser.Negotiation)).Status);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, winner.Offer)).Status);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, loser.Offer)).Status);
        Assert.Equal(2, await GrantCountOfNegotiationAsync(_factory, winner.Negotiation));
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, loser.Negotiation));
    }

    private Task<Guid> HoldAsync(Guid listing, Guid negotiation, Guid offer)
        => ReadAsync(_factory, async db =>
        {
            var row = ListingReservation.Hold(listing, negotiation, offer, ReservationReason.ListingKind, DateTimeOffset.UtcNow);
            db.ListingReservations.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });

    private WebApplicationFactory<Program> WithInterceptor(IInterceptor interceptor)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<Dealoware.Infrastructure.Persistence.DealowareDbContext>(o => o.AddInterceptors(interceptor))));

    private static string G(Guid g) => g.ToString("D").ToUpperInvariant();

    private static int Index(IReadOnlyList<string> statements, Func<string, bool> match, int after = -1)
    {
        for (var i = after + 1; i < statements.Count; i++)
        {
            if (match(statements[i]))
                return i;
        }

        Assert.Fail("A statement is missing:\n" + string.Join("\n---\n", statements.Skip(after + 1)));
        return -1;
    }

    private static bool IsWrite(string sql)
        => Regex.IsMatch(sql, "^(UPDATE|INSERT|DELETE)", RegexOptions.Multiline);

    /// <summary>Each write within one command text (a batch may hold several), from its verb to the end of its line.</summary>
    private static IEnumerable<string> WritesIn(string sql)
        => Regex.Matches(sql, @"^(UPDATE|INSERT|DELETE)[^\r\n]*", RegexOptions.Multiline).Select(m => m.Value);

    /// <summary>
    /// Once, just before the first statement that inserts into <paramref name="table"/>, runs
    /// <paramref name="sql"/> on the same connection and in the same transaction: a row that
    /// the request's own insert then meets.
    /// </summary>
    private sealed class BeforeInsertInto(string table, string sql)
        : BeforeFirst(text => text.Contains($"INSERT INTO \"{table}\"", StringComparison.Ordinal), sql);

    /// <summary>
    /// Once, just before the first statement whose text <paramref name="matches"/>, runs
    /// <paramref name="sql"/> on the same connection and in the same transaction.
    /// </summary>
    private class BeforeFirst(Func<string, bool> matches, string sql) : DbCommandInterceptor
    {
        private int _ran;

        public int Ran => Volatile.Read(ref _ran);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await RunAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await RunAsync(command, cancellationToken);
            return result;
        }

        private async Task RunAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (!matches(command.CommandText) || Interlocked.Exchange(ref _ran, 1) == 1)
            {
                return;
            }

            await using var insert = command.Connection!.CreateCommand();
            insert.Transaction = command.Transaction;
            insert.CommandText = sql;
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Throws at the commit of the accept's transaction (the one that inserted contact grants),
    /// after the unit of work's final save: every statement has run.
    /// </summary>
    private sealed class FaultAtTheAcceptsCommit : DbTransactionInterceptor
    {
        private int _ran;

        public int Ran => Volatile.Read(ref _ran);

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } db && db.ChangeTracker.Entries<AcceptGrant>().Any())
            {
                Interlocked.Increment(ref _ran);
                throw new InvalidOperationException("A fault forced at the accept's commit.");
            }

            return ValueTask.FromResult(result);
        }
    }
}
