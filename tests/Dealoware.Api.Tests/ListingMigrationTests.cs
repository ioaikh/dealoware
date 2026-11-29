using System.Data.Common;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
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
/// T10 spec §10 and §13.2: the T10a migration,
/// <see cref="ListingStatusKindCategoryLocation"/>, and the T10b migration,
/// <see cref="ListingContentVersion"/>. T10-38, T10-39 and T10-41 for each.
/// <para>
/// Rows of the previous release are written with its columns only, by name,
/// before the migrations and after them (the previous release runs on the new
/// schema during a rollback). The new code then reads them with the defaults:
/// Active, single, "other", no structured location, content version 0, and
/// offers with no recorded content version. The owner can then edit such a
/// listing. The same test runs on SQLite, and on PostgreSQL in the PostgreSQL
/// CI job, which runs this class by its name.
/// </para>
/// </summary>
public class ListingMigrationTests
{
    /// <summary>The last migration of the previous release (release-7).</summary>
    private const string PreviousMigrationId = AdminDeleteConfirmTokens.MigrationId;

    private const string PostgresDatabase = "dealoware_t10a_listing_migration";

    private static readonly string[] NewColumns = ["Category", "Kind", "LocationCity", "LocationState", "LocationZip", "Status"];

    /// <summary>T10b's columns: the listing's content version, and the one each offer records.</summary>
    private static readonly (string Table, string Column)[] ContentVersionColumns = [("Artifacts", "ContentVersion"), ("Offers", "ArtifactVersion")];

    private static readonly Rows Before = new(
        Guid.Parse("7a10a000-0000-4000-8000-000000000001"),
        Guid.Parse("7a10a000-0000-4000-8000-000000000002"),
        Guid.Parse("7a10a000-0000-4000-8000-000000000003"),
        Guid.Parse("7a10a000-0000-4000-8000-000000000004"));

    private static readonly Rows After = new(
        Guid.Parse("7a10a000-0000-4000-8000-000000000011"),
        Guid.Parse("7a10a000-0000-4000-8000-000000000012"),
        Guid.Parse("7a10a000-0000-4000-8000-000000000013"),
        Guid.Parse("7a10a000-0000-4000-8000-000000000014"));

    [Fact]
    public async Task T10_38_T10_41_OnSqlite_TheMigrationApplies_AndThePreviousReleasesRowsGetTheDefaults()
    {
        await using var connection = new SqliteConnection($"Data Source=ListingMig_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;

        await RunAsync(options);

        // The SQLite columns: integer and text, required with their defaults, or nullable.
        var columns = await SqliteColumnsAsync(connection, "Artifacts");
        Assert.Equal(("INTEGER", true, "0"), columns["Status"]);
        Assert.Equal(("INTEGER", true, "0"), columns["Kind"]);
        Assert.Equal(("TEXT", true, "'other'"), columns["Category"]);
        Assert.Equal(("TEXT", false, null), columns["LocationState"]);
        Assert.Equal(("TEXT", false, null), columns["LocationCity"]);
        Assert.Equal(("TEXT", false, null), columns["LocationZip"]);
        Assert.Equal(("INTEGER", true, "0"), columns["ContentVersion"]);
        Assert.Equal(("INTEGER", false, null), (await SqliteColumnsAsync(connection, "Offers"))["ArtifactVersion"]);

        // Down takes away the six columns and T10b's two, and nothing else.
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigrationId);
        }

        var left = await SqliteColumnsAsync(connection, "Artifacts");
        Assert.Empty(left.Keys.Intersect(NewColumns));
        Assert.DoesNotContain("ContentVersion", left.Keys);
        Assert.Contains("Version", left.Keys);
        Assert.Contains("Locations", left.Keys);
        var offersLeft = await SqliteColumnsAsync(connection, "Offers");
        Assert.DoesNotContain("ArtifactVersion", offersLeft.Keys);
        Assert.Contains("Version", offersLeft.Keys);
        Assert.Equal(2L, await ScalarAsync(connection, "SELECT COUNT(*) FROM \"Artifacts\""));
        Assert.Equal(2L, await ScalarAsync(connection, "SELECT COUNT(*) FROM \"Offers\""));
    }

    [PostgresOnlyFact]
    public async Task T10_38_T10_41_OnPostgres_TheMigrationApplies_AndThePreviousReleasesRowsGetTheDefaults()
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

        await RunAsync(options);

        // The PostgreSQL columns: the type, whether they can be null, and the default.
        await connection.OpenAsync();
        var columns = new Dictionary<string, (string Type, int? Length, bool Nullable, string? Default)>();
        await using (var cmd = new NpgsqlCommand(
                         "SELECT table_name, column_name, data_type, character_maximum_length, is_nullable, column_default "
                         + "FROM information_schema.columns WHERE table_name IN ('Artifacts', 'Offers')", connection))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                // Artifacts' columns by name; Offers' as "Offers.<name>".
                var name = reader.GetString(0) == "Artifacts" ? reader.GetString(1) : $"Offers.{reader.GetString(1)}";
                columns[name] = (
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.GetString(4) == "YES",
                    reader.IsDBNull(5) ? null : reader.GetString(5));
            }
        }

        Assert.Equal(("integer", null, false, "0"), columns["Status"]);
        Assert.Equal(("integer", null, false, "0"), columns["Kind"]);
        Assert.Equal(("character varying", 32, false, "'other'::character varying"), columns["Category"]);
        Assert.Equal(("character varying", 2, true, null), columns["LocationState"]);
        Assert.Equal(("character varying", 100, true, null), columns["LocationCity"]);
        Assert.Equal(("character varying", 5, true, null), columns["LocationZip"]);

        // T10b: the type of Version, required with 0 on the listing, nullable on the offer.
        Assert.Equal(columns["Version"].Type, columns["ContentVersion"].Type);
        Assert.Equal(("bigint", null, false, "0"), columns["ContentVersion"]);
        Assert.Equal(("bigint", null, true, null), columns["Offers.ArtifactVersion"]);
    }

    // T10-39: the release check passes for this migration, and it only adds.
    [Fact]
    public void T10_39_TheMigration_PassesTheReleaseCheck_AndOnlyAddsColumnsWithDefaults()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        Assert.Contains(ListingStatusKindCategoryLocation.MigrationId, migrations.Keys);
        Assert.True(string.CompareOrdinal(ListingStatusKindCategoryLocation.MigrationId, PreviousMigrationId) > 0);

        var released = migrations.Keys.Where(id => string.CompareOrdinal(id, PreviousMigrationId) <= 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(
            ListingStatusKindCategoryLocation.MigrationId, string.Empty, migrations[ListingStatusKindCategoryLocation.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        // Each provider: six columns added to Artifacts, the three required ones with a default.
        foreach (var operations in migration.OperationsByProvider)
        {
            Assert.All(operations, op => Assert.IsType<AddColumnOperation>(op));
            var added = operations.Cast<AddColumnOperation>().ToList();
            Assert.All(added, c => Assert.Equal("Artifacts", c.Table));
            Assert.Equal(NewColumns, added.Select(c => c.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(0, added.Single(c => c.Name == "Status").DefaultValue);
            Assert.Equal(0, added.Single(c => c.Name == "Kind").DefaultValue);
            Assert.Equal("other", added.Single(c => c.Name == "Category").DefaultValue);
            Assert.All(added.Where(c => c.Name.StartsWith("Location", StringComparison.Ordinal)), c => Assert.True(c.IsNullable));
            Assert.All(added.Where(c => !c.IsNullable), c => Assert.NotNull(c.DefaultValue));
        }
    }

    // T10-39 for T10b: the release check passes, and the migration only adds the two columns.
    [Fact]
    public void T10_39_TheContentVersionMigration_IsTheLast_PassesTheReleaseCheck_AndOnlyAddsTwoColumns()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(ListingContentVersion.MigrationId, ordered[^1]);
        Assert.Equal(ListingStatusKindCategoryLocation.MigrationId, ordered[^2]);

        var released = migrations.Keys.Where(id => string.CompareOrdinal(id, PreviousMigrationId) <= 0).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(
            ListingContentVersion.MigrationId, string.Empty, migrations[ListingContentVersion.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        foreach (var operations in migration.OperationsByProvider)
        {
            var added = operations.Select(op => Assert.IsType<AddColumnOperation>(op)).ToList();
            Assert.Equal(ContentVersionColumns, added.Select(c => (c.Table, c.Name)).ToArray());
            var contentVersion = added.Single(c => c.Name == "ContentVersion");
            Assert.False(contentVersion.IsNullable);
            Assert.Equal(0u, contentVersion.DefaultValue);
            Assert.Equal(typeof(uint), contentVersion.ClrType);
            var recorded = added.Single(c => c.Name == "ArtifactVersion");
            Assert.True(recorded.IsNullable);
            Assert.Null(recorded.DefaultValue);
            Assert.Equal(typeof(uint), recorded.ClrType);
        }
    }

    [Fact]
    public void T10_39_TheFrozenBaseline_IsNotChanged()
    {
        Assert.DoesNotContain(BaselineSchema.Columns, c => c.Table == "Artifacts" && NewColumns.Contains(c.Name));
        Assert.DoesNotContain(BaselineSchema.Pre20Columns, c => c.Table == "Artifacts" && NewColumns.Contains(c.Name));
        foreach (var (table, column) in ContentVersionColumns)
        {
            Assert.DoesNotContain(BaselineSchema.Columns, c => c.Table == table && c.Name == column);
            Assert.DoesNotContain(BaselineSchema.Pre20Columns, c => c.Table == table && c.Name == column);
        }

        Assert.Equal(15, DatabaseMigrationBaseline.BaselineTableNames.Count);
        Assert.Equal(13, DatabaseMigrationBaseline.Pre20TableNames.Count);
    }

    // ---- the shared run -----------------------------------------------------------------

    /// <summary>
    /// The previous release's schema and rows, the migration, a second set of
    /// rows written as the previous release writes them, and both read back
    /// through the new code.
    /// </summary>
    private static async Task RunAsync(DbContextOptions<DealowareDbContext> options)
    {
        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigrationId);
        }

        await using (var db = new DealowareDbContext(options))
        {
            await InsertAsThePreviousReleaseAsync(db, Before);
        }

        await using (var db = new DealowareDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Contains(ListingStatusKindCategoryLocation.MigrationId, await db.Database.GetAppliedMigrationsAsync());
            Assert.Contains(ListingContentVersion.MigrationId, await db.Database.GetAppliedMigrationsAsync());
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        // The previous release, run again on the new schema (a rollback): its insert names only its columns.
        await using (var db = new DealowareDbContext(options))
        {
            await InsertAsThePreviousReleaseAsync(db, After);
        }

        foreach (var rows in new[] { Before, After })
        {
            await using var db = new DealowareDbContext(options);
            var repository = new ArtifactRepository(db);
            var listing = await repository.GetByIdAsync(rows.Listing);
            Assert.NotNull(listing);
            Assert.Equal(ListingStatus.Active, listing.StoredStatus);
            Assert.Equal(ListingStatus.Active, listing.Status);
            Assert.Equal(ListingKind.Single, listing.Kind);
            Assert.Equal("other", listing.Category);
            Assert.Null(listing.LocationState);
            Assert.Null(listing.LocationCity);
            Assert.Null(listing.LocationZip);
            Assert.Equal(0u, listing.Version);
            Assert.Equal(0u, listing.ContentVersion);
            Assert.Equal(["Austin"], listing.Locations.ToArray());
            Assert.Equal("Heirloom clock", Assert.Single(listing.Entities).Name);

            var answer = ArtifactMapper.ToResponse(listing);
            Assert.Equal("Active", answer.Status);
            Assert.Equal("single", answer.Kind);
            Assert.Equal("other", answer.Category);
            Assert.Null(answer.Location);
            Assert.Equal(0u, answer.ContentVersion);

            var negotiation = await db.Negotiations.AsNoTracking().Include(n => n.Offers).SingleAsync(n => n.Id == rows.Negotiation);
            Assert.Equal(NegotiationStatus.Open, negotiation.Status);
            var offer = Assert.Single(negotiation.Offers);
            Assert.Equal(rows.Offer, offer.Id);
            Assert.Equal(OfferStatus.Open, offer.Status);
            Assert.Equal(120.5m, offer.Amount);
            Assert.Equal("as sent", offer.Terms);
            Assert.Null(offer.ArtifactVersion);

            // Such a listing takes new negotiations: the start's claim matches it, and changes nothing.
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                Assert.Equal(1, await repository.ClaimForNewNegotiationAsync(rows.Listing));
                await tx.RollbackAsync();
            }

            // And new offers: the claim at content version 0 matches it.
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                Assert.Equal(1, await repository.ClaimForOfferAsync(rows.Listing, 0u));
                await tx.RollbackAsync();
            }
        }

        // And search finds both.
        await using (var db = new DealowareDbContext(options))
        {
            var found = await new ArtifactRepository(db).SearchDiscoverableAsync("heirloom", "participant:someone");
            Assert.Equal(
                new[] { Before.Listing, After.Listing }.Order().ToArray(),
                found.Select(a => a.Id).Order().ToArray());
        }

        // T10-41 for T10b: the owner edits such a listing with the engine's own steps. The
        // material edit cancels the offer the previous release made, which records no version.
        foreach (var rows in new[] { Before, After })
        {
            await using var db = new DealowareDbContext(options);
            var listings = new ArtifactRepository(db);
            var listing = await listings.GetByIdForOwnerAsync(rows.Listing, "participant:old-owner");
            Assert.NotNull(listing);
            var content = new ListingContent(
                [SubjectEntity.Create("Heirloom clock", "Oak case", facts: ["Keeps time"])],
                "sell",
                locations: ["Austin"]);
            var now = DateTimeOffset.UtcNow;

            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                Assert.Equal(1, await listings.ClaimForOwnerEditAsync(rows.Listing, "participant:old-owner", 0u));
                Assert.Equal(1, await new OfferRepository(db).CancelOpenOffersOfListingAsync(rows.Listing, now));
                Assert.Equal(ListingChange.Material, await listings.ReplaceContentAsync(listing, content, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }

            db.ChangeTracker.Clear();
            var edited = await listings.GetByIdAsync(rows.Listing);
            Assert.Equal("Oak case", Assert.Single(edited!.Entities).Description);
            Assert.Equal(1u, edited.Version);
            Assert.Equal(1u, edited.ContentVersion);
            var offer = await db.Offers.AsNoTracking().SingleAsync(o => o.Id == rows.Offer);
            Assert.Equal(OfferStatus.Cancelled, offer.Status);
            Assert.Equal(1u, offer.Version);
            Assert.Null(offer.ArtifactVersion);
            Assert.Equal(0, await db.SubjectEntities.CountAsync(e => e.Id == rows.Entity));
        }
    }

    private sealed record Rows(Guid Listing, Guid Entity, Guid Negotiation, Guid Offer);

    /// <summary>A listing with one entity, a negotiation on it and an open offer, with the previous release's columns named.</summary>
    private static async Task InsertAsThePreviousReleaseAsync(DealowareDbContext db, Rows rows)
    {
        // SQLite keeps a Guid as upper-case text, and PostgreSQL reads any case.
        string G(Guid id) => id.ToString("D").ToUpperInvariant();
        const string At = "'2026-11-20T08:00:00.0000000Z'";

        // Every value below is a test constant, written as a literal so that each
        // database coerces it to its own column type (uuid on PostgreSQL).
#pragma warning disable EF1003

        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Locations\") "
            + $"VALUES ('{G(rows.Listing)}', 'participant:old-owner', 'sell', {At}, NULL, NULL, '[\"Austin\"]')");
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"SubjectEntities\" (\"Id\", \"Name\", \"Description\", \"ArtifactId\", \"Facts\") "
            + $"VALUES ('{G(rows.Entity)}', 'Heirloom clock', 'Walnut case', '{G(rows.Listing)}', '[\"Keeps time\"]')");
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", "
            + "\"PartyBIntent\", \"Status\", \"StartsAt\", \"EndsAt\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\") "
            + $"VALUES ('{G(rows.Negotiation)}', '{G(rows.Listing)}', 'participant:old-owner', 'participant:old-buyer', 'sell', "
            + $"'buy', 0, NULL, NULL, {At}, NULL, NULL)");
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Offers\" (\"Id\", \"NegotiationId\", \"FromParticipantId\", \"ToParticipantId\", \"Amount\", \"Currency\", "
            + "\"Terms\", \"Status\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\") "
            + $"VALUES ('{G(rows.Offer)}', '{G(rows.Negotiation)}', 'participant:old-owner', 'participant:old-buyer', 120.5, 'USD', "
            + $"'as sent', 0, {At}, NULL, NULL)");
#pragma warning restore EF1003
    }

    private static async Task<Dictionary<string, (string Type, bool NotNull, string? Default)>> SqliteColumnsAsync(
        SqliteConnection connection, string table)
    {
        var columns = new Dictionary<string, (string, bool, string?)>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns[reader.GetString(1)] = (reader.GetString(2), reader.GetInt64(3) == 1, reader.IsDBNull(4) ? null : reader.GetString(4));
        }

        return columns;
    }

    private static async Task<long> ScalarAsync(DbConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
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
