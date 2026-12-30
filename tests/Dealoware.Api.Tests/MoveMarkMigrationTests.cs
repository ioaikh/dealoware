using System.Data.Common;
using System.Globalization;
using Dealoware.Domain.Events;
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
/// T64-09 (E7.1; T64 task document 2.7, 2.8): migration 28, <c>T64DoorwayMoveMark</c>, is the 28th,
/// followed only by T49's (migration 29), T24's (migration 30), T61's (migration 31), the counter's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36), and sorts after T63's; it is one addition, the nullable column
/// <c>EngineEvents.DoorwayBotId</c>, with no default, no index, no key, no raw SQL and no data, and
/// passes the release check; no list of the grants, the database check or the SQLite time columns
/// changes for it. On both databases, from T63's schema with events in it: every event keeps
/// every value and reads no mark; the previous release's insert, which does not name the column,
/// still works and reads none; an event with a mark is kept; down to T63's migration and up again
/// the events are still there. SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the
/// PostgreSQL CI job runs this class by name). The model matching the migrations is
/// <c>DatabasePendingModelChangesTests</c>; the release rules of every migration,
/// <c>ReleaseMigrationRulesTests</c>.
/// </summary>
public class MoveMarkMigrationTests
{
    private const string PostgresDatabase = "dealoware_t64_move_mark_migration";

    private const string Column = "DoorwayBotId";

    [Fact]
    public void T64_09_TheMigration_Is28th_FollowedOnlyByT49sT24sT61sTheCountersDropT47sT23sT28sAndT30s_SortsAfterT63s_IsOneNullableColumn_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T49's migration (29), T24's (30), T61's (31), the counter's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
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
        Assert.EndsWith("_T64DoorwayMoveMark", T64DoorwayMoveMark.MigrationId, StringComparison.Ordinal);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T64DoorwayMoveMark.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T64DoorwayMoveMark.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T64DoorwayMoveMark.MigrationId, source, migrations[T64DoorwayMoveMark.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Empty(ReleaseMigrationRules.TablesCreatedBy([migration]));
        Assert.NotEmpty(migration.OperationsByProvider);
        foreach (var operations in migration.OperationsByProvider)
        {
            var column = Assert.IsType<AddColumnOperation>(Assert.Single(operations));
            Assert.Equal((EngineEvent.TableName, nameof(EngineEvent.DoorwayBotId), typeof(Guid)), (column.Table, column.Name, column.ClrType));
            Assert.Equal(Column, column.Name);
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
            Assert.Null(column.DefaultValueSql);
        }
    }

    [Fact]
    public void T64_09_NoListChanges_TheEventIsHashedWithItsMark_AndOnlyItsExpansionChangesLater()
    {
        Assert.Contains(EngineEvent.TableName, DatabaseTableGrants.MayChange);
        Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[EngineEvent.TableName]);
        Assert.Equal(["ExpandedAt"], DatabaseCheck.ChangedColumns[EngineEvent.TableName]);
        // The mark is written once, with its row, so the restore test's hash keeps it.
        Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(EngineEvent.TableName));
        Assert.Equal(
            ["CreatedAt", "EndsAt", "ExpandedAt"],
            SqliteDateTimeOffsetRewrite.Columns.Where(c => c.Table == EngineEvent.TableName).Select(c => c.Column).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task T64_09_Sqlite_FromT63sSchemaWithEvents_EveryEventIsKept_ThePreviousReleasesInsertWorks_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T64Mark_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await AssertSchemaAsync(options, "SELECT name AS \"Value\" FROM pragma_table_info({0})");
    }

    [PostgresOnlyFact]
    public async Task T64_09_Postgres_FromT63sSchemaWithEvents_EveryEventIsKept_ThePreviousReleasesInsertWorks_AndDownAndUp()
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

        await AssertSchemaAsync(options, "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0}");
        await using (var db = new DealowareDbContext(options))
        {
            // On PostgreSQL the column is a uuid, as the bot's own ID.
            Assert.Equal("uuid", await db.Database.SqlQueryRaw<string>(
                "SELECT data_type::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0} AND column_name = {1}",
                EngineEvent.TableName, Column).SingleAsync());
        }

        NpgsqlConnection.ClearAllPools();
    }

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string columnsSql)
    {
        var negotiation = Guid.NewGuid();
        var listing = Guid.NewGuid();
        var offer = Guid.NewGuid();
        var bot = Guid.NewGuid();
        Task<List<string>> ColumnsAsync(DealowareDbContext db) => db.Database.SqlQueryRaw<string>(columnsSql, EngineEvent.TableName).ToListAsync();

        // T63's schema, with events of the previous release: a move, its warning with an end time, a listing's.
        List<string> before;
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T63DefaultStrategies.MigrationId);
            Assert.DoesNotContain(Column, await ColumnsAsync(db));
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.OfferCountered, "participant", "participant:t64-buyer", $"n:{negotiation:D}", negotiation: negotiation, offer: offer, amount: 424.99m));
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.NegotiationExpiring, "engine", null, $"n:{negotiation:D}", negotiation: negotiation, endsAt: true, dedupeKey: "expiring:t64"));
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.ListingReserved, "participant", "participant:t64-buyer", $"l:{listing:D}", listing: listing));
            before = await RowsAsync(db);
            Assert.Equal(3, before.Count);
        }

        // Up: the column is there, every event keeps every value and reads no mark.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Contains(Column, await ColumnsAsync(db));
            Assert.Equal(before, await RowsAsync(db));
            var events = await db.EngineEvents.AsNoTracking().OrderBy(e => e.Sequence).ToListAsync();
            Assert.Equal(3, events.Count);
            Assert.All(events, e => Assert.Null(e.DoorwayBotId));
            Assert.Equal((EngineEvent.OfferCountered, (Guid?)negotiation, (Guid?)offer, (decimal?)424.99m, "USD"),
                (events[0].Type, events[0].NegotiationId, events[0].OfferId, events[0].Amount, events[0].Currency));

            // The previous release, still serving while this one starts, does not name the column.
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.OfferDeclined, "participant", "participant:t64-seller", $"n:{negotiation:D}", negotiation: negotiation, offer: offer));
            Assert.Null((await db.EngineEvents.AsNoTracking().SingleAsync(e => e.Type == EngineEvent.OfferDeclined)).DoorwayBotId);

            // This release's marked move.
            db.EngineEvents.Add(EngineEvent.Record(
                EngineEvent.OfferPlaced, DateTimeOffset.Parse(At, CultureInfo.InvariantCulture), "participant:t64-buyer",
                negotiationId: negotiation, offerId: Guid.NewGuid(), amount: 90m, currency: "USD", doorwayBotId: bot));
            await db.SaveChangesAsync();
        }

        List<string> all;
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(bot, (await db.EngineEvents.AsNoTracking().SingleAsync(e => e.Type == EngineEvent.OfferPlaced)).DoorwayBotId);
            Assert.Equal(1, await db.EngineEvents.CountAsync(e => e.DoorwayBotId != null));
            all = await RowsAsync(db);
            Assert.Equal(5, all.Count);
        }

        // Down to T63's migration: the column goes, every event stays with every other value.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T63DefaultStrategies.MigrationId);
            Assert.DoesNotContain(Column, await ColumnsAsync(db));
            Assert.Equal(all, await RowsAsync(db));
            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Up again: the marks are lost with the column, and nothing else is.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Contains(Column, await ColumnsAsync(db));
            Assert.Equal(all, await RowsAsync(db));
            Assert.Equal(0, await db.EngineEvents.CountAsync(e => e.DoorwayBotId != null));
        }
    }

    private const string At = "2027-01-05T14:00:00.0000000Z";

    /// <summary>An event as the previous release writes it: every column it knows, and not the new one.</summary>
    private static Task<int> InsertAsPreviousReleaseAsync(
        DealowareDbContext db, string type, string actorKind, string? actorSub, string group,
        Guid? negotiation = null, Guid? offer = null, Guid? listing = null, decimal? amount = null, bool endsAt = false, string? dedupeKey = null)
    {
        // The IDs and texts are the test's own; a null is written as NULL, so each database coerces the rest.
        var values = new List<object>();
        string P(object? value)
        {
            if (value is null)
                return "NULL";
            values.Add(value);
            return $"{{{values.Count - 1}}}";
        }

        var sql =
            "INSERT INTO \"EngineEvents\" (\"Id\", \"Type\", \"FormatVersion\", \"CreatedAt\", \"NegotiationId\", \"OfferId\", \"ReplacesOfferId\", \"ArtifactId\", "
            + "\"Reason\", \"EndsAt\", \"Amount\", \"Currency\", \"ActorKind\", \"ActorSub\", \"DedupeKey\", \"ExpandedAt\", \"OrderGroup\") VALUES ("
            + $"{P(Guid.NewGuid())}, {P(type)}, 1, '{At}', {P(negotiation)}, {P(offer)}, NULL, {P(listing)}, "
            + $"NULL, {(endsAt ? $"'{At}'" : "NULL")}, {P(amount)}, {P(amount is null ? null : "USD")}, {P(actorKind)}, {P(actorSub)}, {P(dedupeKey)}, NULL, {P(group)})";
        return db.Database.ExecuteSqlRawAsync(sql, values);
    }

    /// <summary>Every event as stored, every column but the new one and the ones T24's and T30's migrations add after it, in number order.</summary>
    private static async Task<List<string>> RowsAsync(DealowareDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT * FROM \"EngineEvents\" ORDER BY \"Sequence\"";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            var cells = Enumerable.Range(0, reader.FieldCount)
                .Where(i => reader.GetName(i) is not (Column or nameof(EngineEvent.ParticipantSub) or nameof(EngineEvent.FullBotId)))
                .OrderBy(reader.GetName, StringComparer.Ordinal)
                .Select(i => $"{reader.GetName(i)}={(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))}");
            rows.Add(string.Join(" | ", cells));
        }

        return rows;
    }
}
