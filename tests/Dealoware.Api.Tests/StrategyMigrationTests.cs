using System.Data.Common;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21-30 (task document 3.6, 3.7): migration 24, <c>20261213204731_T21StrategyGuardrails</c>, is
/// the 24th, followed only by T62's (migration 25), T22's (migration 26), T63's (migration 27), T64's first (migration 28), T49's (migration 29), T24's (migration 30), T61's (migration 31), T64's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36); it only adds, with no raw SQL, and passes the release check; the grants, the
/// database check's lists and the SQLite time columns hold the new table and columns. On both
/// databases: the previous release's insert into <c>Strategies</c> (without the new columns)
/// succeeds and reads back the defaults; a flag stored against its default is kept; the live
/// unique index of the copies holds; down and up again. SQLite always; the PostgreSQL case when
/// <c>DB_HOST</c> is set (the PostgreSQL CI job runs this class by name).
/// </summary>
public class StrategyMigrationTests
{
    private const string PostgresDatabase = "dealoware_t21_strategy_migration";

    private static readonly string[] NewStrategyColumns =
    [
        "AcceptNeedsOwner", "AcceptedTerms", "Currency", "HighestValue", "LatestEndAt",
        "LowestValue", "MaxRounds", "StricterAfterDeal", "Version"
    ];

    [Fact]
    public void T21_30_TheMigration_Is24th_FollowedOnlyByT62sT22sT63sT64sT49sT24sT61sT47sT23sT28sAndT30s_OnlyAdds_WithNoRawSql_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T62's migration (25), T22's (26), T63's (27), T64's first (28), T49's (29), T24's (30), T61's (31), T64's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
        Assert.Equal(36, ordered.Count);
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
        Assert.Equal("20261213204731_T21StrategyGuardrails", T21StrategyGuardrails.MigrationId);
        Assert.Equal(T20PlatformCaller.MigrationId, ordered[^14]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T21StrategyGuardrails.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T21StrategyGuardrails.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T21StrategyGuardrails.MigrationId, source, migrations[T21StrategyGuardrails.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal([".AttachedStrategies"], ReleaseMigrationRules.TablesCreatedBy([migration]).ToArray());
        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.DoesNotContain(operations, o => o is SqlOperation);
            Assert.All(operations, o => Assert.True(
                o is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
                $"{o.GetType().Name} is not an addition."));
            // The new columns of Strategies: the two flags and the version not null with a default,
            // everything else nullable, so the previous release's insert stays valid.
            foreach (var column in operations.OfType<AddColumnOperation>())
            {
                Assert.Equal("Strategies", column.Table);
                Assert.True(column.IsNullable || column.DefaultValue is not null, column.Name);
            }

            Assert.Equal(NewStrategyColumns, operations.OfType<AddColumnOperation>().Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            var live = operations.OfType<CreateIndexOperation>().Single(i => i.Name == AttachedStrategyEntityConfiguration.LiveIndex);
            Assert.True(live.IsUnique);
            Assert.Equal(["OwnerParticipantId", "TargetKind", "TargetId"], live.Columns);
            Assert.Equal(AttachedStrategyEntityConfiguration.LiveFilter, live.Filter);
        }
    }

    [Fact]
    public void T21_30_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTableAndColumns()
    {
        Assert.Contains("AttachedStrategies", DatabaseTableGrants.MayChange);
        Assert.DoesNotContain("AttachedStrategies", DatabaseTableGrants.ReadAndAddOnly);
        // The engine never deletes a copy: the delete scan keeps it out of this list.
        Assert.DoesNotContain("AttachedStrategies", DatabaseCheck.HardDeleteTables);
        Assert.DoesNotContain("Strategies", DatabaseCheck.HardDeleteTables);

        Assert.Equal("AttachedAt", DatabaseCheck.CreatedColumns["AttachedStrategies"]);
        Assert.Equal(["UpdatedAt", "DetachedAt"], DatabaseCheck.ChangedColumns["AttachedStrategies"]);
        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns["Strategies"]);

        foreach (var column in new[] { "AttachedAt", "DetachedAt", "LatestEndAt", "UpdatedAt" })
            Assert.Contains(("AttachedStrategies", column), SqliteDateTimeOffsetRewrite.Columns);
        Assert.Contains(("Strategies", "LatestEndAt"), SqliteDateTimeOffsetRewrite.Columns);
    }

    [Fact]
    public async Task T21_30_Sqlite_ThePreviousReleasesInsert_TheFlags_TheLiveIndex_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T21Strategy_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await AssertSchemaAsync(options, ColumnsSql.Sqlite);
    }

    [PostgresOnlyFact]
    public async Task T21_30_Postgres_ThePreviousReleasesInsert_TheFlags_TheLiveIndex_TheTypes_AndDownAndUp()
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs));
        await using (var conn = new NpgsqlConnection(baseCs))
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

        await using (var check = new DealowareDbContext(options))
        {
            // The values as the offers' amounts: numeric(18,2), so more places would be rounded, which the engine refuses first.
            var types = await check.Database
                .SqlQueryRaw<string>(
                    "SELECT column_name || ' ' || data_type || ' ' || coalesce(numeric_precision::text, '') || ' ' || coalesce(numeric_scale::text, '') AS \"Value\" "
                    + "FROM information_schema.columns WHERE table_name IN ('Strategies', 'AttachedStrategies') AND column_name IN ('LowestValue', 'HighestValue') ORDER BY 1")
                .ToListAsync();
            Assert.Equal(4, types.Count);
            Assert.All(types, t => Assert.EndsWith(" numeric 18 2", t, StringComparison.Ordinal));

            var filtered = await check.Database
                .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'AttachedStrategies' AND indexname = {0}", AttachedStrategyEntityConfiguration.LiveIndex)
                .SingleAsync();
            Assert.Contains("UNIQUE", filtered, StringComparison.Ordinal);
            Assert.Contains("WHERE (\"DetachedAt\" IS NULL)", filtered, StringComparison.Ordinal);
        }

        await AssertSchemaAsync(options, ColumnsSql.Postgres);
        NpgsqlConnection.ClearAllPools();
    }

    private static class ColumnsSql
    {
        public const string Sqlite = "SELECT name AS \"Value\" FROM pragma_table_info({0})";

        public const string Postgres = "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0}";
    }

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string columnsSql)
    {
        var owner = "participant:t21-" + Guid.NewGuid().ToString("N");
        var old = Guid.NewGuid();

#pragma warning disable EF1002
        // The previous release names none of the new columns.
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Strategies\" (\"Id\", \"OwnerParticipantId\", \"Name\", \"StrategyBody\", \"CreatedAt\", \"UpdatedAt\", \"IsActive\") "
                + "VALUES ({0}, {1}, 'Made before T21', 'Old body', '2026-11-20T08:00:00.0000000Z', '2026-11-20T08:00:00.0000000Z', TRUE)",
                old, owner);
        }

        await using (var db = new DealowareDbContext(options))
        {
            var read = await db.Strategies.AsNoTracking().SingleAsync(s => s.Id == old);
            Assert.Equal(StrategyGuardrails.Default, read.Guardrails);
            Assert.True(read.AcceptNeedsOwner);
            Assert.False(read.StricterAfterDeal);
            Assert.Null(read.AcceptedTermsJson);
            Assert.Equal(0u, read.Version);
        }

        // A flag set against its database default is stored as set, by the engine's insert.
        var guardrails = StrategyRules.Validate(
            new StrategyGuardrailsInput(LowestValue: 80, HighestValue: 120.5m, Currency: "usd", AcceptNeedsOwner: false, AcceptedTerms: ["Pick-up only"], StricterAfterDeal: true),
            DateTimeOffset.UtcNow,
            stored: null).Guardrails!;
        var made = Strategy.Create(owner, "Made by T21", null, guardrails).Strategy!;
        await using (var db = new DealowareDbContext(options))
        {
            db.Strategies.Add(made);
            await db.SaveChangesAsync();
        }

        await using (var db = new DealowareDbContext(options))
        {
            var read = await db.Strategies.AsNoTracking().SingleAsync(s => s.Id == made.Id);
            Assert.False(read.AcceptNeedsOwner);
            Assert.True(read.StricterAfterDeal);
            Assert.Equal(guardrails, read.Guardrails);
        }

        // One live copy per side and target; a detached one, another side or another target are free.
        var target = Guid.NewGuid();
        const string Insert =
            "INSERT INTO \"AttachedStrategies\" (\"Id\", \"OwnerParticipantId\", \"TargetKind\", \"TargetId\", \"SourceStrategyId\", \"SourceVersion\", \"AttachedAt\", \"DetachedAt\", \"DetachReason\") "
            + "VALUES ({0}, {1}, {2}, {3}, {4}, 0, '2027-01-05T14:00:00.0000000Z', NULL, NULL)";
        const string InsertDetached =
            "INSERT INTO \"AttachedStrategies\" (\"Id\", \"OwnerParticipantId\", \"TargetKind\", \"TargetId\", \"SourceStrategyId\", \"SourceVersion\", \"AttachedAt\", \"DetachedAt\", \"DetachReason\") "
            + "VALUES ({0}, {1}, {2}, {3}, {4}, 0, '2027-01-05T14:00:00.0000000Z', '2027-01-05T15:00:00.0000000Z', 'replaced')";
        var listing = (int)StrategyTargetKind.Listing;
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.ExecuteSqlRawAsync(InsertDetached, Guid.NewGuid(), owner, listing, target, old);
            await db.Database.ExecuteSqlRawAsync(Insert, Guid.NewGuid(), owner, listing, target, old);
            await db.Database.ExecuteSqlRawAsync(InsertDetached, Guid.NewGuid(), owner, listing, target, made.Id);
            await db.Database.ExecuteSqlRawAsync(Insert, Guid.NewGuid(), "participant:other-side", listing, target, old);
            await db.Database.ExecuteSqlRawAsync(Insert, Guid.NewGuid(), owner, (int)StrategyTargetKind.Negotiation, target, old);
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(Insert, Guid.NewGuid(), owner, listing, target, made.Id));
        }
#pragma warning restore EF1002

        await using (var db = new DealowareDbContext(options))
        {
            var copies = await db.AttachedStrategies.AsNoTracking().Where(a => a.TargetId == target).ToListAsync();
            Assert.Equal(5, copies.Count);
            Assert.Equal(3, copies.Count(a => a.DetachedAt is null));
            Assert.All(copies, a =>
            {
                Assert.Equal(StrategyGuardrails.Default, a.Guardrails);
                Assert.Equal(0u, a.Version);
                Assert.Null(a.UpdatedAt);
            });
            Assert.Equal(2, copies.Count(a => a.DetachReason == AttachedStrategy.ReasonReplaced));
        }

        // Down to T20's migration: the table and the nine columns go; the rows of Strategies stay.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T20PlatformCaller.MigrationId);
            var strategyColumns = await db.Database.SqlQueryRaw<string>(columnsSql, "Strategies").ToListAsync();
            Assert.Empty(strategyColumns.Intersect(NewStrategyColumns));
            Assert.Contains("StrategyBody", strategyColumns);
            Assert.Empty(await db.Database.SqlQueryRaw<string>(columnsSql, "AttachedStrategies").ToListAsync());
            Assert.Equal(2, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"Strategies\"").SingleAsync());

            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Equal(
                NewStrategyColumns,
                (await db.Database.SqlQueryRaw<string>(columnsSql, "Strategies").ToListAsync()).Intersect(NewStrategyColumns).Order(StringComparer.Ordinal).ToArray());
        }

        // Up again: the rows read the defaults, as the previous release's rows do.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.All(await db.Strategies.AsNoTracking().Where(s => s.OwnerParticipantId == owner).ToListAsync(),
                s => Assert.Equal(StrategyGuardrails.Default, s.Guardrails));
            Assert.Equal(0, await db.AttachedStrategies.CountAsync());
        }
    }
}
