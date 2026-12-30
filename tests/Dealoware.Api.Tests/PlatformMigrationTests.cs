using Dealoware.Domain.Participants;
using Dealoware.Domain.Platform;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-28 (task document 3.6, 3.7): migration 23, <c>20261213175511_T20PlatformCaller</c>, is the
/// 23rd, followed only by T21's (migration 24), T62's (migration 25), T22's (migration 26), T63's (migration 27), T64's first (migration 28), T49's (migration 29), T24's (migration 30), T61's (migration 31), T64's drop (migration 32), T47's (migration 33), T23's (migration 34), T28's (migration 35) and T30's (migration 36); it only adds, and passes the release check; the database check's lists and the
/// grants hold the new tables; on both databases the new unique indexes hold (one live key per
/// bot, one use per nonce, one participant and one bot per <c>platformRef</c>) and NULLs never
/// collide in them, so the previous release's rows fit. SQLite always; the PostgreSQL case when
/// <c>DB_HOST</c> is set.
/// </summary>
public class PlatformMigrationTests
{
    private const string PostgresDatabase = "dealoware_t20_platform_migration";

    private static readonly string[] Tables = ["Bots", "PlatformPasses", "PlatformUses"];

    [Fact]
    public void T20_28_TheMigration_Is23rd_FollowedOnlyByT21sT62sT22sT63sT64sT49sT24sT61sT47sT23sT28sAndT30s_AndPassesTheReleaseCheck()
    {
        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var ordered = migrations.Keys.Order(StringComparer.Ordinal).ToList();
        // T21's migration (24), T62's (25), T22's (26), T63's (27), T64's first (28), T49's (29), T24's (30), T61's (31), T64's drop (32), T47's (33), T23's (34), T28's (35) and T30's (36) come after it.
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
        Assert.Equal(T21StrategyGuardrails.MigrationId, ordered[^13]);
        Assert.Equal(T20PlatformCaller.MigrationId, ordered[^14]);
        Assert.Equal(22, ordered.IndexOf(T20PlatformCaller.MigrationId));
        Assert.Equal("20261213175511_T20PlatformCaller", T20PlatformCaller.MigrationId);
        Assert.Equal(T18SpeedLimits.MigrationId, ordered[^15]);

        var root = ReleaseMigrationRules.FindRepoRoot();
        var source = root is null
            ? string.Empty
            : File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, T20PlatformCaller.MigrationId + ".cs"));
        var released = ordered.Take(ordered.IndexOf(T20PlatformCaller.MigrationId)).ToList();
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(
            released.Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var migration = ReleaseMigrationRules.Read(T20PlatformCaller.MigrationId, source, migrations[T20PlatformCaller.MigrationId]);

        Assert.Empty(ReleaseMigrationRules.Check([migration], new HashSet<string>(), releasedTables));
        Assert.Equal(
            Tables.Select(t => "." + t).Order(StringComparer.Ordinal),
            ReleaseMigrationRules.TablesCreatedBy([migration]).Order(StringComparer.Ordinal));
        // The unique indexes on the two older tables are on columns this migration adds, nullable.
        Assert.Contains(".Participants.PlatformRef", ReleaseMigrationRules.NewNullableColumnsOf([migration]));
        Assert.Contains(".ApiKeyCredentials.BotId", ReleaseMigrationRules.NewNullableColumnsOf([migration]));
    }

    [Fact]
    public void T20_28_TheGrantsAndTheDatabaseChecksLists_HoldTheNewTables()
    {
        foreach (var table in Tables)
        {
            Assert.True(
                DatabaseTableGrants.MayChange.Contains(table) ^ DatabaseTableGrants.ReadAndAddOnly.Contains(table),
                $"{table} must be in exactly one grant list.");
            Assert.True(DatabaseCheck.CreatedColumns.ContainsKey(table), $"{table} is not in the restore check.");
        }

        Assert.Contains("Bots", DatabaseTableGrants.MayChange);
        Assert.Contains("PlatformPasses", DatabaseTableGrants.MayChange);
        Assert.Contains("PlatformUses", DatabaseTableGrants.ReadAndAddOnly);
        Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns["Bots"]);
        Assert.Equal("CreatedAt", DatabaseCheck.CreatedColumns["PlatformPasses"]);
        Assert.Equal("At", DatabaseCheck.CreatedColumns["PlatformUses"]);
        Assert.Equal(["UpdatedAt"], DatabaseCheck.ChangedColumns["Bots"]);
        Assert.Contains("PlatformPasses", DatabaseCheck.HardDeleteTables);
        // A contact set made after the restore test's cutoff moves UpdatedAt, the column the compare
        // reads for Participants; DatabaseCheckPostgresTests runs the check before and after one.
        Assert.Contains("UpdatedAt", DatabaseCheck.ChangedColumns["Participants"]);
    }

    [Fact]
    public async Task T20_28_Sqlite_TheSchemaIsMade_AndTheUniqueIndexesHold()
    {
        await using var connection = new SqliteConnection($"Data Source=T20Platform_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        await using (var check = new DealowareDbContext(options))
        {
            foreach (var table in Tables)
            {
                var found = await check.Database
                    .SqlQueryRaw<int>("SELECT count(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = {0}", table)
                    .SingleAsync();
                Assert.Equal(1, found);
            }
        }

        await AssertUniqueIndexesHoldAsync(options);
    }

    [PostgresOnlyFact]
    public async Task T20_28_Postgres_TheSchemaIsMade_TheUniqueIndexesHold_AndTheTriggerIsThere()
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
            var triggers = await check.Database
                .SqlQueryRaw<string>("SELECT tgname AS \"Value\" FROM pg_trigger WHERE tgrelid = '\"PlatformUses\"'::regclass AND NOT tgisinternal ORDER BY tgname")
                .ToListAsync();
            Assert.Equal(["platform_uses_append_only_row", "platform_uses_append_only_truncate"], triggers);
        }

        await AssertUniqueIndexesHoldAsync(options);
        NpgsqlConnection.ClearAllPools();
    }

    private static async Task AssertUniqueIndexesHoldAsync(DbContextOptions<DealowareDbContext> options)
    {
        var now = DateTimeOffset.UtcNow;
        var a = Participant.CreateForPlatform("ref-a", "a@example.com", null, now);
        // Participants made as before T20: no platformRef, no mark; any number of them.
        var old1 = Participant.Create("old one");
        var old2 = Participant.Create("old two");
        var bot = Bot.Create(a.Id, "bot-a", "A bot", Bot.ScopeFull, now);
        await using (var db = new DealowareDbContext(options))
        {
            db.Participants.AddRange(a, old1, old2);
            db.Bots.Add(bot);
            db.ApiKeyCredentials.Add(ApiKeyCredential.CreateForBot(bot).Credential);
            // Participant keys (no bot) in any number.
            db.ApiKeyCredentials.Add(ApiKeyCredential.Create(old1.Id).Credential);
            db.ApiKeyCredentials.Add(ApiKeyCredential.Create(old1.Id).Credential);
            db.PlatformUses.Add(PlatformUse.Record(PlatformUse.ParticipantCreate, PlatformUse.Done, "k1", "nonce-0000000000000000001", now));
            await db.SaveChangesAsync();
        }

        await AssertRefusedAsync(options, db => db.ApiKeyCredentials.Add(ApiKeyCredential.CreateForBot(bot).Credential), "IX_ApiKeyCredentials_BotId", "ApiKeyCredentials.BotId");
        await AssertRefusedAsync(options, db => db.Participants.Add(Participant.CreateForPlatform("ref-a", "b@example.com", null, now)), "IX_Participants_PlatformRef", "Participants.PlatformRef");
        await AssertRefusedAsync(options, db => db.Bots.Add(Bot.Create(a.Id, "bot-a", "Another", Bot.ScopeAssistant, now)), "IX_Bots_PlatformRef", "Bots.PlatformRef");
        await AssertRefusedAsync(options, db => db.PlatformUses.Add(PlatformUse.Record(PlatformUse.ContactSet, PlatformUse.Done, "k1", "nonce-0000000000000000001", now)), PlatformUse.NonceIndex, "PlatformUses.PlatformKeyId, PlatformUses.Nonce");

        // A revoked key frees the bot for a new live one.
        await using (var db = new DealowareDbContext(options))
        {
            await db.ApiKeyCredentials.Where(k => k.BotId == bot.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, now));
            db.ApiKeyCredentials.Add(ApiKeyCredential.CreateForBot(bot).Credential);
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.Id && k.RevokedAt == null));
            // The same nonce under another key ID is another use.
            db.PlatformUses.Add(PlatformUse.Record(PlatformUse.ContactSet, PlatformUse.Done, "k2", "nonce-0000000000000000001", now));
            await db.SaveChangesAsync();
        }
    }

    private static async Task AssertRefusedAsync(DbContextOptions<DealowareDbContext> options, Action<DealowareDbContext> add, string index, string sqliteColumns)
    {
        await using var db = new DealowareDbContext(options);
        add(db);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.True(DatabaseErrors.IsUniqueViolationOfIndex(error, index, sqliteColumns), $"{index}: {error.InnerException?.Message}");
    }
}
