using System.Data.Common;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Negotiations;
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
/// T22-32 (task document 3.6, 3.7): migration 26, <c>T22AssistantDoorway</c>, is the 26th,
/// followed only by T63's (migration 27), T64's first (migration 28), T49's (migration 29), T24's (migration 30), T61's (migration 31), T64's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36), and sorts after T62's; it only adds, with no raw SQL, the one nullable column
/// <c>OfferHistory.DoorwayBotId</c> and the three tables <c>WaitingAccepts</c>,
/// <c>DoorwayStops</c> and <c>DoorwayFinalMoves</c> with their keys, indexes and check, and
/// passes the release check; the grants, the database check's lists and the SQLite time columns
/// hold the new tables. On both databases: the previous release's insert into the history
/// (without the new column) succeeds and reads it null; the key of <c>DoorwayFinalMoves</c> and
/// of <c>DoorwayStops</c> refuses a second row for one negotiation and side; the unique filtered
/// index refuses a second waiting row of one offer; the status check refuses any other status;
/// down and up again. On PostgreSQL the history's append-only trigger still refuses an update of a
/// row. SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL CI job runs
/// this class by name). The model matching the migrations is <c>DatabasePendingModelChangesTests</c>.
/// </summary>
public class DoorwayMigrationTests
{
    private const string PostgresDatabase = "dealoware_t22_doorway_migration";

    private static readonly string[] NewTables = [DoorwayFinalMove.TableName, DoorwayStop.TableName, WaitingAccept.TableName];

    [Fact]
    public void T22_32_TheMigration_Is26th_FollowedOnlyByT63sT64sT49sT24sT61sT47sT23sT28sAndT30s_SortsAfterT62s_OnlyAdds_WithNoRawSql_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T63's migration (27), T64's first (28), T49's (29), T24's (30), T61's (31), T64's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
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
        Assert.EndsWith("_T22AssistantDoorway", T22AssistantDoorway.MigrationId, StringComparison.Ordinal);
        // Its ID was made when it was written: after T62's, never the 13 Dec draft's, which sorts before T62's.
        Assert.True(string.CompareOrdinal(T22AssistantDoorway.MigrationId, T62StrategyCopyAtStart.MigrationId) > 0);
        Assert.False(T22AssistantDoorway.MigrationId.StartsWith("20261213225913", StringComparison.Ordinal));

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T22AssistantDoorway.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T22AssistantDoorway.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T22AssistantDoorway.MigrationId, source, migrations[T22AssistantDoorway.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(NewTables.Select(t => "." + t).Order(StringComparer.Ordinal), ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
        foreach (var table in NewTables)
            Assert.DoesNotContain("." + table, releasedTables);

        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.DoesNotContain(operations, o => o is SqlOperation);
            Assert.All(operations, o => Assert.True(
                o is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
                $"{o.GetType().Name} is not an addition."));

            // The one column added to an existing table: nullable, no default, so the previous
            // release's inserts stay valid and its rows read null.
            var column = Assert.Single(operations.OfType<AddColumnOperation>());
            Assert.Equal((OfferHistoryEntry.TableName, nameof(OfferHistoryEntry.DoorwayBotId), typeof(Guid)), (column.Table, column.Name, column.ClrType));
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
            Assert.Null(column.DefaultValueSql);

            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name, StringComparer.Ordinal);
            Assert.Equal(NewTables, tables.Keys.Order(StringComparer.Ordinal).ToArray());
            foreach (var table in tables.Values)
            {
                // No foreign key on purpose (task document 3.6).
                Assert.Empty(table.ForeignKeys);
                Assert.Empty(table.UniqueConstraints);
            }

            var waiting = tables[WaitingAccept.TableName];
            Assert.Equal(["Id"], waiting.PrimaryKey!.Columns);
            Assert.Equal(
                ["BotId", "CreatedAt", "DecidedAt", "DecidedByBotId", "DecidedVia", "Id", "NegotiationId", "OfferId", "ParticipantId", "Reasons", "Status", "Version"],
                waiting.Columns.Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(
                ["DecidedAt", "DecidedByBotId", "DecidedVia"],
                waiting.Columns.Where(c => c.IsNullable).Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(WaitingAccept.StatusMax, waiting.Columns.Single(c => c.Name == "Status").MaxLength);
            Assert.Equal(WaitingAccept.DecidedViaMax, waiting.Columns.Single(c => c.Name == "DecidedVia").MaxLength);
            // Every column's type, pinned here because nothing else compares a hand-written
            // migration with the model (the pending-changes test reads only the snapshot).
            AssertColumnTypes(waiting, new()
            {
                ["Id"] = typeof(Guid), ["OfferId"] = typeof(Guid), ["NegotiationId"] = typeof(Guid),
                ["ParticipantId"] = typeof(Guid), ["BotId"] = typeof(Guid), ["Reasons"] = typeof(int),
                ["Status"] = typeof(string), ["CreatedAt"] = typeof(DateTimeOffset), ["DecidedAt"] = typeof(DateTimeOffset),
                ["DecidedVia"] = typeof(string), ["DecidedByBotId"] = typeof(Guid), ["Version"] = typeof(uint),
            });
            Assert.Equal(0u, waiting.Columns.Single(c => c.Name == "Version").DefaultValue);
            // The status check, in the table's own create, so it narrows nothing.
            var check = Assert.Single(waiting.CheckConstraints);
            Assert.Equal((WaitingAccept.StatusCheck, WaitingAccept.StatusCheckSql), (check.Name, check.Sql));
            Assert.Equal("CK_WaitingAccepts_Status", WaitingAccept.StatusCheck);

            var stops = tables[DoorwayStop.TableName];
            Assert.Equal(["NegotiationId", "Side"], stops.PrimaryKey!.Columns);
            Assert.Equal(["CreatedAt", "NegotiationId", "Reason", "Side"], stops.Columns.Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.All(stops.Columns, c => Assert.False(c.IsNullable, c.Name));
            Assert.Equal((4, 20), (stops.Columns.Single(c => c.Name == "Side").MaxLength!.Value, stops.Columns.Single(c => c.Name == "Reason").MaxLength!.Value));
            AssertColumnTypes(stops, new()
            {
                ["NegotiationId"] = typeof(Guid), ["Side"] = typeof(string), ["Reason"] = typeof(string),
                ["CreatedAt"] = typeof(DateTimeOffset),
            });
            Assert.Empty(stops.CheckConstraints);

            var moves = tables[DoorwayFinalMove.TableName];
            Assert.Equal(["NegotiationId", "Side"], moves.PrimaryKey!.Columns);
            Assert.Equal(["BotId", "CreatedAt", "Move", "NegotiationId", "OfferId", "Side"], moves.Columns.Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(["OfferId"], moves.Columns.Where(c => c.IsNullable).Select(c => c.Name).ToArray());
            Assert.Equal((1, 8), (moves.Columns.Single(c => c.Name == "Side").MaxLength!.Value, moves.Columns.Single(c => c.Name == "Move").MaxLength!.Value));
            AssertColumnTypes(moves, new()
            {
                ["NegotiationId"] = typeof(Guid), ["Side"] = typeof(string), ["Move"] = typeof(string),
                ["OfferId"] = typeof(Guid), ["BotId"] = typeof(Guid), ["CreatedAt"] = typeof(DateTimeOffset),
            });
            Assert.Empty(moves.CheckConstraints);

            var indexes = operations.OfType<CreateIndexOperation>().ToDictionary(i => i.Name, StringComparer.Ordinal);
            Assert.Equal(
                [WaitingAcceptEntityConfiguration.OfferIndex, WaitingAcceptEntityConfiguration.OfferWaitingIndex, WaitingAcceptEntityConfiguration.ParticipantIndex],
                indexes.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.All(indexes.Values, i => Assert.Equal(WaitingAccept.TableName, i.Table));
            var oneWaiting = indexes[WaitingAcceptEntityConfiguration.OfferWaitingIndex];
            Assert.Equal(("IX_WaitingAccepts_Offer_Waiting", true, "\"Status\" = 'waiting'"), (oneWaiting.Name, oneWaiting.IsUnique, oneWaiting.Filter));
            Assert.Equal(["OfferId"], oneWaiting.Columns);
            var participant = indexes[WaitingAcceptEntityConfiguration.ParticipantIndex];
            Assert.Equal(("IX_WaitingAccepts_Participant", false, (string?)null), (participant.Name, participant.IsUnique, participant.Filter));
            Assert.Equal(["ParticipantId", "CreatedAt"], participant.Columns);
            var offer = indexes[WaitingAcceptEntityConfiguration.OfferIndex];
            Assert.Equal(("IX_WaitingAccepts_Offer", false, (string?)null), (offer.Name, offer.IsUnique, offer.Filter));
            Assert.Equal(["OfferId", "Status"], offer.Columns);
        }
    }

    private static void AssertColumnTypes(CreateTableOperation table, Dictionary<string, Type> types)
    {
        Assert.Equal(types.Keys.Order(StringComparer.Ordinal), table.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(table.Columns, c => Assert.True(types[c.Name] == c.ClrType, $"{table.Name}.{c.Name} is {c.ClrType.Name}, not {types[c.Name].Name}."));
    }

    [Fact]
    public void T22_32_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTables()
    {
        // The status of a waiting accept changes; a stop row and a final move never change.
        Assert.Contains(WaitingAccept.TableName, DatabaseTableGrants.MayChange);
        Assert.DoesNotContain(WaitingAccept.TableName, DatabaseTableGrants.ReadAndAddOnly);
        foreach (var table in new[] { DoorwayStop.TableName, DoorwayFinalMove.TableName })
        {
            Assert.Contains(table, DatabaseTableGrants.ReadAndAddOnly);
            Assert.DoesNotContain(table, DatabaseTableGrants.MayChange);
        }

        Assert.Equal(DoorwayStop.TableName, DatabaseTableGrants.DoorwayStopsTable);
        Assert.Equal(DoorwayFinalMove.TableName, DatabaseTableGrants.DoorwayFinalMovesTable);

        foreach (var table in NewTables)
        {
            Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[table]);
            Assert.DoesNotContain(table, DatabaseCheck.HardDeleteTables);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(table), table);
        }

        Assert.Equal(["DecidedAt"], DatabaseCheck.ChangedColumns[WaitingAccept.TableName]);
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(DoorwayStop.TableName));
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(DoorwayFinalMove.TableName));
        // The history's new column is set at the insert and never changed: hashed as the rest of the row.
        Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(OfferHistoryEntry.TableName));
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(OfferHistoryEntry.TableName));

        (string, string)[] times =
        [
            (DoorwayFinalMove.TableName, "CreatedAt"),
            (DoorwayStop.TableName, "CreatedAt"),
            (WaitingAccept.TableName, "CreatedAt"),
            (WaitingAccept.TableName, "DecidedAt")
        ];
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).ToArray());
    }

    [Fact]
    public async Task T22_32_Sqlite_TheHistoryColumn_TheKeys_TheOneWaitingIndex_TheCheck_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T22Doorway_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await using (var check = new DealowareDbContext(options))
        {
            var sql = await check.Database
                .SqlQueryRaw<string>("SELECT sql AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", WaitingAcceptEntityConfiguration.OfferWaitingIndex)
                .SingleAsync();
            Assert.StartsWith("CREATE UNIQUE INDEX", sql, StringComparison.Ordinal);
            Assert.Contains("WHERE \"Status\" = 'waiting'", sql, StringComparison.Ordinal);
        }

        await AssertSchemaAsync(options, ColumnsSql.Sqlite);
    }

    [PostgresOnlyFact]
    public async Task T22_32_Postgres_TheHistoryColumn_TheKeys_TheOneWaitingIndex_TheCheck_TheTrigger_AndDownAndUp()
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
                .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'WaitingAccepts' AND indexname = {0}", WaitingAcceptEntityConfiguration.OfferWaitingIndex)
                .SingleAsync();
            Assert.StartsWith("CREATE UNIQUE INDEX", filtered, StringComparison.Ordinal);
            Assert.Contains("(\"OfferId\")", filtered, StringComparison.Ordinal);
            Assert.Contains("'waiting'", filtered, StringComparison.Ordinal);

            // The history's append-only trigger is still there, and not changed by the column.
            var triggers = await check.Database
                .SqlQueryRaw<string>("SELECT tgname AS \"Value\" FROM pg_trigger WHERE tgrelid = '\"OfferHistory\"'::regclass AND NOT tgisinternal ORDER BY tgname")
                .ToListAsync();
            Assert.Equal(["offer_history_append_only_row", "offer_history_append_only_truncate"], triggers);
        }

        await AssertSchemaAsync(options, ColumnsSql.Postgres);
        NpgsqlConnection.ClearAllPools();
    }

    private static class ColumnsSql
    {
        public const string Sqlite = "SELECT name AS \"Value\" FROM pragma_table_info({0})";

        public const string Postgres = "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0}";
    }

    private const string At = "2027-01-05T14:00:00.0000000Z";

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string columnsSql)
    {
        var negotiation = Guid.NewGuid();
        var offerOne = Guid.NewGuid();
        var offerTwo = Guid.NewGuid();
        var history = Guid.NewGuid();
        var participant = Guid.NewGuid();
        var bot = Guid.NewGuid();

#pragma warning disable EF1002
        // The previous release names no new column: its history row is valid and reads DoorwayBotId null.
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"OfferHistory\" (\"Id\", \"NegotiationId\", \"OfferId\", \"Action\", \"Actor\", \"Amount\", \"Currency\", \"Terms\", \"CreatedAt\") "
                + "VALUES ({0}, {1}, {2}, 'placed', 'participant:t22-buyer', 10.50, 'USD', NULL, '" + At + "')",
                history, negotiation, offerOne);
            var row = await db.OfferHistory.AsNoTracking().SingleAsync(h => h.Id == history);
            Assert.Null(row.DoorwayBotId);
            Assert.Equal(OfferHistoryEntry.Placed, row.Action);

            // A doorway move's row names its bot.
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"OfferHistory\" (\"Id\", \"NegotiationId\", \"OfferId\", \"Action\", \"Actor\", \"CreatedAt\", \"DoorwayBotId\") "
                + "VALUES ({0}, {1}, {2}, 'countered', 'participant:t22-seller', '" + At + "', {3})",
                Guid.NewGuid(), negotiation, offerTwo, bot);
            Assert.Equal(bot, (await db.OfferHistory.AsNoTracking().SingleAsync(h => h.OfferId == offerTwo)).DoorwayBotId);

            if (db.Database.IsNpgsql())
            {
                // The append-only trigger still refuses an update of a history row, the new column's too.
                var refused = await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                    "UPDATE \"OfferHistory\" SET \"DoorwayBotId\" = {0} WHERE \"Id\" = {1}", bot, history));
                Assert.Contains(OfferHistoryEntry.AppendOnlyMessage, refused.Message, StringComparison.Ordinal);
                Assert.Null((await db.OfferHistory.AsNoTracking().SingleAsync(h => h.Id == history)).DoorwayBotId);
            }
        }

        // Stop rows: one per negotiation and side; a and b, and both for the repeat, live side by side.
        await using (var db = new DealowareDbContext(options))
        {
            foreach (var (side, reason) in new[] { (DoorwaySide.A, DoorwayStop.RoundLimit), (DoorwaySide.B, DoorwayStop.RoundLimit), (DoorwaySide.Both, DoorwayStop.Repeat) })
                Assert.Equal(1, await InsertStopAsync(db, negotiation, side, reason));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertStopAsync(db, negotiation, DoorwaySide.A, DoorwayStop.Repeat));
            Assert.Equal(1, await InsertStopAsync(db, Guid.NewGuid(), DoorwaySide.A, DoorwayStop.RoundLimit));
            var stops = await db.DoorwayStops.AsNoTracking().Where(s => s.NegotiationId == negotiation).OrderBy(s => s.Side).ToListAsync();
            Assert.Equal(
                [(DoorwaySide.A, DoorwayStop.RoundLimit), (DoorwaySide.B, DoorwayStop.RoundLimit), (DoorwaySide.Both, DoorwayStop.Repeat)],
                stops.Select(s => (s.Side, s.Reason)).ToArray());
        }

        // Final moves: the key refuses a second one for one negotiation and side, whatever the move.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(1, await InsertFinalMoveAsync(db, negotiation, DoorwaySide.A, DoorwayFinalMove.Decline, offerOne, bot));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertFinalMoveAsync(db, negotiation, DoorwaySide.A, DoorwayFinalMove.Close, null, bot));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertFinalMoveAsync(db, negotiation, DoorwaySide.A, DoorwayFinalMove.Decline, offerOne, Guid.NewGuid()));
            // The other side's own final move, a close with no offer.
            Assert.Equal(1, await InsertFinalMoveAsync(db, negotiation, DoorwaySide.B, DoorwayFinalMove.Close, null, bot));
            var moves = await db.DoorwayFinalMoves.AsNoTracking().Where(m => m.NegotiationId == negotiation).OrderBy(m => m.Side).ToListAsync();
            Assert.Equal(
                [(DoorwaySide.A, DoorwayFinalMove.Decline, (Guid?)offerOne), (DoorwaySide.B, DoorwayFinalMove.Close, (Guid?)null)],
                moves.Select(m => (m.Side, m.Move, m.OfferId)).ToArray());
            Assert.All(moves, m => Assert.Equal(bot, m.BotId));
        }

        // Waiting accepts: one waiting row per offer; decided rows beside it; the status checked.
        await using (var db = new DealowareDbContext(options))
        {
            var first = Guid.NewGuid();
            Assert.Equal(1, await InsertWaitingAsync(db, first, offerOne, negotiation, participant, bot, WaitingAccept.Waiting));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertWaitingAsync(db, Guid.NewGuid(), offerOne, negotiation, participant, bot, WaitingAccept.Waiting));
            // Another offer's wait, and decided rows of the same offer, are not bound by the index.
            Assert.Equal(1, await InsertWaitingAsync(db, Guid.NewGuid(), offerTwo, negotiation, participant, bot, WaitingAccept.Waiting));
            Assert.Equal(1, await InsertWaitingAsync(db, Guid.NewGuid(), offerOne, negotiation, participant, bot, WaitingAccept.Rejected));
            Assert.Equal(1, await InsertWaitingAsync(db, Guid.NewGuid(), offerOne, negotiation, participant, bot, WaitingAccept.Rejected));
            foreach (var status in new[] { "pending", "Waiting", "", "ended" })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertWaitingAsync(db, Guid.NewGuid(), Guid.NewGuid(), negotiation, participant, bot, status));

            // The conditional update of the approval: once decided, a new wait of the offer fits.
            var decidedAt = DateTimeOffset.Parse(At, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(1, await db.WaitingAccepts
                .Where(w => w.Id == first && w.Status == WaitingAccept.Waiting)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(w => w.Status, WaitingAccept.Approved)
                    .SetProperty(w => w.DecidedAt, (DateTimeOffset?)decidedAt)
                    .SetProperty(w => w.DecidedVia, WaitingAccept.ViaFull)
                    .SetProperty(w => w.DecidedByBotId, (Guid?)bot)
                    .SetProperty(w => w.Version, w => w.Version + 1u)));
            Assert.Equal(0, await db.WaitingAccepts
                .Where(w => w.Id == first && w.Status == WaitingAccept.Waiting)
                .ExecuteUpdateAsync(u => u.SetProperty(w => w.Status, WaitingAccept.Rejected)));
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE \"WaitingAccepts\" SET \"Status\" = 'ended' WHERE \"Id\" = {0}", first));
            Assert.Equal(1, await InsertWaitingAsync(db, Guid.NewGuid(), offerOne, negotiation, participant, bot, WaitingAccept.Waiting));

            var read = await db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == first);
            Assert.Equal(
                (offerOne, negotiation, participant, bot, WaitingAccept.Approved, WaitingAccept.ViaFull, (Guid?)bot, 1u),
                (read.OfferId, read.NegotiationId, read.ParticipantId, read.BotId, read.Status, read.DecidedVia, read.DecidedByBotId, read.Version));
            Assert.Equal(WaitingAcceptReasons.EveryAcceptWaits | WaitingAcceptReasons.AfterStop, read.Reasons);
            Assert.Equal(decidedAt, read.DecidedAt);
            Assert.Equal(1, await db.WaitingAccepts.CountAsync(w => w.OfferId == offerOne && w.Status == WaitingAccept.Waiting));
        }
#pragma warning restore EF1002

        // Down to T62's migration: the three tables and the column go; the history rows stay.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T62StrategyCopyAtStart.MigrationId);
            Assert.DoesNotContain("DoorwayBotId", await db.Database.SqlQueryRaw<string>(columnsSql, OfferHistoryEntry.TableName).ToListAsync());
            foreach (var table in NewTables)
                Assert.Empty(await db.Database.SqlQueryRaw<string>(columnsSql, table).ToListAsync());
            Assert.Equal(2, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"OfferHistory\"").SingleAsync());

            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Up again: the rows read DoorwayBotId null, as the previous release's rows do; the new tables are empty.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.All(await db.OfferHistory.AsNoTracking().ToListAsync(), h => Assert.Null(h.DoorwayBotId));
            Assert.Equal(0, await db.WaitingAccepts.CountAsync());
            Assert.Equal(0, await db.DoorwayStops.CountAsync());
            Assert.Equal(0, await db.DoorwayFinalMoves.CountAsync());
        }
    }

#pragma warning disable EF1002
    private static Task<int> InsertStopAsync(DealowareDbContext db, Guid negotiation, string side, string reason)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"DoorwayStops\" (\"NegotiationId\", \"Side\", \"Reason\", \"CreatedAt\") VALUES ({0}, {1}, {2}, '" + At + "')",
            negotiation, side, reason);

    private static Task<int> InsertFinalMoveAsync(DealowareDbContext db, Guid negotiation, string side, string move, Guid? offer, Guid bot)
        => offer is { } id
            ? db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"DoorwayFinalMoves\" (\"NegotiationId\", \"Side\", \"Move\", \"OfferId\", \"BotId\", \"CreatedAt\") VALUES ({0}, {1}, {2}, {3}, {4}, '" + At + "')",
                negotiation, side, move, id, bot)
            : db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"DoorwayFinalMoves\" (\"NegotiationId\", \"Side\", \"Move\", \"BotId\", \"CreatedAt\") VALUES ({0}, {1}, {2}, {3}, '" + At + "')",
                negotiation, side, move, bot);

    private static Task<int> InsertWaitingAsync(DealowareDbContext db, Guid id, Guid offer, Guid negotiation, Guid participant, Guid bot, string status)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"WaitingAccepts\" (\"Id\", \"OfferId\", \"NegotiationId\", \"ParticipantId\", \"BotId\", \"Reasons\", \"Status\", \"CreatedAt\") "
            + "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6}, '" + At + "')",
            id, offer, negotiation, participant, bot, (int)(WaitingAcceptReasons.EveryAcceptWaits | WaitingAcceptReasons.AfterStop), status);
#pragma warning restore EF1002
}
