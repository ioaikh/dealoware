using System.Data.Common;
using System.Globalization;
using Dealoware.Api;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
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
/// T24-33 (task document 3.10, 6): migration 30, <c>T24ReportsSuspensionBlocking</c>, is the 30th,
/// followed only by T61's (migration 31), the counter's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36), and sorts after T49's; it only adds, with no raw SQL and no data, the four nullable columns
/// (<c>Participants.SuspensionReason</c> and <c>SuspendedAt</c>, <c>Artifacts.RemovalReason</c>,
/// <c>EngineEvents.ParticipantSub</c>), the index <c>IX_Participants_NotShown</c> and the tables
/// <c>Reports</c> and <c>ParticipantBlocks</c>, and passes the release check; the grants, the database
/// check's lists and the SQLite time columns hold them. On both databases: up from T49's migration
/// with every row and value kept; the previous release's reads and writes, which name no new column,
/// work on the new schema, and a participant it deactivates is suspended with no reason; one open
/// report per reporter and target, one live block per pair, the two checks; down and up again.
/// SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL CI job runs this
/// class by name). The model matching the migrations is <c>DatabasePendingModelChangesTests</c>.
/// </summary>
public class SuspensionMigrationTests
{
    private const string PostgresDatabase = "dealoware_t24_suspension_migration";

    private static readonly string[] NewTables = [ParticipantBlock.TableName, Report.TableName];

    private static readonly string[] AddedColumns =
    [
        "Artifacts.RemovalReason", "EngineEvents.ParticipantSub", "Participants.SuspendedAt", "Participants.SuspensionReason"
    ];

    [Fact]
    public void T24_33_TheMigration_Is30th_FollowedOnlyByT61sTheCountersDropT47sT23sT28sAndT30s_SortsAfterT49s_OnlyAdds_WithNoRawSqlAndNoData_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T61's migration (31), the counter's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
        Assert.Equal(36, ordered.Count);
        Assert.Equal(T30FullBotMark.MigrationId, ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, ordered[^2]);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, ordered[^3]);
        Assert.Equal(T47Knowledge.MigrationId, ordered[^4]);
        Assert.Equal(T64DropParticipantBudgets_Contract.MigrationId, ordered[^5]);
        Assert.Equal(T61FieldChecks.MigrationId, ordered[^6]);
        Assert.Equal(T24ReportsSuspensionBlocking.MigrationId, ordered[^7]);
        Assert.Equal(T49Ratings.MigrationId, ordered[^8]);
        Assert.EndsWith("_T24ReportsSuspensionBlocking", T24ReportsSuspensionBlocking.MigrationId, StringComparison.Ordinal);
        Assert.True(string.CompareOrdinal(T24ReportsSuspensionBlocking.MigrationId, T49Ratings.MigrationId) > 0);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T24ReportsSuspensionBlocking.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T24ReportsSuspensionBlocking.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T24ReportsSuspensionBlocking.MigrationId, source, migrations[T24ReportsSuspensionBlocking.MigrationId]);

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

            // Nullable with no default, so the previous release's rows are valid and read null.
            var columns = operations.OfType<AddColumnOperation>().ToDictionary(c => $"{c.Table}.{c.Name}", StringComparer.Ordinal);
            Assert.Equal(AddedColumns, columns.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.All(columns.Values, c =>
            {
                Assert.True(c.IsNullable, c.Name);
                Assert.Null(c.DefaultValue);
                Assert.Null(c.DefaultValueSql);
            });
            Assert.Equal((typeof(string), (int?)Participant.SuspensionReasonMax), (columns["Participants.SuspensionReason"].ClrType, columns["Participants.SuspensionReason"].MaxLength));
            Assert.Equal(typeof(DateTimeOffset), columns["Participants.SuspendedAt"].ClrType);
            Assert.Equal((typeof(string), (int?)Artifact.RemovalReasonMax), (columns["Artifacts.RemovalReason"].ClrType, columns["Artifacts.RemovalReason"].MaxLength));
            Assert.Equal((typeof(string), (int?)EngineEvent.MaxActorSubLength), (columns["EngineEvents.ParticipantSub"].ClrType, columns["EngineEvents.ParticipantSub"].MaxLength));

            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name, StringComparer.Ordinal);
            Assert.Equal(NewTables, tables.Keys.Order(StringComparer.Ordinal).ToArray());
            foreach (var table in tables.Values)
            {
                // No foreign key on purpose, as T22's doorway rows (task document 3.10).
                Assert.Empty(table.ForeignKeys);
                Assert.Empty(table.UniqueConstraints);
                Assert.Equal(["Id"], table.PrimaryKey!.Columns);
            }

            var reports = tables[Report.TableName];
            AssertColumnTypes(reports, new()
            {
                ["Id"] = typeof(Guid), ["ReporterSub"] = typeof(string), ["SubjectKind"] = typeof(string),
                ["SubjectId"] = typeof(string), ["SubjectOwnerSub"] = typeof(string), ["Reason"] = typeof(string),
                ["Status"] = typeof(string), ["CreatedAt"] = typeof(DateTimeOffset), ["DecidedAt"] = typeof(DateTimeOffset),
                ["Version"] = typeof(uint),
            });
            // The text can be null, so an erasure can take it and leave the row.
            Assert.Equal(["DecidedAt", "Reason", "SubjectOwnerSub"], reports.Columns.Where(c => c.IsNullable).Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(
                (Report.SubMax, Report.SubjectKindMax, Report.SubMax, Report.SubMax, Report.ReasonMax, Report.StatusMax),
                (MaxLength(reports, "ReporterSub"), MaxLength(reports, "SubjectKind"), MaxLength(reports, "SubjectId"), MaxLength(reports, "SubjectOwnerSub"), MaxLength(reports, "Reason"), MaxLength(reports, "Status")));
            Assert.Equal(0u, reports.Columns.Single(c => c.Name == "Version").DefaultValue);
            Assert.Equal(
                [(Report.StatusCheck, Report.StatusCheckSql), (Report.SubjectKindCheck, Report.SubjectKindCheckSql)],
                reports.CheckConstraints.Select(c => (c.Name, c.Sql)).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray());

            var blocks = tables[ParticipantBlock.TableName];
            AssertColumnTypes(blocks, new()
            {
                ["Id"] = typeof(Guid), ["OwnerSub"] = typeof(string), ["BlockedSub"] = typeof(string),
                ["CreatedAt"] = typeof(DateTimeOffset), ["RemovedAt"] = typeof(DateTimeOffset),
            });
            Assert.Equal(["RemovedAt"], blocks.Columns.Where(c => c.IsNullable).Select(c => c.Name).ToArray());
            Assert.Equal((ParticipantBlock.SubMax, ParticipantBlock.SubMax), (MaxLength(blocks, "OwnerSub"), MaxLength(blocks, "BlockedSub")));
            Assert.Empty(blocks.CheckConstraints);

            var indexes = operations.OfType<CreateIndexOperation>()
                .OrderBy(i => i.Name, StringComparer.Ordinal)
                .Select(i => (i.Name, i.Table, string.Join(',', i.Columns), i.IsUnique, i.Filter))
                .ToArray();
            Assert.Equal(
                [
                    ("IX_ParticipantBlocks_LivePair", "ParticipantBlocks", "OwnerSub,BlockedSub", true, "\"RemovedAt\" IS NULL"),
                    ("IX_Participants_NotShown", "Participants", "Sub", false, "NOT \"IsActive\" OR \"DeletedAt\" IS NOT NULL"),
                    ("IX_Reports_Open_Reporter_Subject", "Reports", "ReporterSub,SubjectKind,SubjectId", true, "\"Status\" = 'open'"),
                    ("IX_Reports_Status_CreatedAt_Id", "Reports", "Status,CreatedAt,Id", false, null),
                    ("IX_Reports_Subject_Status", "Reports", "SubjectKind,SubjectId,Status", false, null),
                ],
                indexes);
        }

        // The checks hold the code's words, all of them.
        Assert.Equal(
            Report.StatusCheckSql,
            "\"Status\" IN (" + string.Join(", ", new[] { Report.Open, Report.Dismissed, Report.Removed, Report.Suspended }.Select(s => $"'{s}'")) + ")");
        Assert.Equal(
            Report.SubjectKindCheckSql,
            "\"SubjectKind\" IN (" + string.Join(", ", new[] { Report.KindListing, Report.KindParticipant }.Select(s => $"'{s}'")) + ")");
    }

    private static int MaxLength(CreateTableOperation table, string column) => table.Columns.Single(c => c.Name == column).MaxLength!.Value;

    /// <summary>Every column's type, pinned here because nothing else compares a hand-written migration with the model.</summary>
    private static void AssertColumnTypes(CreateTableOperation table, Dictionary<string, Type> types)
    {
        Assert.Equal(types.Keys.Order(StringComparer.Ordinal), table.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(table.Columns, c => Assert.True(types[c.Name] == c.ClrType, $"{table.Name}.{c.Name} is {c.ClrType.Name}, not {types[c.Name].Name}."));
    }

    [Fact]
    public void T24_33_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTablesAndColumns()
    {
        // A report's status moves and an unblock marks its row; the engine deletes neither.
        foreach (var table in NewTables)
        {
            Assert.Contains(table, DatabaseTableGrants.MayChange);
            Assert.DoesNotContain(table, DatabaseTableGrants.ReadAndAddOnly);
            Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[table]);
            Assert.DoesNotContain(table, DatabaseCheck.HardDeleteTables);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(table), table);
        }

        Assert.Equal(["DecidedAt"], DatabaseCheck.ChangedColumns[Report.TableName]);
        Assert.Equal(["RemovedAt"], DatabaseCheck.ChangedColumns[ParticipantBlock.TableName]);
        // The new columns are written with UpdatedAt (a suspension, a removal) or at the insert (the
        // event): hashed as the rest of their rows.
        Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey("Participants"));

        (string, string)[] times =
        [
            (ParticipantBlock.TableName, "CreatedAt"),
            (ParticipantBlock.TableName, "RemovedAt"),
            (Report.TableName, "CreatedAt"),
            (Report.TableName, "DecidedAt"),
        ];
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).ToArray());
        Assert.Contains(("Participants", "SuspendedAt"), SqliteDateTimeOffsetRewrite.Columns);
    }

    [Fact]
    public async Task T24_33_Sqlite_UpFromT49_KeepsEveryRow_ThePreviousReleasesWrites_TheIndexes_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T24Suspension_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await AssertSchemaAsync(options, Catalog.Sqlite);

        await using var check = new DealowareDbContext(options);
        foreach (var (name, start, filter) in new[]
                 {
                     (ParticipantEntityConfiguration.NotShownIndex, "CREATE INDEX", "WHERE NOT \"IsActive\" OR \"DeletedAt\" IS NOT NULL"),
                     (ParticipantBlockEntityConfiguration.LivePairIndex, "CREATE UNIQUE INDEX", "WHERE \"RemovedAt\" IS NULL"),
                     ("IX_Reports_Open_Reporter_Subject", "CREATE UNIQUE INDEX", "WHERE \"Status\" = 'open'"),
                 })
        {
            var sql = await check.Database.SqlQueryRaw<string>("SELECT sql AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", name).SingleAsync();
            Assert.StartsWith(start, sql, StringComparison.Ordinal);
            Assert.Contains(filter, sql, StringComparison.Ordinal);
        }
    }

    [PostgresOnlyFact]
    public async Task T24_33_Postgres_UpFromT49_KeepsEveryRow_ThePreviousReleasesWrites_TheIndexes_AndDownAndUp()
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

        await AssertSchemaAsync(options, Catalog.Postgres);

        await using (var check = new DealowareDbContext(options))
        {
            foreach (var (name, start, filter) in new[]
                     {
                         (ParticipantEntityConfiguration.NotShownIndex, "CREATE INDEX", "WHERE ((NOT \"IsActive\") OR (\"DeletedAt\" IS NOT NULL))"),
                         (ParticipantBlockEntityConfiguration.LivePairIndex, "CREATE UNIQUE INDEX", "WHERE (\"RemovedAt\" IS NULL)"),
                         ("IX_Reports_Open_Reporter_Subject", "CREATE UNIQUE INDEX", "'open'"),
                     })
            {
                var sql = await check.Database.SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = {0}", name).SingleAsync();
                Assert.StartsWith(start, sql, StringComparison.Ordinal);
                Assert.Contains(filter, sql, StringComparison.Ordinal);
            }

            // Text of the lengths the code has.
            Assert.Equal(
                ["Artifacts.RemovalReason 500", "EngineEvents.ParticipantSub 200", "Participants.SuspensionReason 500"],
                await check.Database.SqlQueryRaw<string>(
                    "SELECT table_name || '.' || column_name || ' ' || character_maximum_length AS \"Value\" FROM information_schema.columns "
                    + "WHERE table_schema = current_schema() AND table_name || '.' || column_name IN "
                    + "('Artifacts.RemovalReason', 'EngineEvents.ParticipantSub', 'Participants.SuspensionReason') ORDER BY 1").ToListAsync());
        }

        NpgsqlConnection.ClearAllPools();
    }

    /// <summary>Each database's own way to name its tables and their columns.</summary>
    private sealed record Catalog(string Tables, string Columns)
    {
        public static readonly Catalog Sqlite = new(
            "SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name",
            "SELECT name AS \"Value\" FROM pragma_table_info({0})");

        public static readonly Catalog Postgres = new(
            "SELECT table_name::text AS \"Value\" FROM information_schema.tables WHERE table_schema = current_schema() AND table_type = 'BASE TABLE' ORDER BY 1",
            "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0} ORDER BY ordinal_position");
    }

    private const string At = "2026-12-20T14:00:00.0000000Z";

#pragma warning disable EF1002
    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, Catalog catalog)
    {
        Guid active = Guid.NewGuid(), deactivated = Guid.NewGuid(), removed = Guid.NewGuid(), listing = Guid.NewGuid(), engineEvent = Guid.NewGuid();

        // The database as T49's migration leaves it, with rows of its own.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T49Ratings.MigrationId);
            await InsertParticipantAsync(db, active, "true", null);
            await InsertParticipantAsync(db, deactivated, "false", null);
            await InsertParticipantAsync(db, removed, "true", At);
            await InsertListingAsync(db, listing, $"participant:{active}");
            await InsertEventAsync(db, engineEvent, listing);
        }

        // Every table of T49's schema with its columns, and what each one holds.
        Dictionary<string, List<string>> columnsBefore;
        Dictionary<string, List<string>> rowsBefore;
        await using (var db = new DealowareDbContext(options))
        {
            columnsBefore = await ColumnsAsync(db, catalog);
            rowsBefore = await RowsAsync(db, columnsBefore);
            Assert.DoesNotContain(Report.TableName, columnsBefore.Keys);
            Assert.Equal(3, rowsBefore["Participants"].Count);
        }

        // Up, to this migration and no further: the previous release's own columns, read by name as it
        // reads them, hold what they held.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(T24ReportsSuspensionBlocking.MigrationId);
        await using (var db = new DealowareDbContext(options))
        {
            var after = await ColumnsAsync(db, catalog);
            Assert.Equal(NewTables, after.Keys.Except(columnsBefore.Keys).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(
                AddedColumns,
                columnsBefore.SelectMany(t => after[t.Key].Except(t.Value).Select(c => $"{t.Key}.{c}")).Order(StringComparer.Ordinal).ToArray());
            var rowsAfter = await RowsAsync(db, columnsBefore);
            foreach (var table in columnsBefore.Keys.Where(t => t != "__EFMigrationsHistory"))
                Assert.Equal(rowsBefore[table], rowsAfter[table]);

            // The old rows as the new code reads them: a deactivated participant is suspended with no reason.
            var rows = await db.Participants.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(p => p.Id);
            Assert.Equal((false, null, null), (rows[deactivated].IsActive, rows[deactivated].SuspensionReason, rows[deactivated].SuspendedAt));
            Assert.All(rows.Values, p => Assert.Null(p.SuspensionReason));
            Assert.Null((await db.Artifacts.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == listing)).RemovalReason);
            // One column: the model has T30's too, which this schema does not have yet.
            Assert.Null(await db.EngineEvents.AsNoTracking().Where(e => e.Id == engineEvent).Select(e => e.ParticipantSub).SingleAsync());
        }

        // The previous release beside the new one, or after a rollback: its inserts and its
        // deactivation name no new column, and its reactivation leaves the reason as it was.
        await using (var db = new DealowareDbContext(options))
        {
            var late = Guid.NewGuid();
            await InsertParticipantAsync(db, late, "true", null);
            var lateListing = Guid.NewGuid();
            await InsertListingAsync(db, lateListing, $"participant:{late}");
            await InsertEventAsync(db, Guid.NewGuid(), lateListing);
            Assert.Equal(1, await SetActiveAsync(db, late, "false"));
            var row = await db.Participants.AsNoTracking().SingleAsync(p => p.Id == late);
            Assert.Equal((false, null, null), (row.IsActive, row.SuspensionReason, row.SuspendedAt));

            var suspended = await db.Participants.SingleAsync(p => p.Id == active);
            var now = DateTimeOffset.Parse(At, CultureInfo.InvariantCulture);
            Assert.True(suspended.Suspend("TEST reason.", now));
            suspended.MarkEdited(now);
            await db.SaveChangesAsync();
            Assert.Equal(1, await SetActiveAsync(db, active, "true"));
            db.ChangeTracker.Clear();
            row = await db.Participants.AsNoTracking().SingleAsync(p => p.Id == active);
            Assert.Equal((true, "TEST reason.", now), (row.IsActive, row.SuspensionReason, row.SuspendedAt));
        }

        await AssertReportsAsync(options);
        await AssertBlocksAsync(options);

        // Down to T49's migration: what was added goes, the rows stay; and up again.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T49Ratings.MigrationId);
            var down = await ColumnsAsync(db, catalog);
            Assert.Equal(columnsBefore.Keys.Order(StringComparer.Ordinal), down.Keys.Order(StringComparer.Ordinal));
            foreach (var (table, columns) in columnsBefore)
                Assert.Equal(columns, down[table]);
            Assert.Equal(4, (await RowsAsync(db, columnsBefore))["Participants"].Count);
            await db.GetService<IMigrator>().MigrateAsync(T24ReportsSuspensionBlocking.MigrationId);
        }

        await using (var db = new DealowareDbContext(options))
        {
            Assert.All(await db.Participants.IgnoreQueryFilters().AsNoTracking().ToListAsync(), p => Assert.Null(p.SuspensionReason));
            Assert.Equal((0, 0), (await db.Reports.CountAsync(), await db.ParticipantBlocks.CountAsync()));
        }
    }

    /// <summary>One open report per reporter and target; decided ones beside it; the two checks; the entity's own round trip.</summary>
    private static async Task AssertReportsAsync(DbContextOptions<DealowareDbContext> options)
    {
        var now = DateTimeOffset.Parse(At, CultureInfo.InvariantCulture);
        var target = Guid.NewGuid();
        await using (var db = new DealowareDbContext(options))
        {
            db.Reports.Add(Report.OfListing("participant:r", target, "participant:o", "TEST copied\ntext «as sent»", now));
            db.Reports.Add(Report.OfParticipant("participant:r", "participant:o", new string('ü', Report.ReasonMax), now));
            // Another reporter's report of the same listing.
            db.Reports.Add(Report.OfListing("participant:r2", target, "participant:o", "TEST the same", now));
            await db.SaveChangesAsync();
        }

        await using (var db = new DealowareDbContext(options))
        {
            db.Reports.Add(Report.OfListing("participant:r", target, "participant:o", "TEST again", now));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = new DealowareDbContext(options))
        {
            var report = await db.Reports.SingleAsync(r => r.SubjectId == target.ToString("D") && r.ReporterSub == "participant:r");
            Assert.Equal(
                (Report.KindListing, "participant:o", "TEST copied\ntext «as sent»", Report.Open, now, (DateTimeOffset?)null, 0u),
                (report.SubjectKind, report.SubjectOwnerSub, report.Reason, report.Status, report.CreatedAt, report.DecidedAt, report.Version));
            Assert.True(report.Decide(Report.Dismissed, now.AddHours(1)));
            Assert.False(report.Decide(Report.Removed, now.AddHours(2)));
            await db.SaveChangesAsync();
            // Decided: the same person may report the same listing again.
            db.Reports.Add(Report.OfListing("participant:r", target, "participant:o", "TEST again", now));
            await db.SaveChangesAsync();
            Assert.Equal(3, await db.Reports.CountAsync(r => r.SubjectId == target.ToString("D")));
        }

        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal((Report.Dismissed, now.AddHours(1), 1u), await db.Reports.AsNoTracking()
                .Where(r => r.Status == Report.Dismissed).Select(r => new ValueTuple<string, DateTimeOffset?, uint>(r.Status, r.DecidedAt, r.Version)).SingleAsync());
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Reports\" SET \"Status\" = 'closed'"));
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Reports\" SET \"SubjectKind\" = 'offer'"));
            // The text can go while the row stays (T52).
            Assert.Equal(4, await db.Database.ExecuteSqlRawAsync("UPDATE \"Reports\" SET \"Reason\" = NULL"));
        }

        // The entity's own rules.
        Assert.Throws<ArgumentException>(() => Report.OfParticipant("participant:r", "participant:r", "x", now));
        Assert.Throws<ArgumentException>(() => Report.OfListing("participant:o", target, "participant:o", "x", now));
        Assert.Throws<ArgumentException>(() => Report.OfListing("participant:r", Guid.Empty, "participant:o", "x", now));
        foreach (var bad in new[] { "", " ", " x", "x\n", "a\0b", new string('x', Report.ReasonMax + 1) })
            Assert.ThrowsAny<ArgumentException>(() => Report.OfParticipant("participant:r", "participant:o", bad, now));
        Assert.Throws<ArgumentException>(() => Report.OfParticipant("participant:r", "participant:o", "x", now).Decide(Report.Open, now));
    }

    /// <summary>One live block per pair, in each direction its own; a lifted one stays beside a new one.</summary>
    private static async Task AssertBlocksAsync(DbContextOptions<DealowareDbContext> options)
    {
        var now = DateTimeOffset.Parse(At, CultureInfo.InvariantCulture);
        await using (var db = new DealowareDbContext(options))
        {
            db.ParticipantBlocks.Add(ParticipantBlock.Create("participant:a", "participant:b", now));
            db.ParticipantBlocks.Add(ParticipantBlock.Create("participant:b", "participant:a", now));
            await db.SaveChangesAsync();
        }

        await using (var db = new DealowareDbContext(options))
        {
            db.ParticipantBlocks.Add(ParticipantBlock.Create("participant:a", "participant:b", now));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = new DealowareDbContext(options))
        {
            var block = await db.ParticipantBlocks.SingleAsync(b => b.OwnerSub == "participant:a");
            Assert.True(block.Remove(now.AddHours(1)));
            Assert.False(block.Remove(now.AddHours(2)));
            Assert.Equal(now.AddHours(1), block.RemovedAt);
            await db.SaveChangesAsync();
            db.ParticipantBlocks.Add(ParticipantBlock.Create("participant:a", "participant:b", now.AddHours(3)));
            await db.SaveChangesAsync();
            Assert.Equal(2, await db.ParticipantBlocks.CountAsync(b => b.OwnerSub == "participant:a"));
            Assert.Equal(1, await db.ParticipantBlocks.CountAsync(b => b.OwnerSub == "participant:a" && b.RemovedAt == null));
        }

        Assert.Throws<ArgumentException>(() => ParticipantBlock.Create("participant:a", "participant:a", now));
    }

    private static async Task<Dictionary<string, List<string>>> ColumnsAsync(DealowareDbContext db, Catalog catalog)
    {
        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in await db.Database.SqlQueryRaw<string>(catalog.Tables).ToListAsync())
            found[table] = await db.Database.SqlQueryRaw<string>(catalog.Columns, table).ToListAsync();
        return found;
    }

    /// <summary>Every row of each table given, read with the columns given alone, one text a row, sorted.</summary>
    private static async Task<Dictionary<string, List<string>>> RowsAsync(DealowareDbContext db, Dictionary<string, List<string>> columns)
    {
        await db.Database.OpenConnectionAsync();
        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (table, names) in columns)
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            // As text on PostgreSQL, so that a type the reader has no .NET type for (the word list) is read too.
            command.CommandText = $"SELECT {string.Join(", ", names.Select(n => db.Database.IsNpgsql() ? $"\"{n}\"::text" : $"\"{n}\""))} FROM \"{table}\"";
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "(null)" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            rows.Sort(StringComparer.Ordinal);
            found[table] = rows;
        }

        return found;
    }

    // ---- The previous release's writes: they name no column of T24's ----

    private static Task<int> InsertParticipantAsync(DealowareDbContext db, Guid id, string isActive, string? deletedAt)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Participants\" (\"Id\", \"Sub\", \"DisplayName\", \"CreatedAt\", \"IsActive\", \"DeletedAt\") "
            + "VALUES ({0}, {1}, 'TEST before T24', '" + At + "', " + isActive + ", " + (deletedAt is null ? "NULL" : $"'{deletedAt}'") + ")",
            id, $"participant:{id}");

    private static Task<int> SetActiveAsync(DealowareDbContext db, Guid id, string isActive)
        => db.Database.ExecuteSqlRawAsync("UPDATE \"Participants\" SET \"IsActive\" = " + isActive + ", \"Version\" = \"Version\" + 1 WHERE \"Id\" = {0}", id);

    private static Task<int> InsertListingAsync(DealowareDbContext db, Guid id, string owner)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\") VALUES ({0}, {1}, 'sell', '" + At + "', '[]')",
            id, owner);

    private static Task<int> InsertEventAsync(DealowareDbContext db, Guid id, Guid listing)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"EngineEvents\" (\"Id\", \"Type\", \"FormatVersion\", \"CreatedAt\", \"ArtifactId\", \"ActorKind\", \"OrderGroup\") "
            + "VALUES ({0}, 'listing-removed', 1, '" + At + "', {1}, 'operator', {2})",
            id, listing, $"l:{listing:D}");
#pragma warning restore EF1002
}
