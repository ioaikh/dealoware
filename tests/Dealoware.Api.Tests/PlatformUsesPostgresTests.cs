using System.Net;
using Dealoware.Domain.Platform;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-23 (task document 2.9, 3.7), PostgreSQL: <c>PlatformUses</c> is append-only. Its trigger
/// refuses <c>UPDATE</c>, <c>DELETE</c> and <c>TRUNCATE</c>; the row stays as written.
/// </summary>
public class PlatformUsesPostgresTests
{
    [PostgresOnlyFact("Needs PostgreSQL's trigger.")]
    public async Task T20_23_TheTrigger_RefusesUpdateDeleteAndTruncate_OnPlatformUses()
    {
        await using var host = new PlatformTestHost();
        var call = Sign(host, HttpMethod.Post, "/platform/participants",
            new { platformRef = NewRef(), contactEmail = NewEmail(), displayName = "Kept" });
        using (var response = await SendAsync(host, call))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var nonce = call.Header.Split(',').Single(p => p.StartsWith("n=", StringComparison.Ordinal))[2..];
        var row = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().SingleAsync(u => u.Nonce == nonce));

        await RefusedAsync(host, $"""UPDATE "PlatformUses" SET "Outcome" = 'tampered' WHERE "Id" = '{row.Id}'""");
        await RefusedAsync(host, $"""DELETE FROM "PlatformUses" WHERE "Id" = '{row.Id}'""");
        await RefusedAsync(host, """TRUNCATE TABLE "PlatformUses" """);

        var stored = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().SingleAsync(u => u.Id == row.Id));
        Assert.Equal((PlatformUse.ParticipantCreate, PlatformUse.Done, nonce), (stored.Power, stored.Outcome, stored.Nonce));
    }

    /// <summary>Each statement in a transaction rolled back after, so a trigger that let one through changes nothing.</summary>
    private static Task RefusedAsync(SpeedWebApplicationFactory host, string sql)
        => host.ReadAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var error = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync(sql));
            await transaction.RollbackAsync();
            Assert.NotNull(error);
            Assert.Contains("PlatformUses is append-only", error!.Message, StringComparison.Ordinal);
            return 0;
        });
}
