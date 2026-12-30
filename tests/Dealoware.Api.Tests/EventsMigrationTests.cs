using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17 (task document 2.12, T17-28): migration <c>20261213154258_T17Events</c> comes right after
/// T16's, adds the eight tables and nothing else, passes the release check, and seeds the lease row free; the
/// database numbers events in insert order. SQLite always; the PostgreSQL case when
/// <c>DB_HOST</c> is set.
/// </summary>
public class EventsMigrationTests
{
    private const string PostgresDatabase = "dealoware_t17_events_migration";

    private static readonly string[] Tables =
    [
        "CallbackAddresses", "CallbackChallengeWindows", "DealRecords", "DeliveryAttempts",
        "DeliveryDestinations", "EngineEvents", "EventDeliveries", "EventDeliveryLease"
    ];

    [Fact]
    public void T17_28_TheMigration_FollowsT16s_OnlyT18sAfterIt_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T18's migration comes after it, then T20's, then T21's, then T62's, then T22's, then T63's, then T64's first, then T49's, then T24's, then T61's, then T64's drop, then T47's, then T23's, then T28's, then T30's.
        Assert.Equal(T30FullBotMark.MigrationId, ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, ordered[^2]);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, ordered[^3]);
        Assert.Equal(T47Knowledge.MigrationId, ordered[^4]);
        Assert.Equal(T64DropParticipantBudgets_Contract.MigrationId, ordered[^5]);
        Assert.Equal(T61FieldChecks.MigrationId, ordered[^6]);
        Assert.Equal(T24ReportsSuspensionBlocking.MigrationId, ordered[^7]);
        Assert.Equal(T49Ratings.MigrationId, ordered[^8]);
        Assert.Equal(T64DoorwayMoveMark.MigrationId, ordered[^9]);
        Assert.Equal(T63DefaultStrategies.MigrationId, ordered[^10]);
        Assert.Equal(T22AssistantDoorway.MigrationId, ordered[^11]);
        Assert.Equal(T62StrategyCopyAtStart.MigrationId, ordered[^12]);
        Assert.Equal(T21StrategyGuardrails.MigrationId, ordered[^13]);
        Assert.Equal(T20PlatformCaller.MigrationId, ordered[^14]);
        Assert.Equal(T18SpeedLimits.MigrationId, ordered[^15]);
        Assert.Equal(T17Events.MigrationId, ordered[^16]);
        Assert.Equal(T16OfferHistory.MigrationId, ordered[^17]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T17Events.MigrationId + ".cs"));
        var released = migrations.Keys.Where(id => string.CompareOrdinal(id, T17Events.MigrationId) < 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T17Events.MigrationId, source, migrations[T17Events.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(
            Tables.Select(t => "." + t).Order(StringComparer.Ordinal),
            ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void T17_28_EveryNewTable_IsInOneGrantList_TheAttemptsAndDeals_ReadAndAddOnly()
    {
        foreach (var table in Tables)
        {
            Assert.True(
                DatabaseTableGrants.MayChange.Contains(table) ^ DatabaseTableGrants.ReadAndAddOnly.Contains(table),
                $"{table} must be in exactly one grant list.");
        }

        Assert.Contains("DeliveryAttempts", DatabaseTableGrants.ReadAndAddOnly);
        Assert.Contains("DealRecords", DatabaseTableGrants.ReadAndAddOnly);
        foreach (var table in Tables)
            Assert.True(DatabaseCheck.CreatedColumns.ContainsKey(table), $"{table} is not in the restore check.");
    }

    [Fact]
    public async Task T17_28_Sqlite_TheTablesAreMade_TheLeaseRowIsSeededFree_AndEventsAreNumberedInOrder()
    {
        await using var connection = new SqliteConnection($"Data Source=T17Events_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await using var check = new DealowareDbContext(options);
        foreach (var table in Tables)
        {
            var found = await check.Database
                .SqlQueryRaw<int>("SELECT count(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = {0}", table)
                .SingleAsync();
            Assert.Equal(1, found);
        }

        await AssertSeededAndOrderedAsync(options);
    }

    [PostgresOnlyFact]
    public async Task T17_28_Postgres_TheTablesAreMade_TheLeaseRowIsSeededFree_AndEventsAreNumberedInOrder()
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs));
        var server = new NpgsqlConnectionStringBuilder(baseCs);
        await using (var conn = new NpgsqlConnection(server.ConnectionString))
        {
            await conn.OpenAsync();
            await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {PostgresDatabase} WITH (FORCE)", conn))
                await drop.ExecuteNonQueryAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {PostgresDatabase}", conn))
                await create.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(baseCs) { Database = PostgresDatabase }.ConnectionString)
            .Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await AssertSeededAndOrderedAsync(options);
        NpgsqlConnection.ClearAllPools();
    }

    private static async Task AssertSeededAndOrderedAsync(DbContextOptions<DealowareDbContext> options)
    {
        await using (var db = new DealowareDbContext(options))
        {
            var lease = await db.EventDeliveryLease.AsNoTracking().SingleAsync();
            Assert.Equal(EventDeliveryLease.RowId, lease.Id);
            Assert.Null(lease.Holder);
            Assert.Null(lease.LapsesAt);
        }

        var listing = Guid.NewGuid();
        var staged = Enumerable.Range(0, 5)
            .Select(i => EngineEvent.Record(EngineEvent.ListingReopened, DateTimeOffset.UtcNow, "engine", artifactId: listing))
            .ToList();
        await using (var db = new DealowareDbContext(options))
        {
            foreach (var e in staged)
                db.EngineEvents.Add(e);
            await db.SaveChangesAsync();
        }

        await using (var db = new DealowareDbContext(options))
        {
            var stored = await db.EngineEvents.AsNoTracking()
                .Where(e => e.ArtifactId == listing)
                .OrderBy(e => e.Sequence)
                .Select(e => e.Id)
                .ToListAsync();
            Assert.Equal(staged.Select(e => e.Id), stored);
        }
    }
}
