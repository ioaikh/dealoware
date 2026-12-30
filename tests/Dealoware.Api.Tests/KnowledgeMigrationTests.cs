using System.Data.Common;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Knowledge;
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
/// T47-23 (E9.1, task document 2.2, 3.6, 3.7): migration 33, <c>T47Knowledge</c>, is
/// followed only by T23's, T28's and T30's and sorts after T64's drop; it only adds, with no raw SQL, the three tables <c>KnowledgeFiles</c>,
/// <c>KnowledgeRevisions</c> and <c>KnowledgeSuggestions</c> with their keys, indexes and checks,
/// and passes the release check; the grants, the database check's lists and the SQLite time columns
/// hold them. On both databases: the unique index refuses a second file for one kind, subject,
/// audience and owner, and lets a listing's new owner have one of their own; one revision per
/// version of a file; the checks refuse any other kind, audience and status; the rows the entities
/// make are stored whole; the history's trim keeps the latest 100 of one file and touches no other;
/// down and up again. SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL
/// CI job runs this class by name). The model matching the migrations is
/// <c>DatabasePendingModelChangesTests</c>; the release rules of every migration,
/// <c>ReleaseMigrationRulesTests</c>.
/// </summary>
public class KnowledgeMigrationTests
{
    private const string PostgresDatabase = "dealoware_t47_knowledge_migration";

    private static readonly string[] NewTables = [KnowledgeFile.TableName, KnowledgeRevision.TableName, KnowledgeSuggestion.TableName];

    [Fact]
    public void T47_23_TheMigration_Is33rd_FollowedOnlyByT23sT28sAndT30s_SortsAfterT64sDrop_OnlyAdds_WithNoRawSql_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(36, ordered.Count);
        Assert.Equal(T30FullBotMark.MigrationId, ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, ordered[^2]);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, ordered[^3]);
        Assert.Equal(T47Knowledge.MigrationId, ordered[^4]);
        Assert.Equal(T64DropParticipantBudgets_Contract.MigrationId, ordered[^5]);
        Assert.EndsWith("_T47Knowledge", T47Knowledge.MigrationId, StringComparison.Ordinal);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T47Knowledge.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T47Knowledge.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T47Knowledge.MigrationId, source, migrations[T47Knowledge.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(NewTables.Select(t => "." + t).Order(StringComparer.Ordinal), ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
        foreach (var table in NewTables)
            Assert.DoesNotContain("." + table, releasedTables);

        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.All(operations, o => Assert.True(o is CreateTableOperation or CreateIndexOperation, $"{o.GetType().Name} is not one of the three tables or their indexes."));

            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name, StringComparer.Ordinal);
            Assert.Equal(NewTables, tables.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.All(tables.Values, t =>
            {
                Assert.Equal(["Id"], t.PrimaryKey!.Columns);
                // No foreign key on purpose (task document 3.6).
                Assert.Empty(t.ForeignKeys);
                Assert.Empty(t.UniqueConstraints);
            });

            // Every column's type, pinned here because nothing else compares a hand-kept migration
            // with the model (the pending-changes test reads only the snapshot).
            var files = tables[KnowledgeFile.TableName];
            AssertColumns(files, new()
            {
                ["Id"] = (typeof(Guid), false, null), ["ParticipantId"] = (typeof(Guid), false, null),
                ["SubjectKind"] = (typeof(string), false, 12), ["SubjectId"] = (typeof(Guid), false, null),
                ["Audience"] = (typeof(string), false, 8), ["Body"] = (typeof(string), false, null),
                ["Size"] = (typeof(int), false, null), ["Version"] = (typeof(uint), false, null), ["CreatedAt"] = (typeof(DateTimeOffset), false, null),
                ["UpdatedAt"] = (typeof(DateTimeOffset), false, null),
            });
            Assert.Equal(0u, files.Columns.Single(c => c.Name == "Version").DefaultValue);
            Assert.Equal(
                [(KnowledgeFile.AudienceCheck, KnowledgeFile.AudienceCheckSql), (KnowledgeFile.SubjectKindCheck, KnowledgeFile.SubjectKindCheckSql)],
                files.CheckConstraints.Select(c => (c.Name, c.Sql)).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray());

            var revisions = tables[KnowledgeRevision.TableName];
            AssertColumns(revisions, new()
            {
                ["Id"] = (typeof(Guid), false, null), ["FileId"] = (typeof(Guid), false, null),
                ["Version"] = (typeof(uint), false, null), ["Body"] = (typeof(string), false, null),
                ["Source"] = (typeof(string), false, 12), ["Via"] = (typeof(string), true, 12),
                ["BotId"] = (typeof(Guid), true, null), ["SuggestionId"] = (typeof(Guid), true, null),
                ["CreatedAt"] = (typeof(DateTimeOffset), false, null),
            });
            Assert.Empty(revisions.CheckConstraints);

            var suggestions = tables[KnowledgeSuggestion.TableName];
            AssertColumns(suggestions, new()
            {
                ["Id"] = (typeof(Guid), false, null), ["ParticipantId"] = (typeof(Guid), false, null),
                ["SubjectKind"] = (typeof(string), false, 12), ["SubjectId"] = (typeof(Guid), false, null),
                ["Audience"] = (typeof(string), false, 8), ["Lines"] = (typeof(string), false, null),
                ["BotId"] = (typeof(Guid), false, null), ["NegotiationId"] = (typeof(Guid), true, null),
                ["Status"] = (typeof(string), false, 12), ["CreatedAt"] = (typeof(DateTimeOffset), false, null),
                ["DecidedAt"] = (typeof(DateTimeOffset), true, null), ["DecidedVia"] = (typeof(string), true, 12),
                ["DecidedByBotId"] = (typeof(Guid), true, null), ["Version"] = (typeof(uint), false, null),
            });
            Assert.Equal(0u, suggestions.Columns.Single(c => c.Name == "Version").DefaultValue);
            var status = Assert.Single(suggestions.CheckConstraints);
            Assert.Equal((KnowledgeSuggestion.StatusCheck, KnowledgeSuggestion.StatusCheckSql), (status.Name, status.Sql));

            Assert.Equal(
                [
                    "IX_KnowledgeFiles_Participant on KnowledgeFiles (ParticipantId)",
                    "IX_KnowledgeFiles_Subject on KnowledgeFiles (SubjectKind, SubjectId, Audience, ParticipantId) unique",
                    "IX_KnowledgeRevisions_File on KnowledgeRevisions (FileId, Version) unique",
                    "IX_KnowledgeSuggestions_Participant on KnowledgeSuggestions (ParticipantId, Status, CreatedAt)",
                ],
                operations.OfType<CreateIndexOperation>()
                    .Select(i => $"{i.Name} on {i.Table} ({string.Join(", ", i.Columns)}){(i.IsUnique ? " unique" : "")}{(i.Filter is null ? "" : " where " + i.Filter)}")
                    .Order(StringComparer.Ordinal).ToArray());
        }
    }

    private static void AssertColumns(CreateTableOperation table, Dictionary<string, (Type Type, bool Nullable, int? MaxLength)> columns)
    {
        Assert.Equal(columns.Keys.Order(StringComparer.Ordinal), table.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(table.Columns, c => Assert.True(
            columns[c.Name] == (c.ClrType, c.IsNullable, c.MaxLength),
            $"{table.Name}.{c.Name} is {c.ClrType.Name}, nullable {c.IsNullable}, length {c.MaxLength}."));
    }

    [Fact]
    public void T47_23_TheChecksTexts_FollowTheCodesLists_AndTheNamesFit()
    {
        static string In(string column, IEnumerable<string> values) => $"\"{column}\" IN ({string.Join(", ", values.Select(v => $"'{v}'"))})";
        Assert.Equal(KnowledgeFile.SubjectKindCheckSql, In("SubjectKind", KnowledgeSubjectKind.All));
        Assert.Equal(KnowledgeFile.AudienceCheckSql, In("Audience", KnowledgeAudience.All));
        string[] statuses = [KnowledgeSuggestion.Waiting, KnowledgeSuggestion.Approved, KnowledgeSuggestion.Rejected, KnowledgeSuggestion.Added];
        Assert.Equal(KnowledgeSuggestion.StatusCheckSql, In("Status", statuses));
        Assert.All(KnowledgeSubjectKind.All, k => Assert.True(KnowledgeSubjectKind.IsKnown(k) && k.Length <= KnowledgeSubjectKind.Max, k));
        Assert.All(KnowledgeAudience.All, a => Assert.True(KnowledgeAudience.IsKnown(a) && a.Length <= KnowledgeAudience.Max, a));
        Assert.All(statuses, s => Assert.True(s.Length <= KnowledgeSuggestion.StatusMax, s));
        Assert.All(new[] { KnowledgeRevision.SourceOwner, KnowledgeRevision.SourceSuggestion, KnowledgeRevision.SourceAssistant },
            s => Assert.True(s.Length <= KnowledgeRevision.SourceMax, s));
    }

    [Fact]
    public void T47_23_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTables()
    {
        foreach (var table in NewTables)
        {
            Assert.Contains(table, DatabaseTableGrants.MayChange);
            Assert.DoesNotContain(table, DatabaseTableGrants.ReadAndAddOnly);
            Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[table]);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(table), table);
        }

        // Only the history loses rows; a revision itself never changes.
        Assert.Equal([KnowledgeRevision.TableName], NewTables.Where(t => DatabaseCheck.HardDeleteTables.Contains(t)).ToArray());
        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns[KnowledgeFile.TableName]);
        Assert.Equal(["DecidedAt"], DatabaseCheck.ChangedColumns[KnowledgeSuggestion.TableName]);
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(KnowledgeRevision.TableName));

        (string, string)[] times =
        [
            (KnowledgeFile.TableName, "CreatedAt"),
            (KnowledgeFile.TableName, "UpdatedAt"),
            (KnowledgeRevision.TableName, "CreatedAt"),
            (KnowledgeSuggestion.TableName, "CreatedAt"),
            (KnowledgeSuggestion.TableName, "DecidedAt"),
        ];
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).ToArray());
    }

    [Fact]
    public void T47_23_TheEntities_RefuseARowThatCouldNotBeTrue()
    {
        var (person, other, bot) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        KnowledgeFile File(Guid owner, string kind, Guid subject, string audience) => KnowledgeFile.FirstWrite(owner, kind, subject, audience, "x", Now);

        Assert.Throws<ArgumentException>(() => File(Guid.Empty, KnowledgeSubjectKind.Bot, bot, KnowledgeAudience.Public));
        Assert.Throws<ArgumentException>(() => File(person, "person", person, KnowledgeAudience.Public));
        Assert.Throws<ArgumentException>(() => File(person, KnowledgeSubjectKind.Bot, Guid.Empty, KnowledgeAudience.Public));
        Assert.Throws<ArgumentException>(() => File(person, KnowledgeSubjectKind.Bot, bot, "platform"));
        // A person's file is about its owner, never about someone else.
        Assert.Throws<ArgumentException>(() => File(person, KnowledgeSubjectKind.Participant, other, KnowledgeAudience.Private));

        // Only a full bot key names its bot on the owner's own writing; the owner acts in one of three ways.
        Assert.Throws<ArgumentException>(() => KnowledgeRevision.ByOwner(Guid.NewGuid(), 1, "x", WaitingAccept.ViaFull, null, Now));
        Assert.Throws<ArgumentException>(() => KnowledgeRevision.ByOwner(Guid.NewGuid(), 1, "x", WaitingAccept.ViaPass, bot, Now));
        Assert.Throws<ArgumentException>(() => KnowledgeRevision.ByOwner(Guid.NewGuid(), 1, "x", "assistant", null, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => KnowledgeRevision.ByOwner(Guid.NewGuid(), 0, "x", WaitingAccept.ViaPass, null, Now));

        KnowledgeSuggestion Waits(string lines, Guid from) => KnowledgeSuggestion.Waits(person, KnowledgeSubjectKind.Bot, bot, KnowledgeAudience.Public, lines, from, null, Now);
        Assert.Throws<ArgumentException>(() => Waits(string.Empty, bot));
        Assert.Throws<ArgumentException>(() => Waits(new string('x', 4_001), bot));
        Assert.Throws<ArgumentException>(() => Waits("x", Guid.Empty));
        Assert.Equal(4_000, Waits(new string('x', 4_000), bot).Lines.Length);
        // What is added at once is private: a public addition always waits (KNO-8).
        Assert.Equal(KnowledgeAudience.Private, KnowledgeSuggestion.AddedAtOnce(person, KnowledgeSubjectKind.Bot, bot, "x", bot, null, Now).Audience);
    }

    [Fact]
    public async Task T47_23_Sqlite_TheOneFileIndex_TheChecks_TheRows_TheTrim_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T47Knowledge_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await AssertSchemaAsync(options, ColumnsSql.Sqlite);
    }

    [PostgresOnlyFact("The same schema on PostgreSQL; DB_HOST is not set, so only the SQLite case runs.")]
    public async Task T47_23_Postgres_TheOneFileIndex_TheChecks_TheRows_TheTrim_AndDownAndUp()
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

        await AssertSchemaAsync(options, ColumnsSql.Postgres);
        NpgsqlConnection.ClearAllPools();
    }

    private static class ColumnsSql
    {
        public const string Sqlite = "SELECT name AS \"Value\" FROM pragma_table_info({0})";

        public const string Postgres = "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0}";
    }

    private static readonly DateTimeOffset Now = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string columnsSql)
    {
        var (seller, buyer, bot, listing) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        async Task AddAsync(object row)
        {
            await using var db = new DealowareDbContext(options);
            db.Add(row);
            await db.SaveChangesAsync();
        }

        // Markdown is stored exactly as sent, to the last character of the largest body.
        var markdown = "# Terms\r\n\r\n* one\t\"two\" \\ \u00E9\u4E2D\U0001F6B2\n" + new string('x', KnowledgeText.MaxLength);
        markdown = markdown[..KnowledgeText.MaxLength];
        var file = KnowledgeFile.FirstWrite(seller, KnowledgeSubjectKind.Listing, listing, KnowledgeAudience.Public, markdown, Now);
        await AddAsync(file);
        await using (var db = new DealowareDbContext(options))
        {
            var read = await db.KnowledgeFiles.AsNoTracking().SingleAsync(f => f.Id == file.Id);
            Assert.Equal(
                (seller, KnowledgeSubjectKind.Listing, listing, KnowledgeAudience.Public, markdown, 1u, Now, Now),
                (read.ParticipantId, read.SubjectKind, read.SubjectId, read.Audience, read.Body, read.Version, read.CreatedAt, read.UpdatedAt));
            Assert.Equal(KnowledgeText.MaxLength, read.Size);
        }

        // One file per kind, subject, audience and owner: each of the four sets another file apart.
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(KnowledgeFile.FirstWrite(seller, KnowledgeSubjectKind.Listing, listing, KnowledgeAudience.Public, "again", Now)));
        await AddAsync(KnowledgeFile.FirstWrite(seller, KnowledgeSubjectKind.Listing, listing, KnowledgeAudience.Private, "", Now));
        await AddAsync(KnowledgeFile.FirstWrite(seller, KnowledgeSubjectKind.Bot, listing, KnowledgeAudience.Public, "a bot with the same ID", Now));
        await AddAsync(KnowledgeFile.FirstWrite(seller, KnowledgeSubjectKind.Participant, seller, KnowledgeAudience.Public, "", Now));
        // The listing's next owner has a file of their own; the former owner's stays.
        await AddAsync(KnowledgeFile.FirstWrite(buyer, KnowledgeSubjectKind.Listing, listing, KnowledgeAudience.Public, "the new owner's", Now));
        await using (var db = new DealowareDbContext(options))
            Assert.Equal(5, await db.KnowledgeFiles.CountAsync());

        // The database's own checks.
#pragma warning disable EF1002 // test constants, as literals
        await using (var db = new DealowareDbContext(options))
        {
            foreach (var kind in new[] { "Listing", "person", "" })
                await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"KnowledgeFiles\" SET \"SubjectKind\" = {0} WHERE \"Id\" = {1}", kind, file.Id));
            foreach (var audience in new[] { "Public", "platform", "" })
                await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"KnowledgeFiles\" SET \"Audience\" = {0} WHERE \"Id\" = {1}", audience, file.Id));
        }
#pragma warning restore EF1002

        // A rewrite's conditional update: only from the version read, and the version moves by one.
        await using (var db = new DealowareDbContext(options))
        {
            Task<int> RewriteAsync(uint readVersion) => db.KnowledgeFiles
                .Where(f => f.Id == file.Id && f.Version == readVersion)
                .ExecuteUpdateAsync(u => u.SetProperty(f => f.Body, "second").SetProperty(f => f.Size, "second".Length).SetProperty(f => f.Version, f => f.Version + 1u));
            Assert.Equal(1, await RewriteAsync(1));
            Assert.Equal(0, await RewriteAsync(1));
            Assert.Equal(2u, (await db.KnowledgeFiles.AsNoTracking().SingleAsync(f => f.Id == file.Id)).Version);
        }

        // The suggestions: stored whole, the status checked, decided once.
        var waits = KnowledgeSuggestion.Waits(seller, KnowledgeSubjectKind.Listing, listing, KnowledgeAudience.Public, "one\ntwo", bot, Guid.NewGuid(), Now);
        var added = KnowledgeSuggestion.AddedAtOnce(seller, KnowledgeSubjectKind.Participant, seller, "three", bot, null, Now);
        await AddAsync(waits);
        await AddAsync(added);
        await using (var db = new DealowareDbContext(options))
        {
            var rows = await db.KnowledgeSuggestions.AsNoTracking().Where(s => s.ParticipantId == seller).ToListAsync();
            var waiting = rows.Single(s => s.Id == waits.Id);
            Assert.Equal(
                (KnowledgeAudience.Public, "one\ntwo", bot, waits.NegotiationId, KnowledgeSuggestion.Waiting, Now, (DateTimeOffset?)null),
                (waiting.Audience, waiting.Lines, waiting.BotId, waiting.NegotiationId, waiting.Status, waiting.CreatedAt, waiting.DecidedAt));
            Assert.Equal((KnowledgeAudience.Private, KnowledgeSuggestion.Added), (rows.Single(s => s.Id == added.Id).Audience, rows.Single(s => s.Id == added.Id).Status));

            Task<int> DecideAsync(string status) => db.KnowledgeSuggestions
                .Where(s => s.Id == waits.Id && s.Status == KnowledgeSuggestion.Waiting)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, status).SetProperty(s => s.DecidedAt, (DateTimeOffset?)Now)
                    .SetProperty(s => s.DecidedVia, WaitingAccept.ViaFull).SetProperty(s => s.DecidedByBotId, (Guid?)bot));
            foreach (var status in new[] { "ended", "Waiting", "" })
                await Assert.ThrowsAnyAsync<DbException>(() => DecideAsync(status));
            Assert.Equal(1, await DecideAsync(KnowledgeSuggestion.Approved));
            Assert.Equal(0, await DecideAsync(KnowledgeSuggestion.Rejected));
        }

        // The history: one row per version of a file, and only its latest 100 after a trim.
        var otherFile = Guid.NewGuid();
        await using (var db = new DealowareDbContext(options))
        {
            db.KnowledgeRevisions.AddRange(Enumerable.Range(1, 103).Select(v => KnowledgeRevision.ByOwner(file.Id, (uint)v, "v" + v, WaitingAccept.ViaPass, null, Now)));
            db.KnowledgeRevisions.Add(KnowledgeRevision.ByOwner(otherFile, 1, "first", WaitingAccept.ViaFull, bot, Now));
            db.KnowledgeRevisions.Add(KnowledgeRevision.FromSuggestion(otherFile, 2, "second", WaitingAccept.ViaParticipant, bot, waits.Id, Now));
            db.KnowledgeRevisions.Add(KnowledgeRevision.ByAssistant(otherFile, 3, "third", bot, added.Id, Now));
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(KnowledgeRevision.ByOwner(otherFile, 3, "a second third", WaitingAccept.ViaPass, null, Now)));
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(0, await KnowledgeHistory.TrimAsync(db, file.Id, 100));
            Assert.Equal(1, await KnowledgeHistory.TrimAsync(db, file.Id, 101));
            Assert.Equal(2, await KnowledgeHistory.TrimAsync(db, file.Id, 103));
            Assert.Equal(0, await KnowledgeHistory.TrimAsync(db, file.Id, 103));
            var versions = await db.KnowledgeRevisions.AsNoTracking().Where(r => r.FileId == file.Id).OrderBy(r => r.Version).Select(r => r.Version).ToListAsync();
            Assert.Equal((KnowledgeRevision.Kept, 4u, 103u), (versions.Count, versions[0], versions[^1]));

            var others = await db.KnowledgeRevisions.AsNoTracking().Where(r => r.FileId == otherFile).OrderBy(r => r.Version).ToListAsync();
            Assert.Equal(
                [
                    ("first", KnowledgeRevision.SourceOwner, WaitingAccept.ViaFull, (Guid?)bot, (Guid?)null),
                    ("second", KnowledgeRevision.SourceSuggestion, WaitingAccept.ViaParticipant, bot, waits.Id),
                    ("third", KnowledgeRevision.SourceAssistant, null, bot, added.Id),
                ],
                others.Select(r => (r.Body, r.Source, r.Via, r.BotId, r.SuggestionId)).ToArray());
        }

        // Down to T64's drop, the migration before it: the three tables go, and the previous schema stands. Up again: empty.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T64DropParticipantBudgets_Contract.MigrationId);
            foreach (var table in NewTables)
                Assert.Empty(await db.Database.SqlQueryRaw<string>(columnsSql, table).ToListAsync());
            Assert.Equal(0, await db.PlatformDefaultStrategies.CountAsync());
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(0, await db.KnowledgeFiles.CountAsync());
            Assert.Equal(0, await db.KnowledgeRevisions.CountAsync());
            Assert.Equal(0, await db.KnowledgeSuggestions.CountAsync());
        }
    }
}
