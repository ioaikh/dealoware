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
/// T30-29 (E7.1; docs/specs/2026-12-30__spec__spec__t30-full-bot-mark.md): migration 36,
/// <c>T30FullBotMark</c>, is the newest; it is one addition, the nullable column
/// <c>EngineEvents.FullBotId</c>, with no default, no index, no key, no raw SQL and no data, and
/// passes the release check; no list of the grants, the database check or the SQLite time columns
/// changes for it. On both databases, from T28's schema with events in it: every event keeps
/// every value, T64's mark among them, and names no full bot; the previous release's insert, which
/// does not name the column, still works and reads none; an event with one is kept; down to T28's
/// migration and up again the events are still there. SQLite always; the PostgreSQL case when
/// <c>DB_HOST</c> is set (the PostgreSQL CI job runs this class by name).
/// </summary>
public class FullBotMarkMigrationTests
{
    private const string PostgresDatabase = "dealoware_t30_full_bot_mark_migration";

    private const string Column = "FullBotId";

    [Fact]
    public void T30_29_TheMigration_IsThe36thAndNewest_IsOneNullableColumn_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(36, ordered.Count);
        Assert.Equal(T30FullBotMark.MigrationId, ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, ordered[^2]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T30FullBotMark.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T30FullBotMark.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T30FullBotMark.MigrationId, source, migrations[T30FullBotMark.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Empty(ReleaseMigrationRules.TablesCreatedBy([migration]));
        Assert.NotEmpty(migration.OperationsByProvider);
        foreach (var operations in migration.OperationsByProvider)
        {
            var column = Assert.IsType<AddColumnOperation>(Assert.Single(operations));
            Assert.Equal((EngineEvent.TableName, nameof(EngineEvent.FullBotId), typeof(Guid)), (column.Table, column.Name, column.ClrType));
            Assert.Equal(Column, column.Name);
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
            Assert.Null(column.DefaultValueSql);
        }
    }

    [Fact]
    public void T30_29_NoListChanges_TheEventIsHashedWithItsMark_AndOnlyItsExpansionChangesLater()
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
    public async Task T30_29_Sqlite_FromT28sSchemaWithEvents_EveryEventIsKept_ThePreviousReleasesInsertWorks_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T30Mark_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await AssertSchemaAsync(options, "SELECT name AS \"Value\" FROM pragma_table_info({0})");
    }

    [PostgresOnlyFact]
    public async Task T30_29_Postgres_FromT28sSchemaWithEvents_EveryEventIsKept_ThePreviousReleasesInsertWorks_AndDownAndUp()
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
        var assistant = Guid.NewGuid();
        Task<List<string>> ColumnsAsync(DealowareDbContext db) => db.Database.SqlQueryRaw<string>(columnsSql, EngineEvent.TableName).ToListAsync();

        // T28's schema, with events of the previous release: a move, its warning with an end time, a listing's.
        List<string> before;
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T28NegotiationContactEmail.MigrationId);
            Assert.DoesNotContain(Column, await ColumnsAsync(db));
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.OfferCountered, "participant", "participant:t30-buyer", $"n:{negotiation:D}", negotiation: negotiation, offer: offer, amount: 424.99m, doorwayBot: assistant));
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.NegotiationExpiring, "engine", null, $"n:{negotiation:D}", negotiation: negotiation, endsAt: true, dedupeKey: "expiring:t30"));
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.ListingReserved, "participant", "participant:t30-buyer", $"l:{listing:D}", listing: listing));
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
            Assert.All(events, e => Assert.Null(e.FullBotId));
            Assert.Equal([assistant, null, null], events.Select(e => e.DoorwayBotId).ToArray());
            Assert.Equal((EngineEvent.OfferCountered, (Guid?)negotiation, (Guid?)offer, (decimal?)424.99m, "USD"),
                (events[0].Type, events[0].NegotiationId, events[0].OfferId, events[0].Amount, events[0].Currency));

            // The previous release, still serving while this one starts, does not name the column.
            Assert.Equal(1, await InsertAsPreviousReleaseAsync(db, EngineEvent.OfferDeclined, "participant", "participant:t30-seller", $"n:{negotiation:D}", negotiation: negotiation, offer: offer));
            Assert.Null((await db.EngineEvents.AsNoTracking().SingleAsync(e => e.Type == EngineEvent.OfferDeclined)).FullBotId);

            // This release's marked move.
            var placed = EngineEvent.Record(
                EngineEvent.OfferPlaced, DateTimeOffset.Parse(At, CultureInfo.InvariantCulture), "participant:t30-buyer",
                negotiationId: negotiation, offerId: Guid.NewGuid(), amount: 90m, currency: "USD");
            placed.NoteFullBot(new AskingFullBot("participant:t30-buyer", bot));
            db.EngineEvents.Add(placed);
            await db.SaveChangesAsync();
        }

        List<string> all;
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(bot, (await db.EngineEvents.AsNoTracking().SingleAsync(e => e.Type == EngineEvent.OfferPlaced)).FullBotId);
            Assert.Equal(1, await db.EngineEvents.CountAsync(e => e.FullBotId != null));
            all = await RowsAsync(db);
            Assert.Equal(5, all.Count);
        }

        // Down to T28's migration: the column goes, every event stays with every other value.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T28NegotiationContactEmail.MigrationId);
            Assert.DoesNotContain(Column, await ColumnsAsync(db));
            Assert.Equal(all, await RowsAsync(db));
            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Up again: the marks are lost with the column, and nothing else is.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Contains(Column, await ColumnsAsync(db));
            Assert.Equal(all, await RowsAsync(db));
            Assert.Equal(0, await db.EngineEvents.CountAsync(e => e.FullBotId != null));
        }
    }

    private const string At = "2027-01-05T14:00:00.0000000Z";

    /// <summary>An event as the previous release writes it: every column it knows, and not the new one.</summary>
    private static Task<int> InsertAsPreviousReleaseAsync(
        DealowareDbContext db, string type, string actorKind, string? actorSub, string group,
        Guid? negotiation = null, Guid? offer = null, Guid? listing = null, decimal? amount = null, bool endsAt = false, string? dedupeKey = null, Guid? doorwayBot = null)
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
            + "\"Reason\", \"EndsAt\", \"Amount\", \"Currency\", \"ActorKind\", \"ActorSub\", \"DedupeKey\", \"ExpandedAt\", \"OrderGroup\", \"ParticipantSub\", \"DoorwayBotId\") VALUES ("
            + $"{P(Guid.NewGuid())}, {P(type)}, 1, '{At}', {P(negotiation)}, {P(offer)}, NULL, {P(listing)}, "
            + $"NULL, {(endsAt ? $"'{At}'" : "NULL")}, {P(amount)}, {P(amount is null ? null : "USD")}, {P(actorKind)}, {P(actorSub)}, {P(dedupeKey)}, NULL, {P(group)}, NULL, {P(doorwayBot)})";
        return db.Database.ExecuteSqlRawAsync(sql, values);
    }

    /// <summary>Every event as stored, every column but the new one, in number order.</summary>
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
                .Where(i => reader.GetName(i) != Column)
                .OrderBy(reader.GetName, StringComparer.Ordinal)
                .Select(i => $"{reader.GetName(i)}={(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))}");
            rows.Add(string.Join(" | ", cells));
        }

        return rows;
    }
}
