using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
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
/// T61-24 (task document 3.1): migration 31, <c>T61FieldChecks</c>, is followed only by the counter's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36). It makes the four
/// tables <c>FieldCheckChains</c>, <c>FieldCheckTerms</c>, <c>FieldTermProposals</c> and
/// <c>ListingHolds</c> with their keys and indexes and does nothing else: no change to an existing
/// table, no raw SQL, no data; it passes the release check. The grants, the database check's lists and
/// the SQLite time columns hold the four. On both databases: listings stored before it, and by the
/// previous release after it, stay valid; a second open hold on a listing, a second chain of a kind, an
/// entry and a proposal of the same kind and word are refused; down takes the four away and nothing
/// else, and up makes them again. SQLite always; the PostgreSQL case when <c>DB_HOST</c> is set (the
/// PostgreSQL CI job runs this class by name). The model matching the migrations is
/// <c>DatabasePendingModelChangesTests</c>; the release rules of every migration,
/// <c>ReleaseMigrationRulesTests</c>.
/// </summary>
public class FieldCheckMigrationTests
{
    private const string PostgresDatabase = "dealoware_t61_field_checks_migration";

    private static readonly string[] NewTables = [FieldCheckChain.TableName, FieldCheckTerm.TableName, FieldTermProposal.TableName, ListingHold.TableName];

    [Fact]
    public void T61_24_TheMigration_IsFollowedOnlyByTheCountersDropT47sT23sT28sAndT30s_OnlyMakesTheFourTables_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(36, ordered.Count);
        Assert.Equal(T30FullBotMark.MigrationId, ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, ordered[^2]);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, ordered[^3]);
        Assert.Equal(T47Knowledge.MigrationId, ordered[^4]);
        Assert.Equal(T64DropParticipantBudgets_Contract.MigrationId, ordered[^5]);
        Assert.Equal(T61FieldChecks.MigrationId, ordered[^6]);
        Assert.Equal(T24ReportsSuspensionBlocking.MigrationId, ordered[^7]);
        Assert.Equal(T49Ratings.MigrationId, ordered[^8]);
        Assert.EndsWith("_T61FieldChecks", T61FieldChecks.MigrationId, StringComparison.Ordinal);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T61FieldChecks.MigrationId + ".cs"));
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            ordered.SkipLast(6).Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T61FieldChecks.MigrationId, source, migrations[T61FieldChecks.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(NewTables.Select(t => "." + t).Order(StringComparer.Ordinal), ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
        Assert.All(NewTables, t => Assert.DoesNotContain("." + t, releasedTables));

        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.All(operations, o => Assert.True(o is CreateTableOperation or CreateIndexOperation, $"{o.GetType().Name} is not a new table or its index."));
            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name, StringComparer.Ordinal);
            Assert.All(tables.Values, t =>
            {
                Assert.Equal(["Id"], t.PrimaryKey!.Columns);
                Assert.Empty(t.UniqueConstraints);
                Assert.Empty(t.CheckConstraints);
            });

            AssertColumns(tables[FieldCheckChain.TableName],
                ("Id", typeof(Guid), null, false), ("Kind", typeof(string), 20, false), ("Steps", typeof(string), 1000, false),
                ("EndRule", typeof(string), 10, false), ("Version", typeof(uint), null, false),
                ("CreatedAt", typeof(DateTimeOffset), null, false), ("UpdatedAt", typeof(DateTimeOffset), null, false));
            AssertColumns(tables[FieldCheckTerm.TableName],
                ("Id", typeof(Guid), null, false), ("Kind", typeof(string), 20, false), ("List", typeof(string), 10, false),
                ("Term", typeof(string), 100, false), ("CreatedAt", typeof(DateTimeOffset), null, false));
            AssertColumns(tables[FieldTermProposal.TableName],
                ("Id", typeof(Guid), null, false), ("Kind", typeof(string), 20, false), ("List", typeof(string), 10, false),
                ("Term", typeof(string), 100, true), ("TermHash", typeof(string), 64, false), ("Adapter", typeof(string), 20, false),
                ("State", typeof(string), 20, false), ("CreatedAt", typeof(DateTimeOffset), null, false),
                ("DecidedAt", typeof(DateTimeOffset), null, true), ("Version", typeof(uint), null, false));
            AssertColumns(tables[ListingHold.TableName],
                ("Id", typeof(Guid), null, false), ("ArtifactId", typeof(Guid), null, false), ("Source", typeof(string), 20, false),
                ("Field", typeof(string), 20, false), ("Reason", typeof(string), 40, false), ("HeldAt", typeof(DateTimeOffset), null, false),
                ("UpdatedAt", typeof(DateTimeOffset), null, false), ("EndedAt", typeof(DateTimeOffset), null, true),
                ("EndedBy", typeof(string), 20, true));

            var key = Assert.Single(tables.Values.SelectMany(t => t.ForeignKeys));
            Assert.Equal((ListingHold.TableName, "Artifacts", ReferentialAction.Cascade), (key.Table, key.PrincipalTable, key.OnDelete));

            Assert.Equal(
                [
                    ("IX_FieldCheckChains_Kind", FieldCheckChain.TableName, "Kind", true, null),
                    ("IX_FieldCheckTerms_Kind_Term", FieldCheckTerm.TableName, "Kind,Term", true, null),
                    ("IX_FieldTermProposals_Kind_TermHash", FieldTermProposal.TableName, "Kind,TermHash", true, null),
                    (ListingHold.OpenIndexName, ListingHold.TableName, "ArtifactId", true, "\"EndedAt\" IS NULL"),
                ],
                operations.OfType<CreateIndexOperation>()
                    .Select(i => (i.Name, i.Table, string.Join(",", i.Columns), i.IsUnique, i.Filter))
                    .OrderBy(i => i.Name, StringComparer.Ordinal).ToArray());
        }
    }

    private static void AssertColumns(CreateTableOperation table, params (string Name, Type Type, int? MaxLength, bool Nullable)[] expected)
        => Assert.Equal(expected, table.Columns.Select(c => (c.Name, c.ClrType, c.MaxLength, c.IsNullable)).ToArray());

    [Fact]
    public void T61_24_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheFourTables()
    {
        Assert.All(NewTables, t =>
        {
            Assert.Contains(t, DatabaseTableGrants.MayChange);
            Assert.DoesNotContain(t, DatabaseTableGrants.ReadAndAddOnly);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(t), t);
        });

        Assert.Equal(["CreatedAt", "CreatedAt", "CreatedAt", "HeldAt"], NewTables.Select(t => DatabaseCheck.CreatedColumns[t]));
        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns[FieldCheckChain.TableName]);
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(FieldCheckTerm.TableName));
        Assert.Equal(["DecidedAt"], DatabaseCheck.ChangedColumns[FieldTermProposal.TableName]);
        Assert.Equal(["UpdatedAt", "EndedAt"], DatabaseCheck.ChangedColumns[ListingHold.TableName]);
        // Only an entry of a list is deleted for good; its audit row stays.
        Assert.Equal([FieldCheckTerm.TableName], NewTables.Where(t => DatabaseCheck.HardDeleteTables.Contains(t)));

        (string, string)[] times =
        [
            (FieldCheckChain.TableName, "CreatedAt"), (FieldCheckChain.TableName, "UpdatedAt"),
            (FieldCheckTerm.TableName, "CreatedAt"),
            (FieldTermProposal.TableName, "CreatedAt"), (FieldTermProposal.TableName, "DecidedAt"),
            (ListingHold.TableName, "EndedAt"), (ListingHold.TableName, "HeldAt"), (ListingHold.TableName, "UpdatedAt"),
        ];
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).ToArray());
    }

    [Fact]
    public async Task T61_24_Sqlite_StoredListings_TheUniqueIndexes_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T61Checks_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await AssertSchemaAsync(
            new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options,
            "SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table'",
            "SELECT sql AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}");
    }

    [PostgresOnlyFact]
    public async Task T61_24_Postgres_StoredListings_TheUniqueIndexes_AndDownAndUp()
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

        await AssertSchemaAsync(
            new DbContextOptionsBuilder<DealowareDbContext>()
                .UseNpgsql(new NpgsqlConnectionStringBuilder(baseCs) { Database = PostgresDatabase }.ConnectionString)
                .Options,
            "SELECT table_name::text AS \"Value\" FROM information_schema.tables WHERE table_schema = current_schema()",
            "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = {0}");
        NpgsqlConnection.ClearAllPools();
    }

    private static readonly DateTimeOffset At = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    /// <summary>A listing as the previous release writes it: it names none of the new tables.</summary>
    private static async Task<Guid> ListingOfThePreviousReleaseAsync(DbContextOptions<DealowareDbContext> options)
    {
        var id = Guid.NewGuid();
        await using var db = new DealowareDbContext(options);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\") VALUES ({0}, 'participant:t61', 'sell', {1}, '[]')", id, At);
        return id;
    }

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string tablesSql, string indexSql)
    {
        // Up to the schema before it, with a listing stored there; then this migration.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(T24ReportsSuspensionBlocking.MigrationId);
        var tablesBefore = await TablesAsync(options, tablesSql);
        Assert.DoesNotContain(tablesBefore, NewTables.Contains);
        var before = await ListingOfThePreviousReleaseAsync(options);
        // To this migration and no further: the next one takes a table away.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(T61FieldChecks.MigrationId);
        Assert.Equal(tablesBefore.Concat(NewTables).Order(StringComparer.Ordinal), await TablesAsync(options, tablesSql));

        // The previous release runs on the new schema.
        var after = await ListingOfThePreviousReleaseAsync(options);
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(2, await db.Artifacts.CountAsync(a => a.Id == before || a.Id == after));
            Assert.Equal((0, 0, 0, 0), (await db.FieldCheckChains.CountAsync(), await db.FieldCheckTerms.CountAsync(), await db.FieldTermProposals.CountAsync(), await db.ListingHolds.CountAsync()));
            var open = await db.Database.SqlQueryRaw<string>(indexSql, ListingHold.OpenIndexName).SingleAsync();
            Assert.StartsWith("CREATE UNIQUE INDEX", open, StringComparison.Ordinal);
            Assert.Contains("\"EndedAt\" IS NULL", open, StringComparison.Ordinal);
        }

        // The rest of the way: the rows below are written by the model, whose holds have T23's two columns.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync();

        // One open hold for a listing, any number of ended ones.
        var doubt = ListingHoldFindings.Of(new ListingDoubt(ListingHold.SourceFieldCheck, FieldKinds.Subject, FieldCheckReasons.NotListed));
        await SavesAsync(options, db =>
        {
            foreach (var minutes in new[] { 1, 2 })
            {
                var ended = ListingHold.Open(before, doubt, At.AddMinutes(minutes));
                ended.End(ListingHold.EndedByOperator, At.AddMinutes(minutes));
                db.ListingHolds.Add(ended);
            }

            db.ListingHolds.Add(ListingHold.Open(before, doubt, At.AddMinutes(3)));
            db.ListingHolds.Add(ListingHold.Open(after, doubt, At.AddMinutes(3)));
        });
        await RefusesAsync(options, db => db.ListingHolds.Add(ListingHold.Open(before, doubt, At.AddMinutes(4))));

        // One chain for a kind; an entry and a proposal once for a kind and word.
        await SavesAsync(options, db =>
        {
            db.FieldCheckChains.Add(Chain(FieldKinds.Subject));
            db.FieldCheckTerms.Add(FieldCheckTerm.Create(FieldKinds.Subject, FieldTermLists.Refuse, "word", At));
            db.FieldCheckTerms.Add(FieldCheckTerm.Create(FieldKinds.Every, FieldTermLists.Refuse, "word", At));
            db.FieldTermProposals.Add(FieldTermProposal.Propose(FieldKinds.Subject, FieldTermLists.Accept, "word", FieldCheckAdapters.Model, At));
        });
        await RefusesAsync(options, db => db.FieldCheckChains.Add(Chain(FieldKinds.Subject)));
        await RefusesAsync(options, db => db.FieldCheckTerms.Add(FieldCheckTerm.Create(FieldKinds.Subject, FieldTermLists.Accept, "word", At)));
        await RefusesAsync(options, db => db.FieldTermProposals.Add(FieldTermProposal.Propose(FieldKinds.Subject, FieldTermLists.Refuse, "word", FieldCheckAdapters.Model, At)));

        // Every column of the four reads back.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(FieldCheckChain.StartingSteps, (await db.FieldCheckChains.AsNoTracking().SingleAsync()).ReadSteps());
            Assert.Equal(At.AddMinutes(3), (await db.ListingHolds.AsNoTracking().SingleAsync(h => h.ArtifactId == after)).HeldAt);
            Assert.Equal(2, await db.FieldCheckTerms.CountAsync());
            Assert.Equal("word", (await db.FieldTermProposals.AsNoTracking().SingleAsync()).Term);
        }

        // Down takes the four away and leaves the listings; up makes them again, empty.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(T24ReportsSuspensionBlocking.MigrationId);
        Assert.Equal(tablesBefore, await TablesAsync(options, tablesSql));
        await using (var db = new DealowareDbContext(options))
        {
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
            Assert.Equal(2, await db.Artifacts.CountAsync(a => a.Id == before || a.Id == after));
            Assert.Equal(0, await db.ListingHolds.CountAsync());
        }
    }

    private static FieldCheckChain Chain(string kind)
    {
        var chain = FieldCheckChain.Starting(kind);
        chain.Edit(FieldCheckChain.StartingSteps, FieldCheckEndRules.Allow, At);
        return chain;
    }

    private static async Task<List<string>> TablesAsync(DbContextOptions<DealowareDbContext> options, string sql)
    {
        await using var db = new DealowareDbContext(options);
        return (await db.Database.SqlQueryRaw<string>(sql).ToListAsync())
            .Where(t => !t.StartsWith("sqlite_", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToList();
    }

    private static async Task SavesAsync(DbContextOptions<DealowareDbContext> options, Action<DealowareDbContext> add)
    {
        await using var db = new DealowareDbContext(options);
        add(db);
        await db.SaveChangesAsync();
    }

    private static Task RefusesAsync(DbContextOptions<DealowareDbContext> options, Action<DealowareDbContext> add)
        => Assert.ThrowsAsync<DbUpdateException>(() => SavesAsync(options, add));
}
