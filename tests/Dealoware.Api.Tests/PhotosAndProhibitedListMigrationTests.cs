using System.Data.Common;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Prohibited;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-70 and T23-62 (E1.5, E1.6, A5, task document 3.2, 4): migration 34,
/// <c>T23PhotosAndProhibitedList</c>, is the newest and only adds: two tables, two nullable columns
/// and an index on the holds, and the list's starting rows. Column by column it is the model, and it
/// passes the release check; the grants, the database check's lists and the SQLite time columns hold
/// the two tables. On both databases: the release before it writes a listing and a hold as it did;
/// the starting rows are the code's, on a migrated database and on a Development one, and a word the
/// operator deleted does not come back at a restart; the same words once for each kind among the
/// rows not deleted; the checks and the two foreign keys; down and up again. SQLite always; the
/// PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL CI job runs this class by name). The
/// release rules of every migration are <c>ReleaseMigrationRulesTests</c>'.
/// </summary>
public class PhotosAndProhibitedListMigrationTests
{
    private const string PostgresDatabase = "dealoware_t23_photos_migration";

    private static readonly string[] NewTables = [ListingPhoto.TableName, ProhibitedEntry.TableName];

    private static readonly DateTimeOffset At = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void T23_70_TheMigration_IsThe34thAndNewest_OnlyAdds_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(34, ordered.Count);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, ordered[^1]);
        Assert.Equal(T47Knowledge.MigrationId, ordered[^2]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T23PhotosAndProhibitedList.MigrationId + ".cs"));
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            ordered.SkipLast(1).Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T23PhotosAndProhibitedList.MigrationId, source, migrations[T23PhotosAndProhibitedList.MigrationId]);
        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.Equal(NewTables, operations.OfType<CreateTableOperation>().Select(t => t.Name).Order(StringComparer.Ordinal));
            var columns = operations.OfType<AddColumnOperation>().ToList();
            Assert.Equal(["Findings", "ReleasedTextHash"], columns.Select(c => c.Name));
            Assert.All(columns, c => Assert.True(
                c.Table == ListingHold.TableName && c.IsNullable && c.DefaultValue is null && c.DefaultValueSql is null, c.Name));
            // The one statement of its own writes the starting rows of the new table.
            Assert.StartsWith("INSERT INTO \"ProhibitedEntries\" ", Assert.Single(operations.OfType<SqlOperation>()).Sql.TrimStart(), StringComparison.Ordinal);
            Assert.Equal(
                [
                    "IX_ListingHolds_ArtifactId_HeldAt on ListingHolds (ArtifactId, HeldAt)",
                    "IX_ListingPhotos_ArtifactId_CreatedAt on ListingPhotos (ArtifactId, CreatedAt)",
                    "IX_ListingPhotos_NextTryAt on ListingPhotos (NextTryAt) where \"NextTryAt\" IS NOT NULL",
                    "IX_ListingPhotos_RequestedBySub_CreatedAt on ListingPhotos (RequestedBySub, CreatedAt)",
                    "IX_ListingPhotos_Unswept on ListingPhotos (Id) where \"SweptAt\" IS NULL",
                    "IX_ProhibitedEntries_CategoryId on ProhibitedEntries (CategoryId)",
                    "IX_ProhibitedEntries_Kind_Normalized on ProhibitedEntries (Kind, Normalized) unique where \"DeletedAt\" IS NULL",
                ],
                operations.OfType<CreateIndexOperation>().Select(i => Index(i.Name, i.Table, i.Columns, i.IsUnique, i.Filter)).Order(StringComparer.Ordinal));
            Assert.Equal(2 + 2 + 1 + 7, operations.Count);
        }
    }

    /// <summary>A hand-kept migration is compared with the model here: the pending-changes test reads only the snapshot.</summary>
    [Fact]
    public void T23_70_TheTwoTables_AndTheHoldsColumns_AreTheDocuments_AndTheModels()
    {
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options;
        using var db = new DealowareDbContext(options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var type = ReleaseMigrationRules.MigrationsOfTheApp()[T23PhotosAndProhibitedList.MigrationId];
        var operations = ReleaseMigrationRules.Read(T23PhotosAndProhibitedList.MigrationId, string.Empty, type).OperationsByProvider.First();

        string[] photo =
        [
            "ArtifactId Guid", "Attempts Int32", "CheckedAt DateTimeOffset?", "CreatedAt DateTimeOffset", "DeletedAt DateTimeOffset?",
            "FilesAttempt Int32?", "Height Int32?", "Id Guid", "Labels String?", "Lapses Int32", "LastTakenAt DateTimeOffset?",
            "LeaseUntil DateTimeOffset?", "NextTryAt DateTimeOffset?", "RefusedReason String? 40", "RequestedBySub String 256", "State String 12",
            "SweptAt DateTimeOffset?", "UpdatedAt DateTimeOffset", "UploadExpiresAt DateTimeOffset", "UploadedAt DateTimeOffset?",
            "Version UInt32 = 0", "Width Int32?",
        ];
        string[] entry =
        [
            "CategoryId Guid?", "CreatedAt DateTimeOffset", "DeletedAt DateTimeOffset?", "Id Guid", "Kind String 10", "Normalized String 100",
            "Outcome String? 10", "Text String 100", "UpdatedAt DateTimeOffset", "Version UInt32 = 0",
        ];
        foreach (var (table, expected, clr) in new[] { (ListingPhoto.TableName, photo, typeof(ListingPhoto)), (ProhibitedEntry.TableName, entry, typeof(ProhibitedEntry)) })
        {
            var created = operations.OfType<CreateTableOperation>().Single(t => t.Name == table);
            var entity = model.FindEntityType(clr)!;
            Assert.Equal(expected, created.Columns.Select(c => Column(c.Name, c.ClrType, c.IsNullable, c.MaxLength, c.DefaultValue)).Order(StringComparer.Ordinal));
            Assert.Equal(expected, entity.GetProperties().Select(ColumnOf).Order(StringComparer.Ordinal));
            Assert.Equal(["Id"], created.PrimaryKey!.Columns);
            Assert.Empty(created.UniqueConstraints);

            var check = Assert.Single(created.CheckConstraints);
            var modelCheck = Assert.Single(entity.GetCheckConstraints());
            Assert.Equal((modelCheck.Name, modelCheck.Sql), (check.Name, check.Sql));

            // Restrict: neither a listing with photos nor a category with words goes from the database.
            var key = Assert.Single(created.ForeignKeys);
            var modelKey = Assert.Single(entity.GetForeignKeys());
            Assert.Equal((modelKey.GetConstraintName(), modelKey.PrincipalEntityType.GetTableName(), ReferentialAction.Restrict), (key.Name, key.PrincipalTable, key.OnDelete));
            Assert.Equal(DeleteBehavior.Restrict, modelKey.DeleteBehavior);

            Assert.Equal(
                entity.GetIndexes().Select(i => Index(i.GetDatabaseName()!, table, i.Properties.Select(p => p.Name), i.IsUnique, i.GetFilter())).Order(StringComparer.Ordinal),
                operations.OfType<CreateIndexOperation>().Where(i => i.Table == table).Select(i => Index(i.Name, i.Table, i.Columns, i.IsUnique, i.Filter)).Order(StringComparer.Ordinal));
        }

        var hold = model.FindEntityType(typeof(ListingHold))!;
        string[] added = ["Findings String?", "ReleasedTextHash String? 64"];
        Assert.Equal(added, operations.OfType<AddColumnOperation>().Select(c => Column(c.Name, c.ClrType, c.IsNullable, c.MaxLength, c.DefaultValue)));
        Assert.Equal(added, new[] { nameof(ListingHold.Findings), nameof(ListingHold.ReleasedTextHash) }.Select(p => ColumnOf(hold.FindProperty(p)!)));
        Assert.Contains(hold.GetIndexes(), i => i.GetDatabaseName() == ListingHold.HistoryIndexName && !i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["ArtifactId", "HeldAt"]));
    }

    private static string ColumnOf(IProperty p) => Column(p.GetColumnName(), p.ClrType, p.IsNullable, p.GetMaxLength(), p.FindAnnotation(RelationalAnnotationNames.DefaultValue)?.Value);

    private static string Column(string name, Type type, bool nullable, int? length, object? value)
        => $"{name} {(Nullable.GetUnderlyingType(type) ?? type).Name}{(nullable ? "?" : "")}{(length is null ? "" : " " + length)}{(value is null ? "" : " = " + value)}";

    private static string Index(string name, string table, IEnumerable<string> columns, bool unique, string? filter)
        => $"{name} on {table} ({string.Join(", ", columns)}){(unique ? " unique" : "")}{(filter is null ? "" : " where " + filter)}";

    [Fact]
    public void T23_70_TheGrants_TheDatabaseChecksLists_AndTheSqliteTimeColumns_HoldTheTwoTables()
    {
        foreach (var table in NewTables)
        {
            Assert.Contains(table, DatabaseTableGrants.MayChange);
            Assert.DoesNotContain(table, DatabaseTableGrants.ReadAndAddOnly);
            Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[table]);
            Assert.Equal(["UpdatedAt", "DeletedAt"], DatabaseCheck.ChangedColumns[table]);
            // Every delete is a mark on the row.
            Assert.DoesNotContain(table, DatabaseCheck.HardDeleteTables);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(table), table);
        }

        // The holds' two new columns are written with the row's UpdatedAt, which is on the list already.
        Assert.Contains("UpdatedAt", DatabaseCheck.ChangedColumns[ListingHold.TableName]);

        using var db = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options);
        var times = new[] { typeof(ListingPhoto), typeof(ProhibitedEntry) }
            .SelectMany(t => db.Model.FindEntityType(t)!.GetProperties()
                .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset))
                .Select(p => (p.DeclaringType.GetTableName()!, p.Name)))
            .Order();
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).Order());
    }

    [Fact]
    public async Task T23_70_Sqlite_ThePreviousRelease_TheIndexes_TheChecks_AndDownAndUp()
    {
        await using var migrated = await OpenSqliteAsync();
        await AssertSchemaAsync(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(migrated).Options);
    }

    [Fact]
    public async Task T23_62_Sqlite_TheStartingRows_AreTheSameOnBothKindsOfDatabase_AndADeletedWordStaysDeleted()
    {
        await using var migrated = await OpenSqliteAsync();
        await using var development = await OpenSqliteAsync();
        var one = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(migrated).Options;
        var other = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(development).Options;
        await AssertStartingRowsAsync(one, other);

        // To the character as stored: SQLite compares IDs and times as text.
        async Task<List<string>> StoredAsync(DbContextOptions<DealowareDbContext> options)
        {
            await using var db = new DealowareDbContext(options);
            return await db.Database.SqlQueryRaw<string>(
                "SELECT \"Id\" || '|' || \"Kind\" || '|' || \"Text\" || '|' || \"Normalized\" || '|' || COALESCE(\"CategoryId\", '-') || '|' || COALESCE(\"Outcome\", '-') || '|' "
                + "|| \"CreatedAt\" || '|' || typeof(\"Version\") AS \"Value\" FROM \"ProhibitedEntries\" ORDER BY \"Id\"").ToListAsync();
        }

        Assert.Equal(await StoredAsync(other), await StoredAsync(one));
    }

    [PostgresOnlyFact("The same schema on PostgreSQL; DB_HOST is not set, so only the SQLite case runs.")]
    public async Task T23_70_Postgres_ThePreviousRelease_TheIndexes_TheChecks_AndDownAndUp()
    {
        await AssertSchemaAsync(await NewPostgresAsync(PostgresDatabase));
        NpgsqlConnection.ClearAllPools();
    }

    [PostgresOnlyFact("The same rows on PostgreSQL; DB_HOST is not set, so only the SQLite case runs.")]
    public async Task T23_62_Postgres_TheStartingRows_AreTheSameOnBothKindsOfDatabase_AndADeletedWordStaysDeleted()
    {
        await AssertStartingRowsAsync(await NewPostgresAsync(PostgresDatabase + "_seeds"), await NewPostgresAsync(PostgresDatabase + "_development"));
        NpgsqlConnection.ClearAllPools();
    }

    private static async Task<SqliteConnection> OpenSqliteAsync()
    {
        var connection = new SqliteConnection($"Data Source=T23Photos_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<DbContextOptions<DealowareDbContext>> NewPostgresAsync(string database)
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs));
        await using (var conn = new NpgsqlConnection(baseCs))
        {
            await conn.OpenAsync();
            await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", conn))
                await drop.ExecuteNonQueryAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {database}", conn))
                await create.ExecuteNonQueryAsync();
        }

        return new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(baseCs) { Database = database }.ConnectionString)
            .Options;
    }

    // ---- T23-62 ----------------------------------------------------------------------------------

    private static async Task AssertStartingRowsAsync(DbContextOptions<DealowareDbContext> migrated, DbContextOptions<DealowareDbContext> development)
    {
        static Task MigrateAsync(DealowareDbContext db) => DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
        static Task StartAsync(DealowareDbContext db) => DatabaseSchemaBootstrap.ApplyStartupSchemaAsync(db, "Development");

        foreach (var (options, start) in new (DbContextOptions<DealowareDbContext>, Func<DealowareDbContext, Task>)[] { (migrated, MigrateAsync), (development, StartAsync) })
        {
            await using (var db = new DealowareDbContext(options))
                await start(db);
            await using (var db = new DealowareDbContext(options))
            {
                var rows = await db.ProhibitedEntries.AsNoTracking().ToListAsync();
                Assert.Equal(
                    ProhibitedListStart.Rows.OrderBy(r => r.Id),
                    rows.OrderBy(r => r.Id).Select(r => new ProhibitedListStartRow(r.Id, r.Kind, r.Text, r.CategoryId, r.Outcome)));
                Assert.All(rows, r => Assert.Equal(
                    (ProhibitedForm.WordsOf(r.Text), ProhibitedListStart.At, ProhibitedListStart.At, null, 0u),
                    (r.Normalized, r.CreatedAt, r.UpdatedAt, r.DeletedAt, r.Version)));
            }

            // The operator deletes one starting word and changes another; the next start leaves both so.
            await using (var db = new DealowareDbContext(options))
            {
                Assert.True((await db.ProhibitedEntries.SingleAsync(e => e.Text == "guns")).Delete(At));
                (await db.ProhibitedEntries.SingleAsync(e => e.Text == "rifle")).Change("rifles", null, ProhibitedOutcome.Block, At);
                await db.SaveChangesAsync();
            }

            await using (var db = new DealowareDbContext(options))
                await start(db);
            await using (var db = new DealowareDbContext(options))
            {
                Assert.Equal(61, await db.ProhibitedEntries.CountAsync());
                var guns = Assert.Single(await db.ProhibitedEntries.AsNoTracking().Where(e => e.Normalized == "guns").ToListAsync());
                Assert.Equal((At, At, 1u), (guns.DeletedAt, guns.UpdatedAt, guns.Version));
                var rifles = Assert.Single(await db.ProhibitedEntries.AsNoTracking().Where(e => e.Normalized == "rifles").ToListAsync());
                Assert.Equal((ProhibitedOutcome.Block, (Guid?)null, 1u), (rifles.Outcome, rifles.CategoryId, rifles.Version));
                Assert.Equal(0, await db.ProhibitedEntries.CountAsync(e => e.Normalized == "rifle"));
            }
        }
    }

    // ---- T23-70 ----------------------------------------------------------------------------------

    /// <summary>A listing with an open hold, as the previous release writes them: it names no new column.</summary>
    private static async Task<Guid> HeldListingOfThePreviousReleaseAsync(DbContextOptions<DealowareDbContext> options)
    {
        var id = Guid.NewGuid();
        await using var db = new DealowareDbContext(options);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\") VALUES ({0}, 'participant:t23', 'sell', {1}, '[]')", id, At);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"ListingHolds\" (\"Id\", \"ArtifactId\", \"Source\", \"Field\", \"Reason\", \"HeldAt\", \"UpdatedAt\") VALUES ({0}, {1}, 'field-check', 'subject', 'not-listed', {2}, {2})",
            Guid.NewGuid(), id, At);
        return id;
    }

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options)
    {
        async Task AddAsync(object row)
        {
            await using var db = new DealowareDbContext(options);
            db.Add(row);
            await db.SaveChangesAsync();
        }

        async Task<int> SqlAsync(string sql, params object[] values)
        {
            await using var db = new DealowareDbContext(options);
            return await db.Database.ExecuteSqlRawAsync(sql, values);
        }

        // The previous release's rows, stored before the migration and after it, are read as they were.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(T47Knowledge.MigrationId);
        var before = await HeldListingOfThePreviousReleaseAsync(options);
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync();
        var after = await HeldListingOfThePreviousReleaseAsync(options);
        await using (var db = new DealowareDbContext(options))
        {
            var holds = await db.ListingHolds.AsNoTracking().Where(h => h.ArtifactId == before || h.ArtifactId == after).ToListAsync();
            Assert.Equal(2, holds.Count);
            Assert.All(holds, h => Assert.Equal((null, null, "field-check", At), (h.Findings, h.ReleasedTextHash, h.Source, h.HeldAt)));
            Assert.Equal(0, await db.ListingPhotos.CountAsync());
        }

        // Its end of a hold, then a second hold of the same listing: the history index refuses nothing.
        Assert.Equal(1, await SqlAsync("UPDATE \"ListingHolds\" SET \"EndedAt\" = {0}, \"UpdatedAt\" = {0}, \"EndedBy\" = 'operator' WHERE \"ArtifactId\" = {1}", At, before));
        await AddAsync(ListingHold.Open(before, ListingHoldFindings.Of(new ListingDoubt(ListingHold.SourceProhibitedList, "text", "listed")), At));

        // A photo's row is stored whole.
        var photo = ListingPhoto.Slot(before, "participant:t23", At);
        await AddAsync(photo);
        await using (var db = new DealowareDbContext(options))
        {
            var row = await db.ListingPhotos.SingleAsync(p => p.Id == photo.Id);
            Assert.Equal(
                (before, "participant:t23", ListingPhotoState.Uploading, At, At, At.AddMinutes(10), 0u),
                (row.ArtifactId, row.RequestedBySub, row.State, row.CreatedAt, row.UpdatedAt, row.UploadExpiresAt, row.Version));
            Assert.True(row.Uploaded(At.AddMinutes(1)));
            await db.SaveChangesAsync();
        }

        // Two who read the same version: the second write is not made.
        await using (var first = new DealowareDbContext(options))
        await using (var second = new DealowareDbContext(options))
        {
            Assert.True((await first.ListingPhotos.SingleAsync(p => p.Id == photo.Id)).Delete(At.AddMinutes(2)));
            Assert.True((await second.ListingPhotos.SingleAsync(p => p.Id == photo.Id)).Delete(At.AddMinutes(3)));
            await first.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        }

        await using (var db = new DealowareDbContext(options))
        {
            var row = await db.ListingPhotos.AsNoTracking().SingleAsync(p => p.Id == photo.Id);
            Assert.Equal(
                (ListingPhotoState.Checking, At.AddMinutes(1), At.AddMinutes(2), At.AddMinutes(2), null, 2u),
                (row.State, row.UploadedAt, row.DeletedAt, row.UpdatedAt, row.NextTryAt, row.Version));
        }

        // The states, and only those.
        foreach (var state in ListingPhotoState.All)
            Assert.Equal(1, await SqlAsync("UPDATE \"ListingPhotos\" SET \"State\" = {0} WHERE \"Id\" = {1}", state, photo.Id));
        foreach (var state in new[] { "Shown", "deleted", "" })
            await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync("UPDATE \"ListingPhotos\" SET \"State\" = {0} WHERE \"Id\" = {1}", state, photo.Id));

        // A listing whose photo is not known to be swept keeps its row, and no photo is without a listing.
        await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync("DELETE FROM \"Artifacts\" WHERE \"Id\" = {0}", before));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(ListingPhoto.Slot(Guid.NewGuid(), "participant:t23", At)));

        // The list: the same words once for a kind among the rows not deleted.
        var word = ProhibitedEntry.Term("Catapult", null, ProhibitedOutcome.Hold, At);
        await AddAsync(word);
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(ProhibitedEntry.Term("cata\u0336pult!", ProhibitedListStart.Weapons, null, At)));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(ProhibitedEntry.Category("weapons", ProhibitedOutcome.Hold, At)));
        await AddAsync(ProhibitedEntry.Term("weapons", null, ProhibitedOutcome.Hold, At));
        await AddAsync(ProhibitedEntry.Category("catapult", ProhibitedOutcome.Hold, At));
        await using (var db = new DealowareDbContext(options))
        {
            Assert.True((await db.ProhibitedEntries.SingleAsync(e => e.Id == word.Id)).Delete(At));
            await db.SaveChangesAsync();
        }

        await AddAsync(ProhibitedEntry.Term("catapult", ProhibitedListStart.Weapons, null, At));
        await using (var db = new DealowareDbContext(options))
            Assert.Equal(2, await db.ProhibitedEntries.CountAsync(e => e.Kind == ProhibitedEntry.KindTerm && e.Normalized == "catapult"));

        // The check on a row's shape: a term with no category and a category, one column at a time.
        var category = ProhibitedListStart.StolenProperty;
        var single = ProhibitedListStart.Rows.Single(r => r.Text == "stolen").Id;
        foreach (var (column, value, id) in new (string, object, Guid)[]
                 {
                     ("Kind", "phrase", single), ("Kind", "", single), ("Outcome", "refuse", single), ("Outcome", "", single),
                     ("Outcome", "Block", category),
                 })
        {
            await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync($"UPDATE \"ProhibitedEntries\" SET \"{column}\" = {{0}} WHERE \"Id\" = {{1}}", value, id));
        }

        foreach (var id in new[] { single, category })
            await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync("UPDATE \"ProhibitedEntries\" SET \"Outcome\" = NULL WHERE \"Id\" = {0}", id));
        await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync("UPDATE \"ProhibitedEntries\" SET \"CategoryId\" = {0} WHERE \"Id\" = {1}", ProhibitedListStart.Weapons, category));
        Assert.Equal(1, await SqlAsync("UPDATE \"ProhibitedEntries\" SET \"CategoryId\" = {0}, \"Outcome\" = NULL WHERE \"Id\" = {1}", category, single));
        await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync("DELETE FROM \"ProhibitedEntries\" WHERE \"Id\" = {0}", category));

        // Down to T47's: the previous schema stands, its holds kept. Up again: no photo, the starting rows.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T47Knowledge.MigrationId);
            foreach (var table in NewTables)
                await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync($"DELETE FROM \"{table}\""));
            foreach (var column in new[] { "Findings", "ReleasedTextHash" })
                await Assert.ThrowsAnyAsync<DbException>(() => SqlAsync($"UPDATE \"ListingHolds\" SET \"{column}\" = NULL"));
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal((3, 0, 61), (await db.ListingHolds.CountAsync(), await db.ListingPhotos.CountAsync(), await db.ProhibitedEntries.CountAsync()));
        }
    }
}
