using System.Data.Common;
using Dealoware.Domain.Negotiations;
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
/// T62-21 (task document 3.6, 3.7): migration 25, <c>T62StrategyCopyAtStart</c>, is the 25th,
/// followed only by T22's (migration 26), T63's (migration 27), T64's first (migration 28), T49's (migration 29), T24's (migration 30), T61's (migration 31), T64's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36); it only adds, with no raw SQL, and passes the release check; the grants, the database
/// check's lists and the SQLite time columns hold the new table. On both databases: the previous
/// release's inserts into <c>Negotiations</c> and <c>AttachedStrategies</c> (without the new
/// columns) succeed and read back the marker false and <c>SourceCopyId</c> null; the fill's index
/// is there, filtered on the marker; a person's defaults go with the participant's row; down and
/// up again. SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL CI job
/// runs this class by name).
/// </summary>
public class StrategyStartMigrationTests
{
    private const string PostgresDatabase = "dealoware_t62_strategy_migration";

    /// <summary>The five columns migration 25 adds to existing tables, as table.column.</summary>
    private static readonly string[] AddedColumns =
    [
        "AttachedStrategies.EndsAfterMinutes",
        "AttachedStrategies.SourceCopyId",
        "Negotiations.StrategyCopiedAtStart",
        "Strategies.EndsAfterMinutes",
        "Strategies.NoLimitDefaults"
    ];

    [Fact]
    public void T62_21_TheMigration_Is25th_FollowedOnlyByT22sT63sT64sT49sT24sT61sT47sT23sT28sAndT30s_OnlyAdds_WithNoRawSql_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T22's migration (26), T63's (27), T64's first (28), T49's (29), T24's (30), T61's (31), T64's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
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
        Assert.EndsWith("_T62StrategyCopyAtStart", T62StrategyCopyAtStart.MigrationId, StringComparison.Ordinal);
        // It sorts after T21's and after the 13 Dec build's T22 ID, so a later step taking a new ID sorts after it.
        Assert.True(string.CompareOrdinal(T62StrategyCopyAtStart.MigrationId, "20261213225913") > 0);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T62StrategyCopyAtStart.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T62StrategyCopyAtStart.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T62StrategyCopyAtStart.MigrationId, source, migrations[T62StrategyCopyAtStart.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal([".ParticipantStrategyDefaults"], ReleaseMigrationRules.TablesCreatedBy([migration]).ToArray());
        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.DoesNotContain(operations, o => o is SqlOperation);
            Assert.All(operations, o => Assert.True(
                o is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
                $"{o.GetType().Name} is not an addition."));
            // Nullable, or not null with a default, so the previous release's inserts stay valid.
            foreach (var column in operations.OfType<AddColumnOperation>())
                Assert.True(column.IsNullable || column.DefaultValue is not null, column.Name);

            Assert.Equal(AddedColumns, operations.OfType<AddColumnOperation>().Select(c => $"{c.Table}.{c.Name}").Order(StringComparer.Ordinal).ToArray());
            var index = Assert.Single(operations.OfType<CreateIndexOperation>());
            Assert.Equal((NegotiationEntityConfiguration.StrategyNotCopiedIndex, "Negotiations", false), (index.Name, index.Table, index.IsUnique));
            Assert.Equal(["Status"], index.Columns);
            Assert.Equal(NegotiationEntityConfiguration.StrategyNotCopiedFilter, index.Filter);

            var table = Assert.Single(operations.OfType<CreateTableOperation>());
            var key = Assert.Single(table.ForeignKeys);
            Assert.Equal(("Participants", ReferentialAction.Cascade), (key.PrincipalTable, key.OnDelete));
            Assert.Equal(["ParticipantId"], table.PrimaryKey!.Columns);
            // The default end time's range, checked by the database (security review NIT 1): in the
            // new table's own CREATE, so it narrows nothing the previous release writes.
            var check = Assert.Single(table.CheckConstraints);
            Assert.Equal((ParticipantStrategyDefaults.EndsAfterMinutesCheck, ParticipantStrategyDefaults.EndsAfterMinutesCheckSql), (check.Name, check.Sql));
        }
    }

    [Fact]
    public void T62_21_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTable()
    {
        Assert.Contains(ParticipantStrategyDefaults.TableName, DatabaseTableGrants.MayChange);
        Assert.DoesNotContain(ParticipantStrategyDefaults.TableName, DatabaseTableGrants.ReadAndAddOnly);
        Assert.DoesNotContain(ParticipantStrategyDefaults.TableName, DatabaseCheck.HardDeleteTables);

        // The restore test counts the rows made by a cutoff by their CreatedAt (UpdatedAt would miscount).
        Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[ParticipantStrategyDefaults.TableName]);
        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns[ParticipantStrategyDefaults.TableName]);

        // The fill sets the marker without moving UpdatedAt: the restore test's hash leaves it out
        // (task document 2.9, 3.7), and nothing else of the negotiation but T63's marker (T63
        // task document 2.13, 3.7), which its fill sets the same way.
        Assert.Equal(["StrategyCopiedAtStart", "StrategyDefaultsGiven"], DatabaseCheck.UnhashedColumns["Negotiations"]);
        // T62e (task document 3.7): the conversion of the originals' end-time dates.
        Assert.Equal(["EndsAfterMinutes", "LatestEndAt"], DatabaseCheck.UnhashedColumns["Strategies"]);
        // T63f (T63 task document 2.8, 2.13): not a copy's NotSet, since the migrate step's full
        // pass sets the copy's UpdatedAt when it clears a bit (the owner's answer of 25 December
        // 2026, 17:48 ET).
        // T28: the lease of the copy that sends events is written again every few seconds.
        Assert.Equal(["Artifacts", "EventDeliveryLease", "Negotiations", "Strategies"], DatabaseCheck.UnhashedColumns.Keys.Order(StringComparer.Ordinal).ToArray());

        Assert.Contains((ParticipantStrategyDefaults.TableName, "CreatedAt"), SqliteDateTimeOffsetRewrite.Columns);
        Assert.Contains((ParticipantStrategyDefaults.TableName, "UpdatedAt"), SqliteDateTimeOffsetRewrite.Columns);
    }

    [Fact]
    public async Task T62_21_Sqlite_ThePreviousReleasesInserts_TheIndex_TheCascade_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T62Strategy_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await using (var check = new DealowareDbContext(options))
        {
            var sql = await check.Database
                .SqlQueryRaw<string>("SELECT sql AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", NegotiationEntityConfiguration.StrategyNotCopiedIndex)
                .SingleAsync();
            Assert.Contains("WHERE \"StrategyCopiedAtStart\" = FALSE", sql, StringComparison.Ordinal);
        }

        await AssertSchemaAsync(options, ColumnsSql.Sqlite);
    }

    [PostgresOnlyFact]
    public async Task T62_21_Postgres_ThePreviousReleasesInserts_TheIndex_TheCascade_AndDownAndUp()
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
            var filtered = await check.Database
                .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'Negotiations' AND indexname = {0}", NegotiationEntityConfiguration.StrategyNotCopiedIndex)
                .SingleAsync();
            Assert.Contains("(\"Status\")", filtered, StringComparison.Ordinal);
            Assert.Contains("WHERE (\"StrategyCopiedAtStart\" = false)", filtered, StringComparison.Ordinal);

            // The values as on Strategies: numeric(18,2).
            var types = await check.Database
                .SqlQueryRaw<string>(
                    "SELECT column_name || ' ' || data_type || ' ' || coalesce(numeric_precision::text, '') || ' ' || coalesce(numeric_scale::text, '') AS \"Value\" "
                    + "FROM information_schema.columns WHERE table_name = 'ParticipantStrategyDefaults' AND column_name IN ('LowestValue', 'HighestValue') ORDER BY 1")
                .ToListAsync();
            Assert.Equal(2, types.Count);
            Assert.All(types, t => Assert.EndsWith(" numeric 18 2", t, StringComparison.Ordinal));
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
        var owner = "participant:t62-" + Guid.NewGuid().ToString("N");
        var negotiation = Guid.NewGuid();
        var copy = Guid.NewGuid();
        var participant = Guid.NewGuid();
        var strategy = Guid.NewGuid();

#pragma warning disable EF1002
        // The previous release names none of the new columns.
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", \"PartyBIntent\", \"Status\", \"CreatedAt\") "
                + "VALUES ({0}, {1}, 'participant:buyer', {2}, 'buy', 'sell', 0, '2027-01-05T14:00:00.0000000Z')",
                negotiation, Guid.NewGuid(), owner);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"AttachedStrategies\" (\"Id\", \"OwnerParticipantId\", \"TargetKind\", \"TargetId\", \"SourceStrategyId\", \"SourceVersion\", \"AttachedAt\") "
                + "VALUES ({0}, {1}, {2}, {3}, {4}, 0, '2027-01-05T14:00:00.0000000Z')",
                copy, owner, (int)StrategyTargetKind.Negotiation, negotiation, Guid.NewGuid());
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Strategies\" (\"Id\", \"OwnerParticipantId\", \"Name\", \"CreatedAt\", \"UpdatedAt\", \"IsActive\") "
                + "VALUES ({0}, {1}, 'Made before T62', '2026-12-20T08:00:00.0000000Z', '2026-12-20T08:00:00.0000000Z', TRUE)",
                strategy, owner);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Participants\" (\"Id\", \"Sub\", \"CreatedAt\", \"IsActive\") VALUES ({0}, {1}, '2026-12-20T08:00:00.0000000Z', TRUE)",
                participant, owner);
        }

        await using (var db = new DealowareDbContext(options))
        {
            var read = await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation);
            Assert.False(read.StrategyCopiedAtStart);
            Assert.Equal(NegotiationStatus.Open, read.Status);
            var row = await db.AttachedStrategies.AsNoTracking().SingleAsync(a => a.Id == copy);
            Assert.Null(row.SourceCopyId);
            Assert.Null(row.EndsAfterMinutes);
            var original = await db.Strategies.AsNoTracking().SingleAsync(s => s.Id == strategy);
            Assert.Null(original.EndsAfterMinutes);
            Assert.Equal(0, original.NoLimitDefaults);
        }

        // A person's defaults: the row is keyed by the participant's row and goes with it.
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"ParticipantStrategyDefaults\" (\"ParticipantId\", \"EndsAfterMinutes\", \"Currency\", \"CreatedAt\", \"UpdatedAt\") "
                + "VALUES ({0}, 10080, 'EUR', '2027-01-05T14:00:00.0000000Z', '2027-01-05T14:00:00.0000000Z')",
                participant);
            var stored = await db.ParticipantStrategyDefaults.AsNoTracking().SingleAsync(d => d.ParticipantId == participant);
            Assert.Equal((10080, "EUR", 0, 0u), (stored.EndsAfterMinutes!.Value, stored.Currency, stored.NoLimit, stored.Version));
            // The default end time: 1 to 525,600 minutes, or none; 0 and 525,601 refused.
            foreach (var (minutes, kept) in new[] { (1, true), (525_600, true), (0, false), (525_601, false), (-1, false) })
            {
                var update = db.Database.ExecuteSqlRawAsync(
                    "UPDATE \"ParticipantStrategyDefaults\" SET \"EndsAfterMinutes\" = {0} WHERE \"ParticipantId\" = {1}", minutes, participant);
                if (kept)
                    Assert.Equal(1, await update);
                else
                    await Assert.ThrowsAnyAsync<DbException>(() => update);
            }

            Assert.Equal(525_600, (await db.ParticipantStrategyDefaults.AsNoTracking().SingleAsync(d => d.ParticipantId == participant)).EndsAfterMinutes);
            // One row per participant.
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"ParticipantStrategyDefaults\" (\"ParticipantId\", \"CreatedAt\", \"UpdatedAt\") VALUES ({0}, '2027-01-05T14:00:00.0000000Z', '2027-01-05T14:00:00.0000000Z')",
                participant));
        }

        await using (var db = new DealowareDbContext(options))
        {
            // No row for a participant that does not exist; the cascade needs SQLite's foreign
            // keys on, as the engine's own connections have them.
            await db.Database.OpenConnectionAsync();
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"ParticipantStrategyDefaults\" (\"ParticipantId\", \"CreatedAt\", \"UpdatedAt\") VALUES ({0}, '2027-01-05T14:00:00.0000000Z', '2027-01-05T14:00:00.0000000Z')",
                Guid.NewGuid()));
            await db.Database.ExecuteSqlRawAsync("DELETE FROM \"Participants\" WHERE \"Id\" = {0}", participant);
            Assert.Equal(0, await db.ParticipantStrategyDefaults.CountAsync());
        }
#pragma warning restore EF1002

        // Down to T21's migration: the table, the index and the five columns go; the rows stay.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T21StrategyGuardrails.MigrationId);
            Assert.DoesNotContain("StrategyCopiedAtStart", await db.Database.SqlQueryRaw<string>(columnsSql, "Negotiations").ToListAsync());
            var copyColumns = await db.Database.SqlQueryRaw<string>(columnsSql, "AttachedStrategies").ToListAsync();
            Assert.DoesNotContain("SourceCopyId", copyColumns);
            Assert.DoesNotContain("EndsAfterMinutes", copyColumns);
            var strategyColumns = await db.Database.SqlQueryRaw<string>(columnsSql, "Strategies").ToListAsync();
            Assert.DoesNotContain("EndsAfterMinutes", strategyColumns);
            Assert.DoesNotContain("NoLimitDefaults", strategyColumns);
            Assert.Empty(await db.Database.SqlQueryRaw<string>(columnsSql, "ParticipantStrategyDefaults").ToListAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"Negotiations\"").SingleAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"AttachedStrategies\"").SingleAsync());

            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Up again: the rows read the defaults, as the previous release's rows do.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.False((await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation)).StrategyCopiedAtStart);
            Assert.Null((await db.AttachedStrategies.AsNoTracking().SingleAsync(a => a.Id == copy)).SourceCopyId);
            Assert.Equal(0, (await db.Strategies.AsNoTracking().SingleAsync(s => s.Id == strategy)).NoLimitDefaults);
        }
    }
}
