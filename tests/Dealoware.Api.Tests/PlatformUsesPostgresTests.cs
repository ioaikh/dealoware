using Dealoware.Api.Platform;
using Dealoware.Domain.Platform;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-23 (task document 2.9, 3.7), PostgreSQL: <c>PlatformUses</c> is append-only. On a database
/// of its own made by the migrations (the shared test database is made from the model, without
/// the migration's trigger), an insert works and the trigger refuses <c>UPDATE</c>, <c>DELETE</c>
/// and <c>TRUNCATE</c>; the row stays as written.
/// </summary>
public class PlatformUsesPostgresTests
{
    private const string Database = "dealoware_t20_platform_uses";

    [PostgresOnlyFact("Needs PostgreSQL's trigger.")]
    public async Task T20_23_TheTrigger_RefusesUpdateDeleteAndTruncate_OnPlatformUses()
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs));
        await using (var conn = new NpgsqlConnection(baseCs))
        {
            await conn.OpenAsync();
            await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Database} WITH (FORCE)", conn))
                await drop.ExecuteNonQueryAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {Database}", conn))
                await create.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(baseCs) { Database = Database }.ConnectionString)
            .Options;
        await using (var db = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);

        var nonce = PlatformSignature.NewNonce();
        var row = PlatformUse.Record(PlatformUse.ParticipantCreate, PlatformUse.Done, "k1", nonce, DateTimeOffset.UtcNow);
        await using (var db = new DealowareDbContext(options))
        {
            db.PlatformUses.Add(row);
            await db.SaveChangesAsync();
        }

        await RefusedAsync(options, $"""UPDATE "PlatformUses" SET "Outcome" = 'tampered' WHERE "Id" = '{row.Id}'""");
        await RefusedAsync(options, $"""DELETE FROM "PlatformUses" WHERE "Id" = '{row.Id}'""");
        await RefusedAsync(options, """TRUNCATE TABLE "PlatformUses" """);

        await using (var db = new DealowareDbContext(options))
        {
            var stored = await db.PlatformUses.AsNoTracking().SingleAsync(u => u.Id == row.Id);
            Assert.Equal((PlatformUse.ParticipantCreate, PlatformUse.Done, nonce), (stored.Power, stored.Outcome, stored.Nonce));
        }

        NpgsqlConnection.ClearAllPools();
    }

    private static async Task RefusedAsync(DbContextOptions<DealowareDbContext> options, string sql)
    {
        await using var db = new DealowareDbContext(options);
        var error = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync(sql));
        Assert.NotNull(error);
        Assert.Contains("PlatformUses is append-only", error!.Message, StringComparison.Ordinal);
    }
}
