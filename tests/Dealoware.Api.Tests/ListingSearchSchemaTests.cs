using System.Data.Common;
using Dealoware.Domain.Artifacts;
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
/// T11 spec §9.2, §9.6, §9.7, §12 and §13.7 rule 1: the migration
/// <see cref="ListingSearchWordList"/>, the start-up schema of a PostgreSQL test or
/// development database, and the text of the one class. T11-39 (its SQLite part runs in
/// the main job), T11-40, T11-41, T11-56, and rule 1 of T11-42. The PostgreSQL CI job runs
/// this class by its name.
/// </summary>
public class ListingSearchSchemaTests
{
    private const string PostgresOnly = "Reads PostgreSQL's catalog and plans; DB_HOST is not set.";

    /// <summary>The last migration before T11's.</summary>
    private const string PreviousMigrationId = EngineSettingsAndListingLimit.MigrationId;

    private static readonly string[] NewColumns =
        [ListingSearchRules.DescriptionsColumn, ListingSearchRules.NamesColumn, ListingSearchRules.PropertiesColumn, ListingSearchRules.MarkColumn];

    private static readonly string[] ModelIndexes =
        [ListingSearchRules.NewestIndex, ListingSearchRules.StateCategoryIndex, ListingSearchRules.ZipIndex];

    private static readonly string[] AllIndexes =
    [
        ListingSearchRules.WordsIndex, ListingSearchRules.NewestIndex, ListingSearchRules.StateCategoryIndex,
        ListingSearchRules.ZipIndex, ListingSearchRules.CityIndex, ListingSearchRules.IntentIndex, ListingSearchRules.StaleIndex
    ];

    private static readonly Guid OldListing = Guid.Parse("7a11a000-0000-4000-8000-000000000001");

    // ---- T11-39 on SQLite -------------------------------------------------------------------

    [Fact]
    public async Task T11_39_OnSqlite_TheMigrationApplies_ItsColumnsAreNullOnExistingRows_AndIndexes2To4Exist()
    {
        await using var connection = new SqliteConnection($"Data Source=ListingSearchSchema_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigrationId);
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, OldListing, "participant:old-owner", "Heirloom clock");
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        var columns = await SqliteColumnsAsync(connection);
        Assert.Equal(("TEXT", false, null), columns[ListingSearchRules.NamesColumn]);
        Assert.Equal(("TEXT", false, null), columns[ListingSearchRules.DescriptionsColumn]);
        Assert.Equal(("TEXT", false, null), columns[ListingSearchRules.PropertiesColumn]);
        Assert.Equal(("INTEGER", false, null), columns[ListingSearchRules.MarkColumn]);
        Assert.DoesNotContain(ListingSearchRules.WordListColumn, columns.Keys);

        // The existing row: every new column null, so it is stale.
        Assert.Equal(1L, await SqliteScalarAsync(connection,
            "SELECT count(*) FROM \"Artifacts\" WHERE \"SearchNames\" IS NULL AND \"SearchDescriptions\" IS NULL "
            + "AND \"SearchProperties\" IS NULL AND \"SearchTextVersion\" IS NULL"));

        // Indexes 2, 3 and 4, with their descending columns and the Active condition; none unique.
        var indexes = await SqliteIndexesAsync(connection);
        Assert.Equal(ModelIndexes.Order(StringComparer.Ordinal), indexes.Keys.Where(k => k.StartsWith("IX_Artifacts_Search_", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(
            "CREATE INDEX \"IX_Artifacts_Search_Newest\" ON \"Artifacts\" (\"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            indexes[ListingSearchRules.NewestIndex]);
        Assert.Equal(
            "CREATE INDEX \"IX_Artifacts_Search_State_Category\" ON \"Artifacts\" (\"LocationState\", \"Category\", \"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            indexes[ListingSearchRules.StateCategoryIndex]);
        Assert.Equal(
            "CREATE INDEX \"IX_Artifacts_Search_Zip\" ON \"Artifacts\" (\"LocationZip\", \"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            indexes[ListingSearchRules.ZipIndex]);

        // Down takes away the four columns and the three indexes, and nothing else; up again works.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigrationId);
        }

        Assert.Empty((await SqliteColumnsAsync(connection)).Keys.Intersect(NewColumns));
        Assert.DoesNotContain((await SqliteIndexesAsync(connection)).Keys, k => k.StartsWith("IX_Artifacts_Search_", StringComparison.Ordinal));
        Assert.Equal(1L, await SqliteScalarAsync(connection, "SELECT count(*) FROM \"Artifacts\""));

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        Assert.Equal(NewColumns.Order(StringComparer.Ordinal), (await SqliteColumnsAsync(connection)).Keys.Intersect(NewColumns).Order(StringComparer.Ordinal));
    }

    // ---- T11-39 on PostgreSQL ---------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_39_OnPostgres_TheMigrationApplies_WithTheWordListAndTheSevenIndexes_AndItsRawSqlRunsTwice()
    {
        const string name = "dealoware_t11a_schema_migration";
        await ListingSearchDatabase.RecreatePostgresAsync(name);
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(name));
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseNpgsql(connection).Options;

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigrationId);
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, OldListing, "participant:old-owner", "Heirloom clock");
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        await connection.OpenAsync();
        var columns = await PostgresColumnsAsync(connection);
        Assert.Equal(("text", true, null, null), columns[ListingSearchRules.NamesColumn]);
        Assert.Equal(("text", true, null, null), columns[ListingSearchRules.DescriptionsColumn]);
        Assert.Equal(("text", true, null, null), columns[ListingSearchRules.PropertiesColumn]);
        // The mark has the type of Version.
        Assert.Equal((columns["Version"].Type, true, null, null), columns[ListingSearchRules.MarkColumn]);
        Assert.Equal("tsvector", columns[ListingSearchRules.WordListColumn].Type);
        Assert.Equal("ALWAYS", columns[ListingSearchRules.WordListColumn].Generated);

        // The existing row: the texts and the mark null; the word list holds its intent's words only.
        Assert.Equal(1L, await PostgresScalarAsync<long>(connection,
            "SELECT count(*) FROM \"Artifacts\" WHERE \"SearchNames\" IS NULL AND \"SearchDescriptions\" IS NULL "
            + "AND \"SearchProperties\" IS NULL AND \"SearchTextVersion\" IS NULL"));
        Assert.Equal("'sell':1", await PostgresScalarAsync<string>(connection, "SELECT \"SearchWords\"::text FROM \"Artifacts\""));

        // The seven indexes, none unique.
        var catalog = await CatalogAsync(connection);
        Assert.Equal(AllIndexes.Order(StringComparer.Ordinal), catalog.Indexes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(0L, await PostgresScalarAsync<long>(connection,
            "SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid "
            + "WHERE c.relname LIKE 'IX\\_Artifacts\\_Search\\_%' AND i.indisunique"));

        // The raw SQL a second time changes nothing and fails nothing.
        foreach (var sql in ListingSearchRules.PostgresStatements)
        {
            await using var again = new NpgsqlCommand(sql, connection);
            await again.ExecuteNonQueryAsync();
        }

        Assert.Equal(catalog, await CatalogAsync(connection));

        // Down: the word list, the seven indexes and the four columns go; the row stays. Up again.
        await connection.CloseAsync();
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigrationId);
        }

        await connection.OpenAsync();
        var left = await PostgresColumnsAsync(connection);
        Assert.Empty(left.Keys.Intersect(NewColumns.Append(ListingSearchRules.WordListColumn)));
        Assert.Empty((await CatalogAsync(connection)).Indexes);
        Assert.Equal(1L, await PostgresScalarAsync<long>(connection, "SELECT count(*) FROM \"Artifacts\""));
        await connection.CloseAsync();

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await connection.OpenAsync();
        Assert.Equal(catalog, await CatalogAsync(connection));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_39_ADatabaseMadeByTheStartUpPath_HoldsTheWordListAndIndexesOfOneMadeByTheMigration()
    {
        const string migrated = "dealoware_t11a_schema_migrated";
        const string started = "dealoware_t11a_schema_started";
        await ListingSearchDatabase.RecreatePostgresAsync(migrated);
        await ListingSearchDatabase.RecreatePostgresAsync(started);

        await using (var db = Context(migrated))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        // The start-up path, twice, as two starts of a test host or of the engine in Development.
        for (var start = 0; start < 2; start++)
        {
            await using var db = Context(started);
            await DatabaseSchemaBootstrap.ApplyStartupSchemaAsync(db, "Development");
        }

        var fromMigration = await CatalogOfAsync(migrated);
        var fromStartUp = await CatalogOfAsync(started);
        Assert.Equal(7, fromMigration.Indexes.Count);
        Assert.False(string.IsNullOrEmpty(fromMigration.WordList));
        Assert.Equal(fromMigration, fromStartUp);
    }

    // ---- T11-41: the definitions and the one place --------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_41_TheStoredDefinitions_AreThoseOfTheOneClassAndOfSection9_6_AsPostgresWritesThem()
    {
        const string migrated = "dealoware_t11a_schema_defined";
        const string probe = "dealoware_t11a_schema_probe";
        await ListingSearchDatabase.RecreatePostgresAsync(migrated);
        await ListingSearchDatabase.RecreatePostgresAsync(probe);
        await using (var db = Context(migrated))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        // A bare listing table with the columns the definitions read, of the same types; then the
        // class's statements, and indexes 2, 3 and 4 as section 9.6 writes them. PostgreSQL
        // stores each in its own rewritten form, which is compared, not the letters.
        await using (var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(probe)))
        {
            await connection.OpenAsync();
            var statements = new List<string>
            {
                "CREATE TABLE \"Artifacts\" (\"Id\" uuid NOT NULL, \"CreatedAt\" timestamp with time zone NOT NULL, "
                + "\"DeletedAt\" timestamp with time zone, \"Status\" integer NOT NULL, \"Intent\" character varying(256) NOT NULL, "
                + "\"Category\" character varying(32) NOT NULL, \"LocationState\" character varying(2), "
                + "\"LocationCity\" character varying(100), \"LocationZip\" character varying(5), \"Version\" bigint NOT NULL, "
                + "\"SearchNames\" text, \"SearchDescriptions\" text, \"SearchProperties\" text, \"SearchTextVersion\" bigint)",
                "CREATE INDEX \"IX_Artifacts_Search_Newest\" ON \"Artifacts\" (\"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
                "CREATE INDEX \"IX_Artifacts_Search_State_Category\" ON \"Artifacts\" (\"LocationState\", \"Category\", \"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
                "CREATE INDEX \"IX_Artifacts_Search_Zip\" ON \"Artifacts\" (\"LocationZip\", \"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            };
            statements.AddRange(ListingSearchRules.PostgresStatements);
            foreach (var sql in statements)
            {
                await using var cmd = new NpgsqlCommand(sql, connection);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        var stored = await CatalogOfAsync(migrated);
        var expected = await CatalogOfAsync(probe);
        Assert.Equal(expected.WordList, stored.WordList);
        Assert.Equal(7, expected.Indexes.Count);
        foreach (var (index, definition) in expected.Indexes)
            Assert.Equal(definition, stored.Indexes[index]);

        // What PostgreSQL holds names the English rules and the four weights.
        Assert.Contains("'english'::regconfig", stored.WordList, StringComparison.Ordinal);
        foreach (var weight in new[] { "'A'::\"char\"", "'B'::\"char\"", "'C'::\"char\"", "'D'::\"char\"" })
            Assert.Contains(weight, stored.WordList, StringComparison.Ordinal);
        Assert.Contains("USING gin (\"SearchWords\")", stored.Indexes[ListingSearchRules.WordsIndex], StringComparison.Ordinal);
    }

    /// <summary>The fold strings as the class holds them, written out here so that a change to them is seen.</summary>
    private const string PinnedFrom =
        "ÀÁÂÃÄÅÇÈÉÊËÌÍÎÏÑÒÓÔÕÖØÙÚÛÜÝàáâãäåçèéêëìíîïñòóôõöøùúûüýÿĀāĂăĄąĆćĈĉĊċČčĎďĐđĒēĔĕĖėĘęĚěĜĝĞğĠġĢģĤĥĦħĨĩĪīĬĭĮįİıĴĵĶķĹĺĻļĽľŁłŃńŅņŇňŌōŎŏŐőŔŕŖŗŘřŚśŜŝŞşŠšŢţŤťŦŧŨũŪūŬŭŮůŰűŲųŴŵŶŷŸŹźŻżŽž";

    private const string PinnedTo =
        "AAAAAACEEEEIIIINOOOOOOUUUUYaaaaaaceeeeiiiinoooooouuuuyyAaAaAaCcCcCcCcDdDdEeEeEeEeEeGgGgGgGgHhHhIiIiIiIiIiJjKkLlLlLlLlNnNnNnOoOoOoRrRrRrSsSsSsSsTtTtTtUuUuUuUuUuUuWwYyYZzZzZz";

    private static string PinnedClean(string x)
        => "regexp_replace(translate(" + x + ", '" + PinnedFrom
           + string.Concat(Enumerable.Range(0x300, 112).Select(c => (char)c))
           + "', '" + PinnedTo + "'), '[^A-Za-z0-9]+', ' ', 'g')";

    [Fact]
    public void T11_41_TheTextOfTheOneClass_IsPinned()
    {
        Assert.Equal(PinnedFrom, ListingSearchRules.FoldLetters);
        Assert.Equal(PinnedTo, ListingSearchRules.FoldPlain);
        Assert.Equal(PinnedClean("x"), ListingSearchRules.CleanSql("x"));
        Assert.Equal("\"DeletedAt\" IS NULL AND \"Status\" = 0", ListingSearchRules.ActiveCondition);
        Assert.Equal("\"SearchTextVersion\" IS DISTINCT FROM \"Version\"", ListingSearchRules.StaleCondition);

        var expression =
            "setweight(to_tsvector('english'::regconfig, " + PinnedClean("coalesce(\"SearchNames\", '')") + "), 'A') || "
            + "setweight(to_tsvector('english'::regconfig, " + PinnedClean("coalesce(\"SearchDescriptions\", '')") + "), 'B') || "
            + "setweight(to_tsvector('english'::regconfig, " + PinnedClean("coalesce(\"SearchProperties\", '')") + "), 'C') || "
            + "setweight(to_tsvector('english'::regconfig, " + PinnedClean("coalesce(\"Intent\", '')") + "), 'D')";
        Assert.Equal(expression, ListingSearchRules.WordListExpression);

        string[] statements =
        [
            "ALTER TABLE \"Artifacts\" ADD COLUMN IF NOT EXISTS \"SearchWords\" tsvector GENERATED ALWAYS AS (" + expression + ") STORED",
            "CREATE INDEX IF NOT EXISTS \"IX_Artifacts_Search_Words\" ON \"Artifacts\" USING gin (\"SearchWords\") WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            "CREATE INDEX IF NOT EXISTS \"IX_Artifacts_Search_City\" ON \"Artifacts\" (\"LocationState\", lower(\"LocationCity\"), \"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            "CREATE INDEX IF NOT EXISTS \"IX_Artifacts_Search_Intent\" ON \"Artifacts\" (lower(btrim(\"Intent\")), \"CreatedAt\" DESC, \"Id\" DESC) WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0",
            "CREATE INDEX IF NOT EXISTS \"IX_Artifacts_Search_Stale\" ON \"Artifacts\" (\"Id\") WHERE \"SearchTextVersion\" IS DISTINCT FROM \"Version\"",
        ];
        Assert.Equal(statements, ListingSearchRules.PostgresStatements);
        Assert.Equal(statements[0], ListingSearchRules.AddWordListColumnSql);
        Assert.Equal(AllIndexes, ListingSearchRules.Indexes.Select(i => i.Name));
        Assert.Equal(Enumerable.Range(1, 7), ListingSearchRules.Indexes.Select(i => i.Number));
    }

    [Fact]
    public void T11_41_TheMigrationAndTheStartUpSchema_TakeTheirTextFromTheOneClass()
    {
        // The migration, for PostgreSQL: the model's part, then exactly the class's statements.
        var migration = ReadMigration();
        var postgres = migration.OperationsByProvider[ReleaseMigrationRules.Providers.ToList().IndexOf(ReleaseMigrationRules.PostgresProvider)];
        Assert.Equal(ListingSearchRules.PostgresStatements, postgres.OfType<SqlOperation>().Select(o => o.Sql));
        Assert.All(postgres.OfType<CreateIndexOperation>(), i => Assert.Equal(ListingSearchRules.ActiveCondition, i.Filter));

        // On SQLite, the model's part only.
        var sqlite = migration.OperationsByProvider[ReleaseMigrationRules.Providers.ToList().IndexOf(ReleaseMigrationRules.SqliteProvider)];
        Assert.Empty(sqlite.OfType<SqlOperation>());

        // No SQL of the word list or of an index is spelt in either file: both read the class.
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        foreach (var file in new[]
                 {
                     "src/Dealoware.Infrastructure/Persistence/Migrations/20261129000100_ListingSearchWordList.cs",
                     "src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs",
                     "src/Dealoware.Infrastructure/Persistence/SearchTextRefill.cs",
                 })
        {
            var source = File.ReadAllText(Path.Combine(root!, file));
            foreach (var spelt in new[] { "CREATE INDEX", "tsvector", "translate(", "IS DISTINCT FROM", "\"Status\" = 0" })
                Assert.DoesNotContain(spelt, source, StringComparison.OrdinalIgnoreCase);
        }

        var bootstrap = File.ReadAllText(Path.Combine(root!, "src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs"));
        Assert.Contains("ListingSearchRules.PostgresStatements", bootstrap, StringComparison.Ordinal);
    }

    // ---- T11-40: the release check ------------------------------------------------------------

    [Fact]
    public void T11_40_TheMigration_PassesTheReleaseCheck_AndOnlyAdds_AndTheBaselineIsUnchanged()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T11's migration follows the last one before it; only T11f's, which sets a statistics
        // target and nothing else, T12's, which lengthens a negotiation's column on
        // PostgreSQL and nothing else (T12 spec §10.3), T13's (T13 spec §15), T15's, T16's, T17's, T18's, T20's, T21's, T62's, T22's, T63's, T64's two, T49's, T24's, T61's, T47's, T23's, T28's and T30's, come after it.
        var at = ordered.IndexOf(ListingSearchWordList.MigrationId);
        Assert.Equal(PreviousMigrationId, ordered[at - 1]);
        Assert.Equal([ListingSearchWordStatistics.MigrationId, NegotiationOwnerIntentLength.MigrationId, NegotiationDealAndReservations.MigrationId, T15OfferOpenSlots.MigrationId, T16OfferHistory.MigrationId, T17Events.MigrationId, T18SpeedLimits.MigrationId, T20PlatformCaller.MigrationId, T21StrategyGuardrails.MigrationId, T62StrategyCopyAtStart.MigrationId, T22AssistantDoorway.MigrationId, T63DefaultStrategies.MigrationId, T64DoorwayMoveMark.MigrationId, T49Ratings.MigrationId, T24ReportsSuspensionBlocking.MigrationId, T61FieldChecks.MigrationId, T64DropParticipantBudgets_Contract.MigrationId, T47Knowledge.MigrationId, T23PhotosAndProhibitedList.MigrationId, T28NegotiationContactEmail.MigrationId, T30FullBotMark.MigrationId], ordered.Skip(at + 1));

        var released = ordered.Where(id => string.CompareOrdinal(id, PreviousMigrationId) <= 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReadMigration();

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        foreach (var operations in migration.OperationsByProvider)
        {
            var added = operations.OfType<AddColumnOperation>().ToList();
            Assert.Equal(NewColumns.Order(StringComparer.Ordinal), added.Select(c => c.Name).Order(StringComparer.Ordinal));
            Assert.All(added, c =>
            {
                Assert.Equal("Artifacts", c.Table);
                Assert.True(c.IsNullable);
                Assert.Null(c.DefaultValue);
                Assert.Null(c.DefaultValueSql);
            });
            Assert.Equal(typeof(uint), added.Single(c => c.Name == ListingSearchRules.MarkColumn).ClrType);
            Assert.All(added.Where(c => c.Name != ListingSearchRules.MarkColumn), c => Assert.Equal(typeof(string), c.ClrType));

            var indexes = operations.OfType<CreateIndexOperation>().ToList();
            Assert.Equal(ModelIndexes, indexes.Select(i => i.Name));
            Assert.All(indexes, i => Assert.False(i.IsUnique));
            Assert.Equal(["CreatedAt", "Id"], indexes[0].Columns);
            Assert.Equal([true, true], indexes[0].IsDescending!);
            Assert.Equal(["LocationState", "Category", "CreatedAt", "Id"], indexes[1].Columns);
            Assert.Equal([false, false, true, true], indexes[1].IsDescending!);
            Assert.Equal(["LocationZip", "CreatedAt", "Id"], indexes[2].Columns);
            Assert.Equal([false, true, true], indexes[2].IsDescending!);

            Assert.All(operations, op => Assert.True(op is AddColumnOperation or CreateIndexOperation or SqlOperation, op.GetType().Name));
        }

        // BaselineSchema and the frozen lists are not edited.
        Assert.DoesNotContain(BaselineSchema.Columns, c => c.Table == "Artifacts" && (NewColumns.Contains(c.Name) || c.Name == ListingSearchRules.WordListColumn));
        Assert.DoesNotContain(BaselineSchema.Pre20Columns, c => c.Table == "Artifacts" && (NewColumns.Contains(c.Name) || c.Name == ListingSearchRules.WordListColumn));
        Assert.Equal(15, DatabaseMigrationBaseline.BaselineTableNames.Count);
        Assert.Equal(13, DatabaseMigrationBaseline.Pre20TableNames.Count);
    }

    // ---- T11-56: the word list is PostgreSQL's ------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_56_TheWordList_FollowsItsTexts_RefusesADirectWrite_AndIsTheIntentsWordsForAnOldInsert()
    {
        const string name = "dealoware_t11a_schema_words";
        await ListingSearchDatabase.RecreatePostgresAsync(name);
        await using (var db = Context(name))
        {
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, OldListing, "participant:old-owner", "Heirloom clock", intent: "Sell");
        }

        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(name));
        await connection.OpenAsync();
        var id = $"'{OldListing}'";

        // An insert that names none of the new columns: the intent's words only (weight D, which PostgreSQL does not print).
        Assert.Equal("'sell':1", await PostgresScalarAsync<string>(connection, $"SELECT \"SearchWords\"::text FROM \"Artifacts\" WHERE \"Id\" = {id}"));

        // A change to a text column gives a new word list in the same statement, folded and cut.
        var words = await PostgresScalarAsync<string>(connection,
            $"UPDATE \"Artifacts\" SET \"SearchNames\" = 'Pokémon Café', \"SearchProperties\" = 'plate Smørrebrød' WHERE \"Id\" = {id} RETURNING \"SearchWords\"::text");
        Assert.Equal("'cafe':2A 'plate':3C 'pokemon':1A 'sell':5 'smorrebrod':4C", words);

        // A change of the intent too; a change of another column leaves it as it was.
        Assert.Contains("'buy'", await PostgresScalarAsync<string>(connection,
            $"UPDATE \"Artifacts\" SET \"Intent\" = 'buy' WHERE \"Id\" = {id} RETURNING \"SearchWords\"::text"), StringComparison.Ordinal);
        var before = await PostgresScalarAsync<string>(connection, $"SELECT \"SearchWords\"::text FROM \"Artifacts\" WHERE \"Id\" = {id}");
        Assert.Equal(before, await PostgresScalarAsync<string>(connection,
            $"UPDATE \"Artifacts\" SET \"Category\" = 'goods', \"Version\" = \"Version\" + 1 WHERE \"Id\" = {id} RETURNING \"SearchWords\"::text"));

        // A direct write is refused, by an update and by an insert.
        foreach (var sql in new[]
                 {
                     $"UPDATE \"Artifacts\" SET \"SearchWords\" = to_tsvector('simple', 'forged') WHERE \"Id\" = {id}",
                     "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\", \"SearchWords\") "
                     + "VALUES (gen_random_uuid(), 'x', 'sell', now(), '[]', to_tsvector('simple', 'forged'))",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
            // generated_always: a write to a column PostgreSQL makes by itself.
            Assert.Equal("428C9", refused.SqlState);
        }
    }

    // ---- T11-42, rule 1 of spec §13.7 ---------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_EachOfTheSevenIndexes_IsNamedInThePlanOfTheConditionItWasMadeFor()
    {
        const string name = "dealoware_t11a_schema_plans";
        await ListingSearchDatabase.RecreatePostgresAsync(name);
        await using (var db = Context(name))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(name));
        await connection.OpenAsync();

        // A few thousand listings: statuses, categories, states, cities, ZIPs, intents, a rare
        // word, and a few stale rows.
        foreach (var sql in new[]
                 {
                     "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\", \"Category\", "
                     + "\"LocationState\", \"LocationCity\", \"LocationZip\", \"Status\", \"SearchNames\", \"SearchTextVersion\", \"Version\") "
                     + "SELECT md5('t11a-plan-' || i)::uuid, 'owner-' || (i % 50), CASE WHEN i % 3 = 0 THEN 'buy' ELSE 'sell' END, "
                     + "timestamptz '2026-01-01 00:00:00+00' + i * interval '1 hour', '[]', "
                     + "(ARRAY['goods','vehicles','property','services','rentals','other'])[1 + i % 6], "
                     + "(ARRAY['TX','CA','NY','WA'])[1 + i % 4], 'City ' || (i % 40), lpad((i % 300)::text, 5, '0'), "
                     + "CASE WHEN i % 10 = 0 THEN 1 ELSE 0 END, "
                     + "'Item ' || i || CASE WHEN i % 100 = 0 THEN ' rareword' ELSE ' lamp' END, "
                     + "CASE WHEN i % 50 = 0 THEN NULL ELSE 0 END, 0 "
                     + "FROM generate_series(1, 4000) AS i",
                     "ANALYZE \"Artifacts\"",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            await cmd.ExecuteNonQueryAsync();
        }

        foreach (var index in ListingSearchRules.Indexes)
        {
            var plan = await PlanAsync(connection, $"SELECT \"Id\" FROM \"Artifacts\" WHERE {index.Condition}");
            Assert.True(plan.Contains($"\"{index.Name}\"", StringComparison.Ordinal) || plan.Contains(index.Name, StringComparison.Ordinal),
                $"Index {index.Number} is not in the plan of its condition:\n{plan}");
            if (index.FirstColumn is { } first)
            {
                Assert.True(
                    plan.Split('\n').Any(l => l.Contains("Index Cond:", StringComparison.Ordinal) && l.Contains(first, StringComparison.Ordinal)),
                    $"Index {index.Number} has no condition on {first} in the plan:\n{plan}");
            }
        }
    }

    /// <summary>
    /// The plan of <paramref name="query"/>, the parameters of <see cref="ListingSearchRules.Indexes"/>
    /// bound, with a full read switched off for the planning only (spec §13.7, rule 4).
    /// </summary>
    internal static async Task<string> PlanAsync(NpgsqlConnection connection, string query)
    {
        await using var tx = await connection.BeginTransactionAsync();
        await using (var off = new NpgsqlCommand("SET LOCAL enable_seqscan = off", connection, tx))
            await off.ExecuteNonQueryAsync();

        await using var explain = new NpgsqlCommand("EXPLAIN " + query, connection, tx);
        explain.Parameters.AddWithValue("word", "rareword");
        explain.Parameters.AddWithValue("time", new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero));
        explain.Parameters.AddWithValue("state", "TX");
        explain.Parameters.AddWithValue("category", "goods");
        explain.Parameters.AddWithValue("zip", "00042");
        explain.Parameters.AddWithValue("city", "city 7");
        explain.Parameters.AddWithValue("intent", "SELL");
        var lines = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                lines.Add(reader.GetString(0));
        }

        await tx.RollbackAsync();
        return string.Join('\n', lines);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static ReleaseMigrationRules.ReleaseMigration ReadMigration()
        => ReleaseMigrationRules.Read(
            ListingSearchWordList.MigrationId, string.Empty, ReleaseMigrationRules.MigrationsOfTheApp()[ListingSearchWordList.MigrationId]);

    private static DealowareDbContext Context(string database)
        => new(new DbContextOptionsBuilder<DealowareDbContext>().UseNpgsql(ListingSearchDatabase.PostgresConnectionString(database)).Options);

    /// <summary>The word list's expression and each search index's definition, as PostgreSQL holds them.</summary>
    internal sealed record Catalog(string WordList, IReadOnlyDictionary<string, string> Indexes)
    {
        public bool Equals(Catalog? other)
            => other is not null && WordList == other.WordList
               && Indexes.Count == other.Indexes.Count
               && Indexes.All(p => other.Indexes.TryGetValue(p.Key, out var d) && d == p.Value);

        public override int GetHashCode() => WordList.GetHashCode(StringComparison.Ordinal);
    }

    internal static async Task<Catalog> CatalogOfAsync(string database)
    {
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(database));
        await connection.OpenAsync();
        return await CatalogAsync(connection);
    }

    internal static async Task<Catalog> CatalogAsync(NpgsqlConnection connection)
    {
        var expression = await PostgresScalarAsync<string?>(connection,
            "SELECT pg_get_expr(d.adbin, d.adrelid) FROM pg_attrdef d "
            + "JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum "
            + "WHERE d.adrelid = '\"Artifacts\"'::regclass AND a.attname = 'SearchWords'");
        var indexes = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand(
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'Artifacts' AND indexname LIKE 'IX\\_Artifacts\\_Search\\_%'",
            connection);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            indexes[reader.GetString(0)] = reader.GetString(1);
        return new Catalog(expression ?? string.Empty, indexes);
    }

    private static async Task<T> PostgresScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        var value = await cmd.ExecuteScalarAsync();
        return value is DBNull or null ? default! : (T)value;
    }

    private static async Task<Dictionary<string, (string Type, bool Nullable, string? Default, string? Generated)>> PostgresColumnsAsync(NpgsqlConnection connection)
    {
        var columns = new Dictionary<string, (string, bool, string?, string?)>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand(
            "SELECT column_name, data_type, is_nullable, column_default, NULLIF(is_generated, 'NEVER') "
            + "FROM information_schema.columns WHERE table_name = 'Artifacts'", connection);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns[reader.GetString(0)] = (
                reader.GetString(1),
                reader.GetString(2) == "YES",
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4));
        }

        return columns;
    }

    private static async Task<Dictionary<string, (string Type, bool NotNull, string? Default)>> SqliteColumnsAsync(SqliteConnection connection)
    {
        var columns = new Dictionary<string, (string, bool, string?)>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(\"Artifacts\")";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns[reader.GetString(1)] = (reader.GetString(2), reader.GetInt64(3) == 1, reader.IsDBNull(4) ? null : reader.GetString(4));
        return columns;
    }

    private static async Task<Dictionary<string, string>> SqliteIndexesAsync(SqliteConnection connection)
    {
        var indexes = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Artifacts' AND sql IS NOT NULL";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            indexes[reader.GetString(0)] = reader.GetString(1);
        return indexes;
    }

    private static async Task<long> SqliteScalarAsync(SqliteConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
