using System.Collections.Concurrent;
using System.Data.Common;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Dealoware.SearchProof;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11-60 (spec §10.2, corrected after the speed proof, T11g): on PostgreSQL the search's find
/// and loads run in one read-only transaction that sets, for it alone, the read-ahead and the
/// memory of a sort, bitmap or hash. Each statement runs under them; nothing is left on the
/// pooled connection, after an answer or after a time-limit cancel; on SQLite nothing changes.
/// work_mem is the engine's setting (<see cref="ListingSearchOptions"/>), read from it at a
/// value other than the default too. At most the gate's places of searches read at once, and
/// the wait for a place counts against the time limit. The PostgreSQL CI job runs this class
/// by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchSettingsTests
{
    private const string PostgresOnly = "Reads the settings of the search's statements on PostgreSQL; DB_HOST is not set.";

    private const string Caller = "participant:settings-caller";

    /// <summary>The server's own values of the settings, of read only, of the hash memory, of the parallel workers and of JIT, in PostgreSQL 16.</summary>
    private static readonly (string ReadAhead, string WorkMem, string ReadOnly, string HashMem, string Parallel, string Jit) ServerDefaults = ("1", "4MB", "off", "2", "2", "on");

    /// <summary>The search's values, with the work_mem of the engine's setting.</summary>
    private static (string ReadAhead, string WorkMem, string ReadOnly, string HashMem, string Parallel, string Jit) SearchSettings(int workMemMegabytes)
        => ("64", workMemMegabytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + "MB", "on", "1", "0", "off");

    /// <summary>The places of the gate in the gate tests: not the default, so a gate sized by a constant would show.</summary>
    private const int Places = 4;

    [Fact]
    public void T11g_TheSettingsAreTheNamedValues_SentAsFixedText()
    {
        Assert.Equal(64, ListingSearchStore.SearchReadAhead);
        Assert.Equal(1, ListingSearchStore.SearchHashMemMultiplier);
        foreach (var workMem in new[] { 16, 32, 64 })
        {
            Assert.Equal(
                "SET TRANSACTION READ ONLY; SET LOCAL effective_io_concurrency = 64; SET LOCAL work_mem = '" + workMem + "MB'; SET LOCAL hash_mem_multiplier = 1; "
                + "SET LOCAL max_parallel_workers_per_gather = 0; SET LOCAL jit = off",
                ListingSearchStore.SearchSettingsSql(workMem));
        }

        // Only a whole number in range is ever written into the text, whatever made the options.
        Assert.Throws<ArgumentOutOfRangeException>(() => ListingSearchStore.SearchSettingsSql(15));
        Assert.Throws<ArgumentOutOfRangeException>(() => ListingSearchStore.SearchSettingsSql(65));
        Assert.Throws<ArgumentOutOfRangeException>(() => ListingSearchStore.SearchSettingsSql(-1));

        // A store made without settings takes the defaults; with them, their work_mem.
        using var db = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.Equal(ListingSearchStore.SearchSettingsSql(16), new ListingSearchStore(db).SettingsSql);
        Assert.Equal(ListingSearchStore.SearchSettingsSql(48), new ListingSearchStore(db, null, new ListingSearchOptions { WorkMemMegabytes = 48 }).SettingsSql);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_EachStatementOfTheFindAndTheLoads_RunsInOneReadOnlyTransaction_UnderTheSettings_AtTheDefaultWorkMem()
        => await EachStatementRunsUnderTheSettings("dealoware_ci_listing_search_settings_each", options: null, expectedWorkMem: 16);

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_EachStatementOfTheFindAndTheLoads_RunsUnderTheWorkMemOfTheEngineSetting_NotADefault()
        => await EachStatementRunsUnderTheSettings(
            "dealoware_ci_listing_search_settings_each_32", new ListingSearchOptions { Places = 3, WorkMemMegabytes = 32 }, expectedWorkMem: 32);

    private static async Task EachStatementRunsUnderTheSettings(string name, ListingSearchOptions? options, int expectedWorkMem)
    {
        await using var database = await SeededAsync(name);
        var watch = new SettingsWatch();
        var requests = new[]
        {
            new ListingSearchRequest("lamp"),
            new ListingSearchRequest("lamp", Sort: "best"),
            new ListingSearchRequest("lamp red", Limit: 5),
            new ListingSearchRequest("rare"),
            new ListingSearchRequest("lamp", State: "TX", Category: "goods"),
            new ListingSearchRequest("lamp", ValueUnit: "USD", ValueMin: "10", TimeFrom: "2025-01-01T00:00:00Z"),
        };

        foreach (var request in requests)
        {
            watch.Clear();
            await using var db = database.Context(watch);
            var store = new ListingSearchStore(db, new ListingSearchGate(options?.Places ?? ListingSearchOptions.DefaultPlaces), options);
            var search = new ListingSearch(new ArtifactRepository(db, store), ListingSearchTimeLimit.Default, NullLoggerFactory.Instance);
            var result = await search.SearchAsync(Caller, request, CancellationToken.None);
            Assert.Equal(ListingSearchOutcome.Found, result.Outcome);
            Assert.NotEmpty(result.Listings);

            var seen = watch.Seen;
            var reads = seen.Where(s => !s.Sql.Contains("unnest(@words::text[])", StringComparison.Ordinal)).ToList();
            // The find, and the loads of the page (these listings have no entities, so the loads
            // of entities' properties may not be sent).
            Assert.Single(reads, s => SlowSearchStatements.IsFind(s.Sql));
            Assert.Contains(reads, s => SlowSearchStatements.IsLoad(s.Sql));
            Assert.True(reads.Count >= 4, $"{request.Q}: {reads.Count} statements.");
            Assert.All(reads, s => Assert.Equal(SearchSettings(expectedWorkMem), s.Settings));
            Assert.Single(reads.Select(s => s.Transaction).Distinct());
            Assert.All(reads, s => Assert.NotNull(s.Transaction));

            // Statement 1 reads no table and runs before the transaction, with the server's own values.
            var ask = Assert.Single(seen, s => s.Sql.Contains("unnest(@words::text[])", StringComparison.Ordinal));
            Assert.Null(ask.Transaction);
            Assert.Equal(ServerDefaults, ask.Settings);
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_NothingIsLeftOnThePooledConnection_AfterASearch_ForTheNextCommand()
    {
        // One connection in the pool, and no reset when it goes back: what the search leaves,
        // the next use of the connection sees.
        const string name = "dealoware_ci_listing_search_settings_pool";
        await using var database = await SeededAsync(name);
        var watch = new SettingsWatch();
        await using (var db = PoolOfOne(name, watch))
        {
            var result = await Search(db).SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None);
            Assert.Equal(ListingSearchOutcome.Found, result.Outcome);
        }

        var searchBackend = Assert.Single(watch.Seen.Select(s => s.Backend).Distinct());
        await using var next = PoolOfOne(name);
        var (backend, settings, inTransaction) = await StateAsync(next);
        Assert.Equal(searchBackend, backend);
        Assert.Equal(ServerDefaults, settings);
        Assert.False(inTransaction);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_ATimeLimitCancel_RollsTheTransactionBack_AndLeavesTheConnectionClean()
    {
        const string name = "dealoware_ci_listing_search_settings_cancel";
        await using var database = await SeededAsync(name);
        var slow = new SlowSearchStatements { Find = TimeSpan.FromSeconds(5) };
        var watch = new SettingsWatch();
        await using (var db = PoolOfOne(name, watch, slow))
        {
            var search = new ListingSearch(new ArtifactRepository(db), new ListingSearchTimeLimit(TimeSpan.FromMilliseconds(400)), NullLoggerFactory.Instance);
            var started = DateTime.UtcNow;
            var result = await search.SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None);
            Assert.Equal(ListingSearchOutcome.TimeLimitReached, result.Outcome);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4), "The answer waited for the slow statement.");
        }

        // The slow statement ran inside the search's transaction, under its settings.
        Assert.Contains(watch.Seen, s => s.Transaction is not null && s.Settings == SearchSettings(ListingSearchOptions.DefaultWorkMemMegabytes));
        var searchBackend = Assert.Single(watch.Seen.Select(s => s.Backend).Distinct());

        // The same connection, next: no transaction left (aborted or not), the server's values,
        // and nothing of the search still running on the server.
        await using var next = PoolOfOne(name);
        var (backend, settings, inTransaction) = await StateAsync(next);
        Assert.Equal(searchBackend, backend);
        Assert.Equal(ServerDefaults, settings);
        Assert.False(inTransaction);
        Assert.Equal(1, await ScalarAsync<int>(next, "SELECT 1"));
        await using var server = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString("postgres"));
        await server.OpenAsync();
        await using var running = new NpgsqlCommand(
            $"SELECT count(*) FROM pg_stat_activity WHERE pid = {backend} AND state <> 'idle'", server);
        Assert.Equal(0L, (long)(await running.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task T11g_OnSqlite_NoTransactionIsOpened_AndNoSettingIsSent()
    {
        if (ListingSearchDatabase.OnPostgres)
            return;

        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_ci_listing_search_settings_sqlite");
        var counter = new ListingSearchTransactionCounter();
        var commands = new CountingDbCommandInterceptor();
        await using var db = database.Context(counter, commands);
        var result = await Search(db).SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None);
        Assert.Equal(ListingSearchOutcome.Found, result.Outcome);
        Assert.Contains(commands.Statements, SlowSearchStatements.IsFind);
        Assert.Equal(0, counter.Count);
        Assert.DoesNotContain(commands.Statements, s => s.Contains("SET ", StringComparison.Ordinal));
    }

    // ---- The gate: at most its places of searches read PostgreSQL at once ---------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_OneSearchMoreThanThePlaces_WaitsForAPlace_ThenIsAnswered()
    {
        await using var database = await SeededAsync("dealoware_ci_listing_search_settings_gate");
        var gate = new ListingSearchGate(Places);
        var hold = new HoldFinds(TimeSpan.FromMilliseconds(800));
        var started = DateTime.UtcNow;
        var results = await Task.WhenAll(Enumerable.Range(0, Places + 1).Select(_ => GatedSearchAsync(database, gate, hold, TimeSpan.FromSeconds(10))));

        Assert.All(results, r => Assert.Equal(ListingSearchOutcome.Found, r.Result.Outcome));
        Assert.Equal(Places, hold.MostAtOnce);
        // The one more waited for a place: it ended a hold after the others.
        Assert.True(results.Max(r => r.Ended) - started >= TimeSpan.FromMilliseconds(1500), "No search waited for a place.");
        Assert.Equal(Places, gate.Free);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_OneSearchMoreThatGetsAPlaceTooLate_IsRefusedAtTheLimit_AndThePlacesAreAllGivenBack()
    {
        await using var database = await SeededAsync("dealoware_ci_listing_search_settings_gate_limit");
        var gate = new ListingSearchGate(Places);
        var hold = new HoldFinds(TimeSpan.FromMilliseconds(1200));
        var results = await Task.WhenAll(Enumerable.Range(0, Places + 1).Select(_ => GatedSearchAsync(database, gate, hold, TimeSpan.FromMilliseconds(2000))));

        Assert.Equal(Places, results.Count(r => r.Result.Outcome == ListingSearchOutcome.Found));
        Assert.Equal(1, results.Count(r => r.Result.Outcome == ListingSearchOutcome.TimeLimitReached));
        Assert.Equal(Places, hold.MostAtOnce);
        Assert.Equal(Places, gate.Free);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_TheWaitForAPlace_CountsAgainstTheTimeLimit_TheSearchIsRefusedAtItsLimit_WithItsFindNeverSent()
    {
        // Every place is held 3 s by searches with a long limit; one more, with a limit of 1 s,
        // must be refused near 1 s, while it still waits for a place: before its find is sent,
        // and not when a place comes free at 3 s.
        await using var database = await SeededAsync("dealoware_ci_listing_search_settings_gate_wait");
        var gate = new ListingSearchGate(Places);
        var hold = new HoldFinds(TimeSpan.FromSeconds(3));
        var holders = Enumerable.Range(0, Places).Select(_ => GatedSearchAsync(database, gate, hold, TimeSpan.FromSeconds(20))).ToList();
        var waited = DateTime.UtcNow;
        while (hold.Now < Places)
        {
            Assert.True(DateTime.UtcNow - waited < TimeSpan.FromSeconds(10), "The holders did not all reach their find.");
            await Task.Delay(10);
        }

        Assert.Equal(0, gate.Free);
        var commands = new CountingDbCommandInterceptor();
        ListingSearchResult result;
        TimeSpan took;
        await using (var db = database.Context(commands))
        {
            var search = new ListingSearch(new ArtifactRepository(db, new ListingSearchStore(db, gate)), new ListingSearchTimeLimit(TimeSpan.FromSeconds(1)), NullLoggerFactory.Instance);
            var started = DateTime.UtcNow;
            result = await search.SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None);
            took = DateTime.UtcNow - started;
        }

        Assert.Equal(ListingSearchOutcome.TimeLimitReached, result.Outcome);
        Assert.True(took >= TimeSpan.FromMilliseconds(900) && took < TimeSpan.FromMilliseconds(2000), $"Refused after {took.TotalMilliseconds:0} ms, not near its limit of 1,000 ms.");
        Assert.DoesNotContain(commands.Statements, SlowSearchStatements.IsFind);
        Assert.DoesNotContain(commands.Statements, s => s.Contains("SET LOCAL", StringComparison.Ordinal));
        // Still waiting when it was refused: every place was held, and the holders still are.
        Assert.Equal(Places, hold.Now);

        var answers = await Task.WhenAll(holders);
        Assert.All(answers, a => Assert.Equal(ListingSearchOutcome.Found, a.Result.Outcome));
        Assert.Equal(Places, gate.Free);
    }

    [Fact]
    public async Task T11g_OnSqlite_NoSearchWaitsAtTheGate()
    {
        if (ListingSearchDatabase.OnPostgres)
            return;

        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_ci_listing_search_settings_gate_sqlite");
        var gate = new ListingSearchGate(1);
        await gate.EnterAsync(CancellationToken.None);
        await using var db = database.Context();
        var search = new ListingSearch(new ArtifactRepository(db, new ListingSearchStore(db, gate)), new ListingSearchTimeLimit(TimeSpan.FromSeconds(2)), NullLoggerFactory.Instance);
        Assert.Equal(ListingSearchOutcome.Found, (await search.SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None)).Outcome);
        Assert.Equal(0, gate.Free);
    }

    // ---- The transaction ends with the search, and on a fault of its first command --------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_TheSearchEndsItsTransactionItself_BeforeItsContextIsDisposed_AndGivesItsPlaceBack()
    {
        await using var database = await SeededAsync("dealoware_ci_listing_search_settings_own_end");
        var gate = new ListingSearchGate(Places);
        var watch = new SettingsWatch();
        await using var db = database.Context(watch);
        var search = new ListingSearch(new ArtifactRepository(db, new ListingSearchStore(db, gate)), ListingSearchTimeLimit.Default, NullLoggerFactory.Instance);
        var result = await search.SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None);

        // The context is still alive: the search, not the context's disposal, ended the transaction.
        Assert.Equal(ListingSearchOutcome.Found, result.Outcome);
        Assert.Contains(watch.Seen, s => s.Transaction is not null);
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal(Places, gate.Free);
        var (_, settings, inTransaction) = await StateAsync(db);
        Assert.Equal(ServerDefaults, settings);
        Assert.False(inTransaction);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11g_WhenTheSettingsCommandFailsOrIsCancelled_TheTransactionIsRolledBack_AndThePlaceGivenBack()
    {
        const string name = "dealoware_ci_listing_search_settings_fault";
        await using var database = await SeededAsync(name);
        foreach (var fault in new[] { SettingsFault.Throws, SettingsFault.IsCancelled })
        {
            var gate = new ListingSearchGate(Places);
            var watch = new SettingsWatch();
            await using (var db = PoolOfOne(name, new FailSettings(fault), watch))
            {
                var store = new ListingSearchStore(db, gate);
                using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                var thrown = await Assert.ThrowsAnyAsync<Exception>(() => store.BeginReadsAsync(cancel.Token));
                Assert.True(fault == SettingsFault.Throws ? thrown is InvalidOperationException : thrown is OperationCanceledException, $"{fault}: {thrown.GetType().Name}");

                // Rolled back at once: no transaction on the context, the place given back.
                Assert.Null(db.Database.CurrentTransaction);
                Assert.Equal(Places, gate.Free);
            }

            // The same server process, next: no transaction and the server's own values.
            await using var next = PoolOfOne(name);
            var (_, settings, inTransaction) = await StateAsync(next);
            Assert.Equal(ServerDefaults, settings);
            Assert.False(inTransaction);
        }
    }

    // ---- The speed proof's plans run under the engine's settings (T11h) -----------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11h_TheProofsPlanStep_ExplainsUnderTheEnginesSettings_NoJit_NoParallelWorkers()
    {
        // A server made eager for JIT and parallel workers, for this session: the same find
        // explained without the engine's settings shows them (when this server has JIT), and
        // under them, as the proof's plan step runs it, shows neither.
        const string name = "dealoware_ci_listing_search_settings_proof_plans";
        await using var database = await SeededAsync(name);
        var finds = new FindCapture();
        await using (var db = database.Context(finds))
            Assert.Equal(ListingSearchOutcome.Found, (await Search(db).SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None)).Outcome);
        var (sql, parameters) = Assert.Single(finds.Finds);

        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(name));
        await connection.OpenAsync();
        await using (var eager = new NpgsqlCommand(
                         "SET jit_above_cost = 0; SET jit_inline_above_cost = 0; SET jit_optimize_above_cost = 0; "
                         + "SET parallel_setup_cost = 0; SET parallel_tuple_cost = 0; SET min_parallel_table_scan_size = 0; "
                         + "SET min_parallel_index_scan_size = 0; SET enable_indexscan = off; SET enable_bitmapscan = off", connection))
            await eager.ExecuteNonQueryAsync();

        await using (var available = new NpgsqlCommand("SELECT pg_jit_available()", connection))
        {
            var bare = await PlanCapture.ExplainUnderSearchSettingsAsync(connection, "SELECT 1", sql, parameters, CancellationToken.None);
            if ((bool)(await available.ExecuteScalarAsync())!)
                Assert.Contains(bare, l => l.StartsWith("JIT:", StringComparison.Ordinal));
            Assert.Contains(bare, l => l.Contains("Workers Planned", StringComparison.Ordinal));
        }

        var settings = ListingSearchStore.SearchSettingsSql(PlanCapture.ProofWorkMemMegabytes);
        var plan = await PlanCapture.ExplainUnderSearchSettingsAsync(connection, settings, sql, parameters, CancellationToken.None);
        Assert.Contains(plan, l => l.Contains("Execution Time:", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, l => l.TrimStart().StartsWith("JIT:", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, l => l.Contains("Gather", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, l => l.Contains("Workers Planned", StringComparison.Ordinal));

        // The settings were the transaction's only: the session has its own values back.
        await using var after = new NpgsqlCommand("SELECT current_setting('jit'), current_setting('work_mem'), current_setting('max_parallel_workers_per_gather'), current_setting('transaction_read_only')", connection);
        await using var reader = await after.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(("on", "4MB", "2", "off"), (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
    }

    /// <summary>Keeps the text and a copy of the parameters of each find a search sends.</summary>
    private sealed class FindCapture : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<(string Sql, IReadOnlyList<NpgsqlParameter> Parameters)> _finds = new();

        public IReadOnlyList<(string Sql, IReadOnlyList<NpgsqlParameter> Parameters)> Finds => _finds.ToArray();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (SlowSearchStatements.IsFind(command.CommandText))
                _finds.Enqueue((command.CommandText, command.Parameters.OfType<NpgsqlParameter>().Select(p => p.Clone()).ToList()));
            return ValueTask.FromResult(result);
        }
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private static async Task<(ListingSearchResult Result, DateTime Ended)> GatedSearchAsync(
        ListingSearchDatabase database, ListingSearchGate gate, HoldFinds hold, TimeSpan limit)
    {
        await using var db = database.Context(hold);
        var search = new ListingSearch(new ArtifactRepository(db, new ListingSearchStore(db, gate)), new ListingSearchTimeLimit(limit), NullLoggerFactory.Instance);
        var result = await search.SearchAsync(Caller, new ListingSearchRequest("lamp"), CancellationToken.None);
        return (result, DateTime.UtcNow);
    }

    /// <summary>Holds each find for a while, honouring its cancellation, and counts how many are held at once.</summary>
    private sealed class HoldFinds(TimeSpan hold) : DbCommandInterceptor
    {
        private int _now;
        private int _most;

        public int MostAtOnce => Volatile.Read(ref _most);

        /// <summary>How many finds are held now.</summary>
        public int Now => Volatile.Read(ref _now);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!SlowSearchStatements.IsFind(command.CommandText))
                return result;

            var now = Interlocked.Increment(ref _now);
            int most;
            while (now > (most = Volatile.Read(ref _most)) && Interlocked.CompareExchange(ref _most, now, most) != most)
            {
            }

            try
            {
                await Task.Delay(hold, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _now);
            }

            return result;
        }
    }

    private enum SettingsFault
    {
        Throws,
        IsCancelled,
    }

    /// <summary>Makes the search's settings command fail, or wait until it is cancelled.</summary>
    private sealed class FailSettings(SettingsFault fault) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.StartsWith("SET TRANSACTION READ ONLY; ", StringComparison.Ordinal))
                return result;
            if (fault == SettingsFault.Throws)
                throw new InvalidOperationException("The settings command failed (test).");
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return result;
        }
    }

    /// <summary>
    /// A context whose connections come from a pool of one, which does not reset a connection
    /// when it goes back: the next context gets the same server process, as the search left it.
    /// </summary>
    private static DealowareDbContext PoolOfOne(string database, params IInterceptor[] interceptors)
        => new(new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(ListingSearchDatabase.PostgresConnectionString(database) + ";Maximum Pool Size=1;No Reset On Close=true")
            .AddInterceptors(interceptors)
            .Options);

    private static ListingSearch Search(DealowareDbContext db)
        => new(new ArtifactRepository(db), ListingSearchTimeLimit.Default, NullLoggerFactory.Instance);

    /// <summary>
    /// A PostgreSQL database made by the migrations, with 60 listings that hold "lamp" (half also "red",
    /// one "rare"), Active, of other owners, in Texas and in the category goods, each with a
    /// value in USD and a time period.
    /// </summary>
    private static async Task<ListingSearchDatabase> SeededAsync(string name)
    {
        var database = await ListingSearchDatabase.CreateAsync(name);
        await using var db = database.Context();
        var sql = new[]
        {
            "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\", \"Status\", \"Category\", "
            + "\"LocationState\", \"LocationCity\", \"LocationZip\", \"SearchNames\", \"SearchDescriptions\", \"SearchProperties\", \"SearchTextVersion\", \"Version\") "
            + "SELECT ('6a110000-0000-4000-8000-' || lpad(i::text, 12, '0'))::uuid, 'participant:settings-owner', 'sell', "
            + "timestamptz '2025-01-01 00:00:00+00' + i * interval '1 hour', '[]', 0, 'goods', 'TX', 'Austin', '78701', "
            + "'Lamp ' || i || CASE WHEN i % 2 = 0 THEN ' red' ELSE '' END || CASE WHEN i = 7 THEN ' rare' ELSE '' END, 'A lamp', 'color red', 0, 0 "
            + "FROM generate_series(1, 60) AS g(i)",
            "INSERT INTO \"ArtifactValues\" (\"Id\", \"Amount\", \"Currency\", \"ArtifactId\") "
            + "SELECT ('6a120000-0000-4000-8000-' || lpad(i::text, 12, '0'))::uuid, 50, 'USD', ('6a110000-0000-4000-8000-' || lpad(i::text, 12, '0'))::uuid "
            + "FROM generate_series(1, 60) AS g(i)",
            "INSERT INTO \"TimePeriods\" (\"Id\", \"Start\", \"End\", \"ArtifactId\") "
            + "SELECT ('6a130000-0000-4000-8000-' || lpad(i::text, 12, '0'))::uuid, timestamptz '2025-01-01 00:00:00+00', timestamptz '2026-01-01 00:00:00+00', "
            + "('6a110000-0000-4000-8000-' || lpad(i::text, 12, '0'))::uuid FROM generate_series(1, 60) AS g(i)",
        };
        foreach (var statement in sql)
            await db.Database.ExecuteSqlRawAsync(statement);
        await db.Database.ExecuteSqlRawAsync("ANALYZE \"Artifacts\"");
        return database;
    }

    private static async Task<(int Backend, (string, string, string, string, string, string) Settings, bool InTransaction)> StateAsync(DealowareDbContext db)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT pg_backend_pid(), current_setting('effective_io_concurrency'), current_setting('work_mem'), current_setting('transaction_read_only'), "
            + "current_setting('hash_mem_multiplier'), current_setting('max_parallel_workers_per_gather'), current_setting('jit')", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var state = (reader.GetInt32(0), (reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6)), false);
        await reader.CloseAsync();

        // A statement outside a transaction is its own: two in a row see two start times.
        await using var first = new NpgsqlCommand("SELECT now()", connection);
        var t1 = (DateTime)(await first.ExecuteScalarAsync())!;
        await Task.Delay(20);
        var t2 = (DateTime)(await first.ExecuteScalarAsync())!;
        return (state.Item1, state.Item2, t1 == t2);
    }

    private static async Task<T> ScalarAsync<T>(DealowareDbContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// For each statement of a search, before it runs: its text, its transaction, the server
    /// process, and the settings and read only as they stand for it, read on the same
    /// connection and in the same transaction.
    /// </summary>
    private sealed class SettingsWatch : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<(string Sql, DbTransaction? Transaction, int Backend, (string, string, string, string, string, string) Settings)> _seen = new();

        public IReadOnlyList<(string Sql, DbTransaction? Transaction, int Backend, (string, string, string, string, string, string) Settings)> Seen => _seen.ToArray();

        public void Clear() => _seen.Clear();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command is NpgsqlCommand && !command.CommandText.StartsWith("SELECT pg_backend_pid()", StringComparison.Ordinal))
            {
                await using var read = command.Connection!.CreateCommand();
                read.Transaction = command.Transaction;
                read.CommandText = "SELECT pg_backend_pid(), current_setting('effective_io_concurrency'), current_setting('work_mem'), current_setting('transaction_read_only'), "
                    + "current_setting('hash_mem_multiplier'), current_setting('max_parallel_workers_per_gather'), current_setting('jit')";
                await using var reader = await read.ExecuteReaderAsync(CancellationToken.None);
                await reader.ReadAsync(CancellationToken.None);
                _seen.Enqueue((command.CommandText, command.Transaction, reader.GetInt32(0), (reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6))));
            }

            return result;
        }
    }
}
