using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Xunit.Abstractions;
using Roles = Dealoware.Api.Tests.DatabaseRolesPostgresTests;

namespace Dealoware.Api.Tests;

/// <summary>
/// T64-12, T64-13 (E6.4; T64 task document 3): the September usage counter's table is dropped.
/// T64-12: the migration is followed only by T47's, T23's, T28's and T30's; the drop is its only operation; the release check takes it
/// once the release its comment names is tagged, and refuses it before; its <c>Down</c> makes the
/// Baseline's table and index; neither the model nor any list holds the table, and the frozen
/// baseline keeps it. T64-13, on both databases, from the schema before it with counter rows
/// beside a listing, its negotiation, an offer, its history and an event: the whole migrate step
/// passes, the table is gone and every row of every other table is the same; down and up again. On
/// PostgreSQL, with the two logins of <c>dbroles</c>: the step's rights and <c>dbcheck</c> pass, and
/// the SQL of the operator's note, read from the note itself, makes the table release N's lists
/// ask for, with its owner and rights. The names and numbers of other migrations are not used
/// here, so a new ID for this one changes nothing in this class; a later step's migration, whatever
/// tables and columns it adds, changes one pin,
/// <see cref="T64_12_TheMigration_IsFollowedOnlyByT47sT23sT28sAndT30s_AndTheDropIsItsOnlyOperation"/>'s. SQLite always; the
/// PostgreSQL case when <c>DB_HOST</c> is set (the PostgreSQL CI job runs this class by name).
/// </summary>
public class CounterTableDropTests(ITestOutputHelper log)
{
    private const string Table = "ParticipantBudgets";

    private const string OperatorsNote = "docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md";

    private const string TaskDocument = "docs/specs/2026-12-26__spec__spec__t64-assistant-mark-and-counter.md";

    private static readonly string Drop = T64DropParticipantBudgets_Contract.MigrationId;

    private static readonly IReadOnlyList<string> Ordered =
        ReleaseMigrationRules.MigrationsOfTheApp().Keys.Order(StringComparer.Ordinal).ToList();

    /// <summary>The drop's own place, not counted from the end: other steps' migrations come after it.</summary>
    private static readonly int At = Ordered.ToList().IndexOf(Drop);

    /// <summary>The migration before the drop, whichever it is.</summary>
    private static readonly string Before = Ordered[At - 1];

    /// <summary>
    /// The schema before the drop: every table's columns but the counter's, and every row in them. A
    /// later migration's tables and columns are not in it, so they are not compared.
    /// </summary>
    private sealed record Kept(IReadOnlyDictionary<string, string> Columns, List<string> Rows);

    // ---- T64-12: the migration ------------------------------------------------------------------

    [Fact]
    public void T64_12_TheMigration_IsFollowedOnlyByT47sT23sT28sAndT30s_AndTheDropIsItsOnlyOperation()
    {
        Assert.Equal(T30FullBotMark.MigrationId, Ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, Ordered[^2]);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, Ordered[^3]);
        Assert.Equal(T47Knowledge.MigrationId, Ordered[^4]);
        Assert.Equal(Drop, Ordered[^5]);
        Assert.EndsWith("_T64DropParticipantBudgets" + ReleaseMigrationRules.ContractSuffix, Drop, StringComparison.Ordinal);
        foreach (var provider in ReleaseMigrationRules.Providers)
        {
            var drop = Assert.IsType<DropTableOperation>(Assert.Single(Migration(provider).UpOperations));
            Assert.Equal((Table, null), (drop.Name, drop.Schema));
        }
    }

    [Fact]
    public void T64_12_TheReleaseCheck_TakesItWithItsReleaseTagged_AndRefusesItWithout()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var source = ReadRepoFile($"{ReleaseMigrationRules.MigrationsFolder}/{Drop}.cs");
        var named = Assert.Single(ReleaseMigrationRules.ContractComment().Matches(source)).Groups[1].Value;
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            Ordered.Take(At).Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        Assert.Contains("." + Table, releasedTables);
        var migration = ReleaseMigrationRules.Read(Drop, source, migrations[Drop]);

        IReadOnlyList<ReleaseMigrationRules.Finding> Check(params string[] tagged)
            => ReleaseMigrationRules.Check([migration], tagged.ToHashSet(StringComparer.Ordinal), releasedTables);

        Assert.Empty(Check(named));

        // Without that tag it is refused, whatever other release is tagged.
        var before = $"release-{int.Parse(named["release-".Length..], CultureInfo.InvariantCulture) - 1}";
        foreach (var tagged in new[] { Array.Empty<string>(), [before] })
        {
            var finding = Assert.Single(Check(tagged));
            Assert.Equal((Drop, "contract", $"the release it names, {named}, is not tagged"), (finding.MigrationId, finding.Rule, finding.Detail));
        }
    }

    [Fact]
    public void T64_12_Down_MakesTheBaselinesTableAndIndex()
    {
        foreach (var provider in ReleaseMigrationRules.Providers)
        {
            var baseline = new Baseline { ActiveProvider = provider }.UpOperations;
            var down = Migration(provider).DownOperations;
            Assert.Equal(2, down.Count);

            Assert.Equal(
                Described(baseline.OfType<CreateTableOperation>().Single(t => t.Name == Table)),
                Described(Assert.IsType<CreateTableOperation>(down[0])));
            Assert.Equal(
                Described(baseline.OfType<CreateIndexOperation>().Single(i => i.Table == Table)),
                Described(Assert.IsType<CreateIndexOperation>(down[1])));
        }
    }

    [Fact]
    public void T64_12_NeitherTheModelNorAnyList_HoldsTheTable_AndTheFrozenBaselineKeepsIt()
    {
        using var db = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.DoesNotContain(db.Model.GetEntityTypes(), e => e.GetTableName() == Table);
        Assert.DoesNotContain(Table, DatabaseTableGrants.MayChange);
        Assert.DoesNotContain(Table, DatabaseTableGrants.ReadAndAddOnly);
        Assert.False(DatabaseCheck.CreatedColumns.ContainsKey(Table));
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(Table));
        Assert.DoesNotContain(SqliteDateTimeOffsetRewrite.Columns, c => c.Table == Table);

        // A database made before the migrations still has it, and is stamped by these lists.
        Assert.Contains(Table, DatabaseMigrationBaseline.BaselineTableNames);
        Assert.Contains(Table, DatabaseMigrationBaseline.Pre20TableNames);
        Assert.Equal(6, BaselineSchema.Columns.Count(c => c.Table == Table));
        Assert.Single(BaselineSchema.PrimaryKeys, k => k.Table == Table);
    }

    // ---- T64-13: the drop on a database with rows -------------------------------------------------

    [Fact]
    public async Task T64_13_Sqlite_FromTheSchemaBeforeIt_TheTableGoes_EveryOtherRowStays_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T64Drop_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        // The table as the Baseline makes it, then with the rows.
        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(Before);
        var table = await SqliteTableAsync(connection);
        Assert.Equal(2, table.Count);
        var kept = await SeedAsync(() => new DealowareDbContext(options));
        Assert.Equal(table, await SqliteTableAsync(connection));

        await using (var db = new DealowareDbContext(options))
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await DatabaseMigrateCommand.RunAsync(db, output, _ => null, DatabaseConnectionGate.Production));
        }

        await AssertDroppedAsync(() => new DealowareDbContext(options), kept);
        Assert.Empty(await SqliteTableAsync(connection));

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(Before);
            // The Baseline's table and index again, empty.
            Assert.Equal(table, await SqliteTableAsync(connection));
            Assert.Empty(await RowsOfAsync(db, Table));
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await AssertDroppedAsync(() => new DealowareDbContext(options), kept);
    }

    [PostgresOnlyFact("Reads PostgreSQL's catalog and rights; DB_HOST is not set.")]
    public async Task T64_13_Postgres_FromTheSchemaBeforeIt_TheStepAndDbcheckPass_EveryOtherRowStays_AndTheNotesSqlMakesReleaseNsTable()
    {
        // The logins as a release has them: the migrations and the step as dealoware_migrate.
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);
        DealowareDbContext Migrate() => new(new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(setup.ConnectionString(DatabaseRoles.MigrateRole, setup.MigratePassword)).Options);
        await using var super = await Roles.OpenSuperAsync(Roles.Database);

        // The table as the Baseline makes it, then with the rows.
        await using (var db = Migrate())
            await db.GetService<IMigrator>().MigrateAsync(Before);
        var table = await PostgresTableAsync(super);
        Assert.Contains($"owner {DatabaseRoles.MigrateRole}", table);
        Assert.Equal(6, table.Count(l => l.StartsWith("column ", StringComparison.Ordinal)));
        var kept = await SeedAsync(Migrate);
        Assert.Equal(table, await PostgresTableAsync(super));

        // Release N's own step gives the API's login these rights on a table of its first list.
        await using (var db = Migrate())
        {
            await db.Database.ExecuteSqlRawAsync(
                $"REVOKE ALL ON TABLE public.\"{Table}\" FROM {DatabaseRoles.AppRole}; "
                + $"GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.\"{Table}\" TO {DatabaseRoles.AppRole}");
        }

        var rights = await PostgresRightsAsync(super);
        Assert.Equal(4, rights.Count(r => r.StartsWith(DatabaseRoles.AppRole + " ", StringComparison.Ordinal)));

        // The whole migrate step: the drop, then the rights on every listed table.
        await AssertStepPassesAsync();
        await AssertDroppedAsync(Migrate, kept);
        await AssertDbcheckPassesAsync();

        // Down and up again: the table as the Baseline makes it, and empty.
        await using (var db = Migrate())
        {
            await db.GetService<IMigrator>().MigrateAsync(Before);
            Assert.Equal(table, await PostgresTableAsync(super));
            Assert.Empty(await RowsOfAsync(db, Table));
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await AssertDroppedAsync(Migrate, kept);

        // A rollback past release N (the operator's note): its SQL, as the master login, makes the
        // very table release N's step left, with its owner and the API's rights, and empty.
        await using (var master = new NpgsqlConnection(setup.ConnectionString(Roles.Master, setup.MasterPassword)))
        {
            await master.OpenAsync();
            await ExecuteAsync(master, SqlOf(OperatorsNote));
            Assert.Equal("dealoware_t58a_master", await Roles.ScalarAsync<string>(master, "SELECT current_user::text"));
        }

        Assert.Equal(table, await PostgresTableAsync(super));
        Assert.Equal(rights, await PostgresRightsAsync(super));

        // Release N's lists are this commit's without the tables of later steps (T49's two, T24's
        // two, T61's four, T47's three and T23's two), and with this one. This commit's step finds one table too many, this
        // one, and none missing: no table release N lists is missing. Its step would still refuse
        // the other thirteen (the operator's note, "Forward again after that", step 1).
        await using (var db = Migrate())
        {
            Assert.Empty(await RowsOfAsync(db, Table));
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(1, await DatabaseMigrateCommand.RunAsync(db, output, ProductionEnv, DatabaseConnectionGate.Production));
            log.WriteLine(output.ToString());
            Assert.Contains("(1 table(s) in the database are in neither list; 0 listed table(s) are missing)", output.ToString(), StringComparison.Ordinal);
        }

        // Release 18's write, by the API's login.
        await using (var app = new NpgsqlConnection(setup.ConnectionString(DatabaseRoles.AppRole, setup.AppPassword)))
        {
            await app.OpenAsync();
            await ExecuteAsync(app, $"INSERT INTO \"{Table}\" VALUES ('{Guid.NewGuid():D}', 'participant:t64-after', 1000, 0, now(), now())");
        }

        // Forward again: the table dropped by hand as dealoware_migrate, and the step passes.
        await using (var db = Migrate())
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE public.\"{Table}\";");
        await AssertStepPassesAsync();
        await AssertDroppedAsync(Migrate, kept);
        await AssertDbcheckPassesAsync();

        async Task AssertStepPassesAsync()
        {
            await using var db = Migrate();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var code = await DatabaseMigrateCommand.RunAsync(db, output, ProductionEnv, DatabaseConnectionGate.Production);
            log.WriteLine(output.ToString());
            Assert.Equal(0, code);
            Assert.Contains("migrate: every step ok", output.ToString(), StringComparison.Ordinal);
        }

        async Task AssertDbcheckPassesAsync()
        {
            await using var app = new NpgsqlConnection(setup.ConnectionString(DatabaseRoles.AppRole, setup.AppPassword));
            var result = await DatabaseCheck.RunAsync(app, DateTimeOffset.UtcNow.AddMinutes(1));
            Assert.Equal(Ordered[^1], result.Migration);
            Assert.Equal(DatabaseCheck.CreatedColumns.Keys, result.Tables.Select(t => t.Table));
            Assert.DoesNotContain(result.Tables, t => t.Table == Table);
            // It counts, in every table that was there before the drop, the rows that were there.
            var counted = result.Tables.Where(t => kept.Columns.ContainsKey(t.Table)).ToList();
            Assert.NotEmpty(counted);
            Assert.All(counted, t => Assert.Contains($"{t.Table} has {(t.Rows ?? 0) + t.UncutRows}", kept.Rows));
        }
    }

    [Fact]
    public void T64_13_TheTableTheOperatorMakesAgain_IsWrittenTheSameInTheNoteAndInTheTaskDocument()
        => Assert.Equal(SqlOf(TaskDocument), SqlOf(OperatorsNote));

    // ---- helpers ---------------------------------------------------------------------------------

    private static string? ProductionEnv(string name) => name == "ASPNETCORE_ENVIRONMENT" ? "Production" : null;

    private static T64DropParticipantBudgets_Contract Migration(string provider) => new() { ActiveProvider = provider };

    private static List<string> Described(CreateTableOperation table)
        =>
        [
            $"table {table.Schema}.{table.Name}",
            .. table.Columns.Select(c => $"column {c.Name} {c.ClrType.Name} {c.ColumnType} max {c.MaxLength} null {c.IsNullable} default {c.DefaultValue}{c.DefaultValueSql}"),
            $"key {table.PrimaryKey!.Name} ({string.Join(", ", table.PrimaryKey.Columns)})",
            $"foreign {table.ForeignKeys.Count} unique {table.UniqueConstraints.Count} checks {table.CheckConstraints.Count}",
        ];

    private static string Described(CreateIndexOperation index)
        => $"index {index.Name} on {index.Schema}.{index.Table} ({string.Join(", ", index.Columns)}) unique {index.IsUnique} filter {index.Filter}";

    /// <summary>
    /// The schema before the drop with two participants, a listing, its negotiation, an offer, the
    /// offer's history and its event, and three counter rows as an older release wrote them (one of
    /// a participant no longer there), after the migrate step's own data passes, so that the step
    /// under test finds nothing left to fill. The model and the passes ask for the newest schema, so
    /// they run there; then the schema goes down to the one before the drop, where the counter's
    /// rows are written. Returns what every other table has there.
    /// </summary>
    private static async Task<Kept> SeedAsync(Func<DealowareDbContext> open)
    {
        var now = DateTimeOffset.UtcNow;
        (string Sub, long Units)[] used;
        await using (var db = open())
        {
            await db.GetService<IMigrator>().MigrateAsync();
            var seller = Participant.Create("Seller");
            var buyer = Participant.Create("Buyer");
            var listing = Artifact.Create(
                seller.Sub, [SubjectEntity.Create("Bike", "A red bike", [EntityProperty.Create("color", "string", "red")])], "sell",
                [ArtifactValue.Create(100m, "USD")], ["Boston"]);
            var (negotiation, negotiationErrors) = Negotiation.Create(listing.Id, buyer.Sub, seller.Sub, "buy", "sell", endsAt: now.AddDays(7));
            Assert.Empty(negotiationErrors);
            var (offer, offerErrors) = Offer.Create(negotiation!.Id, buyer.Sub, seller.Sub, 90.5m, "USD", "Cash");
            Assert.Empty(offerErrors);
            db.AddRange(seller, buyer, listing, negotiation, offer!);
            db.Add(OfferHistoryEntry.Of(offer!, OfferHistoryEntry.Placed, buyer.Sub, now));
            db.Add(EngineEvent.Record(EngineEvent.OfferPlaced, now, buyer.Sub, negotiation.Id, offer!.Id, amount: 90.5m, currency: "USD"));
            await db.SaveChangesAsync();
            used = [(seller.Sub, 0L), (buyer.Sub, 7L), ("participant:t64-gone", 1_000L)];
        }

        await using (var db = open())
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await DatabaseMigrateCommand.RefillSearchTextAsync(db, output));
            Assert.Equal(0, await DatabaseMigrateCommand.SeedPlatformDefaultsAsync(db, output));
            Assert.Equal(0, await DatabaseMigrateCommand.FillStrategyCopiesAsync(db, output));
            Assert.Equal(0, await DatabaseMigrateCommand.GiveStrategyDefaultsAsync(db, output));
        }

        await using (var db = open())
        {
            await db.GetService<IMigrator>().MigrateAsync(Before);
            foreach (var (sub, units) in used)
            {
                Assert.Equal(1, await db.Database.ExecuteSqlAsync(
                    $"""INSERT INTO "ParticipantBudgets" ("Id", "ParticipantSub", "LimitUnits", "UsedUnits", "CreatedAt", "UpdatedAt") VALUES ({Guid.NewGuid()}, {sub}, {1_000L}, {units}, {now}, {now})"""));
            }

            Assert.Equal(3, (await RowsOfAsync(db, Table)).Count);
            var columns = await OtherColumnsAsync(db);
            var rows = await OtherRowsAsync(db, columns);
            foreach (var table in new[] { "Participants", "Artifacts", "SubjectEntities", "Negotiations", "Offers", OfferHistoryEntry.TableName, EngineEvent.TableName, "AttachedStrategies" })
                Assert.Contains(rows, r => r.StartsWith(table + ": ", StringComparison.Ordinal));
            return new Kept(columns, rows);
        }
    }

    /// <summary>Every migration is applied, the table is gone, and every other table has the rows it had.</summary>
    private static async Task AssertDroppedAsync(Func<DealowareDbContext> open, Kept kept)
    {
        await using var db = open();
        Assert.Equal(Ordered, await db.Database.GetAppliedMigrationsAsync());
        var tables = await DatabaseMigrationBaseline.ListUserTablesAsync(db, CancellationToken.None);
        Assert.DoesNotContain(Table, tables);
        Assert.Equal(
            DatabaseTableGrants.MayChange.Concat(DatabaseTableGrants.ReadAndAddOnly).Order(StringComparer.Ordinal),
            tables.Where(t => t != "__EFMigrationsLock").Order(StringComparer.Ordinal)); // EF's own, on SQLite
        Assert.Equal(kept.Rows, await OtherRowsAsync(db, kept.Columns));
    }

    /// <summary>Every table but the counter's, with its columns as a SELECT names them.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> OtherColumnsAsync(DealowareDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        var columns = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in (await DatabaseMigrationBaseline.ListUserTablesAsync(db, CancellationToken.None)).Where(t => t != Table))
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\" WHERE 1 = 0";
            await using var reader = await command.ExecuteReaderAsync();
            columns.Add(table, string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => $"\"{reader.GetName(i)}\"")));
        }

        return columns;
    }

    /// <summary>Those tables (an empty one too), with every row of those columns as stored.</summary>
    private static async Task<List<string>> OtherRowsAsync(DealowareDbContext db, IReadOnlyDictionary<string, string> columns)
    {
        var rows = new List<string>();
        foreach (var (table, own) in columns.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            var stored = await RowsOfAsync(db, table, own);
            rows.Add($"{table} has {stored.Count}");
            rows.AddRange(stored.Select(r => $"{table}: {r}"));
        }

        return rows;
    }

    private static async Task<List<string>> RowsOfAsync(DealowareDbContext db, string table, string columns = "*")
    {
        // PostgreSQL gives a row's own text, which every type has; SQLite's cells are read one by one.
        var sql = db.Database.IsNpgsql()
            ? $"SELECT t::text FROM (SELECT {columns} FROM public.\"{table}\") t"
            : $"SELECT {columns} FROM \"{table}\"";
        await db.Database.OpenConnectionAsync();
        return (await ReadAsync(db.Database.GetDbConnection(), sql)).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The counter's table and its index as SQLite keeps their text.</summary>
    private static Task<List<string>> SqliteTableAsync(SqliteConnection connection)
        => ReadAsync(connection, $"SELECT type, name, sql FROM sqlite_master WHERE tbl_name = '{Table}' AND sql IS NOT NULL ORDER BY type, name");

    /// <summary>The counter's table in PostgreSQL's catalog: its owner, columns in order, constraints and indexes.</summary>
    private static Task<List<string>> PostgresTableAsync(NpgsqlConnection connection)
        => ReadAsync(connection, $"""
            SELECT 'owner ' || pg_get_userbyid(relowner) FROM pg_class WHERE oid = 'public."{Table}"'::regclass
            UNION ALL
            SELECT 'column ' || a.attnum || ' ' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod) || ' not null ' || a.attnotnull::text || ' default ' || a.atthasdef::text
            FROM pg_attribute a WHERE a.attrelid = 'public."{Table}"'::regclass AND a.attnum > 0 AND NOT a.attisdropped
            UNION ALL
            SELECT 'constraint ' || conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'public."{Table}"'::regclass
            UNION ALL
            SELECT 'index ' || indexdef FROM pg_indexes WHERE schemaname = 'public' AND tablename = '{Table}'
            ORDER BY 1
            """);

    /// <summary>Every login's rights on the counter's table.</summary>
    private static Task<List<string>> PostgresRightsAsync(NpgsqlConnection connection)
        => ReadAsync(connection, $"""
            SELECT pg_get_userbyid(r.grantee) || ' ' || r.privilege_type || ' from ' || pg_get_userbyid(r.grantor)
            FROM pg_class c, aclexplode(c.relacl) r WHERE c.oid = 'public."{Table}"'::regclass
            ORDER BY 1
            """);

    private static async Task<List<string>> ReadAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount)
                .Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The one SQL block of a document that starts a transaction: the counter's table made again.</summary>
    private static string SqlOf(string document)
        => Assert.Single(Regex.Matches(ReadRepoFile(document), @"^```sql\n(BEGIN;\n.*?\nCOMMIT;)\n```$", RegexOptions.Singleline | RegexOptions.Multiline)).Groups[1].Value;

    private static string ReadRepoFile(string path)
    {
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root, path)).Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
