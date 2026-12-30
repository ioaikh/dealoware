using System.Data.Common;
using System.Net;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §15 and §16.2 (T13-35, T13-36): the migration that adds the reservations table,
/// <c>Negotiations.PausedAt</c> and the pause-limit setting row, on both databases; and rows of
/// the previous release, which read and act as before. The PostgreSQL tests run in CI's
/// PostgreSQL job, which runs every NegotiationDeal class.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealMigrationTests
{
    /// <summary>The migration's ID (spec §15.1): the next free number after T12's.</summary>
    private const string MigrationId = "20261203000100_NegotiationDealAndReservations";

    /// <summary>The migration before it: T12's.</summary>
    private const string MigrationBefore = NegotiationOwnerIntentLength.MigrationId;

    private const string PostgresDatabase = "dealoware_t13_deal_migration";
    private const string Table = "ListingReservations";

    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealMigrationTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T13-35 ----

    // The release check passes over the migration, read with its source, without being
    // loosened (spec §15.2, rule 1): the table is new, the column nullable, the raw SQL holds
    // none of the refused words.
    [Fact]
    public void T13_35_TheMigration_FollowsT12s_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        Assert.Contains(MigrationId, migrations.Keys);
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T15's, T16's, T17's, T18's, T20's, T21's, T62's, T22's, T63's, T64's first, T49's, T24's, T61's, T64's drop, T47's, T23's, T28's and T30's come after it.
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
        Assert.Equal(T21StrategyGuardrails.MigrationId, ordered[^13]);
        Assert.Equal(T20PlatformCaller.MigrationId, ordered[^14]);
        Assert.Equal(T18SpeedLimits.MigrationId, ordered[^15]);
        Assert.Equal(T17Events.MigrationId, ordered[^16]);
        Assert.Equal(T16OfferHistory.MigrationId, ordered[^17]);
        Assert.Equal(T15OfferOpenSlots.MigrationId, ordered[^18]);
        Assert.Equal(MigrationId, ordered[^19]);
        Assert.Equal(MigrationBefore, ordered[^20]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, MigrationId + ".cs"));
        if (root is not null)
        {
            Assert.Contains("negotiation-pause-limit-days", source, StringComparison.Ordinal);
            Assert.Contains(EngineSetting.PauseLimitId.ToString("D").ToUpperInvariant(), source, StringComparison.Ordinal);
        }

        var released = migrations.Keys.Where(id => string.CompareOrdinal(id, MigrationId) < 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        Assert.DoesNotContain(releasedTables, t => t.EndsWith("." + Table, StringComparison.Ordinal));
        var migration = ReleaseMigrationRules.Read(MigrationId, source, migrations[MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        // Table keys are "schema.name"; the migrations name no schema.
        Assert.Equal(["." + Table], ReleaseMigrationRules.TablesCreatedBy([migration]).ToArray());
    }

    // The lists that follow the schema (spec §15.3), and the frozen baseline untouched.
    [Fact]
    public void T13_35_TheListsThatFollowTheSchema_NameTheTableAndItsColumns()
    {
        Assert.Equal("ReservedAt", DatabaseCheck.CreatedColumns[Table]);
        Assert.Equal(["ReleasedAt"], DatabaseCheck.ChangedColumns[Table]);
        Assert.Contains(Table, DatabaseTableGrants.MayChange);
        Assert.Contains((Table, "ReservedAt"), SqliteDateTimeOffsetRewrite.Columns);
        Assert.Contains((Table, "ReleasedAt"), SqliteDateTimeOffsetRewrite.Columns);
        Assert.Contains(("Negotiations", "PausedAt"), SqliteDateTimeOffsetRewrite.Columns);
        Assert.DoesNotContain(BaselineSchema.Columns, c => c.Table == Table);
        Assert.DoesNotContain(BaselineSchema.Columns, c => c.Table == "Negotiations" && c.Name == "PausedAt");
    }

    [Fact]
    public void T13_35_TheModel_HasTheTableTheIndexAndTheColumn_AndSqliteHasNoPendingChange()
    {
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options;
        using var db = new DealowareDbContext(options);
        Assert.False(db.Database.HasPendingModelChanges());

        var reservation = db.Model.FindEntityType(typeof(ListingReservation))!;
        Assert.Equal(Table, reservation.GetTableName());
        var holding = Assert.Single(reservation.GetIndexes(), i => i.GetDatabaseName() == ListingReservation.HoldingIndexName);
        Assert.True(holding.IsUnique);
        Assert.Equal("\"ReleasedAt\" IS NULL", holding.GetFilter());
        Assert.Equal([nameof(ListingReservation.ArtifactId)], holding.Properties.Select(p => p.Name).ToArray());
        Assert.All(reservation.GetForeignKeys(), fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        Assert.Equal(3, reservation.GetForeignKeys().Count());
        Assert.True(reservation.FindProperty(nameof(ListingReservation.ReleasedAt))!.IsNullable);
        Assert.True(db.Model.FindEntityType(typeof(Negotiation))!.FindProperty(nameof(Negotiation.PausedAt))!.IsNullable);
    }

    // On SQLite: up from T12's schema with rows of the previous release in it, the table, its
    // index, its keys, the column and the setting row; down takes them away and leaves the rows;
    // up again.
    [Fact]
    public async Task T13_35_OnSqlite_UpDownAndUp_TheTableTheIndexTheKeysTheColumnAndTheSettingRow()
    {
        await using var connection = new SqliteConnection($"Data Source=DealMig_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(MigrationBefore);
        Assert.DoesNotContain(Table, await SqliteNamesAsync(connection, "table"));
        Assert.DoesNotContain("PausedAt", await SqliteColumnsAsync(connection, "Negotiations"));

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(
                EngineSetting.PauseLimitDefaultDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
                (await db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == EngineSetting.PauseLimitKey)).Value);
            Assert.Equal(EngineSetting.PauseLimitId, (await db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == EngineSetting.PauseLimitKey)).Id);
        }

        Assert.Equal(
            ["ArtifactId", "Id", "NegotiationId", "OfferId", "Reason", "ReleasedAt", "ReservedAt"],
            (await SqliteColumnsAsync(connection, Table)).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains("PausedAt", await SqliteColumnsAsync(connection, "Negotiations"));
        var index = await SqliteScalarAsync(connection, $"SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '{ListingReservation.HoldingIndexName}'");
        Assert.Contains("CREATE UNIQUE INDEX", index, StringComparison.Ordinal);
        Assert.Contains("WHERE \"ReleasedAt\" IS NULL", index, StringComparison.Ordinal);
        Assert.Equal(
            ["Artifacts", "Negotiations", "Offers"],
            (await SqliteForeignTablesAsync(connection, Table)).Order(StringComparer.Ordinal).ToArray());

        await using (var db = new DealowareDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(MigrationBefore);
        Assert.DoesNotContain(Table, await SqliteNamesAsync(connection, "table"));
        Assert.DoesNotContain("PausedAt", await SqliteColumnsAsync(connection, "Negotiations"));
        Assert.Equal("0", await SqliteScalarAsync(connection, "SELECT COUNT(*) FROM \"EngineSettings\" WHERE \"Key\" = 'negotiation-pause-limit-days'"));
        Assert.Equal("1", await SqliteScalarAsync(connection, "SELECT COUNT(*) FROM \"EngineSettings\" WHERE \"Key\" = 'listing-limit'"));

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        Assert.Contains(Table, await SqliteNamesAsync(connection, "table"));
    }

    [PostgresOnlyFact]
    public async Task T13_35_OnPostgres_UpDownAndUp_TheTableTheFilteredUniqueIndexTheKeysTheColumnAndTheSettingRow()
    {
        await using (var server = OpenPostgres("postgres"))
        {
            await server.OpenAsync();
            foreach (var sql in new[] { $"DROP DATABASE IF EXISTS {PostgresDatabase} WITH (FORCE)", $"CREATE DATABASE {PostgresDatabase}" })
            {
                await using var cmd = new NpgsqlCommand(sql, server);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        await using var connection = OpenPostgres(PostgresDatabase);
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseNpgsql(connection).Options;

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        await AssertPostgresSchemaAsync(connection);

        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(0, await db.ListingReservations.CountAsync());
            await db.GetService<IMigrator>().MigrateAsync(MigrationBefore);
        }

        Assert.Equal("0", await PgScalarAsync(connection, $"SELECT count(*) FROM information_schema.tables WHERE table_name = '{Table}'"));
        Assert.Equal("0", await PgScalarAsync(connection, "SELECT count(*) FROM information_schema.columns WHERE table_name = 'Negotiations' AND column_name = 'PausedAt'"));
        Assert.Equal("0", await PgScalarAsync(connection, "SELECT count(*) FROM \"EngineSettings\" WHERE \"Key\" = 'negotiation-pause-limit-days'"));

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        await AssertPostgresSchemaAsync(connection);
    }

    // ---- T13-36: rows of the previous release ----

    // An old negotiation, inserted with the previous release's columns (no PausedAt, no
    // reservation), with the owner as party B as T12 starts them: it reads as before and its
    // accept now makes the deal, reserving the single item.
    [Fact]
    public async Task T13_36_AnOldOpenNegotiation_ReadsAsBefore_AndItsAcceptMakesTheDeal()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var id = Guid.NewGuid();
        var offer = Guid.NewGuid();
        await InsertNegotiationAsThePreviousReleaseAsync(id, listing, buyer.Sub, owner.Sub);
        await InsertOfferAsThePreviousReleaseAsync(offer, id, owner.Sub, buyer.Sub, OfferStatus.Open);

        Assert.Equal("Open", await StatusReadAsync(buyer.Client, id));
        Assert.Null((await NegotiationAsync(_factory, id)).PausedAt);

        await OkAsync(AcceptAsync(buyer.Client, offer));

        Assert.Equal("Agreed", await StatusReadAsync(owner.Client, id));
        Assert.Single(await ReservationsAsync(_factory, listing));
    }

    // An old Open negotiation holding an Accepted offer (the previous release's accept left
    // its negotiation Open): shown as it is, never moved to Agreed by a read, and can be closed.
    [Fact]
    public async Task T13_36_AnOldOpenNegotiationHoldingAnAcceptedOffer_IsShownAsItIs_AndCanBeClosed()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var id = Guid.NewGuid();
        var accepted = Guid.NewGuid();
        await InsertNegotiationAsThePreviousReleaseAsync(id, listing, buyer.Sub, owner.Sub);
        await InsertOfferAsThePreviousReleaseAsync(accepted, id, owner.Sub, buyer.Sub, OfferStatus.Accepted);
        var before = await SnapshotAsync(_factory, listing);

        Assert.Equal("Open", await StatusReadAsync(buyer.Client, id));
        Assert.Equal("Open", await StatusReadAsync(owner.Client, id));
        using (var offerRead = await buyer.Client.GetAsync($"/offers/{accepted}"))
        {
            Assert.Equal(HttpStatusCode.OK, offerRead.StatusCode);
            Assert.Equal("Accepted", (await JsonAsync(offerRead)).GetProperty("status").GetString());
        }

        Assert.Equal(before, await SnapshotAsync(_factory, listing));

        await OkAsync(CloseAsync(buyer.Client, id));

        var closed = await NegotiationAsync(_factory, id);
        Assert.Equal(NegotiationStatus.Closed, closed.Status);
        Assert.Null(closed.PausedAt);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, accepted)).Status);
        Assert.Empty(await ReservationsAsync(_factory, listing));
    }

    // ---- Support ----

    private static async Task AssertPostgresSchemaAsync(NpgsqlConnection connection)
    {
        Assert.Equal(
            "ArtifactId,Id,NegotiationId,OfferId,Reason,ReleasedAt,ReservedAt",
            await PgScalarAsync(connection,
                $"SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_name = '{Table}'"));
        Assert.Equal("YES", await PgScalarAsync(connection,
            $"SELECT is_nullable FROM information_schema.columns WHERE table_name = '{Table}' AND column_name = 'ReleasedAt'"));
        Assert.Equal("timestamp with time zone|YES", await PgScalarAsync(connection,
            "SELECT data_type || '|' || is_nullable FROM information_schema.columns WHERE table_name = 'Negotiations' AND column_name = 'PausedAt'"));

        var index = await PgScalarAsync(connection,
            $"SELECT indexdef FROM pg_indexes WHERE tablename = '{Table}' AND indexname = '{ListingReservation.HoldingIndexName}'");
        Assert.Contains("CREATE UNIQUE INDEX", index, StringComparison.Ordinal);
        Assert.Contains("(\"ArtifactId\")", index, StringComparison.Ordinal);
        Assert.Contains("WHERE (\"ReleasedAt\" IS NULL)", index, StringComparison.Ordinal);

        // Three foreign keys, each delete restricted ('r').
        Assert.Equal(
            "Artifacts:r,Negotiations:r,Offers:r",
            await PgScalarAsync(connection,
                "SELECT string_agg(f.relname::text || ':' || c.confdeltype::text, ',' ORDER BY f.relname) FROM pg_constraint c "
                + "JOIN pg_class t ON t.oid = c.conrelid JOIN pg_class f ON f.oid = c.confrelid "
                + $"WHERE c.contype = 'f' AND t.relname = '{Table}'"));

        Assert.Equal("7", await PgScalarAsync(connection,
            "SELECT \"Value\" FROM \"EngineSettings\" WHERE \"Key\" = 'negotiation-pause-limit-days' AND \"Id\" = '5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100200'"));
    }

    /// <summary>
    /// A negotiation with the previous release's columns named (no <c>PausedAt</c>), Open, with no
    /// end time.
    /// </summary>
    private Task InsertNegotiationAsThePreviousReleaseAsync(Guid id, Guid listing, string partyA, string partyB)
        => ReadAsync(_factory, db =>
        {
            const string At = "'2026-12-01T08:00:00.0000000Z'";
#pragma warning disable EF1003 // test constants and IDs the test made, as literals so each database coerces them
            return db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", "
                + "\"PartyBIntent\", \"Status\", \"StartsAt\", \"EndsAt\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Version\") "
                + $"VALUES ('{G(id)}', '{G(listing)}', '{partyA}', '{partyB}', 'buy', 'sell', 0, NULL, NULL, {At}, NULL, NULL, 0)");
#pragma warning restore EF1003
        });

    /// <summary>An offer with the previous release's columns named, made against the listing's first content version.</summary>
    private Task InsertOfferAsThePreviousReleaseAsync(Guid id, Guid negotiation, string from, string to, OfferStatus status)
        => ReadAsync(_factory, db =>
        {
            const string At = "'2026-12-01T08:05:00.0000000Z'";
#pragma warning disable EF1003 // test constants and IDs the test made, as literals so each database coerces them
            return db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Offers\" (\"Id\", \"NegotiationId\", \"FromParticipantId\", \"ToParticipantId\", \"Status\", \"Amount\", "
                + "\"Currency\", \"Terms\", \"ArtifactVersion\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Version\") "
                + $"VALUES ('{G(id)}', '{G(negotiation)}', '{from}', '{to}', {(int)status}, 500, 'USD', 'as seen', 0, {At}, NULL, NULL, 0)");
#pragma warning restore EF1003
        });

    /// <summary>SQLite keeps a Guid as upper-case text, and PostgreSQL reads any case.</summary>
    private static string G(Guid g) => g.ToString("D").ToUpperInvariant();

    private static async Task<List<string>> SqliteNamesAsync(SqliteConnection connection, string type)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM sqlite_master WHERE type = '{type}'";
        return await ReadAllAsync(command);
    }

    private static async Task<List<string>> SqliteColumnsAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
        return await ReadAllAsync(command);
    }

    private static async Task<List<string>> SqliteForeignTablesAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"table\" || ':' || on_delete FROM pragma_foreign_key_list('{table}')";
        var keys = await ReadAllAsync(command);
        Assert.All(keys, k => Assert.EndsWith(":RESTRICT", k, StringComparison.Ordinal));
        return keys.Select(k => k[..k.IndexOf(':')]).ToList();
    }

    private static async Task<string> SqliteScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task<List<string>> ReadAllAsync(DbCommand command)
    {
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<string> PgScalarAsync(NpgsqlConnection connection, string sql)
    {
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static NpgsqlConnection OpenPostgres(string database)
        => new(new NpgsqlConnectionStringBuilder
        {
            Host = Environment.GetEnvironmentVariable("DB_HOST"),
            Port = Environment.GetEnvironmentVariable("DB_PORT") is { Length: > 0 } p ? int.Parse(p) : 5432,
            Database = database,
            Username = Environment.GetEnvironmentVariable("DB_USERNAME"),
            Password = Environment.GetEnvironmentVariable("DB_PASSWORD"),
            SslMode = SslMode.Disable,
            Pooling = false,
        }.ConnectionString);
}
