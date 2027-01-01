using System.Diagnostics;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-10 (task document §2.4, review item B1): the counting statement and its data source. On
/// both databases the statement takes its rows in one order and returns each count; on PostgreSQL
/// its data source has <c>synchronous_commit</c> off (read back on its own connection), at most 8
/// connections (16 before the owner's decision of 22 December 2026, option (a)) and 3 seconds to
/// open one (T67); a 9th statement at once waits for a place and is refused after about a second.
/// In CI's PostgreSQL list by name.
/// </summary>
public sealed class SpeedCounterSqlTests
{
    [Fact]
    public void T18_10_TheRowsOfOneStatement_AreInOneOrder_KindThenSubject_EachOnce()
    {
        var ordered = SpeedCounter.InOrder(
        [
            new SpeedTake(SpeedWindow.KeyKind, "b", 60),
            new SpeedTake(SpeedWindow.AddressKind, "z", 60),
            new SpeedTake(SpeedWindow.ChangesKind, "a", 60),
            new SpeedTake(SpeedWindow.KeyKind, "a", 60),
            new SpeedTake(SpeedWindow.AddressKind, "z", 60),
        ]);

        Assert.Equal(
            [(SpeedWindow.AddressKind, "z"), (SpeedWindow.ChangesKind, "a"), (SpeedWindow.KeyKind, "a"), (SpeedWindow.KeyKind, "b")],
            ordered.Select(t => (t.Kind, t.Subject)).ToArray());
    }

    [Fact]
    public async Task T18_10_TheStatement_CountsInItsWindow_ReturnsEveryCount_AndStartsAgainInALaterWindow()
    {
        await using var host = new SpeedWebApplicationFactory();
        var a = "sql-" + TestIds.Letters(12);
        var b = "sql-" + TestIds.Letters(12);
        await AwayFromWindowEdgeAsync(host);

        var first = await host.Counter.TakeAsync(
            [new SpeedTake(SpeedWindow.KeyKind, b, 60), new SpeedTake(SpeedWindow.AddressKind, a, 60)], CancellationToken.None);
        Assert.Equal([(SpeedWindow.AddressKind, a, 1), (SpeedWindow.KeyKind, b, 1)],
            first.OrderBy(c => c.Kind, StringComparer.Ordinal).Select(c => (c.Kind, c.Subject, c.Count)).ToArray());

        var second = await host.Counter.TakeAsync(
            [new SpeedTake(SpeedWindow.AddressKind, a, 60), new SpeedTake(SpeedWindow.KeyKind, b, 60)], CancellationToken.None);
        Assert.All(second, c => Assert.Equal(2, c.Count));

        // The window starts at a whole multiple of its length; the seconds left run to its end.
        var count = second.Single(c => c.Kind == SpeedWindow.AddressKind);
        Assert.Equal(0, count.WindowStartedAt.ToUnixTimeSeconds() % 60);
        Assert.InRange(count.DatabaseNow, count.WindowStartedAt, count.WindowEndsAt);
        Assert.InRange(count.SecondsLeft, 1, 60);

        // The row's window moved back a minute: the next take starts the count again at 1.
        await MoveWindowsBackAsync(host, w => w.Subject == a, TimeSpan.FromMinutes(1));
        var third = await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, a, 60)], CancellationToken.None);
        Assert.Equal(1, Assert.Single(third).Count);
        var row = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking().SingleAsync(w => w.Subject == a));
        Assert.Equal(1, row.Count);
        Assert.Equal(count.WindowStartedAt, row.WindowStartedAt);
    }

    [Fact]
    public async Task T18_10_AWindowOtherThan60_AlignsToItsOwnMultiples()
    {
        await using var host = new SpeedWebApplicationFactory();
        var subject = "sql-" + TestIds.Letters(12);
        var counts = await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.TokenKind, subject, 7)], CancellationToken.None);
        var count = Assert.Single(counts);
        Assert.Equal(0, count.WindowStartedAt.ToUnixTimeSeconds() % 7);
        Assert.InRange(count.SecondsLeft, 1, 7);
        Assert.InRange(count.DatabaseNow - count.WindowStartedAt, TimeSpan.Zero, TimeSpan.FromSeconds(7));
    }

    /// <summary>
    /// T22-15 (T22e2; T22 task document 2.7): the day's arithmetic of the doorway's two counted
    /// limits on the counting statement. A take with a window of <see cref="SpeedWindow.DaySeconds"/>
    /// starts its window at midnight UTC, ends it at the next, and its seconds left run to that end
    /// on the database's clock, rounded up (the 429's <c>Retry-After</c> to the next UTC midnight).
    /// </summary>
    [Fact]
    public async Task T22_15_ADoorwayDayTake_StartsAtMidnightUtc_EndsADayLater_AndItsSecondsLeftRunToThatEnd()
    {
        await using var host = new SpeedWebApplicationFactory();
        var day = SpeedWindow.DoorwayDaySubject(Guid.NewGuid(), Dealoware.Domain.Doorway.DoorwaySide.A);
        var safety = SpeedWindow.DoorwaySafetySubject(Guid.NewGuid());

        var counts = await host.Counter.TakeAsync(
            [new SpeedTake(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds), new SpeedTake(SpeedWindow.DoorwaySafetyKind, safety, SpeedWindow.DaySeconds)],
            CancellationToken.None);

        Assert.Equal(2, counts.Count);
        Assert.All(counts, count =>
        {
            Assert.Equal(1, count.Count);
            Assert.Equal(SpeedWindow.DaySeconds, count.WindowSeconds);
            Assert.Equal(TimeSpan.Zero, count.WindowStartedAt.UtcDateTime.TimeOfDay);
            Assert.Equal(0, count.WindowStartedAt.ToUnixTimeSeconds() % SpeedWindow.DaySeconds);
            Assert.Equal(count.WindowStartedAt.AddDays(1), count.WindowEndsAt);
            Assert.InRange(count.DatabaseNow, count.WindowStartedAt, count.WindowEndsAt);
            Assert.Equal((int)Math.Ceiling((count.WindowEndsAt - count.DatabaseNow).TotalSeconds), count.SecondsLeft);
            Assert.InRange(count.SecondsLeft, 1, SpeedWindow.DaySeconds);
        });
    }

    [PostgresOnlyFact("The counter's data source is PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_10_OnPostgres_TheDataSource_HasSynchronousCommitOff_8Connections_AndThreeSecondsToOpenOne()
    {
        await using var host = new SpeedWebApplicationFactory();
        await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, "sql-" + TestIds.Letters(12), 60)], CancellationToken.None);
        var source = host.Counter.PostgresDataSource;
        Assert.NotNull(source);

        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString);
        Assert.Equal(SpeedCounter.MaxConnections, settings.MaxPoolSize);
        Assert.Equal(8, settings.MaxPoolSize);
        Assert.Equal(1, settings.MinPoolSize);
        Assert.Equal(3, settings.Timeout);
        Assert.Equal(1, SpeedCounter.ConnectionWaitSeconds);
        Assert.Equal(2, settings.CommandTimeout);

        await using var connection = await source.OpenConnectionAsync();
        await using var show = connection.CreateCommand();
        show.CommandText = "SHOW synchronous_commit";
        Assert.Equal("off", (string?)await show.ExecuteScalarAsync());

        // The engine's own connections keep the server's setting.
        var engine = await host.ReadAsync(db => db.Database.SqlQueryRaw<string>("SELECT current_setting('synchronous_commit') AS \"Value\"").ToListAsync());
        Assert.Equal("on", Assert.Single(engine));
    }

    [PostgresOnlyFact("The counter's 8 connections are PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_10_OnPostgres_A9thStatementAtOnce_Waits_AndIsRefusedAfterOneSecond()
    {
        await using var host = new SpeedWebApplicationFactory();
        await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, "sql-" + TestIds.Letters(12), 60)], CancellationToken.None);

        // Every place taken, as by a flood's eight statements under way.
        using (await CounterHold.AllAsync(host.Counter))
        {
            var waited = Stopwatch.StartNew();
            var refused = await Assert.ThrowsAsync<SpeedCounterUnavailableException>(() =>
                host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, "sql-" + TestIds.Letters(12), 60)], CancellationToken.None));
            waited.Stop();
            // The wait for a place, not the longer limit on opening a connection.
            Assert.InRange(waited.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(2.8));
            Assert.IsType<TimeoutException>(refused.InnerException);
            // No connection was obtained: the statement was never sent (re-check fix).
            Assert.False(refused.StatementSent);
        }

        // Free again: the next statement passes.
        var after = await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, "sql-" + TestIds.Letters(12), 60)], CancellationToken.None);
        Assert.Equal(1, Assert.Single(after).Count);
    }

    [PostgresOnlyFact("Row locks are PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_10_OnPostgres_AStatementQueuedOnALockedRow_IsRefusedAfterItsTwoSeconds()
    {
        await using var host = new SpeedWebApplicationFactory();
        var subject = "sql-" + TestIds.Letters(12);
        await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, subject, 60)], CancellationToken.None);
        var source = host.Counter.PostgresDataSource!;

        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM \"SpeedWindows\" WHERE \"Kind\" = @k AND \"Subject\" = @s FOR UPDATE", connection, transaction))
        {
            hold.Parameters.AddWithValue("k", SpeedWindow.AddressKind);
            hold.Parameters.AddWithValue("s", subject);
            await hold.ExecuteScalarAsync();
        }

        var waited = Stopwatch.StartNew();
        var timedOut = await Assert.ThrowsAsync<SpeedCounterUnavailableException>(() =>
            host.Counter.TakeAsync([new SpeedTake(SpeedWindow.AddressKind, subject, 60)], CancellationToken.None));
        Assert.InRange(waited.Elapsed, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(8));
        // The statement was sent and timed out: the copy's memory keeps its count (re-check fix).
        Assert.True(timedOut.StatementSent);
        await transaction.RollbackAsync();
    }

    [PostgresOnlyFact("Row locks are PostgreSQL's; DB_HOST is not set.")]
    public async Task T18_10_OnPostgres_APlaceIsHeldUntilItsStatementEnds()
    {
        await using var host = new SpeedWebApplicationFactory();
        SpeedTake[] take = [new SpeedTake(SpeedWindow.AddressKind, "sql-" + TestIds.Letters(12), 86400)];
        await host.Counter.TakeAsync(take, CancellationToken.None);
        Assert.Equal(SpeedCounter.MaxConnections, host.Counter.Places.CurrentCount);

        await using var connection = await host.Counter.PostgresDataSource!.OpenConnectionAsync();
        Task<IReadOnlyList<SpeedCount>> waits;
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var hold = new NpgsqlCommand("SELECT 1 FROM \"SpeedWindows\" WHERE \"Kind\" = @k AND \"Subject\" = @s FOR UPDATE", connection, transaction);
            hold.Parameters.AddWithValue("k", take[0].Kind);
            hold.Parameters.AddWithValue("s", take[0].Subject);
            Assert.NotNull(await hold.ExecuteScalarAsync());

            waits = host.Counter.TakeAsync(take, CancellationToken.None);
            await Task.Delay(500);
            Assert.False(waits.IsCompleted);
            Assert.Equal(SpeedCounter.MaxConnections - 1, host.Counter.Places.CurrentCount);
            await transaction.RollbackAsync();
        }

        Assert.Equal(2, Assert.Single(await waits).Count);
        Assert.Equal(SpeedCounter.MaxConnections, host.Counter.Places.CurrentCount);
    }
}
