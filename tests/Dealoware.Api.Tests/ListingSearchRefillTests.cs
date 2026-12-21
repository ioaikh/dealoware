using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Dealoware.Api.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>An API host on a SQLite store made beforehand, with the background refill pass left on.</summary>
public sealed class ListingSearchRefillOnFactory : IsolatedWebApplicationFactory
{
    public ListingSearchRefillOnFactory(string sqliteConnectionString)
        : base(
            sqliteConnectionString,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
    {
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The setting absent, as in production: the test run's own value is cleared.
        builder.UseSetting(SearchTextRefillService.DisabledSetting, string.Empty);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>
/// T11 spec §9.4 and §12.3: stale rows and the refill pass, as the migrate step and the
/// engine's background service run it: T11-54, its clauses that search added by T11b with
/// T11-44, and the migrate step's line and exit codes. Runs on SQLite, and in the PostgreSQL
/// CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchRefillTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    private const string PostgresOnly = "Reads PostgreSQL's plan of the refill's read; DB_HOST is not set.";

    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchRefillTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- A rollback played through ---------------------------------------------------------------

    [Fact]
    public async Task T11_54_RowsWrittenAsThePreviousReleaseWritesThem_AreStale_AndThePassPutsThemInStep_MovingNoVersionOrTime()
    {
        var owner = await RegisterAsync(_factory, "owner");
        await WithDbAsync(ListingSearchSupport.SettleAsync);

        // One inserted with only the previous release's columns; one whose name the previous
        // release changed, moving the version and leaving the mark behind.
        var inserted = Guid.NewGuid();
        await WithDbAsync(db => ListingSearchSupport.InsertAsThePreviousReleaseAsync(
            db, inserted, owner.Sub, "Heirloom clock", property: ("maker", "Ansonia")));
        var renamed = await CreateIdAsync(owner.Client, Body("Oak bench"));
        var renamedAt = new DateTimeOffset(2026, 11, 29, 9, 30, 0, TimeSpan.Zero);
        await WithDbAsync(db => ListingSearchSupport.RenameAsThePreviousReleaseAsync(db, renamed, "Oak garden bench", renamedAt));

        var insertedBefore = await RowAsync(inserted);
        Assert.Equal((null, null, null, null), (insertedBefore.Names, insertedBefore.Descriptions, insertedBefore.Properties, insertedBefore.Mark));
        var renamedBefore = await RowAsync(renamed);
        Assert.Equal(("Oak bench", 0u, 1u), (renamedBefore.Names, renamedBefore.Mark, renamedBefore.Version));

        // The owner reads both, and keeps the versions for an edit after the pass.
        var insertedTag = await ETagAsync(owner.Client, inserted);
        var renamedTag = await ETagAsync(owner.Client, renamed);
        Assert.Equal(Tag(0), insertedTag);
        Assert.Equal(Tag(1), renamedTag);

        var result = await WithDbAsync(db => SearchTextRefill.RunAsync(db));
        Assert.Equal(new SearchTextRefillResult(2, 0, 0), result);

        var insertedAfter = await RowAsync(inserted);
        Assert.Equal(("Heirloom clock", "As written before", "maker Ansonia"), (insertedAfter.Names, insertedAfter.Descriptions, insertedAfter.Properties));
        Assert.True(insertedAfter.InStep);
        Assert.Equal((insertedBefore.Version, insertedBefore.UpdatedAt, insertedBefore.ContentVersion),
            (insertedAfter.Version, insertedAfter.UpdatedAt, insertedAfter.ContentVersion));

        var renamedAfter = await RowAsync(renamed);
        Assert.Equal("Oak garden bench", renamedAfter.Names);
        Assert.True(renamedAfter.InStep);
        Assert.Equal((renamedBefore.Version, renamedBefore.UpdatedAt, renamedBefore.ContentVersion),
            (renamedAfter.Version, renamedAfter.UpdatedAt, renamedAfter.ContentVersion));

        // The versions read before the pass still serve the owner's If-Match.
        using (var edited = await EditAsync(owner.Client, inserted, Body("Heirloom mantel clock"), insertedTag))
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using (var edited = await EditAsync(owner.Client, renamed, Body("Oak garden bench, oiled"), renamedTag))
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.True((await RowAsync(inserted)).InStep);
        Assert.Equal("Oak garden bench, oiled", (await RowAsync(renamed)).Names);
    }

    // ---- The pass itself -----------------------------------------------------------------------

    [Fact]
    public async Task T11_54_ThePass_WorksThroughMoreRowsThanOneRoundReads_OneListingPerTransaction_AndASecondPassWritesNothing()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_rounds");
        const int listings = SearchTextRefill.RoundSize + 1;
        await using (var db = database.Context())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            for (var i = 0; i < listings; i++)
                await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, Guid.NewGuid(), "participant:old-owner", $"Item {i}");
            await tx.CommitAsync();
        }

        var counter = new ListingSearchCountingInterceptor();
        await using (var db = database.Context(counter, counter.TransactionCounter))
        {
            Assert.Equal(new SearchTextRefillResult(listings, 0, 0), await SearchTextRefill.RunAsync(db));
        }

        // A sweep of three rounds (500 rows, then 1 after the 500th, then none), and a second
        // sweep that finds nothing stale. One transaction for each listing.
        Assert.Equal(4, counter.Statements.Count(s => s.Contains(ListingSearchRules.StaleCondition, StringComparison.Ordinal)));
        Assert.Equal(listings, counter.Transactions);

        await using (var db = database.Context())
        {
            Assert.Equal(0, await db.Artifacts.CountAsync(a => a.SearchTextVersion == null || a.SearchTextVersion != a.Version));
            Assert.Equal(listings, await db.Set<ArtifactSearchText>().CountAsync(s => s.SearchNames!.StartsWith("Item ")));
        }

        counter.Reset();
        await using (var db = database.Context(counter, counter.TransactionCounter))
        {
            Assert.Equal(new SearchTextRefillResult(0, 0, 0), await SearchTextRefill.RunAsync(db));
        }

        Assert.Empty(counter.Statements.Where(s => s.Contains("UPDATE ", StringComparison.Ordinal)));
        Assert.Equal(0, counter.Transactions);
    }

    [Fact]
    public async Task T11_54_APassWithNothingStale_SendsOneStatement_TheRoundsRead_AndCountsNothing()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_idle");
        await using (var db = database.Context())
        {
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, Guid.NewGuid(), "participant:old-owner", "Brass kettle");
            await ListingSearchSupport.SettleAsync(db);
        }

        var counter = new ListingSearchCountingInterceptor();
        await using (var db = database.Context(counter, counter.TransactionCounter))
        {
            Assert.Equal(new SearchTextRefillResult(0, 0, 0), await SearchTextRefill.RunAsync(db));
        }

        var statement = Assert.Single(counter.Statements);
        Assert.Contains(ListingSearchRules.StaleCondition, statement, StringComparison.Ordinal);
        Assert.DoesNotContain("COUNT", statement, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, counter.Transactions);
    }

    [Fact]
    public async Task T11_54_ARowChangedBetweenThePassesReadAndItsWrite_IsSkipped_AndIsRightAfterTheNextRound()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_skip");
        var id = Guid.NewGuid();
        await using (var db = database.Context())
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, id, "participant:old-owner", "Brass kettle");

        // Another write lands just before the pass's write: a new name, and the version moved.
        var hook = new ListingSearchHookInterceptor { Marker = $"SET \"{ListingSearchRules.NamesColumn}\"" };
        hook.Hook = async command =>
        {
            hook.Hook = null;
            await EditBesideAsync(command, id, "Copper kettle");
        };

        await using (var db = database.Context(hook))
        {
            Assert.Equal(new SearchTextRefillResult(1, 0, 0), await SearchTextRefill.RunAsync(db));
        }

        // The first write matched nothing; the next round's wrote the new text.
        Assert.Equal([0, 1], hook.WriteResults);
        await using (var db = database.Context())
        {
            var row = await ListingSearchSupport.RowAsync(db, id);
            Assert.Equal("Copper kettle", row.Names);
            Assert.Equal(1u, row.Version);
            Assert.True(row.InStep);
        }
    }

    [Fact]
    public async Task T11_54_AnEditBetweenTheReadOfTheVersionAndTheReadOfTheContent_LeavesTheRowStale_NeverInStepWithOldWords()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_between");
        var id = Guid.NewGuid();
        await using (var db = database.Context())
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, id, "participant:old-owner", "Brass kettle");

        // The edit lands after the pass has read the version and before it reads the content.
        var hook = new ListingSearchHookInterceptor { Marker = "FROM \"SubjectEntities\"" };
        hook.Hook = async command =>
        {
            hook.Hook = null;
            await EditBesideAsync(command, id, "Copper kettle");
        };
        var writes = new ListingSearchHookInterceptor { Marker = $"SET \"{ListingSearchRules.NamesColumn}\"" };

        await using (var db = database.Context(hook, writes))
        {
            Assert.Equal(new SearchTextRefillResult(1, 0, 0), await SearchTextRefill.RunAsync(db));
        }

        // The write made from that read matched nothing, so the row stayed stale; the next
        // round read the new version and the new name together.
        Assert.Equal([0, 1], writes.WriteResults);
        await using (var db = database.Context())
        {
            var row = await ListingSearchSupport.RowAsync(db, id);
            Assert.Equal("Copper kettle", row.Names);
            Assert.True(row.InStep);
        }
    }

    // ---- The engine's background pass ----------------------------------------------------------

    [Fact]
    public async Task T11_54_AListingFault_IsLoggedOnce_TenInARowEndTheRun_AtMostTwoErrorLinesARun_TheListingsAfterThemAreReached_AndTheNextRunTriesThemAgain()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_fault");

        // More listings that always fail than one round reads, all before a good one in the
        // order of the ID: they must not hold it up.
        const int faulty = SearchTextRefill.RoundSize + 1;
        var good = Guid.Parse("ffffffff-0000-4000-8000-000000000001");
        await using (var db = database.Context())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            for (var i = 0; i < faulty; i++)
            {
                await ListingSearchSupport.InsertAsThePreviousReleaseAsync(
                    db, Guid.Parse($"00000000-0000-4000-8000-{i:D12}"), "participant:old-owner", $"Faulty kettle {i}");
            }

            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, good, "participant:old-owner", "Brass kettle");
            await tx.CommitAsync();
        }

        // The write of a listing named "Faulty ..." fails, every time.
        var fault = new ListingSearchHookInterceptor
        {
            Marker = $"SET \"{ListingSearchRules.NamesColumn}\"",
            Hook = command => command.Parameters.Cast<DbParameter>()
                .Any(p => p.Value is string text && text.StartsWith("Faulty", StringComparison.Ordinal))
                ? throw new InvalidOperationException("Faulty kettle: the test made the write fail.")
                : Task.CompletedTask,
        };
        var services = new ServiceCollection();
        services.AddScoped(_ => database.Context(fault));
        await using var provider = services.BuildServiceProvider();
        var logs = new CollectingLoggerProvider();
        using var loggers = LoggerFactory.Create(b => b.AddProvider(logs));
        var service = new SearchTextRefillService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            loggers.CreateLogger<SearchTextRefillService>(),
            new ConfigurationBuilder().Build());

        // A run stops after ten faults in a row, and writes two lines at Error: its first
        // fault, with its type only, and the summary.
        var errorLine = $"{typeof(SearchTextRefillService).FullName}|Error|Search text refill failed: InvalidOperationException||";
        var summaryLine = $"{typeof(SearchTextRefillService).FullName}|Error|Search text refill: {SearchTextRefillService.MostFaultsInARow} listings failed (InvalidOperationException)||";
        var first = await service.RunOnceAsync(CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal((0, SearchTextRefillService.MostFaultsInARow), (first.Listings, first.Failed));
        Assert.Equal(Guid.Parse($"00000000-0000-4000-8000-{SearchTextRefillService.MostFaultsInARow - 1:D12}"), first.StoppedAfter);
        Assert.Equal(SearchTextRefillService.MostFaultsInARow, fault.Seen);
        Assert.Equal([errorLine, summaryLine], logs.Lines);

        // Each run starts after the last listing the one before tried, so the good listing
        // after the failing ones is reached: in the run that comes to it, at the 51st here.
        var runs = 1;
        while (!(await RowOfAsync(database, good)).InStep)
        {
            logs.Clear();
            Assert.NotNull(await service.RunOnceAsync(CancellationToken.None));
            runs++;
            var errors = logs.Lines.Where(l => l.Contains("|Error|", StringComparison.Ordinal)).ToList();
            Assert.InRange(errors.Count, 1, 2);
            Assert.Equal(errorLine, errors[0]);
            Assert.True(runs <= faulty / SearchTextRefillService.MostFaultsInARow + 1, $"The good listing was not reached in {runs} runs.");
        }

        Assert.Equal(faulty / SearchTextRefillService.MostFaultsInARow + 1, runs);
        Assert.Contains(logs.Lines, l => l.Contains("|Information|Search text refilled: Listings=1,", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("kettle", StringComparison.OrdinalIgnoreCase));

        // Once the fault is gone, the next run fills the failing ones.
        fault.Hook = null;
        logs.Clear();
        Assert.Equal(new SearchTextRefillResult(faulty, 0, 0), await service.RunOnceAsync(CancellationToken.None));
        Assert.Equal(
            $"{typeof(SearchTextRefillService).FullName}|Information|Search text refilled: Listings={faulty}, StaleLeft=0, StaleNew=0, SizesStale=0||",
            Assert.Single(logs.Lines));

        // A run that fills nothing writes no line.
        Assert.Equal(new SearchTextRefillResult(0, 0, 0), await service.RunOnceAsync(CancellationToken.None));
        Assert.Single(logs.Lines);
    }

    [Fact]
    public async Task T11_54_TheApiHost_RunsThePassAtStart_WhenItsSettingIsAbsent()
    {
        var connectionString = $"Data Source=ListingSearchRefillOn_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(keeper).Options;
        var id = Guid.NewGuid();
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, id, "participant:old-owner", "Brass kettle");
        }

        await using var host = new ListingSearchRefillOnFactory(connectionString);
        using var client = host.CreateClient();

        ListingSearchRow? row = null;
        for (var attempt = 0; attempt < 100 && row?.InStep != true; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(100);
            await using var db = new DealowareDbContext(options);
            row = await ListingSearchSupport.RowAsync(db, id);
        }

        Assert.True(row!.InStep, "The host did not run the refill pass at start.");
        Assert.Equal("Brass kettle", row.Names);
        Assert.Contains(host.LogCollector.Lines, l =>
            l.StartsWith($"{typeof(SearchTextRefillService).FullName}|Information|Search text refilled: Listings=1,", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" true ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    public void T11_54_OnlyTheValueTrue_TurnsTheBackgroundPassOff(string? setting, bool off)
        => Assert.Equal(off, SearchTextRefillService.IsDisabled(setting));

    [Fact]
    public void T11_54_TheTestRun_TurnsTheBackgroundPassOff_AndTheEngineRunsItEveryFiveMinutes()
    {
        Assert.True(SearchTextRefillService.IsDisabled(Environment.GetEnvironmentVariable(SearchTextRefillService.DisabledSetting)));
        Assert.Equal(TimeSpan.FromMinutes(5), SearchTextRefillService.Interval);
        Assert.Equal(500, SearchTextRefill.RoundSize);
    }

    // ---- The migrate step ------------------------------------------------------------------------

    [Fact]
    public async Task T11_54_TheMigrateStep_PrintsItsLine_AndEnds0_WhenNothingWasStale()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_migrate_empty");
        await using var db = database.Context();
        var output = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(0, await DatabaseMigrateCommand.RefillSearchTextAsync(db, output));
        Assert.Equal("Search text refilled: Listings=0, StaleLeft=0, StaleNew=0, SizesStale=0" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public async Task T11_54_TheMigrateStep_Ends1_OnAFault_AndPrintsItsTypeOnly()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_migrate_fault");
        await using (var db = database.Context())
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, Guid.NewGuid(), "participant:old-owner", "Brass kettle");

        var fault = new ListingSearchHookInterceptor
        {
            Marker = $"SET \"{ListingSearchRules.NamesColumn}\"",
            Hook = _ => throw new InvalidOperationException("Brass kettle: the test made the write fail."),
        };
        await using var faulty = database.Context(fault);
        var output = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, await DatabaseMigrateCommand.RefillSearchTextAsync(faulty, output));
        Assert.Equal("Search text refill failed: InvalidOperationException" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public async Task T11_54_TheMigrateStep_Ends1_WhenAStaleRowLastChangedBeforeItStartedIsLeft()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_migrate_left");
        var id = Guid.NewGuid();
        await using (var db = database.Context())
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, id, "participant:old-owner", "Brass kettle");

        // Each time the pass writes, the row's version has moved again and its time has not:
        // the pass cannot fill it, and the row was last changed before the pass started.
        var hook = new ListingSearchHookInterceptor
        {
            Marker = $"SET \"{ListingSearchRules.NamesColumn}\"",
            Hook = command => ListingSearchHookInterceptor.ExecuteBesideAsync(command,
                $"UPDATE \"Artifacts\" SET \"Version\" = \"Version\" + 1 WHERE \"Id\" = '{SqlId(command, id)}'"),
        };
        await using var db2 = database.Context(hook);
        var output = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, await DatabaseMigrateCommand.RefillSearchTextAsync(db2, output));
        Assert.Equal("Search text refilled: Listings=0, StaleLeft=1, StaleNew=0, SizesStale=1" + Environment.NewLine, output.ToString());
        Assert.Equal(SearchTextRefill.MostRoundsWithNothingFilled, hook.Seen);
    }

    [Fact]
    public async Task T11_54_ARowAnOlderVersionWritesDuringThePass_CountsInStaleNew_DoesNotFailTheStep_AndTheNextPassFillsIt()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_migrate_new");
        var id = Guid.NewGuid();
        await using (var db = database.Context())
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, id, "participant:old-owner", "Brass kettle");

        // An older version, still serving, writes the listing while the pass runs.
        var later = DateTimeOffset.UtcNow.AddMinutes(1).ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture);
        var hook = new ListingSearchHookInterceptor
        {
            Marker = $"SET \"{ListingSearchRules.NamesColumn}\"",
            Hook = command => ListingSearchHookInterceptor.ExecuteBesideAsync(command,
                $"UPDATE \"Artifacts\" SET \"Version\" = \"Version\" + 1, \"UpdatedAt\" = '{later}' WHERE \"Id\" = '{SqlId(command, id)}'"),
        };
        await using (var db = database.Context(hook))
        {
            var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await DatabaseMigrateCommand.RefillSearchTextAsync(db, output));
            Assert.Equal("Search text refilled: Listings=0, StaleLeft=0, StaleNew=1, SizesStale=1" + Environment.NewLine, output.ToString());
        }

        // The next pass, as the engine's own, fills it.
        await using (var db = database.Context())
        {
            Assert.Equal(new SearchTextRefillResult(1, 0, 0), await SearchTextRefill.RunAsync(db));
            Assert.True((await ListingSearchSupport.RowAsync(db, id)).InStep);
        }
    }

    [Fact]
    public void T11_54_TheMigrateStep_RunsThePassRightAfterTheMigrations_AndStopsWhenItFails()
    {
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!, "src/Dealoware.Api/DatabaseMigrateCommand.cs"));
        var migrations = source.IndexOf("await DatabaseSchemaBootstrap.ApplyMigrationsAsync(", StringComparison.Ordinal);
        var refill = source.IndexOf("await RefillSearchTextAsync(db, Console.Out)", StringComparison.Ordinal);
        var stop = source.IndexOf("return 1;", refill, StringComparison.Ordinal);
        var grants = source.IndexOf("await DatabaseRoles.ApplyAppGrantsAsync(", StringComparison.Ordinal);

        Assert.True(migrations >= 0 && refill > migrations, "The refill pass must run after the migrations.");
        Assert.True(stop > refill && stop < grants, "A failed refill must end the migrate step.");
    }

    // ---- (PG) The pass finds its rows through index 7 ----------------------------------------------
    // T18 (task document 2.11): the pass also reads the rows whose sizes are stale, through
    // IX_Artifacts_Size_Stale; the rows in step for both carry their sizes' mark, as every row
    // written after T18 does, and a few rows are stale for one or the other.

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_54_OnPostgres_ThePassFindsItsRowsThroughTheStaleRowsIndex()
    {
        await using var database = await ListingSearchDatabase.CreateAsync("dealoware_t11a_refill_plan");
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString("dealoware_t11a_refill_plan"));
        await connection.OpenAsync();
        foreach (var sql in new[]
                 {
                     "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\", \"SearchTextVersion\", \"Version\", "
                     + "\"StoredBytes\", \"StoredParts\", \"StoredSizeVersion\") "
                     + "SELECT md5('t11a-stale-' || i)::uuid, 'owner', 'sell', now(), '[]', CASE WHEN i % 100 = 0 THEN NULL ELSE 0 END, 0, "
                     + "10, 1, CASE WHEN i % 100 = 50 THEN NULL ELSE 0 END "
                     + "FROM generate_series(1, 5000) AS i",
                     "ANALYZE \"Artifacts\"",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var explain = new NpgsqlCommand("EXPLAIN " + SearchTextRefill.RoundSql, connection);
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(0));
        }

        Assert.Contains(plan, l => l.Contains(ListingSearchRules.StaleIndex, StringComparison.Ordinal));
        Assert.Contains(plan, l => l.Contains(ListingSearchRules.SizeStaleIndex, StringComparison.Ordinal));
        Assert.DoesNotContain(plan, l => l.Contains("Seq Scan", StringComparison.Ordinal));

        // A later round of a sweep, after an ID, too.
        await using var later = new NpgsqlCommand("EXPLAIN " + SearchTextRefill.LaterRoundSql.Replace("{0}", "@after", StringComparison.Ordinal), connection);
        later.Parameters.AddWithValue("after", Guid.Parse("80000000-0000-4000-8000-000000000000"));
        var laterPlan = new List<string>();
        await using (var reader = await later.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                laterPlan.Add(reader.GetString(0));
        }

        Assert.Contains(laterPlan, l => l.Contains(ListingSearchRules.StaleIndex, StringComparison.Ordinal));
        Assert.Contains(laterPlan, l => l.Contains(ListingSearchRules.SizeStaleIndex, StringComparison.Ordinal));
        Assert.DoesNotContain(laterPlan, l => l.Contains("Seq Scan", StringComparison.Ordinal));
    }

    // ---- T11b: the clauses that search -------------------------------------------------------

    [Fact]
    public async Task T11_44_RowsWithOnlyThePreviousReleasesColumns_AreStale_AndAfterThePass_AreFoundByAWordOfTheirNameAPropertyAndTheirIntent()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        await WithDbAsync(ListingSearchSupport.SettleAsync);
        var (name, property, intent) = (Word(), Word(), Word());
        var id = Guid.NewGuid();
        await WithDbAsync(db => ListingSearchSupport.InsertAsThePreviousReleaseAsync(
            db, id, owner.Sub, $"Heirloom {name}", intent, property: ("maker", property)));
        Assert.False((await RowAsync(id)).InStep);

        Assert.Equal(new SearchTextRefillResult(1, 0, 0), await WithDbAsync(db => SearchTextRefill.RunAsync(db)));

        Assert.True((await RowAsync(id)).InStep);
        foreach (var word in new[] { name, property, intent })
            Assert.Equal(new[] { id }, Ids(await OkAsync(searcher.Client, Url(word))));
    }

    [Fact]
    public async Task T11_54_BeforeThePass_AnInsertedRowIsFoundOnlyByItsIntent_ARenamedOneOnlyByItsOldName_AndAfterIt_EachByItsCurrentWords()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        await WithDbAsync(ListingSearchSupport.SettleAsync);

        var (name, property, intent) = (Word(), Word(), Word());
        var inserted = Guid.NewGuid();
        await WithDbAsync(db => ListingSearchSupport.InsertAsThePreviousReleaseAsync(
            db, inserted, owner.Sub, $"Heirloom {name}", intent, property: ("maker", property)));
        var (oldName, newName) = (Word(), Word());
        var renamed = await CreateListingAsync(owner.Client, $"{oldName} bench");
        await WithDbAsync(db => ListingSearchSupport.RenameAsThePreviousReleaseAsync(db, renamed, $"{newName} bench", DateTimeOffset.UtcNow));

        // Stale: the inserted row by its intent and by nothing else; the renamed one only by its old name.
        Assert.Equal(new[] { inserted }, Ids(await OkAsync(searcher.Client, Url(intent))));
        Assert.Empty(Ids(await OkAsync(searcher.Client, Url(name))));
        Assert.Empty(Ids(await OkAsync(searcher.Client, Url(property))));
        Assert.Equal(new[] { renamed }, Ids(await OkAsync(searcher.Client, Url(oldName))));
        Assert.Empty(Ids(await OkAsync(searcher.Client, Url(newName))));

        Assert.Equal(new SearchTextRefillResult(2, 0, 0), await WithDbAsync(db => SearchTextRefill.RunAsync(db)));

        foreach (var word in new[] { name, property, intent })
            Assert.Equal(new[] { inserted }, Ids(await OkAsync(searcher.Client, Url(word))));
        Assert.Equal(new[] { renamed }, Ids(await OkAsync(searcher.Client, Url(newName))));
        Assert.Empty(Ids(await OkAsync(searcher.Client, Url(oldName))));
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>A write of another release beside the pass: a new name for the listing's entity, and the next version.</summary>
    private static async Task EditBesideAsync(DbCommand command, Guid id, string name)
    {
        var key = SqlId(command, id);
        await ListingSearchHookInterceptor.ExecuteBesideAsync(command,
            $"UPDATE \"SubjectEntities\" SET \"Name\" = '{name}' WHERE \"ArtifactId\" = '{key}'");
        await ListingSearchHookInterceptor.ExecuteBesideAsync(command,
            $"UPDATE \"Artifacts\" SET \"Version\" = \"Version\" + 1 WHERE \"Id\" = '{key}'");
    }

    /// <summary>The ID as a literal: upper case, as SQLite keeps it; PostgreSQL reads any case.</summary>
    private static string SqlId(DbCommand command, Guid id) => id.ToString("D").ToUpperInvariant();

    private async Task<T> WithDbAsync<T>(Func<DealowareDbContext, Task<T>> work)
    {
        using var scope = _factory.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    private async Task WithDbAsync(Func<DealowareDbContext, Task> work)
    {
        using var scope = _factory.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    private static async Task<ListingSearchRow> RowOfAsync(ListingSearchDatabase database, Guid id)
    {
        await using var db = database.Context();
        return await ListingSearchSupport.RowAsync(db, id);
    }

    private Task<ListingSearchRow> RowAsync(Guid id) => WithDbAsync(db => ListingSearchSupport.RowAsync(db, id));

    private static async Task<string> ETagAsync(HttpClient owner, Guid id)
    {
        using var response = await owner.GetAsync($"/artifacts/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.ETag!.Tag;
    }
}
