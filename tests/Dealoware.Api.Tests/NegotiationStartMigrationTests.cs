using System.Net;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §10 and §11.2 (T12-18, T12-20): the migration that lengthens the owner's intent,
/// <see cref="NegotiationOwnerIntentLength"/>, on PostgreSQL only; and a negotiation of the
/// previous release, made the old way with the owner not a party, which still works.
/// The PostgreSQL tests run in CI's PostgreSQL job, which runs every NegotiationStart class.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartMigrationTests
{
    private const string PostgresDatabase = "dealoware_t12_owner_intent_migration";

    /// <summary>The migration before T12's: T11f's.</summary>
    private const string MigrationBefore = ListingSearchWordStatistics.MigrationId;

    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationStartMigrationTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T12-18 ----

    // The release check passes over the migration, read with its source (spec §10.2, rule 1),
    // and the migration is one lengthening, on PostgreSQL only, with no type named.
    [Fact]
    public void T12_18_TheMigration_PassesTheReleaseCheck_AndOnlyLengthensPartyBIntent_OnPostgres()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        Assert.Contains(NegotiationOwnerIntentLength.MigrationId, migrations.Keys);
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(MigrationBefore, ordered[ordered.IndexOf(NegotiationOwnerIntentLength.MigrationId) - 1]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, NegotiationOwnerIntentLength.MigrationId + ".cs"));
        Assert.DoesNotContain("migrationBuilder.Sql(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("type:", source, StringComparison.Ordinal);

        var released = migrations.Keys.Where(id => string.CompareOrdinal(id, NegotiationOwnerIntentLength.MigrationId) < 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(
            NegotiationOwnerIntentLength.MigrationId, source, migrations[NegotiationOwnerIntentLength.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        // By provider, in the order of ReleaseMigrationRules.Providers: SQLite nothing; PostgreSQL one alter.
        Assert.Equal(
            [ReleaseMigrationRules.SqliteProvider, ReleaseMigrationRules.PostgresProvider],
            ReleaseMigrationRules.Providers);
        Assert.Empty(migration.OperationsByProvider[0]);
        var up = Assert.IsType<AlterColumnOperation>(Assert.Single(migration.OperationsByProvider[1]));
        AssertLengthening(up, from: 50, to: 256);

        var down = Assert.IsType<AlterColumnOperation>(Assert.Single(
            migrations[NegotiationOwnerIntentLength.MigrationId](ReleaseMigrationRules.PostgresProvider).DownOperations));
        AssertLengthening(down, from: 256, to: 50);
        Assert.Empty(migrations[NegotiationOwnerIntentLength.MigrationId](ReleaseMigrationRules.SqliteProvider).DownOperations);
    }

    // What Npgsql sends for it: the column's type, and nothing else (no change of null or
    // default). Generated with no server.
    [Fact]
    public void T12_18_OnPostgres_TheMigrationSendsOnlyTheNewLength()
    {
        var options = new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql("Host=unused.invalid;Database=unused")
            .Options;
        using var db = new DealowareDbContext(options);

        var script = db.GetService<IMigrator>().GenerateScript(MigrationBefore, NegotiationOwnerIntentLength.MigrationId);
        Assert.Contains(NegotiationOwnerIntentLength.MigrationId, script);
        Assert.Equal(
            ["ALTER TABLE \"Negotiations\" ALTER COLUMN \"PartyBIntent\" TYPE character varying(256);"],
            SchemaStatements(script));

        var back = db.GetService<IMigrator>().GenerateScript(NegotiationOwnerIntentLength.MigrationId, MigrationBefore);
        Assert.Equal(
            ["ALTER TABLE \"Negotiations\" ALTER COLUMN \"PartyBIntent\" TYPE character varying(50);"],
            SchemaStatements(back));
    }

    [Fact]
    public void T12_18_TheModel_GivesPartyBIntent256_AndPartyAIntent50_AndSqliteHasNoPendingChange()
    {
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options;
        using var db = new DealowareDbContext(options);
        var negotiation = db.Model.FindEntityType(typeof(Negotiation))!;
        Assert.Equal(256, negotiation.FindProperty(nameof(Negotiation.PartyBIntent))!.GetMaxLength());
        Assert.Equal(50, negotiation.FindProperty(nameof(Negotiation.PartyAIntent))!.GetMaxLength());
        Assert.False(negotiation.FindProperty(nameof(Negotiation.PartyBIntent))!.IsNullable);
        Assert.False(db.Database.HasPendingModelChanges());

        // BaselineSchema is frozen (spec §10.2, rule 2): the column as it was, with no length.
        Assert.Contains(BaselineSchema.Columns, c => c.Table == "Negotiations" && c.Name == "PartyBIntent" && c.Kind == BaselineColumnKind.String && !c.IsNullable);
    }

    [PostgresOnlyFact]
    public async Task T12_18_OnPostgres_AfterTheMigrations_PartyBIntentIs256_PartyAIntent50_AndDownAndUpRunOnAnEmptyTable()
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

        Assert.Equal(("character varying", 256), await ColumnAsync(connection, "PartyBIntent"));
        Assert.Equal(("character varying", 50), await ColumnAsync(connection, "PartyAIntent"));

        await using (var db = new DealowareDbContext(options))
        {
            Assert.Equal(0, await db.Negotiations.CountAsync());
            await db.GetService<IMigrator>().MigrateAsync(MigrationBefore);
        }

        Assert.Equal(("character varying", 50), await ColumnAsync(connection, "PartyBIntent"));

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        Assert.Equal(("character varying", 256), await ColumnAsync(connection, "PartyBIntent"));
        Assert.Equal(("character varying", 50), await ColumnAsync(connection, "PartyAIntent"));
    }

    // ---- T12-20: a negotiation of the previous release, the owner not a party ----

    [Fact]
    public async Task T12_20_AnOldNegotiation_WithTheOwnerNotAParty_StillReads_TakesAnOfferACounterAnAccept_AndIsAgreed()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var seller = await RegisterAsync(_factory, "old-a");
        var buyer = await RegisterAsync(_factory, "old-b");
        // T13 (spec §17.2, rule 3): repeatable, as on a single listing the accept of a negotiation
        // whose owner is not a party is refused (row 6, T13-07).
        var listing = await CreateIdAsync(owner.Client, Body(extra: "\"kind\": \"repeatable\""));
        var id = Guid.NewGuid();
        await InsertAsThePreviousReleaseAsync(id, listing, seller.Sub, buyer.Sub);

        // It reads, for each of its parties, as before; the owner is not a party.
        foreach (var party in new[] { seller, buyer })
        {
            using var read = await party.Client.GetAsync($"/negotiations/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var body = await JsonAsync(read);
            Assert.Equal("Open", body.GetProperty("status").GetString());
            Assert.Equal(seller.Sub, body.GetProperty("partyAParticipantId").GetString());
            Assert.Equal(buyer.Sub, body.GetProperty("partyBParticipantId").GetString());
            Assert.Equal("sell", body.GetProperty("partyAIntent").GetString());
            Assert.Equal("buy", body.GetProperty("partyBIntent").GetString());
        }

        using (var notAParty = await owner.Client.GetAsync($"/negotiations/{id}"))
            Assert.Equal(HttpStatusCode.NotFound, notAParty.StatusCode);

        // While it is live, it counts for its parties (spec §7.3): a start by one names it.
        using (var live = await StartAsync(buyer.Client, listing, "buy"))
        {
            Assert.Equal(HttpStatusCode.Conflict, live.StatusCode);
            Assert.Equal(id, (await JsonAsync(live)).GetProperty("negotiationId").GetGuid());
        }

        var offer = await CreatedIdAsync(PlaceAsync(seller.Client, id, 500m));
        var counter = await CreatedIdAsync(CounterAsync(buyer.Client, offer, 450m));
        await OkAsync(AcceptAsync(seller.Client, counter));
        // T13 (spec §17.2, rule 3): the accept makes it Agreed, and the close after it is refused.
        using (var close = await buyer.Client.PostAsync($"/negotiations/{id}/close", null))
            await NegotiationDealHelper.AssertRefusedAsync(close, NegotiationDealHelper.AgreedRefusal);

        var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));
        Assert.Equal(NegotiationStatus.Agreed, row.Status);
        Assert.Equal(seller.Sub, row.PartyAParticipantId);
        Assert.Equal(buyer.Sub, row.PartyBParticipantId);

        // T12 never touched it. Once it is Agreed, it no longer counts, and one of its parties
        // starts on the listing anew, with the owner as party B.
        var fresh = await StartIdAsync(buyer.Client, listing, "buy");
        var started = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == fresh));
        Assert.Equal(owner.Sub, started.PartyBParticipantId);
    }

    // ---- Support ----

    private static void AssertLengthening(AlterColumnOperation operation, int from, int to)
    {
        Assert.Equal("Negotiations", operation.Table);
        Assert.Equal("PartyBIntent", operation.Name);
        Assert.Equal(to, operation.MaxLength);
        Assert.Equal(from, operation.OldColumn.MaxLength);
        Assert.False(operation.IsNullable);
        Assert.False(operation.OldColumn.IsNullable);
        Assert.Null(operation.ColumnType);
        Assert.Null(operation.OldColumn.ColumnType);
        Assert.Equal(typeof(string), operation.ClrType);
        Assert.Equal(typeof(string), operation.OldColumn.ClrType);
    }

    /// <summary>
    /// The script's lines that change the schema: without comments, the transaction's lines,
    /// blank lines, and the lines of the migration history's own row.
    /// </summary>
    private static List<string> SchemaStatements(string script)
        => script.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0
                        && !l.StartsWith("--", StringComparison.Ordinal)
                        && l != "START TRANSACTION;"
                        && l != "COMMIT;"
                        && !l.Contains("__EFMigrationsHistory", StringComparison.Ordinal)
                        && !l.StartsWith("VALUES (", StringComparison.Ordinal)
                        && !l.StartsWith("WHERE \"MigrationId\"", StringComparison.Ordinal))
            .ToList();

    /// <summary>
    /// A negotiation with the previous release's columns named (release-8, as
    /// <c>ListingMigrationTests</c> writes them, with the Version it had): party A and party B
    /// two participants, the listing's owner neither.
    /// </summary>
    private Task InsertAsThePreviousReleaseAsync(Guid id, Guid listing, string partyA, string partyB)
        => ReadAsync(_factory, db =>
        {
            // SQLite keeps a Guid as upper-case text, and PostgreSQL reads any case.
            string G(Guid g) => g.ToString("D").ToUpperInvariant();
            const string At = "'2026-11-20T08:00:00.0000000Z'";
#pragma warning disable EF1003 // test constants and IDs the test made, as literals so each database coerces them
            return db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", "
                + "\"PartyBIntent\", \"Status\", \"StartsAt\", \"EndsAt\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Version\") "
                + $"VALUES ('{G(id)}', '{G(listing)}', '{partyA}', '{partyB}', 'sell', 'buy', 0, NULL, NULL, {At}, NULL, NULL, 0)");
#pragma warning restore EF1003
        });

    private static async Task<(string Type, int? Length)> ColumnAsync(NpgsqlConnection connection, string column)
    {
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT data_type, character_maximum_length FROM information_schema.columns "
            + "WHERE table_name = 'Negotiations' AND column_name = @column",
            connection);
        cmd.Parameters.AddWithValue("column", column);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"no column {column}");
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1));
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
