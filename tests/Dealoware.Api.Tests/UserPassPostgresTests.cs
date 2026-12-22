using System.IdentityModel.Tokens.Jwt;
using System.Net;
using Dealoware.Api.Platform;
using Dealoware.Domain.Platform;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-16 (task document 2.6, review C3), PostgreSQL: a session ended on one copy of the engine is
/// refused by another within 50 seconds; two ends of one session at once, and an end racing the
/// pass's own revoke, all answer 204 and revoke each pass once; T18's clean-up deletes pass
/// records an hour after their pass expired.
/// </summary>
public class UserPassPostgresTests
{
    private const string Reason = "Needs two copies of the engine on one PostgreSQL database.";

    [PostgresOnlyFact(Reason)]
    public async Task T20_16_ASessionEndedOnHostA_IsRefusedByHostB_Within50Seconds()
    {
        await using var hostA = new PlatformTestHost();
        await using var hostB = new PlatformTestHost(hostA);
        var (sub, _) = await CreateParticipantAsync(hostA);
        var session = NewSession();
        var pass = await IssuePassAsync(hostA, sub, session);
        var kept = await IssuePassAsync(hostA, sub, NewSession());
        using (var warm = await WithPassAsync(hostB, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        using (var end = await SignedAsync(hostA, HttpMethod.Post, "/platform/sessions/end", new { session }))
            Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
        using (var onA = await WithPassAsync(hostA, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, onA.StatusCode);

        // The pass lives five minutes: the move stays inside it, so only the revoke refuses it.
        hostB.Clock.Move(TimeSpan.FromSeconds(51));
        using (var onB = await WithPassAsync(hostB, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, onB.StatusCode);
        using (var other = await WithPassAsync(hostB, kept, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_16_TwoEndsOfOneSessionAtOnce_Both204_EachPassRevokedOnce()
    {
        await using var host = new PlatformTestHost();
        await using var other = new PlatformTestHost(host);
        var (sub, _) = await CreateParticipantAsync(host);
        var connectionString = await host.ReadAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        foreach (var commit in new[] { false, true, false, true })
        {
            var session = NewSession();
            var passes = new[] { await IssuePassAsync(host, sub, session), await IssuePassAsync(host, sub, session) };

            // Rows for both passes' jtis, written and not committed, hold both ends at the key
            // once both have read the session's passes (the rows are not visible to them). Rolled
            // back, the two ends meet on the keys themselves; committed, each finds its row there.
            await using var holder = new NpgsqlConnection(connectionString);
            await holder.OpenAsync();
            await using var hold = await holder.BeginTransactionAsync();
            foreach (var pass in passes)
            {
                await using var insert = new NpgsqlCommand(
                    "INSERT INTO \"RevokedTokens\" (\"Jti\", \"Sub\", \"RevokedAt\", \"ExpiresAt\") VALUES (@jti, @sub, now(), now() + interval '1 hour')",
                    holder, hold);
                insert.Parameters.AddWithValue("jti", new JwtSecurityTokenHandler().ReadJwtToken(pass).Id);
                insert.Parameters.AddWithValue("sub", sub);
                await insert.ExecuteNonQueryAsync();
            }

            var both = Task.WhenAll(
                SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session }),
                SignedAsync(other, HttpMethod.Post, "/platform/sessions/end", new { session }));
            await WaitForLockWaitersAsync(connectionString, 2);
            if (commit)
                await hold.CommitAsync();
            else
                await hold.RollbackAsync();

            foreach (var end in await both)
            {
                Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
                end.Dispose();
            }

            foreach (var pass in passes)
            {
                Assert.Equal(1, await RevokedCountAsync(host, pass));
                using var refused = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
                Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            }
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_16_AnEndRacingThePasssOwnRevoke_Both204_ThePassRevokedOnce()
    {
        await using var host = new PlatformTestHost();
        await using var other = new PlatformTestHost(host);
        var (sub, _) = await CreateParticipantAsync(host);
        var connectionString = await host.ReadAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        for (var round = 0; round < 3; round++)
        {
            var session = NewSession();
            var pass = await IssuePassAsync(host, sub, session);
            var jti = new JwtSecurityTokenHandler().ReadJwtToken(pass).Id;

            // A row for the pass's jti, written and not committed, holds both inserts at the key
            // once both calls have passed their checks (the row is not visible to them); rolled
            // back, the two inserts meet on the key itself.
            await using var holder = new NpgsqlConnection(connectionString);
            await holder.OpenAsync();
            await using var hold = await holder.BeginTransactionAsync();
            await using (var insert = new NpgsqlCommand(
                "INSERT INTO \"RevokedTokens\" (\"Jti\", \"Sub\", \"RevokedAt\", \"ExpiresAt\") VALUES (@jti, @sub, now(), now() + interval '1 hour')",
                holder, hold))
            {
                insert.Parameters.AddWithValue("jti", jti);
                insert.Parameters.AddWithValue("sub", sub);
                await insert.ExecuteNonQueryAsync();
            }

            var end = SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session });
            var revoke = WithPassAsync(other, pass, HttpMethod.Post, "/auth/revoke", new { tokenJti = jti });
            await WaitForLockWaitersAsync(connectionString, 2);
            await hold.RollbackAsync();

            foreach (var answer in await Task.WhenAll(end, revoke))
            {
                var text = await answer.Content.ReadAsStringAsync();
                Assert.True(answer.StatusCode == HttpStatusCode.NoContent, $"{(int)answer.StatusCode} {text}");
                answer.Dispose();
            }

            Assert.Equal(1, await RevokedCountAsync(host, pass));
            using var refused = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }
    }

    /// <summary>Waits until <paramref name="count"/> sessions of the test's database wait on a lock (up to 30 seconds).</summary>
    private static async Task WaitForLockWaitersAsync(string connectionString, int count)
    {
        await using var watcher = new NpgsqlConnection(connectionString);
        await watcher.OpenAsync();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var query = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", watcher);
            var waiting = Convert.ToInt32(await query.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            if (waiting >= count)
                return;
            Assert.True(DateTime.UtcNow < until, $"{waiting} of {count} calls reached the held key.");
            await Task.Delay(50);
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_16_TheCleanUp_DeletesPassRecords_AnHourAfterTheirPassExpired()
    {
        await using var host = new PlatformTestHost();
        var (_, id) = await CreateParticipantAsync(host);
        var now = await SpeedTestSupport.DatabaseNowAsync(host);
        var marker = "pass-" + TestIds.Letters(10) + "-";
        var hash = PlatformEndpoints.SessionHash(NewSession());
        await host.ReadAsync(db =>
        {
            db.PlatformPasses.Add(PlatformPass.Create(marker + "gone", id, hash, now.AddMinutes(-66), now.AddMinutes(-61)));
            db.PlatformPasses.Add(PlatformPass.Create(marker + "late", id, hash, now.AddMinutes(-64), now.AddMinutes(-59)));
            db.PlatformPasses.Add(PlatformPass.Create(marker + "live", id, hash, now, now.AddMinutes(5)));
            return db.SaveChangesAsync();
        });

        var result = await host.ReadAsync(db => SpeedCleanup.RunOnceAsync(db, now, CancellationToken.None));

        Assert.True(result.Passes >= 1, $"deleted {result.Passes}");
        var left = await host.ReadAsync(db => db.PlatformPasses.AsNoTracking()
            .Where(p => p.Jti.StartsWith(marker)).Select(p => p.Jti).ToListAsync());
        Assert.Equal([marker + "late", marker + "live"], left.Order(StringComparer.Ordinal).ToArray());
    }

    private static Task<int> RevokedCountAsync(SpeedWebApplicationFactory host, string pass)
    {
        var jti = new JwtSecurityTokenHandler().ReadJwtToken(pass).Id;
        return host.ReadAsync(db => db.RevokedTokens.CountAsync(r => r.Jti == jti));
    }
}
