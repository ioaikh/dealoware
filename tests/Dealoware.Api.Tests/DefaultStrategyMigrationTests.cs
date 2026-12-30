using System.Data.Common;
using Dealoware.Api;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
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
/// T63-25 (task document 2.18, 3.6, 3.7): migration 27, <c>T63DefaultStrategies</c>, is the 27th,
/// followed only by T64's first (migration 28), T49's (29), T24's (30), T61's (31), T64's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36), and sorts after T22's; it only adds, with no raw SQL and no data, the three tables
/// <c>PlatformDefaultStrategies</c>, <c>ParticipantDefaultChoices</c> and
/// <c>NegotiationSideGoals</c> with their keys, indexes and checks, the three columns of
/// <c>AttachedStrategies</c> and the new marker of <c>Negotiations</c> with its filtered index, and
/// passes the release check; the grants, the database check's lists and the SQLite time columns
/// hold the new tables, and the new marker is left out of the restore test's hash. On both
/// databases: the previous release's inserts into <c>AttachedStrategies</c> and
/// <c>Negotiations</c> (without the new columns) succeed and read back 0, 0 and false; the five
/// built-ins of the code fit the table, and the filtered unique index refuses a second row in use
/// of a type (a row not in use, or deleted, fits); the checks refuse a type, an end time and a
/// goal outside their lists; the choices row goes with its participant; a side's goal is one row
/// per negotiation and side; down to T22's migration and up again. SQLite always; the PostgreSQL
/// case when <c>DB_HOST</c> is set (the PostgreSQL CI job runs this class by name). The model
/// matching the migrations is <c>DatabasePendingModelChangesTests</c>; the release rules of every
/// migration, <c>ReleaseMigrationRulesTests</c>.
/// <para>
/// T63-19 (task document 2.5): the seed of the five built-ins. After the migrate step on an empty
/// database they are there with their fixed IDs, in use, built in, at version 0, with no audit
/// row; a run again inserts nothing; an operator's edit of a built-in stays; a built-in deleted
/// while another of its type is in use is not put back. SQLite through the whole migrate step;
/// PostgreSQL through the migrations and the step's seed, on its own database.
/// </para>
/// </summary>
public class DefaultStrategyMigrationTests
{
    private const string PostgresDatabase = "dealoware_t63_defaults_migration";

    private const string SeedPostgresDatabase = "dealoware_t63_defaults_seed";

    private static readonly string[] NewTables = [NegotiationSideGoal.TableName, ParticipantDefaultChoices.TableName, PlatformDefaultStrategy.TableName];

    private static readonly string[] AddedColumns =
    [
        "AttachedStrategies.DefaultKind", "AttachedStrategies.DefaultType", "AttachedStrategies.NotSet",
        "Negotiations.StrategyDefaultsGiven"
    ];

    [Fact]
    public void T63_25_TheMigration_Is27th_FollowedOnlyByT64sT49sT24sT61sT47sT23sT28sAndT30s_SortsAfterT22s_OnlyAdds_WithNoRawSqlAndNoData_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T64's first migration (28), T49's (29), T24's (30), T61's (31), T64's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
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
        Assert.EndsWith("_T63DefaultStrategies", T63DefaultStrategies.MigrationId, StringComparison.Ordinal);
        // Its ID was made when it was written, so it sorts after T22's.
        Assert.True(string.CompareOrdinal(T63DefaultStrategies.MigrationId, T22AssistantDoorway.MigrationId) > 0);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T63DefaultStrategies.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T63DefaultStrategies.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T63DefaultStrategies.MigrationId, source, migrations[T63DefaultStrategies.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(NewTables.Select(t => "." + t).Order(StringComparer.Ordinal), ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
        foreach (var table in NewTables)
            Assert.DoesNotContain("." + table, releasedTables);

        foreach (var operations in migration.OperationsByProvider)
        {
            // No raw SQL, no trigger, no data (the built-ins are the seed's, task document 2.5).
            Assert.DoesNotContain(operations, o => o is SqlOperation);
            Assert.All(operations, o => Assert.True(
                o is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
                $"{o.GetType().Name} is not an addition."));

            // The columns added to existing tables: nullable, or not null with a default, so the
            // previous release's inserts stay valid and read "not a default copy", nothing "not
            // set", "defaults not given".
            var columns = operations.OfType<AddColumnOperation>().ToDictionary(c => $"{c.Table}.{c.Name}", StringComparer.Ordinal);
            Assert.Equal(AddedColumns, columns.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.Equal((typeof(int), false, (object?)0), (columns["AttachedStrategies.DefaultKind"].ClrType, columns["AttachedStrategies.DefaultKind"].IsNullable, columns["AttachedStrategies.DefaultKind"].DefaultValue));
            Assert.Equal((typeof(int), false, (object?)0), (columns["AttachedStrategies.NotSet"].ClrType, columns["AttachedStrategies.NotSet"].IsNullable, columns["AttachedStrategies.NotSet"].DefaultValue));
            Assert.Equal((typeof(bool), false, (object?)false), (columns["Negotiations.StrategyDefaultsGiven"].ClrType, columns["Negotiations.StrategyDefaultsGiven"].IsNullable, columns["Negotiations.StrategyDefaultsGiven"].DefaultValue));
            var defaultType = columns["AttachedStrategies.DefaultType"];
            Assert.Equal((typeof(string), true, (object?)null, (int?)16), (defaultType.ClrType, defaultType.IsNullable, defaultType.DefaultValue, defaultType.MaxLength));
            Assert.All(columns.Values, c => Assert.Null(c.DefaultValueSql));

            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name, StringComparer.Ordinal);
            Assert.Equal(NewTables, tables.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.All(tables.Values, t => Assert.Empty(t.UniqueConstraints));

            var platform = tables[PlatformDefaultStrategy.TableName];
            Assert.Equal(["Id"], platform.PrimaryKey!.Columns);
            Assert.Empty(platform.ForeignKeys);
            // No price, no currency and no accept flag (task document 2.5).
            AssertColumnTypes(platform, new()
            {
                ["Id"] = typeof(Guid), ["NegotiationType"] = typeof(string), ["Name"] = typeof(string),
                ["StrategyBody"] = typeof(string), ["MaxRounds"] = typeof(int), ["AcceptedTermsJson"] = typeof(string),
                ["StricterAfterDeal"] = typeof(bool), ["EndsAfterMinutes"] = typeof(int), ["InUse"] = typeof(bool),
                ["IsBuiltIn"] = typeof(bool), ["Version"] = typeof(uint), ["CreatedAt"] = typeof(DateTimeOffset),
                ["UpdatedAt"] = typeof(DateTimeOffset), ["DeletedAt"] = typeof(DateTimeOffset),
            });
            Assert.Equal(
                ["AcceptedTermsJson", "DeletedAt", "MaxRounds", "Name", "StrategyBody"],
                platform.Columns.Where(c => c.IsNullable).Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal((16, 500, 10_000), (MaxLength(platform, "NegotiationType"), MaxLength(platform, "Name"), MaxLength(platform, "StrategyBody")));
            Assert.Equal(0u, platform.Columns.Single(c => c.Name == "Version").DefaultValue);
            Assert.Equal(
                [
                    (PlatformDefaultStrategy.EndsAfterMinutesCheck, PlatformDefaultStrategy.EndsAfterMinutesCheckSql),
                    (PlatformDefaultStrategy.NegotiationTypeCheck, PlatformDefaultStrategy.NegotiationTypeCheckSql),
                ],
                platform.CheckConstraints.Select(c => (c.Name, c.Sql)).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray());

            var choices = tables[ParticipantDefaultChoices.TableName];
            Assert.Equal(["ParticipantId"], choices.PrimaryKey!.Columns);
            var key = Assert.Single(choices.ForeignKeys);
            Assert.Equal(("Participants", ReferentialAction.Cascade), (key.PrincipalTable, key.OnDelete));
            Assert.Equal(["ParticipantId"], key.Columns);
            // The marked original has no foreign key: the original's delete clears it (task document 2.6).
            AssertColumnTypes(choices, new()
            {
                ["ParticipantId"] = typeof(Guid), ["DefaultStrategyId"] = typeof(Guid), ["Goal"] = typeof(string),
                ["CreatedAt"] = typeof(DateTimeOffset), ["UpdatedAt"] = typeof(DateTimeOffset),
            });
            Assert.Equal(["DefaultStrategyId", "Goal"], choices.Columns.Where(c => c.IsNullable).Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(32, MaxLength(choices, "Goal"));
            var goalCheck = Assert.Single(choices.CheckConstraints);
            Assert.Equal((ParticipantDefaultChoices.GoalCheck, ParticipantDefaultChoices.GoalCheckSql), (goalCheck.Name, goalCheck.Sql));

            var goals = tables[NegotiationSideGoal.TableName];
            Assert.Equal(["NegotiationId", "Side"], goals.PrimaryKey!.Columns);
            // No foreign key, as T22's doorway rows (task document 3.6).
            Assert.Empty(goals.ForeignKeys);
            AssertColumnTypes(goals, new()
            {
                ["NegotiationId"] = typeof(Guid), ["Side"] = typeof(string), ["Goal"] = typeof(string),
                ["Picked"] = typeof(bool), ["CreatedAt"] = typeof(DateTimeOffset),
            });
            Assert.All(goals.Columns, c => Assert.False(c.IsNullable, c.Name));
            Assert.Equal((1, 32), (MaxLength(goals, "Side"), MaxLength(goals, "Goal")));
            Assert.Empty(goals.CheckConstraints);

            var indexes = operations.OfType<CreateIndexOperation>().ToDictionary(i => i.Name, StringComparer.Ordinal);
            Assert.Equal(
                [NegotiationEntityConfiguration.DefaultsNotGivenIndex, PlatformDefaultStrategyEntityConfiguration.InUseIndex],
                indexes.Keys.Order(StringComparer.Ordinal).ToArray());
            var inUse = indexes[PlatformDefaultStrategyEntityConfiguration.InUseIndex];
            Assert.Equal(("IX_PlatformDefaultStrategies_InUse", PlatformDefaultStrategy.TableName, true, "\"InUse\" = TRUE AND \"DeletedAt\" IS NULL"), (inUse.Name, inUse.Table, inUse.IsUnique, inUse.Filter));
            Assert.Equal(["NegotiationType"], inUse.Columns);
            var notGiven = indexes[NegotiationEntityConfiguration.DefaultsNotGivenIndex];
            Assert.Equal(("IX_Negotiations_DefaultsNotGiven", "Negotiations", false, "\"StrategyDefaultsGiven\" = FALSE"), (notGiven.Name, notGiven.Table, notGiven.IsUnique, notGiven.Filter));
            Assert.Equal(["Status"], notGiven.Columns);
        }
    }

    private static int MaxLength(CreateTableOperation table, string column) => table.Columns.Single(c => c.Name == column).MaxLength!.Value;

    /// <summary>Every column's type, pinned here because nothing else compares a hand-written migration with the model.</summary>
    private static void AssertColumnTypes(CreateTableOperation table, Dictionary<string, Type> types)
    {
        Assert.Equal(types.Keys.Order(StringComparer.Ordinal), table.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(table.Columns, c => Assert.True(types[c.Name] == c.ClrType, $"{table.Name}.{c.Name} is {c.ClrType.Name}, not {types[c.Name].Name}."));
    }

    [Fact]
    public void T63_25_TheChecksText_FollowTheCodesLists()
    {
        Assert.Equal(
            PlatformDefaultStrategy.NegotiationTypeCheckSql,
            "\"NegotiationType\" IN (" + string.Join(", ", NegotiationTypes.All.Select(t => "'" + t + "'")) + ")");
        Assert.Equal(
            ParticipantDefaultChoices.GoalCheckSql,
            "\"Goal\" IS NULL OR \"Goal\" IN (" + string.Join(", ", NegotiationGoals.All.Select(g => "'" + g + "'")) + ")");
        Assert.Equal(
            PlatformDefaultStrategy.EndsAfterMinutesCheckSql,
            $"\"EndsAfterMinutes\" >= {StrategyRules.EndsAfterMinutesLowest} AND \"EndsAfterMinutes\" <= {StrategyRules.EndsAfterMinutesHighest}");
        Assert.All(NegotiationTypes.All, t => Assert.True(t.Length <= NegotiationTypes.CodeMax, t));
        Assert.All(NegotiationGoals.All, g => Assert.True(g.Length <= NegotiationGoals.CodeMax, g));

        // The built-ins of the code: one per type, in the types' order, with distinct fixed IDs.
        Assert.Equal(NegotiationTypes.All, PlatformDefaultBuiltIns.All.Select(b => b.NegotiationType).ToArray());
        Assert.Equal(5, PlatformDefaultBuiltIns.All.Select(b => b.Id).Distinct().Count());
        Assert.InRange(PlatformDefaultBuiltIns.EndsAfterMinutes, StrategyRules.EndsAfterMinutesLowest, StrategyRules.EndsAfterMinutesHighest);
    }

    [Fact]
    public void T63_25_TheGrantsTheDatabaseChecksListsAndTheSqliteTimeColumns_HoldTheNewTables()
    {
        // The platform defaults and the choices change; a side's goal is written once.
        foreach (var table in new[] { PlatformDefaultStrategy.TableName, ParticipantDefaultChoices.TableName })
        {
            Assert.Contains(table, DatabaseTableGrants.MayChange);
            Assert.DoesNotContain(table, DatabaseTableGrants.ReadAndAddOnly);
        }

        Assert.Contains(NegotiationSideGoal.TableName, DatabaseTableGrants.ReadAndAddOnly);
        Assert.DoesNotContain(NegotiationSideGoal.TableName, DatabaseTableGrants.MayChange);
        Assert.Equal(NegotiationSideGoal.TableName, DatabaseTableGrants.NegotiationSideGoalsTable);

        foreach (var table in NewTables)
        {
            Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns[table]);
            Assert.DoesNotContain(table, DatabaseCheck.HardDeleteTables);
            Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(table), table);
        }

        // A soft delete, as Artifacts; a choice sets UpdatedAt; a side's goal never changes.
        Assert.Equal(["UpdatedAt", "DeletedAt"], DatabaseCheck.ChangedColumns[PlatformDefaultStrategy.TableName]);
        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns[ParticipantDefaultChoices.TableName]);
        Assert.False(DatabaseCheck.ChangedColumns.ContainsKey(NegotiationSideGoal.TableName));

        // The fill sets the new marker without moving UpdatedAt (task document 3.7): left out of the hash.
        Assert.Contains("StrategyDefaultsGiven", DatabaseCheck.UnhashedColumns["Negotiations"]);
        // T63f: the migrate step's full pass clears a NotSet bit beside a value (2.8, 2.13) and sets
        // the copy's UpdatedAt, so a copy cleared after the cutoff is left out of the live side's
        // known records, and NotSet stays in the hash (the owner's answer of 25 December 2026,
        // 17:48 ET): no column of a copy is left out.
        Assert.False(DatabaseCheck.UnhashedColumns.ContainsKey(AttachedStrategy.TableName));
        Assert.Contains("UpdatedAt", DatabaseCheck.ChangedColumns[AttachedStrategy.TableName]);

        (string, string)[] times =
        [
            (NegotiationSideGoal.TableName, "CreatedAt"),
            (ParticipantDefaultChoices.TableName, "CreatedAt"),
            (ParticipantDefaultChoices.TableName, "UpdatedAt"),
            (PlatformDefaultStrategy.TableName, "CreatedAt"),
            (PlatformDefaultStrategy.TableName, "DeletedAt"),
            (PlatformDefaultStrategy.TableName, "UpdatedAt"),
        ];
        Assert.Equal(times, SqliteDateTimeOffsetRewrite.Columns.Where(c => NewTables.Contains(c.Table)).ToArray());
    }

    [Fact]
    public async Task T63_25_Sqlite_ThePreviousReleasesInserts_TheOneInUseIndex_TheChecks_TheCascade_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T63Defaults_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await using (var check = new DealowareDbContext(options))
        {
            var inUse = await check.Database
                .SqlQueryRaw<string>("SELECT sql AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", PlatformDefaultStrategyEntityConfiguration.InUseIndex)
                .SingleAsync();
            Assert.StartsWith("CREATE UNIQUE INDEX", inUse, StringComparison.Ordinal);
            Assert.Contains("WHERE \"InUse\" = TRUE AND \"DeletedAt\" IS NULL", inUse, StringComparison.Ordinal);
            var notGiven = await check.Database
                .SqlQueryRaw<string>("SELECT sql AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", NegotiationEntityConfiguration.DefaultsNotGivenIndex)
                .SingleAsync();
            Assert.Contains("WHERE \"StrategyDefaultsGiven\" = FALSE", notGiven, StringComparison.Ordinal);
        }

        await AssertSchemaAsync(options, ColumnsSql.Sqlite);
    }

    [PostgresOnlyFact]
    public async Task T63_25_Postgres_ThePreviousReleasesInserts_TheOneInUseIndex_TheChecks_TheCascade_AndDownAndUp()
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
            var inUse = await check.Database
                .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'PlatformDefaultStrategies' AND indexname = {0}", PlatformDefaultStrategyEntityConfiguration.InUseIndex)
                .SingleAsync();
            Assert.StartsWith("CREATE UNIQUE INDEX", inUse, StringComparison.Ordinal);
            Assert.Contains("(\"NegotiationType\")", inUse, StringComparison.Ordinal);
            Assert.Contains("(\"InUse\" = true)", inUse, StringComparison.Ordinal);
            Assert.Contains("(\"DeletedAt\" IS NULL)", inUse, StringComparison.Ordinal);
            var notGiven = await check.Database
                .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'Negotiations' AND indexname = {0}", NegotiationEntityConfiguration.DefaultsNotGivenIndex)
                .SingleAsync();
            Assert.Contains("(\"Status\")", notGiven, StringComparison.Ordinal);
            Assert.Contains("WHERE (\"StrategyDefaultsGiven\" = false)", notGiven, StringComparison.Ordinal);
        }

        await AssertSchemaAsync(options, ColumnsSql.Postgres);
        NpgsqlConnection.ClearAllPools();
    }

    // ---- T63-19: the seed of the built-ins ---------------------------------------------------------

    [Fact]
    public async Task T63_19_Sqlite_TheMigrateStep_SeedsTheFiveBuiltIns_KeepsAnEdit_AndDoesNotPutBackADeletedOne()
    {
        await using var connection = new SqliteConnection($"Data Source=T63Seed_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await AssertSeedAsync(options, async (db, output) =>
        {
            // The whole migrate step, as the release runs it (the PostgreSQL-only checks are skipped).
            var code = await DatabaseMigrateCommand.RunAsync(db, output, _ => null, DatabaseConnectionGate.Production);
            Assert.Contains("Database migrations applied.", output.ToString(), StringComparison.Ordinal);
            return code;
        });
    }

    [PostgresOnlyFact]
    public async Task T63_19_Postgres_TheMigrationsAndTheSeed_SeedTheFiveBuiltIns_KeepAnEdit_AndDoNotPutBackADeletedOne()
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs));
        await using (var conn = new NpgsqlConnection(baseCs))
        {
            await conn.OpenAsync();
            await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {SeedPostgresDatabase} WITH (FORCE)", conn))
                await drop.ExecuteNonQueryAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {SeedPostgresDatabase}", conn))
                await create.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(baseCs) { Database = SeedPostgresDatabase }.ConnectionString)
            .Options;

        await AssertSeedAsync(options, async (db, output) =>
        {
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
            return await DatabaseMigrateCommand.SeedPlatformDefaultsAsync(db, output);
        });
        NpgsqlConnection.ClearAllPools();
    }

    /// <summary>
    /// Runs <paramref name="migrate"/> on the empty database, checks the five built-ins, then edits
    /// the sale's built-in and replaces the rental's (another rental row in use, the built-in
    /// deleted), runs it again and checks that nothing came back or changed.
    /// </summary>
    private static async Task AssertSeedAsync(
        DbContextOptions<DealowareDbContext> options,
        Func<DealowareDbContext, StringWriter, Task<int>> migrate)
    {
        using (var output = new StringWriter())
        {
            await using var db = new DealowareDbContext(options);
            Assert.Equal(0, await migrate(db, output));
            Assert.Contains("Platform default strategies seeded: Inserted=5", output.ToString(), StringComparison.Ordinal);
        }

        await using (var check = new DealowareDbContext(options))
        {
            var rows = await check.PlatformDefaultStrategies.AsNoTracking().ToListAsync();
            Assert.Equal(
                PlatformDefaultBuiltIns.All.Select(b => b.Id).Order(),
                rows.Select(r => r.Id).Order());
            foreach (var builtIn in PlatformDefaultBuiltIns.All)
            {
                var row = rows.Single(r => r.Id == builtIn.Id);
                Assert.Equal(builtIn.NegotiationType, row.NegotiationType);
                Assert.Equal(builtIn.Name, row.Name);
                Assert.Equal(builtIn.StrategyBody, row.StrategyBody);
                Assert.True(row.InUse);
                Assert.True(row.IsBuiltIn);
                Assert.Equal(0u, row.Version);
                Assert.Equal(PlatformDefaultBuiltIns.MaxRounds, row.MaxRounds);
                Assert.Equal(PlatformDefaultBuiltIns.EndsAfterMinutes, row.EndsAfterMinutes);
                Assert.Null(row.AcceptedTermsJson);
                Assert.False(row.StricterAfterDeal);
                Assert.Null(row.DeletedAt);
            }

            Assert.Equal(NegotiationTypes.All.Order(StringComparer.Ordinal), rows.Select(r => r.NegotiationType).Order(StringComparer.Ordinal));
            // No operator acted: the seed writes no audit row.
            Assert.Equal(0, await check.AdminAuditLog.CountAsync());
        }

        // The operator edits the sale's built-in, and replaces the rental's: another rental row
        // in use, the built-in no longer in use and deleted.
        var rentalOwn = Guid.NewGuid();
        await using (var operatorDb = new DealowareDbContext(options))
        {
            Assert.Equal(1, await operatorDb.PlatformDefaultStrategies
                .Where(p => p.Id == PlatformDefaultBuiltIns.SaleId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Name, "The operator's sale")
                    .SetProperty(p => p.Version, 1u)));
            Assert.Equal(1, await InsertPlatformDefaultAsync(
                operatorDb, rentalOwn, NegotiationTypes.Rental, "The operator's rental", "Guidance of the operator.", 1_440, inUse: false, builtIn: false));
            Assert.Equal(1, await operatorDb.PlatformDefaultStrategies
                .Where(p => p.Id == PlatformDefaultBuiltIns.RentalId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.InUse, false)));
            Assert.Equal(1, await operatorDb.PlatformDefaultStrategies
                .Where(p => p.Id == rentalOwn)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.InUse, true)));
            Assert.Equal(1, await operatorDb.PlatformDefaultStrategies
                .Where(p => p.Id == PlatformDefaultBuiltIns.RentalId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.Parse(At, System.Globalization.CultureInfo.InvariantCulture))));
        }

        // A run again inserts nothing and rewrites nothing.
        using (var output = new StringWriter())
        {
            await using var db = new DealowareDbContext(options);
            Assert.Equal(0, await migrate(db, output));
            Assert.Contains("Platform default strategies seeded: Inserted=0", output.ToString(), StringComparison.Ordinal);
        }

        await using (var after = new DealowareDbContext(options))
        {
            var rows = await after.PlatformDefaultStrategies.AsNoTracking().ToListAsync();
            Assert.Equal(6, rows.Count);
            var sale = rows.Single(r => r.Id == PlatformDefaultBuiltIns.SaleId);
            Assert.Equal("The operator's sale", sale.Name);
            Assert.Equal(1u, sale.Version);
            Assert.True(sale.InUse);
            var rental = rows.Single(r => r.Id == PlatformDefaultBuiltIns.RentalId);
            Assert.NotNull(rental.DeletedAt);
            Assert.False(rental.InUse);
            Assert.Equal(rentalOwn, rows.Single(r => r.NegotiationType == NegotiationTypes.Rental && r.InUse && r.DeletedAt == null).Id);
            Assert.Equal(0, await after.AdminAuditLog.CountAsync());
        }
    }

    private static class ColumnsSql
    {
        public const string Sqlite = "SELECT name AS \"Value\" FROM pragma_table_info({0})";

        public const string Postgres = "SELECT column_name::text AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0}";
    }

    private const string At = "2027-01-05T14:00:00.0000000Z";

    private static async Task AssertSchemaAsync(DbContextOptions<DealowareDbContext> options, string columnsSql)
    {
        var owner = "participant:t63-" + Guid.NewGuid().ToString("N");
        var negotiation = Guid.NewGuid();
        var copy = Guid.NewGuid();
        var participant = Guid.NewGuid();

#pragma warning disable EF1002
        // The previous release names none of the new columns: its rows are valid and read 0, 0 and false.
        await using (var db = new DealowareDbContext(options))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", \"PartyBIntent\", \"Status\", \"CreatedAt\", \"StrategyCopiedAtStart\") "
                + "VALUES ({0}, {1}, 'participant:buyer', {2}, 'buy', 'sell', 0, '" + At + "', TRUE)",
                negotiation, Guid.NewGuid(), owner);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"AttachedStrategies\" (\"Id\", \"OwnerParticipantId\", \"TargetKind\", \"TargetId\", \"SourceStrategyId\", \"SourceVersion\", \"AttachedAt\", \"SourceCopyId\") "
                + "VALUES ({0}, {1}, {2}, {3}, {4}, 0, '" + At + "', NULL)",
                copy, owner, (int)StrategyTargetKind.Negotiation, negotiation, Guid.NewGuid());
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Participants\" (\"Id\", \"Sub\", \"CreatedAt\", \"IsActive\") VALUES ({0}, {1}, '" + At + "', TRUE)",
                participant, owner);
        }

        await using (var db = new DealowareDbContext(options))
        {
            var read = await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation);
            Assert.False(read.StrategyDefaultsGiven);
            Assert.True(read.StrategyCopiedAtStart);
            var row = await db.AttachedStrategies.AsNoTracking().SingleAsync(a => a.Id == copy);
            Assert.Equal((StrategyDefaultKind.None, 0, (string?)null), (row.DefaultKind, row.NotSet, row.DefaultType));
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
                "SELECT CAST(\"DefaultKind\" + \"NotSet\" AS integer) AS \"Value\" FROM \"AttachedStrategies\" WHERE \"Id\" = {0}", copy).SingleAsync());
            // The fill's index finds it: the marker false, Open.
            Assert.Equal(1, await db.Negotiations.CountAsync(n => !n.StrategyDefaultsGiven && n.Status == NegotiationStatus.Open));
        }

        // The platform defaults: the five built-ins of the code fit, each in use for its type; the
        // filtered unique index refuses a second row in use of a type, but not a row not in use
        // or a deleted one.
        await using (var db = new DealowareDbContext(options))
        {
            foreach (var builtIn in PlatformDefaultBuiltIns.All)
                Assert.Equal(1, await InsertPlatformDefaultAsync(db, builtIn.Id, builtIn.NegotiationType, builtIn.Name, builtIn.StrategyBody, PlatformDefaultBuiltIns.EndsAfterMinutes, inUse: true, builtIn: true));

            var rows = await db.PlatformDefaultStrategies.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            Assert.Equal(PlatformDefaultBuiltIns.All.Select(b => b.Id), rows.Select(r => r.Id));
            Assert.All(rows, r =>
            {
                var builtIn = PlatformDefaultBuiltIns.All.Single(b => b.NegotiationType == r.NegotiationType);
                Assert.Equal((builtIn.Id, builtIn.Name, builtIn.StrategyBody), (r.Id, r.Name, r.StrategyBody));
                Assert.Equal((true, true, 0u, PlatformDefaultBuiltIns.EndsAfterMinutes, (int?)PlatformDefaultBuiltIns.MaxRounds, false, (string?)null, (DateTimeOffset?)null),
                    (r.InUse, r.IsBuiltIn, r.Version, r.EndsAfterMinutes, r.MaxRounds, r.StricterAfterDeal, r.AcceptedTermsJson, r.DeletedAt));
            });

            foreach (var type in NegotiationTypes.All)
                await Assert.ThrowsAnyAsync<DbException>(() => InsertPlatformDefaultAsync(db, Guid.NewGuid(), type, "A second one", "Guidance", 60, inUse: true, builtIn: false));

            var draft = Guid.NewGuid();
            Assert.Equal(1, await InsertPlatformDefaultAsync(db, draft, NegotiationTypes.Sale, "A draft", "Guidance", 60, inUse: false, builtIn: false));
            Assert.Equal(1, await InsertPlatformDefaultAsync(db, Guid.NewGuid(), NegotiationTypes.Sale, "Another draft", "Guidance", 60, inUse: false, builtIn: false));
            Assert.Equal(1, await InsertPlatformDefaultAsync(db, Guid.NewGuid(), NegotiationTypes.Sale, "Deleted, once in use", "Guidance", 60, inUse: true, builtIn: false, deleted: true));

            // The in-use choice: clearing the built-in first lets the draft take its place, not before.
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE \"PlatformDefaultStrategies\" SET \"InUse\" = {0} WHERE \"Id\" = {1}", true, draft));
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"PlatformDefaultStrategies\" SET \"InUse\" = {0} WHERE \"Id\" = {1}", false, PlatformDefaultBuiltIns.SaleId));
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"PlatformDefaultStrategies\" SET \"InUse\" = {0} WHERE \"Id\" = {1}", true, draft));
            Assert.Equal(draft, (await db.PlatformDefaultStrategies.AsNoTracking().SingleAsync(p => p.NegotiationType == NegotiationTypes.Sale && p.InUse && p.DeletedAt == null)).Id);

            // The checks: the type one of the five, the end time 1 to 525,600 minutes.
            foreach (var type in new[] { "Sale", "unknown", "", " sale", "other " })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertPlatformDefaultAsync(db, Guid.NewGuid(), type, "x", "x", 60, inUse: false, builtIn: false));
            foreach (var minutes in new[] { 0, -1, 525_601 })
                await Assert.ThrowsAnyAsync<DbException>(() => InsertPlatformDefaultAsync(db, Guid.NewGuid(), NegotiationTypes.Rental, "x", "x", minutes, inUse: false, builtIn: false));
            foreach (var minutes in new[] { 1, 525_600 })
                Assert.Equal(1, await InsertPlatformDefaultAsync(db, Guid.NewGuid(), NegotiationTypes.Rental, "x", "x", minutes, inUse: false, builtIn: false));
        }

        // A person's default choices: one row per participant, the goal checked, gone with the participant.
        await using (var db = new DealowareDbContext(options))
        {
            var strategy = Guid.NewGuid();
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"ParticipantDefaultChoices\" (\"ParticipantId\", \"DefaultStrategyId\", \"CreatedAt\", \"UpdatedAt\") VALUES ({0}, {1}, '" + At + "', '" + At + "')",
                participant, strategy));
            var stored = await db.ParticipantDefaultChoices.AsNoTracking().SingleAsync(c => c.ParticipantId == participant);
            Assert.Equal(((Guid?)strategy, (string?)null), (stored.DefaultStrategyId, stored.Goal));

            foreach (var goal in NegotiationGoals.All)
                Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                    "UPDATE \"ParticipantDefaultChoices\" SET \"Goal\" = {0} WHERE \"ParticipantId\" = {1}", goal, participant));
            foreach (var goal in new[] { "fast", "Max-Value", "", "fair value" })
                await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                    "UPDATE \"ParticipantDefaultChoices\" SET \"Goal\" = {0} WHERE \"ParticipantId\" = {1}", goal, participant));
            Assert.Equal(NegotiationGoals.MaxBenefits, (await db.ParticipantDefaultChoices.AsNoTracking().SingleAsync(c => c.ParticipantId == participant)).Goal);
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"ParticipantDefaultChoices\" SET \"Goal\" = NULL WHERE \"ParticipantId\" = {0}", participant));

            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"ParticipantDefaultChoices\" (\"ParticipantId\", \"CreatedAt\", \"UpdatedAt\") VALUES ({0}, '" + At + "', '" + At + "')",
                participant));
        }

        await using (var db = new DealowareDbContext(options))
        {
            // No row for a participant that does not exist; the cascade needs SQLite's foreign
            // keys on, as the engine's own connections have them.
            await db.Database.OpenConnectionAsync();
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
            await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"ParticipantDefaultChoices\" (\"ParticipantId\", \"CreatedAt\", \"UpdatedAt\") VALUES ({0}, '" + At + "', '" + At + "')",
                Guid.NewGuid()));
            await db.Database.ExecuteSqlRawAsync("DELETE FROM \"Participants\" WHERE \"Id\" = {0}", participant);
            Assert.Equal(0, await db.ParticipantDefaultChoices.CountAsync());
        }

        // A side's goal: one row per negotiation and side.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(1, await InsertSideGoalAsync(db, negotiation, NegotiationSideGoal.SideA, NegotiationGoals.MaxValue, picked: true));
            Assert.Equal(1, await InsertSideGoalAsync(db, negotiation, NegotiationSideGoal.SideB, NegotiationGoals.FairValue, picked: false));
            await Assert.ThrowsAnyAsync<DbException>(() => InsertSideGoalAsync(db, negotiation, NegotiationSideGoal.SideA, NegotiationGoals.Express, picked: true));
            var goals = await db.NegotiationSideGoals.AsNoTracking().Where(g => g.NegotiationId == negotiation).OrderBy(g => g.Side).ToListAsync();
            Assert.Equal(
                [(NegotiationSideGoal.SideA, NegotiationGoals.MaxValue, true), (NegotiationSideGoal.SideB, NegotiationGoals.FairValue, false)],
                goals.Select(g => (g.Side, g.Goal, g.Picked)).ToArray());
        }
#pragma warning restore EF1002

        // Down to T22's migration: the three tables, the index and the four columns go; the rows stay.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(T22AssistantDoorway.MigrationId);
            Assert.DoesNotContain("StrategyDefaultsGiven", await db.Database.SqlQueryRaw<string>(columnsSql, "Negotiations").ToListAsync());
            var copyColumns = await db.Database.SqlQueryRaw<string>(columnsSql, "AttachedStrategies").ToListAsync();
            Assert.Empty(copyColumns.Intersect(["DefaultKind", "DefaultType", "NotSet"]));
            Assert.Contains("SourceCopyId", copyColumns);
            foreach (var table in NewTables)
                Assert.Empty(await db.Database.SqlQueryRaw<string>(columnsSql, table).ToListAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"Negotiations\"").SingleAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT CAST(count(*) AS integer) AS \"Value\" FROM \"AttachedStrategies\"").SingleAsync());

            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Up again: the rows read the defaults, as the previous release's rows do; the new tables are empty.
        await using (var db = new DealowareDbContext(options))
        {
            Assert.False((await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation)).StrategyDefaultsGiven);
            var row = await db.AttachedStrategies.AsNoTracking().SingleAsync(a => a.Id == copy);
            Assert.Equal((StrategyDefaultKind.None, 0, (string?)null), (row.DefaultKind, row.NotSet, row.DefaultType));
            Assert.Equal(0, await db.PlatformDefaultStrategies.CountAsync());
            Assert.Equal(0, await db.ParticipantDefaultChoices.CountAsync());
            Assert.Equal(0, await db.NegotiationSideGoals.CountAsync());
        }
    }

#pragma warning disable EF1002, EF1003 // test constants and IDs the test made, as literals so each database coerces them
    private static Task<int> InsertPlatformDefaultAsync(
        DealowareDbContext db, Guid id, string type, string name, string body, int minutes, bool inUse, bool builtIn, bool deleted = false)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"PlatformDefaultStrategies\" (\"Id\", \"NegotiationType\", \"Name\", \"StrategyBody\", \"MaxRounds\", \"StricterAfterDeal\", \"EndsAfterMinutes\", \"InUse\", \"IsBuiltIn\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\") "
            + "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, '" + At + "', '" + At + "', " + (deleted ? "'" + At + "'" : "NULL") + ")",
            id, type, name, body, PlatformDefaultBuiltIns.MaxRounds, PlatformDefaultBuiltIns.StricterAfterDeal, minutes, inUse, builtIn);

    private static Task<int> InsertSideGoalAsync(DealowareDbContext db, Guid negotiation, string side, string goal, bool picked)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"NegotiationSideGoals\" (\"NegotiationId\", \"Side\", \"Goal\", \"Picked\", \"CreatedAt\") VALUES ({0}, {1}, {2}, {3}, '" + At + "')",
            negotiation, side, goal, picked);
#pragma warning restore EF1002, EF1003
}
