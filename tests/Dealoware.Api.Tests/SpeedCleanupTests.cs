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
/// <para>
/// T22-30 (T22 task document 2.7), the part T22c builds: the two doorway kinds on T18's table and
/// statement, their subjects at most 64 characters, a day's window that is the UTC day, the
/// read-only <c>ISpeedCounter.PeekAsync</c>, and the clean-up keeping the doorway's kinds two days and
/// every other kind as built. The doorway's calls counted are T22e2's.
/// </para>
/// </summary>
public sealed class SpeedCleanupTests
{
    [Fact]
    public void T22_30_TheCleanUpsAge_IsTwoDaysForTheDoorwayKinds_AndAsBuiltForEveryOtherKind()
    {
        Assert.Equal(TimeSpan.FromDays(2), SpeedCleanup.CounterAgeFor(SpeedWindow.DoorwayDayKind, 0));
        Assert.Equal(TimeSpan.FromDays(2), SpeedCleanup.CounterAgeFor(SpeedWindow.DoorwaySafetyKind, 600));
        foreach (var kind in new[] { SpeedWindow.AddressKind, SpeedWindow.KeyKind, SpeedWindow.ChangesKind, SpeedWindow.SearchesKind,
                     SpeedWindow.RegisterKind, SpeedWindow.TokenKind, SpeedWindow.PlatformKind })
        {
            Assert.Equal(TimeSpan.FromHours(2), SpeedCleanup.CounterAgeFor(kind, 0));
            Assert.Equal(TimeSpan.FromHours(2), SpeedCleanup.CounterAgeFor(kind, 3600));
            // Review fix N4 as built: twice the longest window when that is longer.
            Assert.Equal(TimeSpan.FromHours(4), SpeedCleanup.CounterAgeFor(kind, 7200));
        }

        Assert.Equal([SpeedWindow.DoorwayDayKind, SpeedWindow.DoorwaySafetyKind], SpeedWindow.DoorwayKinds.ToArray());
    }

    [Fact]
    public void T22_30_TheDoorwayKindsAndSubjects_FitTheTable()
    {
        Assert.Equal(("doorway-day", "doorway-safety"), (SpeedWindow.DoorwayDayKind, SpeedWindow.DoorwaySafetyKind));
        Assert.All(SpeedWindow.DoorwayKinds, kind => Assert.True(kind.Length <= SpeedWindow.KindMax, kind));
        Assert.Equal(86_400, SpeedWindow.DaySeconds);

        var negotiation = Guid.NewGuid();
        var a = SpeedWindow.DoorwayDaySubject(negotiation, "a");
        Assert.Equal(negotiation.ToString("N") + ":a", a);
        Assert.Equal(34, a.Length);
        Assert.Equal(negotiation.ToString("N") + ":b", SpeedWindow.DoorwayDaySubject(negotiation, "b"));
        Assert.Throws<ArgumentException>(() => SpeedWindow.DoorwayDaySubject(negotiation, "both"));
        Assert.Throws<ArgumentException>(() => SpeedWindow.DoorwayDaySubject(negotiation, "A"));

        var participant = Guid.NewGuid();
        var safety = SpeedWindow.DoorwaySafetySubject(participant);
        Assert.Equal(participant.ToString("D"), safety);
        Assert.Equal(36, safety.Length);
        Assert.All(new[] { a, safety }, subject => Assert.True(subject.Length <= SpeedWindow.SubjectMax, subject));
    }

    [Fact]
    public async Task T22_30_TheDoorwayKinds_AreTakenByTheStatement_InTheUtcDay_AndPeekAsyncReadsWithoutAdding()
    {
        await using var host = new SpeedWebApplicationFactory();
        var day = SpeedWindow.DoorwayDaySubject(Guid.NewGuid(), "a");
        var other = SpeedWindow.DoorwayDaySubject(Guid.NewGuid(), "b");
        var safety = SpeedWindow.DoorwaySafetySubject(Guid.NewGuid());

        // Nothing counted yet: 0, and the read adds no row.
        Assert.Equal(0, await host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds, CancellationToken.None));
        Assert.False(await host.ReadAsync(db => db.SpeedWindows.AnyAsync(w => w.Subject == day)));

        var takes = new[]
        {
            new SpeedTake(SpeedWindow.DoorwaySafetyKind, safety, SpeedWindow.DaySeconds),
            new SpeedTake(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds),
        };
        var first = await host.Counter.TakeAsync(takes, CancellationToken.None);
        Assert.Equal([(SpeedWindow.DoorwayDayKind, 1), (SpeedWindow.DoorwaySafetyKind, 1)], first.OrderBy(c => c.Kind, StringComparer.Ordinal).Select(c => (c.Kind, c.Count)).ToArray());
        var counted = await host.Counter.TakeAsync(takes, CancellationToken.None);
        Assert.All(counted, c => Assert.Equal(2, c.Count));

        // The window is the UTC day: it starts at midnight UTC and ends at the next.
        var count = counted.Single(c => c.Kind == SpeedWindow.DoorwayDayKind);
        Assert.Equal(TimeSpan.Zero, count.WindowStartedAt.TimeOfDay);
        Assert.Equal(count.WindowStartedAt.UtcDateTime.Date, count.DatabaseNow.UtcDateTime.Date);
        Assert.Equal(count.WindowStartedAt.AddDays(1), count.WindowEndsAt);

        // The read adds nothing, sends no counting statement, and reads each row on its own.
        var statements = host.Counter.Statements;
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(2, await host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds, CancellationToken.None));
            Assert.Equal(2, await host.Counter.PeekAsync(SpeedWindow.DoorwaySafetyKind, safety, SpeedWindow.DaySeconds, CancellationToken.None));
        }

        Assert.Equal(statements, host.Counter.Statements);
        Assert.Equal(0, await host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, other, SpeedWindow.DaySeconds, CancellationToken.None));
        Assert.Equal(0, await host.Counter.PeekAsync(SpeedWindow.DoorwaySafetyKind, day, SpeedWindow.DaySeconds, CancellationToken.None));
        var row = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking().SingleAsync(w => w.Kind == SpeedWindow.DoorwayDayKind && w.Subject == day));
        Assert.Equal(2, row.Count);

        // A row of an earlier day reads 0, and the next take starts it again at 1.
        await MoveWindowsBackAsync(host, w => w.Kind == SpeedWindow.DoorwayDayKind && w.Subject == day, TimeSpan.FromDays(1));
        Assert.Equal(0, await host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds, CancellationToken.None));
        Assert.Equal(2, (await host.ReadAsync(db => db.SpeedWindows.AsNoTracking().SingleAsync(w => w.Kind == SpeedWindow.DoorwayDayKind && w.Subject == day))).Count);
        var again = await host.Counter.TakeAsync([new SpeedTake(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds)], CancellationToken.None);
        Assert.Equal(1, Assert.Single(again).Count);
        Assert.Equal(1, await host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, day, SpeedWindow.DaySeconds, CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() => host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, new string('s', SpeedWindow.SubjectMax + 1), SpeedWindow.DaySeconds, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, day, 0, CancellationToken.None));
    }

    [Fact]
    public async Task T22_30_TheCleanUp_KeepsTheDoorwayKindsTwoDays_AndEveryOtherKindAsBuilt()
    {
        await using var host = new SpeedWebApplicationFactory();
        var marker = "door-" + TestIds.Letters(10) + "-";
        var now = await DatabaseNowAsync(host);
        await host.ReadAsync(db =>
        {
            foreach (var kind in SpeedWindow.DoorwayKinds)
            {
                db.SpeedWindows.Add(SpeedWindow.Of(kind, marker + "3h", now.AddHours(-3), 5, now.AddHours(-3)));
                db.SpeedWindows.Add(SpeedWindow.Of(kind, marker + "47h", now.AddHours(-47), 5, now.AddHours(-47)));
                db.SpeedWindows.Add(SpeedWindow.Of(kind, marker + "49h", now.AddHours(-49), 5, now.AddHours(-49)));
            }

            db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.ChangesKind, marker + "3h", now.AddHours(-3), 5, now.AddHours(-3)));
            db.SpeedWindows.Add(SpeedWindow.Of(SpeedWindow.SearchesKind, marker + "1h", now.AddHours(-1), 5, now.AddHours(-1)));
            return db.SaveChangesAsync();
        });

        var result = await host.ReadAsync(db => SpeedCleanup.RunOnceAsync(db, now, CancellationToken.None));
        Assert.True(result.Counters >= 3, $"deleted {result.Counters}");

        var left = await host.ReadAsync(db => db.SpeedWindows.AsNoTracking()
            .Where(w => w.Subject.StartsWith(marker)).Select(w => new { w.Kind, w.Subject }).ToListAsync());
        Assert.Equal(
            [
                (SpeedWindow.DoorwayDayKind, marker + "3h"), (SpeedWindow.DoorwayDayKind, marker + "47h"),
                (SpeedWindow.DoorwaySafetyKind, marker + "3h"), (SpeedWindow.DoorwaySafetyKind, marker + "47h"),
                (SpeedWindow.SearchesKind, marker + "1h"),
            ],
            left.Select(r => (r.Kind, r.Subject)).OrderBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Subject, StringComparer.Ordinal).ToArray());
    }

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
