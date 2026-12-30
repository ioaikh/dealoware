using System.Data.Common;
using Dealoware.Domain.Platform;
using Dealoware.Domain.Ratings;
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
/// T49-32, T49-33 (T49 task document 2.2, section 4): migration 29, <c>T49Ratings</c>, is the 29th,
/// followed only by T24's (migration 30), T61's (migration 31), the counter's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36), and sorts after T64's; it only adds, with no raw SQL and no data, the tables
/// <c>Ratings</c> and <c>DealFeedbacks</c> with their keys and checks and the nullable column
/// <c>PlatformUses.ArtifactId</c>, and passes the release check; the grants, the database check's
/// lists and the SQLite time columns hold the new tables. On both databases: the previous release's
/// insert into <c>PlatformUses</c> (without the new column) succeeds and reads null; the checks
/// refuse a wrong kind, score, side and thumb, and take every right one; a level's name is not
/// checked; the keys refuse a second row of one subject and of one side; down to T64's migration and
/// up again. SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL CI job
/// runs this class by name). The model matching the migrations is
/// <c>DatabasePendingModelChangesTests</c>; the release rules of every migration,
/// <c>ReleaseMigrationRulesTests</c>.
/// </summary>
public class RatingMigrationTests
{
    private const string PostgresDatabase = "dealoware_t49_rating_migration";

    private static readonly string[] NewTables = [DealFeedback.TableName, Rating.TableName];

    [Fact]
    public void T49_32_TheMigration_Is29th_FollowedOnlyByT24sT61sTheCountersDropT47sT23sT28sAndT30s_SortsAfterT64s_OnlyAdds_WithNoRawSqlAndNoData_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T24's migration (30), T61's (31), the counter's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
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
        Assert.EndsWith("_T49Ratings", T49Ratings.MigrationId, StringComparison.Ordinal);
        // Its ID was made when it was written, and it sorts after T64's, which merged first.
        Assert.True(string.CompareOrdinal(T49Ratings.MigrationId, T64DoorwayMoveMark.MigrationId) > 0);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T49Ratings.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T49Ratings.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T49Ratings.MigrationId, source, migrations[T49Ratings.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(NewTables.Select(t => "." + t).Order(StringComparer.Ordinal), ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
        foreach (var table in NewTables)
            Assert.DoesNotContain("." + table, releasedTables);

        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.DoesNotContain(operations, o => o is SqlOperation);
            Assert.All(operations, o => Assert.True(
                o is AddColumnOperation or CreateTableOperation,
                $"{o.GetType().Name} is not an addition."));

            // The one column added to an existing table is nullable, so the previous release's
            // inserts stay valid.
            var column = Assert.Single(operations.OfType<AddColumnOperation>());
            Assert.Equal(
                ("PlatformUses", "ArtifactId", typeof(Guid), true, (object?)null, (string?)null),
                (column.Table, column.Name, column.ClrType, column.IsNullable, column.DefaultValue, column.DefaultValueSql));

            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name, StringComparer.Ordinal);
            Assert.Equal(NewTables, tables.Keys.Order(StringComparer.Ordinal).ToArray());
            // No foreign key: a rating's ID points at three tables, and a side's feedback is kept as
            // T63's side goals (task document 2.2).
            Assert.All(tables.Values, t => Assert.Empty(t.ForeignKeys));
            Assert.All(tables.Values, t => Assert.Empty(t.UniqueConstraints));

            var ratings = tables[Rating.TableName];
            Assert.Equal((Rating.KeyName, "Kind,SubjectId"), (ratings.PrimaryKey!.Name, string.Join(',', ratings.PrimaryKey.Columns)));
            AssertColumnTypes(ratings, new()
            {
                ["Kind"] = typeof(string), ["SubjectId"] = typeof(Guid), ["Score"] = typeof(int), ["Level"] = typeof(string),
                ["ReasonsJson"] = typeof(string), ["CreatedAt"] = typeof(DateTimeOffset), ["UpdatedAt"] = typeof(DateTimeOffset),
                ["Version"] = typeof(uint),
            });
            Assert.Equal(["UpdatedAt"], ratings.Columns.Where(c => c.IsNullable).Select(c => c.Name).ToArray());
            Assert.Equal((Rating.KindMax, RatingLevels.NameMax, (int?)null), (MaxLength(ratings, "Kind"), MaxLength(ratings, "Level"), MaxLength(ratings, "ReasonsJson")));
            Assert.Equal(0u, ratings.Columns.Single(c => c.Name == "Version").DefaultValue);
            Assert.Equal(
                [(Rating.KindCheck, Rating.KindCheckSql), (Rating.ScoreCheck, Rating.ScoreCheckSql)],
                ratings.CheckConstraints.Select(c => (c.Name, c.Sql)).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray());

            var feedbacks = tables[DealFeedback.TableName];
            Assert.Equal(["NegotiationId", "Side"], feedbacks.PrimaryKey!.Columns);
            AssertColumnTypes(feedbacks, new()
            {
                ["NegotiationId"] = typeof(Guid), ["Side"] = typeof(string), ["WentThrough"] = typeof(bool),
                ["Thumb"] = typeof(string), ["CreatedAt"] = typeof(DateTimeOffset),
            });
            Assert.All(feedbacks.Columns, c => Assert.False(c.IsNullable, c.Name));
            Assert.Equal((DealFeedback.SideMax, DealFeedback.ThumbMax), (MaxLength(feedbacks, "Side"), MaxLength(feedbacks, "Thumb")));
            Assert.Equal(
                [(DealFeedback.SideCheck, DealFeedback.SideCheckSql), (DealFeedback.ThumbCheck, DealFeedback.ThumbCheckSql)],
                feedbacks.CheckConstraints.Select(c => (c.Name, c.Sql)).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray());
        }
    }

    private static int? MaxLength(CreateTableOperation table, string column) => table.Columns.Single(c => c.Name == column).MaxLength;

    /// <summary>Every column's type, pinned here because nothing else compares a hand-written migration with the model.</summary>
    private static void AssertColumnTypes(CreateTableOperation table, Dictionary<string, Type> types)
    {
        Assert.Equal(types.Keys.Order(StringComparer.Ordinal), table.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(table.Columns, c => Assert.True(types[c.Name] == c.ClrType, $"{table.Name}.{c.Name} is {c.ClrType.Name}, not {types[c.Name].Name}."));
    }

    [Fact]
    public void T49_32_TheChecksText_FollowTheCodesLists()
    {
        Assert.Equal(Rating.KindCheckSql, "\"Kind\" IN (" + Quoted(Rating.Kinds) + ")");
        Assert.Equal(Rating.ScoreCheckSql, $"\"Score\" >= {Rating.ScoreLowest} AND \"Score\" <= {Rating.ScoreHighest}");
        Assert.Equal(DealFeedback.SideCheckSql, "\"Side\" IN (" + Quoted([DealFeedback.SideA, DealFeedback.SideB]) + ")");
        Assert.Equal(DealFeedback.ThumbCheckSql, "\"Thumb\" IN (" + Quoted(DealFeedback.Thumbs) + ")");
        Assert.All(Rating.Kinds, k => Assert.True(k.Length <= Rating.KindMax, k));
        Assert.All(RatingLevels.All, l => Assert.True(l.Length <= RatingLevels.NameMax, l));
        Assert.All(DealFeedback.Thumbs, t => Assert.True(t.Length <= DealFeedback.ThumbMax, t));

        static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => "'" + n + "'"));
    }

    [Fact]
    public void T49_33_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTables()
    {
        // A rating is changed in place; a side's feedback is written once.
        Assert.Contains(Rating.TableName, DatabaseTableGrants.MayChange);
        Assert.DoesNotContain(Rating.TableName, DatabaseTableGrants.ReadAndAddOnly);
        Assert.Contains(DealFeedback.TableName, DatabaseTableGrants.ReadAndAddOnly);
        Assert.DoesNotContain(DealFeedback.TableName, DatabaseTableGrants.MayChange);
        Assert.Equal(DealFeedback.TableName, DatabaseTableGrants.DealFeedbacksTable);

        foreach (var table in NewTables)
        {
            Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[table]);
            Assert.DoesNotContain(table, DatabaseCheck.HardDeleteTables);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(table), table);
        }

        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns[Rating.TableName]);
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(DealFeedback.TableName));

        (string, string)[] times =
        [
            (DealFeedback.TableName, "CreatedAt"),
            (Rating.TableName, "CreatedAt"),
            (Rating.TableName, "UpdatedAt"),
        ];
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).ToArray());
    }

    [Fact]
    public async Task T49_32_Sqlite_ThePreviousReleasesInsert_TheChecks_TheKeys_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T49Ratings_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await AssertSchemaAsync(options, "SELECT name AS \"Value\" FROM pragma_table_info({0})");
    }

    [PostgresOnlyFact]
    public async Task T49_32_Postgres_ThePreviousReleasesInsert_TheChecks_TheKeys_AndDownAndUp()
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
            // The insert race of a listing's first ratings is known by the key's own name (2.3).
            Assert.Equal([Rating.KeyName], await check.Database
                .SqlQueryRaw<string>("SELECT conname::text AS \"Value\" FROM pg_constraint WHERE contype = 'p' AND conrelid = '\"Ratings\"'::regclass")
                .ToListAsync());
        }

        await AssertSchemaAsync(options, "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0}");
        NpgsqlConnection.ClearAllPools();
    }

    private const string At = "2027-01-05T14:00:00.0000000Z";

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string columnsSql)
    {
        var use = Guid.NewGuid();
        var subject = Guid.NewGuid();
        var negotiation = Guid.NewGuid();

        // The previous release does not name the new column: its row is valid and reads null.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"PlatformUses\" (\"Id\", \"At\", \"Power\", \"Outcome\", \"PlatformKeyId\", \"Nonce\") VALUES ({0}, '" + At + "', 'session-end', 'done', 'k1', {1})",
                use, "nonce-" + use.ToString("N")));
            var row = await db.PlatformUses.AsNoTracking().SingleAsync(u => u.Id == use);
            Assert.Equal((PlatformUse.SessionEnd, (Guid?)null), (row.Power, row.ArtifactId));
        }

        // A rating: every kind and both ends of the score fit; the checks refuse the rest; a
        // level's name is not the database's to check; one row per kind and subject.
        await using (var db = new DealowareDbContext(options))
        {
            foreach (var kind in Rating.Kinds)
                Assert.Equal(1, await InsertRatingAsync(db, kind, subject, 500, RatingLevels.Known));
            foreach (var score in new[] { Rating.ScoreLowest, Rating.ScoreHighest })
                Assert.Equal(1, await InsertRatingAsync(db, Rating.KindParticipant, Guid.NewGuid(), score, RatingLevels.New));
            Assert.Equal(1, await InsertRatingAsync(db, Rating.KindParticipant, Guid.NewGuid(), 1, "a later name"));

            foreach (var kind in new[] { "Participant", "deal", "", " bot" })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertRatingAsync(db, kind, Guid.NewGuid(), 500, RatingLevels.Known));
            foreach (var score in new[] { -1, 1001 })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertRatingAsync(db, Rating.KindBot, Guid.NewGuid(), score, RatingLevels.Known));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertRatingAsync(db, Rating.KindBot, subject, 600, RatingLevels.Known));

            var stored = await db.Ratings.AsNoTracking().SingleAsync(r => r.Kind == Rating.KindBot && r.SubjectId == subject);
            Assert.Equal((500, RatingLevels.Known, 0u, (DateTimeOffset?)null), (stored.Score, stored.Level, stored.Version, stored.UpdatedAt));
            Assert.Equal(["TEST reason"], stored.Reasons);
        }

        // A side's feedback: each side once, the side a or b, the thumb up or down.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(1, await InsertFeedbackAsync(db, negotiation, DealFeedback.SideA, DealFeedback.ThumbUp));
            Assert.Equal(1, await InsertFeedbackAsync(db, negotiation, DealFeedback.SideB, DealFeedback.ThumbDown));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertFeedbackAsync(db, negotiation, DealFeedback.SideA, DealFeedback.ThumbDown));
            foreach (var side in new[] { "c", "A", "" })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertFeedbackAsync(db, Guid.NewGuid(), side, DealFeedback.ThumbUp));
            foreach (var thumb in new[] { "sideways", "Up", "" })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertFeedbackAsync(db, Guid.NewGuid(), DealFeedback.SideA, thumb));

            var rows = await db.DealFeedbacks.AsNoTracking().OrderBy(f => f.Side).ToListAsync();
            Assert.Equal(
                [(negotiation, DealFeedback.SideA, true, DealFeedback.ThumbUp), (negotiation, DealFeedback.SideB, true, DealFeedback.ThumbDown)],
                rows.Select(f => (f.NegotiationId, f.Side, f.WentThrough, f.Thumb)).ToArray());
        }

        // Down to T64's migration: the two tables and the column go; the use's row stays.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T64DoorwayMoveMark.MigrationId);
            var columns = await db.Database.SqlQueryRaw<string>(columnsSql, "PlatformUses").ToListAsync();
            Assert.DoesNotContain("ArtifactId", columns);
            Assert.Contains("BotId", columns);
            foreach (var table in NewTables)
                Assert.Empty(await db.Database.SqlQueryRaw<string>(columnsSql, table).ToListAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"PlatformUses\"").SingleAsync());

            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Up again: the row reads null, as the previous release's do; the new tables are empty.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Null((await db.PlatformUses.AsNoTracking().SingleAsync(u => u.Id == use)).ArtifactId);
            Assert.Equal(0, await db.Ratings.CountAsync());
            Assert.Equal(0, await db.DealFeedbacks.CountAsync());
        }
    }

#pragma warning disable EF1002, EF1003 // test constants and IDs the test made, as literals so each database coerces them
    private static Task<int> InsertRatingAsync(DealowareDbContext db, string kind, Guid subject, int score, string level)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Ratings\" (\"Kind\", \"SubjectId\", \"Score\", \"Level\", \"ReasonsJson\", \"CreatedAt\") VALUES ({0}, {1}, {2}, {3}, {4}, '" + At + "')",
            kind, subject, score, level, "[\"TEST reason\"]");

    private static Task<int> InsertFeedbackAsync(DealowareDbContext db, Guid negotiation, string side, string thumb)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"DealFeedbacks\" (\"NegotiationId\", \"Side\", \"WentThrough\", \"Thumb\", \"CreatedAt\") VALUES ({0}, {1}, TRUE, {2}, '" + At + "')",
            negotiation, side, thumb);
#pragma warning restore EF1002, EF1003
}
