using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11-58 (spec §10.2 and §12.1, corrected after the speed proof): the word list's statistics target, set by
/// a migration of its own on PostgreSQL and by the start-up schema, from the one class. The
/// PostgreSQL CI job runs this class by its name.
/// </summary>
public class ListingSearchWordStatisticsTests
{
    private const string PostgresOnly = "Reads PostgreSQL's catalog; DB_HOST is not set.";

    private const string TargetSql =
        "SELECT COALESCE(attstattarget, -1)::int FROM pg_attribute WHERE attrelid = '\"Artifacts\"'::regclass AND attname = 'SearchWords'";

    [Fact]
    public void T11f_TheStatement_IsPinned_AndTheMigrationRunsIt_OnPostgresOnly_AndPassesTheReleaseCheck()
    {
        Assert.Equal("ALTER TABLE \"Artifacts\" ALTER COLUMN \"SearchWords\" SET STATISTICS 1000", ListingSearchRules.SetWordListStatisticsSql);
        Assert.Equal(1000, ListingSearchRules.WordListStatisticsTarget);
        Assert.Equal([ListingSearchRules.SetWordListStatisticsSql], ListingSearchRules.PostgresStatisticsStatements);
        Assert.Equal("ALTER TABLE \"Artifacts\" ALTER COLUMN \"SearchWords\" SET STATISTICS -1", ListingSearchRules.ResetWordListStatisticsSql);

        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T12's migration comes after it (T12 spec §10.3), T13's after that (T13 spec §15), T15's, T16's, T17's, T18's, T20's, T21's, T62's, T22's, T63's, T64's first, T49's, T24's, T61's, T64's drop, T47's, T23's, T28's and T30's last.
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
        Assert.Equal(T15OfferOpenSlots.MigrationId, ordered[^18]);
        Assert.Equal(NegotiationDealAndReservations.MigrationId, ordered[^19]);
        Assert.Equal(NegotiationOwnerIntentLength.MigrationId, ordered[^20]);
        Assert.Equal(ListingSearchWordStatistics.MigrationId, ordered[^21]);
        Assert.Equal(ListingSearchWordList.MigrationId, ordered[^22]);

        var id = ListingSearchWordStatistics.MigrationId;
        var migration = ReleaseMigrationRules.Read(id, string.Empty, migrations[id]);
        var providers = ReleaseMigrationRules.Providers.ToList();
        var postgres = migration.OperationsByProvider[providers.IndexOf(ReleaseMigrationRules.PostgresProvider)];
        Assert.Equal(ListingSearchRules.PostgresStatisticsStatements, postgres.Select(o => Assert.IsType<SqlOperation>(o).Sql));
        Assert.Empty(migration.OperationsByProvider[providers.IndexOf(ReleaseMigrationRules.SqliteProvider)]);

        var released = ordered.Where(m => string.CompareOrdinal(m, id) < 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(released.Select(m => ReleaseMigrationRules.Read(m, string.Empty, migrations[m])));
        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        // The migration and the start-up schema spell no statistics statement: both read the class.
        // The migrate step does not analyze the table (spec §9.6): no statement of the class does.
        Assert.All(ListingSearchRules.PostgresStatisticsStatements, sql => Assert.DoesNotContain("ANALYZE", sql, StringComparison.OrdinalIgnoreCase));

        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        foreach (var file in new[]
                 {
                     "src/Dealoware.Infrastructure/Persistence/Migrations/20261130000100_ListingSearchWordStatistics.cs",
                     "src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs",
                 })
        {
            Assert.DoesNotContain("SET STATISTICS", File.ReadAllText(Path.Combine(root!, file)), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("ListingSearchRules.PostgresStatisticsStatements",
            File.ReadAllText(Path.Combine(root!, "src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs")), StringComparison.Ordinal);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_TheMigrationSetsTheTarget_DownPutsBackTheDefault_AndTheStartUpPathSetsItToo()
    {
        const string migrated = "dealoware_t11f_statistics_migrated";
        const string started = "dealoware_t11f_statistics_started";
        await ListingSearchDatabase.RecreatePostgresAsync(migrated);
        await ListingSearchDatabase.RecreatePostgresAsync(started);

        await using (var db = Context(migrated))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
        Assert.Equal(ListingSearchRules.WordListStatisticsTarget, await TargetAsync(migrated));

        // Down to T11a's migration: the default again; and up.
        await using (var db = Context(migrated))
            await db.GetService<IMigrator>().MigrateAsync(ListingSearchWordList.MigrationId);
        Assert.Equal(-1, await TargetAsync(migrated));
        await using (var db = Context(migrated))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
        Assert.Equal(ListingSearchRules.WordListStatisticsTarget, await TargetAsync(migrated));

        // The start-up path, twice, as two starts of a test host or of the engine in Development.
        for (var start = 0; start < 2; start++)
        {
            await using var db = Context(started);
            await DatabaseSchemaBootstrap.ApplyStartupSchemaAsync(db, "Development");
            Assert.Equal(ListingSearchRules.WordListStatisticsTarget, await TargetAsync(started));
        }

        // Nothing else differs between the two: the word list and the seven indexes.
        Assert.Equal(await ListingSearchSchemaTests.CatalogOfAsync(migrated), await ListingSearchSchemaTests.CatalogOfAsync(started));
    }

    private static DealowareDbContext Context(string database)
        => new(new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(ListingSearchDatabase.PostgresConnectionString(database)).Options);

    private static async Task<int> TargetAsync(string database)
    {
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(TargetSql, connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}
