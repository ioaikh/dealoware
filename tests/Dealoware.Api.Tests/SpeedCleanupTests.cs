using Dealoware.Domain.Participants;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-13 (task document §2.4): the clean-up deletes counters whose window started more than two
/// hours ago and token records an hour after they expired, in batches of <c>Take(5000)</c> with
/// <c>ExecuteDeleteAsync</c>; a counter just moved into the current window survives a delete that
/// runs at once. On both databases (CI's PostgreSQL list names the class).
/// </summary>
public sealed class SpeedCleanupTests
{
    [Fact]
    public async Task T18_13_OldCountersAndExpiredTokenRecords_AreDeleted_InBatchesOf5000_AndTheRestStay()
    {
        await using var host = new SpeedWebApplicationFactory();
        var marker = "clean-" + TestIds.Letters(10) + "-";
        var now = await DatabaseNowAsync(host);
        var participant = Guid.NewGuid();
        await host.ReadAsync(async db =>
        {
            for (var i = 0; i <= SpeedCleanup.Batch; i++)
                db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.AddressKind, marker + i, now.AddHours(-3), 3, now.AddHours(-3)));
            db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.KeyKind, marker + "recent", now.AddMinutes(-119), 1, now.AddMinutes(-119)));
            db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.KeyKind, marker + "now", now, 1, now));
            db.IssuedTokens.Add(IssuedToken.Create(marker + "gone", participant, Guid.NewGuid(), now.AddMinutes(-61), now.AddHours(-2)));
            db.IssuedTokens.Add(IssuedToken.Create(marker + "late", participant, Guid.NewGuid(), now.AddMinutes(-59), now.AddHours(-2)));
            db.IssuedTokens.Add(IssuedToken.Create(marker + "live", participant, Guid.NewGuid(), now.AddMinutes(30), now));
            return await db.SaveChangesAsync();
        });

        host.CommandCounter.Reset();
        var result = await host.ReadAsync(db => SpeedCleanup.RunOnceAsync(db, now, CancellationToken.None));

        Assert.True(result.Counters >= SpeedCleanup.Batch + 1, $"deleted {result.Counters}");
        Assert.True(result.IssuedTokens >= 1, $"deleted {result.IssuedTokens}");
        var counterDeletes = host.CommandCounter.Statements
            .Where(s => s.Contains("DELETE", StringComparison.OrdinalIgnoreCase) && s.Contains("\"SpeedWindows\"", StringComparison.Ordinal))
            .ToList();
        Assert.True(counterDeletes.Count >= 2, $"{counterDeletes.Count} delete statements");
        Assert.All(counterDeletes, s => Assert.Contains(SpeedCleanup.Batch.ToString(System.Globalization.CultureInfo.InvariantCulture), s, StringComparison.Ordinal));

        var left = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking()
            .Where(w => w.Subject.StartsWith(marker)).Select(w => w.Subject).ToListAsync());
        Assert.Equal([marker + "now", marker + "recent"], left.Order(StringComparer.Ordinal).ToArray());
        var tokens = await host.ReadAsync(db => db.IssuedTokens.AsNoTracking()
            .Where(t => t.Jti.StartsWith(marker)).Select(t => t.Jti).ToListAsync());
        Assert.Equal([marker + "late", marker + "live"], tokens.Order(StringComparer.Ordinal).ToArray());

        // A second pass finds nothing of ours.
        await host.ReadAsync(db => SpeedCleanup.RunOnceAsync(db, now, CancellationToken.None));
        Assert.Equal(2, await host.ReadAsync(db => db.SpeedWindows.CountAsync(w => w.Subject.StartsWith(marker))));
    }

    [Fact]
    public async Task T18_13_ACounterMovedIntoTheCurrentWindow_SurvivesTheCleanUp_AndCountsFrom1()
    {
        await using var host = new SpeedWebApplicationFactory();
        var subject = "clean-" + TestIds.Letters(12);
        var now = await DatabaseNowAsync(host);
        await host.ReadAsync(db =>
        {
            db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.AddressKind, subject, now.AddHours(-3), 40, now.AddHours(-3)));
            return db.SaveChangesAsync();
        });

        var moved = await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, subject, 60)], CancellationToken.None);
        Assert.Equal(1, Assert.Single(moved).Count);
        await host.ReadAsync(db => SpeedCleanup.RunOnceAsync(db, now, CancellationToken.None));

        var row = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking().SingleAsync(w => w.Subject == subject));
        Assert.Equal(1, row.Count);
    }

    [PostgresOnlyFact("A delete waiting on a row a counter statement holds is PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_13_OnPostgres_ADeleteRunningWhileTheCounterMovesTheRow_LeavesTheMovedRow()
    {
        await using var host = new SpeedWebApplicationFactory();
        var subject = "clean-" + TestIds.Letters(12);
        var now = await DatabaseNowAsync(host);
        await host.ReadAsync(db =>
        {
            db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.AddressKind, subject, now.AddHours(-3), 40, now.AddHours(-3)));
            return db.SaveChangesAsync();
        });
        await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, "clean-" + TestIds.Letters(12), 60)], CancellationToken.None);

        // The counter's statement moves the row inside a transaction that is not yet committed.
        await using var connection = await host.Counter.PostgresDataSource!.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var take = new NpgsqlCommand(SpeedCounter.PostgresTakeSql, connection, transaction))
        {
            take.Parameters.Add(new NpgsqlParameter<string[]>("kinds", [SpeedWindow.AddressKind]));
            take.Parameters.Add(new NpgsqlParameter<string[]>("subjects", [subject]));
            take.Parameters.Add(new NpgsqlParameter<int[]>("windows", [60]));
            await take.ExecuteNonQueryAsync();
        }

        // The clean-up runs at once and waits on the row.
        var cleanup = Task.Run(() => host.ReadAsync(db => SpeedCleanup.RunOnceAsync(db, now, CancellationToken.None)));
        await Task.Delay(TimeSpan.FromMilliseconds(700));
        Assert.False(cleanup.IsCompleted, "The clean-up did not wait on the row the counter holds.");
        await transaction.CommitAsync();
        await cleanup.WaitAsync(TimeSpan.FromSeconds(30));

        var row = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking().SingleAsync(w => w.Subject == subject));
        Assert.Equal(1, row.Count);
        Assert.True(row.WindowStartedAt > now.AddMinutes(-2));
    }
}
