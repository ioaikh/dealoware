using Dealoware.Infrastructure.Speed;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18 review fixes to the copy's memory (task document 2.4, section 5.4): a failed statement
/// lowers the copy's own counts again (nit 1), a window ended by the database's clock refuses
/// nothing (N3), and a full memory makes room without losing the subjects known to be over (N1);
/// the 429's wait is never longer than one window (N2). No database.
/// </summary>
public sealed class SpeedMemoryTests
{
    private static SpeedAsk Ask(string subject, int limit = 2, int window = 60)
        => new(new SpeedTake("address", subject, window), limit, "speed-address-per-minute");

    /// <summary>A clock at least 20 seconds before the end of its minute, so a test's steps stay in one window.</summary>
    private static MovableClock MidMinute()
    {
        var clock = new MovableClock();
        var into = clock.GetUtcNow().ToUnixTimeMilliseconds() % 60_000;
        if (into > 30_000)
            clock.Move(TimeSpan.FromMilliseconds(60_000 - into + 5_000));
        return clock;
    }

    private static SpeedCount CountOf(SpeedAsk ask, int count, DateTimeOffset databaseNow)
    {
        var started = DateTimeOffset.FromUnixTimeSeconds(databaseNow.ToUnixTimeSeconds() / ask.Take.WindowSeconds * ask.Take.WindowSeconds);
        return new SpeedCount(ask.Take.Kind, ask.Take.Subject, count, started, databaseNow, ask.Take.WindowSeconds);
    }

    [Fact]
    public void AFailedStatement_LowersTheCopysOwnCountAgain_SoItRefusesNothingTheDatabaseWouldPass()
    {
        var memory = new SpeedMemory(MidMinute());
        var asks = new[] { Ask("a", limit: 2) };

        // Three sends reach the limit plus one on this copy; the fourth would be refused.
        for (var i = 0; i < 3; i++)
            Assert.Null(memory.RefusesOrSendsOn(asks));
        Assert.NotNull(memory.RefusesOrSendsOn(asks));

        // The three never reached the database: each is taken back.
        for (var i = 0; i < 3; i++)
            memory.Unsend(asks);
        Assert.Null(memory.RefusesOrSendsOn(asks));
    }

    [Fact]
    public void AWindowEndedByTheDatabasesClock_RefusesNothing_ThoughTheCopysClockIsStillInIt()
    {
        var clock = MidMinute();
        var memory = new SpeedMemory(clock);
        var ask = Ask("b", limit: 1);
        Assert.Null(memory.RefusesOrSendsOn([ask]));
        Assert.Null(memory.RefusesOrSendsOn([ask]));

        // The database's clock is 70 seconds ahead: its window (and the count over the limit)
        // ended for it 10 seconds ago or more.
        var databaseNow = clock.GetUtcNow().AddSeconds(70);
        var count = CountOf(ask, 2, databaseNow);
        memory.Record([ask], [count with { WindowStartedAt = count.WindowStartedAt.AddSeconds(-60) }]);
        Assert.Null(memory.Refuses([ask]));
        Assert.Null(memory.RefusesOrSendsOn([ask]));
    }

    [Fact]
    public void AFullMemory_DropsEntriesThatAreNotOver_AndKeepsTheOnesThatAre()
    {
        var clock = MidMinute();
        var memory = new SpeedMemory(clock, capacity: 10);
        var over = Ask("over", limit: 1);
        Assert.Null(memory.RefusesOrSendsOn([over]));
        memory.Record([over], [CountOf(over, 2, clock.GetUtcNow())]);
        Assert.NotNull(memory.Refuses([over]));

        // Many new subjects: the memory stays at its size and the subject over stays refused.
        for (var i = 0; i < 50; i++)
            Assert.Null(memory.RefusesOrSendsOn([Ask("new-" + i)]));
        Assert.True(memory.Count <= 10);
        Assert.NotNull(memory.Refuses([over]));
        // The newest subject was kept: room was made for it.
        Assert.Null(memory.RefusesOrSendsOn([Ask("new-49")]));
        Assert.Null(memory.RefusesOrSendsOn([Ask("new-49")]));
        Assert.NotNull(memory.RefusesOrSendsOn([Ask("new-49")]));
    }

    [Fact]
    public void ARecordedWindowEnd_IsNeverMoreThanOneWindowAway()
    {
        // Re-check fix: the statement's now() from before a lock wait, 3 seconds before the start
        // of the window the row was moved into; the memory's refusal still waits at most 60.
        var clock = MidMinute();
        var memory = new SpeedMemory(clock);
        var ask = Ask("late", limit: 1);
        var started = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds() / 60 * 60 + 60);
        memory.Record([ask], [new SpeedCount(ask.Take.Kind, ask.Take.Subject, 5, started, started.AddSeconds(-3), 60)]);
        var wait = memory.Refuses([ask]);
        Assert.NotNull(wait);
        Assert.InRange(wait!.Value, 59, 60);
    }

    [Theory]
    [InlineData(60, 0, 60)]
    [InlineData(60, 59.2, 1)]
    // The statement's now() earlier than the start of the window another statement moved the row into.
    [InlineData(60, -3, 60)]
    [InlineData(30, -10, 30)]
    public void TheWait_IsFromOneSecondToOneWindow(int window, double secondsIntoWindow, int expected)
    {
        var started = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var count = new SpeedCount("key", "k", 9, started, started.AddSeconds(secondsIntoWindow), window);
        Assert.Equal(expected, count.SecondsLeft);
    }
}
