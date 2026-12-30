using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Platform;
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
/// CE-01 (E4.1, E4.3, E6.1): migration 35, <c>T28NegotiationContactEmail</c>, is followed only by T30's
/// (migration 36) and only adds: four columns of <c>Negotiations</c> and one of <c>PlatformUses</c>, all nullable, with no
/// default, index or constraint, as the model has them; it passes the release check. On both
/// databases: what the previous release stored keeps its values with the new columns empty, its
/// inserts still work after the migration, and down and up again. SQLite always; the PostgreSQL case
/// when <c>DB_HOST</c> is set (the PostgreSQL CI job runs this class by name).
/// </summary>
public class NegotiationContactEmailMigrationTests
{
    private const string PostgresDatabase = "dealoware_t28_contact_migration";

    private static readonly string[] Added =
    [
        "Negotiations.PartyAContactEmail String 256", "Negotiations.PartyAContactEmailVerifiedAt DateTimeOffset",
        "Negotiations.PartyBContactEmail String 256", "Negotiations.PartyBContactEmailVerifiedAt DateTimeOffset",
        "PlatformUses.NegotiationId Guid",
    ];

    [Fact]
    public void CE_01_TheMigration_IsThe35th_FollowedOnlyByT30s_OnlyAddsFiveEmptyColumns_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(36, ordered.Count);
        Assert.Equal(T30FullBotMark.MigrationId, ordered[^1]);
        Assert.Equal(T28NegotiationContactEmail.MigrationId, ordered[^2]);
        Assert.Equal(T23PhotosAndProhibitedList.MigrationId, ordered[^3]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T28NegotiationContactEmail.MigrationId + ".cs"));
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            ordered.SkipLast(2).Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T28NegotiationContactEmail.MigrationId, source, migrations[T28NegotiationContactEmail.MigrationId]);
        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));

        foreach (var operations in migration.OperationsByProvider)
        {
            var columns = operations.Select(o => Assert.IsType<AddColumnOperation>(o)).ToList();
            Assert.Equal(Added, columns.Select(c => $"{c.Table}.{c.Name} {c.ClrType.Name}{(c.MaxLength is { } max ? " " + max : "")}"));
            Assert.All(columns, c => Assert.True(c.IsNullable && c.DefaultValue is null && c.DefaultValueSql is null, c.Name));
        }

        // The model's, column by column, with no index and no foreign key on any of them.
        using var db = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite("Data Source=:memory:").Options);
        foreach (var added in Added)
        {
            var (table, name) = (added.Split('.')[0], added.Split('.', ' ')[1]);
            var property = db.Model.FindEntityType(table == "Negotiations" ? typeof(Negotiation) : typeof(PlatformUse))!.FindProperty(name)!;
            Assert.Equal(added, $"{table}.{property.GetColumnName()} {(Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType).Name}{(property.GetMaxLength() is { } max ? " " + max : "")}");
            Assert.True(property.IsNullable && !property.IsIndex() && !property.IsForeignKey(), name);
        }

        Assert.Equal(Participant.ContactEmailMax, 256);
        Assert.Equal(
            ["PartyAContactEmailVerifiedAt", "PartyBContactEmailVerifiedAt"],
            SqliteDateTimeOffsetRewrite.Columns.Where(c => c.Table == "Negotiations" && c.Column.StartsWith("Party", StringComparison.Ordinal)).Select(c => c.Column));
    }

    [Fact]
    public async Task CE_01_Sqlite_ThePreviousReleasesRowsAndInserts_AndDownAndUp()
    {
        await using var connection = new SqliteConnection($"Data Source=T28Contact_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await AssertAsync(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options);
    }

    [PostgresOnlyFact]
    public async Task CE_01_Postgres_ThePreviousReleasesRowsAndInserts_AndDownAndUp()
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs));
        await using (var conn = new NpgsqlConnection(baseCs))
        {
            await conn.OpenAsync();
            foreach (var sql in new[] { $"DROP DATABASE IF EXISTS {PostgresDatabase} WITH (FORCE)", $"CREATE DATABASE {PostgresDatabase}" })
            {
                await using var command = new NpgsqlCommand(sql, conn);
                await command.ExecuteNonQueryAsync();
            }
        }

        await AssertAsync(new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(baseCs) { Database = PostgresDatabase }.ConnectionString)
            .Options);
        NpgsqlConnection.ClearAllPools();
    }

    private const string At = "2027-01-05T14:00:00.0000000Z";

    private static async Task AssertAsync(DbContextOptions<DealowareDbContext> options)
    {
        async Task MigrateAsync(string? to)
        {
            await using var db = new DealowareDbContext(options);
            await db.GetService<IMigrator>().MigrateAsync(to);
        }

        // The previous release's inserts, which name none of the new columns.
        async Task<(Guid Negotiation, Guid Use)> InsertAsync()
        {
            var (listing, negotiation, use) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            await using var db = new DealowareDbContext(options);
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", \"PartyBIntent\", \"Status\", \"CreatedAt\") "
                + "VALUES ({0}, {1}, 'participant:a', 'participant:b', 'buy', 'sell', 0, '" + At + "')",
                negotiation, listing));
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"PlatformUses\" (\"Id\", \"At\", \"Power\", \"Outcome\", \"PlatformKeyId\", \"Nonce\") VALUES ({0}, '" + At + "', 'contact-set', 'done', 'k1', {1})",
                use, "nonce-" + use.ToString("N")));
            return (negotiation, use);
        }

        async Task AssertEmptyAsync((Guid Negotiation, Guid Use) row)
        {
            await using var db = new DealowareDbContext(options);
            var negotiation = await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == row.Negotiation);
            Assert.Equal(new NegotiationContacts("participant:a", "participant:b", null, null), negotiation.Contacts());
            Assert.Equal((NegotiationStatus.Open, 0u, (DateTimeOffset?)null), (negotiation.Status, negotiation.Version, negotiation.UpdatedAt));
            Assert.Null((await db.PlatformUses.AsNoTracking().SingleAsync(u => u.Id == row.Use)).NegotiationId);
        }

        await MigrateAsync(T23PhotosAndProhibitedList.MigrationId);
        var before = await InsertAsync();
        await MigrateAsync(null);
        await AssertEmptyAsync(before);
        var after = await InsertAsync();
        await AssertEmptyAsync(after);

        // Both sides written and read back, the time as kept, the version unmoved.
        var at = new DateTimeOffset(2027, 1, 5, 15, 0, 0, TimeSpan.Zero).AddTicks(1234560);
        await using (var db = new DealowareDbContext(options))
        {
            var negotiations = new NegotiationRepository(db);
            await negotiations.SetContactAsync(after.Negotiation, "participant:a", new VerifiedContact("a@example.com", at), at);
            await negotiations.SetContactAsync(after.Negotiation, "participant:b", new VerifiedContact("b@example.com", at.AddMinutes(1)), updatedAt: null);
            await Assert.ThrowsAsync<InvalidOperationException>(() => negotiations.SetContactAsync(after.Negotiation, "participant:c", new VerifiedContact("c@example.com", at), at));
            Assert.Equal(
                new NegotiationContacts("participant:a", "participant:b", new VerifiedContact("a@example.com", at), new VerifiedContact("b@example.com", at.AddMinutes(1))),
                await negotiations.GetContactsAsync(after.Negotiation));
            Assert.Null(await negotiations.GetContactsAsync(Guid.NewGuid()));
            var row = await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == after.Negotiation);
            Assert.Equal((0u, at), (row.Version, row.UpdatedAt));
        }

        // Down leaves the rows without the columns, and up again has them empty.
        await MigrateAsync(T23PhotosAndProhibitedList.MigrationId);
        await using (var db = new DealowareDbContext(options))
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Negotiations.AsNoTracking().ToListAsync());
        await MigrateAsync(null);
        await using (var db = new DealowareDbContext(options))
            Assert.Equal(new NegotiationContacts("participant:a", "participant:b", null, null), await new NegotiationRepository(db).GetContactsAsync(after.Negotiation));
    }

    /// <summary>The domain's one way to set a side: the address with its mark, of a party; its text never shows an address.</summary>
    [Fact]
    public void CE_01_ASide_IsSetWhole_ForAPartyOnly_AndNoTextShowsTheAddress()
    {
        var (negotiation, _) = Negotiation.StartFromListing(Guid.NewGuid(), "participant:a", "buy", "participant:b", "sell");
        var at = new DateTimeOffset(2027, 1, 5, 9, 0, 0, TimeSpan.FromHours(-5));
        var contact = new VerifiedContact("a@example.com", at);

        negotiation!.SetContact("participant:a", contact);

        Assert.Equal(("a@example.com", at, TimeSpan.Zero), (negotiation.PartyAContactEmail, negotiation.PartyAContactEmailVerifiedAt!.Value, negotiation.PartyAContactEmailVerifiedAt!.Value.Offset));
        Assert.Null(negotiation.Contacts().Of("participant:b"));
        Assert.Equal("a@example.com", negotiation.Contacts().Of("participant:a")!.Email);
        Assert.Throws<ArgumentException>(() => negotiation.SetContact("participant:c", contact));
        Assert.Throws<ArgumentException>(() => negotiation.Contacts().Of("participant:c"));
        Assert.DoesNotContain("a@example.com", $"{contact} {negotiation.Contacts()} {new NegotiationContactState(NegotiationStatus.Open, null, contact)}", StringComparison.Ordinal);
    }
}
