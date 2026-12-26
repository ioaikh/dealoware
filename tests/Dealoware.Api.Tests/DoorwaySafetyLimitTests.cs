using System.Net;
using System.Text.Json;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayLimitSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e2 (task document 2.7, 2.9, 2.10, 3.4; E6.4, question 2 (a), question 16 (a)): the safety
/// limit at the doorway. T22-16 (every call of a participant that names a tool counted, over all
/// its assistant keys and negotiations, a wrong body, a hidden target and a repeat included; past
/// it 429 <c>safetyLimit</c>, checked before the daily limit; the participant told once a day;
/// <c>ParticipantBudgets</c> neither read nor written by the doorway; the counter unreachable 503),
/// T22-30 (the doorway's calls counted by T18 as built; the two kinds' subjects within the table),
/// and the safety-limit counts of T22-03 (a 404 read, counted by the safety limit only) and T22-10
/// (a repeat answered from its receipt, counted by the safety limit only). Every limit is set
/// through the console; each test waits away from a UTC midnight so its day stays one. Runs on
/// SQLite, and in CI's PostgreSQL job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwaySafetyLimitTests : IClassFixture<DoorwaySafetyHost>, IDisposable
{
    private readonly DoorwaySafetyHost _host;

    public DoorwaySafetyLimitTests(DoorwaySafetyHost host)
    {
        _host = host;
        _host.CountersUp();
        ResetSearch(_host);
    }

    public void Dispose()
    {
        _host.CountersUp();
        ResetSearch(_host);
    }

    private async Task<int> CountAsync(DoorwayParty party)
        => await SafetyCountAsync(_host, await ParticipantIdAsync(_host, party.Sub));

    // ---- T22-16: what is counted ----------------------------------------------------------------

    [Fact]
    public async Task T22_16_EveryCallThatNamesATool_IsCounted_OverAllItsKeysAndNegotiations_RefusedOnesIncluded()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);
        var buyer = deal.Buyer;
        var second = await DealAsync(_host);
        var listing = await ListingTestHarness.CreateIdAsync(second.Owner.Client);
        var otherNegotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        // A second assistant key of the same participant.
        var bot = await PlatformTestSupport.CreateBotAsync(_host, buyer.Sub, "assistant", name: "Second helper");
        using var secondKey = PlatformTestSupport.KeyClient(_host, bot.ApiKey);
        Assert.Equal(0, await CountAsync(buyer));

        // Reads with either key, on either negotiation.
        await ReadOkAsync(buyer.Assistant, "get_profile");
        await ReadOkAsync(secondKey, "get_negotiation", Target(deal.Negotiation));
        await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(otherNegotiation));
        Assert.Equal(3, await CountAsync(buyer));

        // A wrong body (400), a tool not on the list (400), each counted.
        using (var wrong = await InvokeAsync(buyer.Assistant, "get_negotiation", new { negotiationId = "not-an-id" }))
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using (var unknown = await InvokeAsync(secondKey, "share_contact_email", null))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(5, await CountAsync(buyer));

        // T22-03: a hidden target is 404, counted by the safety limit only: no daily row of the
        // negotiation the caller cannot see.
        using (var hidden = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(second.Negotiation)))
            await DoorwayTestSupport.AssertNotFoundAsync(hidden);
        using (var unknownTarget = await InvokeAsync(buyer.Assistant, "get_strategy", Target(Guid.NewGuid())))
            await DoorwayTestSupport.AssertNotFoundAsync(unknownTarget);
        Assert.Equal(7, await CountAsync(buyer));
        Assert.False(await AnyDailyRowAsync(_host, second.Negotiation));

        // T22-10: a keyed move, then its repeat answered from its receipt: each counted by the
        // safety limit, the repeat not counted again by the daily limit.
        var key = "safety-" + TestIds.Letters(12);
        var daily = await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A);
        using (var first = await KeyedAsync(buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 40m)))
            await MovedAsync(first, "create_offer");
        using (var again = await KeyedAsync(buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 40m)))
            await MovedAsync(again, "create_offer");
        Assert.Equal(9, await CountAsync(buyer));
        Assert.Equal(daily + 1, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));

        // A call that names no tool counts nothing; neither does a person's own key, refused at the gate.
        using (var none = await RawAsync(buyer.Assistant, """{"input":"hello"}"""))
            Assert.Equal(HttpStatusCode.OK, none.StatusCode);
        using (var person = await InvokeAsync(buyer.Client, "get_profile"))
            await AssertErrorAsync(person, HttpStatusCode.Forbidden, OnlyAnAssistantKey);
        Assert.Equal(9, await CountAsync(buyer));

        // The other party's count is its own.
        Assert.Equal(0, await CountAsync(deal.Owner));
    }

    // ---- T22-16: past the limit ---------------------------------------------------------------

    [Fact]
    public async Task T22_16_PastTheLimit_EveryCallIs429_CheckedBeforeTheDailyLimit_AndTheParticipantIsToldOnceADay()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 2, safety: 4);
        var deal = await DealAsync(_host);
        var buyer = deal.Buyer;
        var buyerId = await ParticipantIdAsync(_host, buyer.Sub);

        await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        await ReadOkAsync(buyer.Assistant, "get_strategy", Target(deal.Negotiation));
        // The third call on the negotiation passes the side's daily limit (safety 3 of 4).
        using (var daily = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(deal.Negotiation)))
            await AssertDailyLimitedAsync(_host, daily);
        var profile = ByName(await ReadOkAsync(buyer.Assistant, "get_profile"));
        Assert.Equal(4, profile["safetyLimit"].Value.GetInt32());
        Assert.Equal(4, profile["safetyUsed"].Value.GetInt32());

        // The fifth: the safety limit, checked before the daily limit, which is not taken.
        using (var safety = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(deal.Negotiation)))
            await AssertSafetyLimitedAsync(_host, safety);
        Assert.Equal(3, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));

        // Every call of the participant then, each tool, each key, a wrong body included.
        var bot = await PlatformTestSupport.CreateBotAsync(_host, buyer.Sub, "assistant", name: "Another helper");
        using var secondKey = PlatformTestSupport.KeyClient(_host, bot.ApiKey);
        foreach (var (client, tool, parameters) in new (HttpClient, string, object?)[]
                 {
                     (buyer.Assistant, "get_profile", null),
                     (secondKey, "list_artifacts", new { q = "bike" }),
                     (secondKey, "create_offer", Place(deal.Negotiation, 10m)),
                     (buyer.Assistant, "get_negotiation", new { negotiationId = 7 })
                 })
        {
            using var refused = await InvokeAsync(client, tool, parameters);
            await AssertSafetyLimitedAsync(_host, refused);
        }

        Assert.Equal(9, await SafetyCountAsync(_host, buyerId));

        // Told once a day: one doorway-stopped, safety-limit, naming no negotiation and no
        // listing, in the participant's order group, its actor the participant.
        var told = Assert.Single(await SafetyEventsAsync(_host, buyer.Sub));
        Assert.Null(told.NegotiationId);
        Assert.Null(told.ArtifactId);
        Assert.Null(told.OfferId);
        Assert.Equal($"p:{buyerId:D}", told.OrderGroup);
        Assert.Equal(EngineEvent.ActorParticipant, told.ActorKind);
        Assert.False(told.IsListingEvent);
        var day = DateOnly.FromDateTime((await DatabaseNowAsync(_host)).UtcDateTime);
        Assert.Equal(EngineEvent.SafetyLimitKey(buyerId, day), told.DedupeKey);
        Assert.Equal($"safety-limit:{buyerId:N}:{day:yyyy-MM-dd}", told.DedupeKey);
        // And the daily limit's own stop, to that side's owner.
        var dailyStop = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.DoorwayStopped));
        Assert.Equal(EngineEvent.ReasonDailyLimit, dailyStop.Reason);

        // Another participant is not affected.
        var other = ByName(await ReadOkAsync(deal.Owner.Assistant, "get_profile"));
        Assert.Equal(1, other["safetyUsed"].Value.GetInt32());

        // The next day the calls are allowed again (the row's window moved back one day).
        await SpeedTestSupport.MoveWindowsBackAsync(_host,
            w => w.Kind == SpeedWindow.DoorwaySafetyKind && w.Subject == SpeedWindow.DoorwaySafetySubject(buyerId), TimeSpan.FromDays(1));
        var nextDay = ByName(await ReadOkAsync(buyer.Assistant, "get_profile"));
        Assert.Equal(1, nextDay["safetyUsed"].Value.GetInt32());
    }

    [Fact]
    public async Task T22_16_ALimitLoweredBelowTheDaysCount_StillTellsOnce_AndALimitRaisedAfterAStopDoesNotTellTwice()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 10);
        var party = await PartyAsync(_host, "busy");
        for (var i = 0; i < 3; i++)
            await ReadOkAsync(party.Assistant, "get_profile");
        Assert.Empty(await SafetyEventsAsync(_host, party.Sub));

        // The operator lowers the limit below the day's count: the next call is refused and told.
        await SetLimitAsync(_host, AssistantSetting.SafetyLimitKey, 2);
        using (var refused = await InvokeAsync(party.Assistant, "get_profile"))
            await AssertSafetyLimitedAsync(_host, refused);
        Assert.Single(await SafetyEventsAsync(_host, party.Sub));

        // Raised again, the calls pass; lowered once more, refused, and not told a second time.
        await SetLimitAsync(_host, AssistantSetting.SafetyLimitKey, 10);
        await ReadOkAsync(party.Assistant, "get_profile");
        await SetLimitAsync(_host, AssistantSetting.SafetyLimitKey, 1);
        using (var again = await InvokeAsync(party.Assistant, "get_profile"))
            await AssertSafetyLimitedAsync(_host, again);
        Assert.Single(await SafetyEventsAsync(_host, party.Sub));
        await SetLimitAsync(_host, AssistantSetting.SafetyLimitKey, AssistantSetting.SafetyLimitDefault);
    }

    /// <summary>
    /// Review T22E2-TEST-1: several calls past the safety limit at once are each 429
    /// <c>safetyLimit</c> (none 500), and the participant is told once: the dedupe key's unique
    /// index decides a race between their tells. Repeated, each round with a participant of its own.
    /// </summary>
    [Fact]
    public async Task T22_16_SeveralCallsPastTheLimitAtOnce_AreEach429_AndTheParticipantIsToldOnce()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1);
        for (var round = 0; round < 3; round++)
        {
            var party = await PartyAsync(_host, "racer");
            await ReadOkAsync(party.Assistant, "get_profile");

            var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => InvokeAsync(party.Assistant, "get_profile")));
            try
            {
                foreach (var answer in answers)
                    await AssertSafetyLimitedAsync(_host, answer);
            }
            finally
            {
                foreach (var answer in answers)
                    answer.Dispose();
            }

            Assert.Single(await SafetyEventsAsync(_host, party.Sub));
            Assert.Equal(5, await CountAsync(party));
        }

        await SetLimitAsync(_host, AssistantSetting.SafetyLimitKey, AssistantSetting.SafetyLimitDefault);
    }

    // ---- T22-16: the usage counter is gone from the doorway --------------------------------------

    [Fact]
    public async Task T22_16_TheDoorway_NeitherReadsNorWritesParticipantBudgets()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);
        // T64: the engine makes no such row any more, so the test writes one, as a release before T64 left it.
        await ListingTestHarness.ReadAsync(_host, db =>
        {
            var row = Dealoware.Domain.Budget.ParticipantBudget.Create(deal.Buyer.Sub, 1_000);
            row.RecordUsage(7);
            db.ParticipantBudgets.Add(row);
            return db.SaveChangesAsync();
        });
        var before = await ListingTestHarness.ReadAsync(_host, db => db.ParticipantBudgets.AsNoTracking()
            .Where(b => b.ParticipantSub == deal.Buyer.Sub).Select(b => new { b.UsedUnits, b.LimitUnits, b.UpdatedAt }).SingleAsync());
        Assert.Equal((7L, 1_000L), (before.UsedUnits, before.LimitUnits));

        _host.Commands.Start();
        IReadOnlyList<string> statements;
        try
        {
            await ReadOkAsync(deal.Buyer.Assistant, "get_profile");
            await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
            await MoveOkAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 25m));
            using (var refused = await InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 26m)))
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            using (var unknown = await InvokeAsync(deal.Buyer.Assistant, "raw_db_query", null))
                Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        }
        finally
        {
            statements = _host.Commands.Stop();
        }

        Assert.NotEmpty(statements);
        Assert.DoesNotContain(statements, s => s.Contains("ParticipantBudgets", StringComparison.OrdinalIgnoreCase));
        var after = await ListingTestHarness.ReadAsync(_host, db => db.ParticipantBudgets.AsNoTracking()
            .Where(b => b.ParticipantSub == deal.Buyer.Sub).Select(b => new { b.UsedUnits, b.LimitUnits, b.UpdatedAt }).SingleAsync());
        Assert.Equal(before, after);
        Assert.Equal(5, await CountAsync(deal.Buyer));
    }

    // ---- T22-16: the counter unreachable ------------------------------------------------------

    [Fact]
    public async Task T22_16_TheCounterUnreachable_Is503WithRetryAfter5_AndNothingRuns()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);
        var rows = await RowsAsync(_host, deal.Negotiation);

        _host.DoorwayCounterDown = true;
        try
        {
            using (var read = await InvokeAsync(deal.Buyer.Assistant, "get_profile"))
                await AssertUnavailableAsync(read);
            using (var move = await InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 30m)))
                await AssertUnavailableAsync(move);
            using (var search = await InvokeAsync(deal.Buyer.Assistant, "list_artifacts", new { q = "bike" }))
                await AssertUnavailableAsync(search);
            // The allowance on the public route fails closed the same way.
            using (var status = await deal.Buyer.Client.GetAsync("/budget/status"))
                await AssertUnavailableAsync(status);
            // A call that names no tool takes no doorway counter.
            using (var none = await RawAsync(deal.Buyer.Assistant, """{"input":"hello"}"""))
                Assert.Equal(HttpStatusCode.OK, none.StatusCode);
        }
        finally
        {
            _host.DoorwayCounterDown = false;
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Empty(await SafetyEventsAsync(_host, deal.Buyer.Sub));
        await ReadOkAsync(deal.Buyer.Assistant, "get_profile");
    }

    /// <summary>
    /// Review T22E2-C3 (2.7, NFR-8: every counter fails closed): with only the daily counter
    /// unreachable, a read and a move on a negotiation are each 503 with <c>Retry-After: 5</c>,
    /// nothing of the move is written and no receipt kept (its key moves afresh later), while the
    /// safety count is still taken and a call on no negotiation goes on.
    /// </summary>
    [Fact]
    public async Task T22_16_OnlyTheDailyCounterUnreachable_ReadsAndMovesOnANegotiationAre503_AndNothingIsWritten()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);
        var rows = await RowsAsync(_host, deal.Negotiation);
        var daily = await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A);
        var safety = await CountAsync(deal.Buyer);
        var key = "down-" + TestIds.Letters(12);

        _host.DownTakeKinds = new HashSet<string> { SpeedWindow.DoorwayDayKind };
        try
        {
            using (var read = await InvokeAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation)))
                await AssertUnavailableAsync(read);
            using (var move = await KeyedAsync(deal.Buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 31m)))
                await AssertUnavailableAsync(move);
            await ReadOkAsync(deal.Buyer.Assistant, "get_profile");
        }
        finally
        {
            _host.CountersUp();
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Equal(daily, await DailyCountAsync(_host, deal.Negotiation, DoorwaySide.A));
        Assert.Equal(safety + 3, await CountAsync(deal.Buyer));
        using (var again = await KeyedAsync(deal.Buyer.Assistant, key, "create_offer", Place(deal.Negotiation, 31m)))
            await MovedAsync(again, "create_offer");
    }

    /// <summary>
    /// Review T22E2-C3: with only the safety count's read unreachable, <c>get_profile</c> and
    /// <c>/budget/status</c> are each 503 with <c>Retry-After: 5</c>; a read on a negotiation goes on.
    /// </summary>
    [Fact]
    public async Task T22_16_OnlyTheAllowancesReadUnreachable_GetProfileAndBudgetStatusAre503()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);

        _host.DownPeekKinds = new HashSet<string> { SpeedWindow.DoorwaySafetyKind };
        try
        {
            using (var profile = await InvokeAsync(deal.Buyer.Assistant, "get_profile"))
                await AssertUnavailableAsync(profile);
            using (var status = await deal.Buyer.Client.GetAsync("/budget/status"))
                await AssertUnavailableAsync(status);
            await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));
        }
        finally
        {
            _host.CountersUp();
        }

        await ReadOkAsync(deal.Buyer.Assistant, "get_profile");
    }

    // ---- T22-30: T18 at the doorway -----------------------------------------------------------

    [Fact]
    public async Task T22_30_TheDoorwaysCalls_AreCountedByT18AsBuilt_AndTheDoorwaysSubjectsFitTheTable()
    {
        await AwayFromMidnightAsync(_host);
        await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        var deal = await DealAsync(_host);
        var buyerId = await ParticipantIdAsync(_host, deal.Buyer.Sub);
        var keyId = await ListingTestHarness.ReadAsync(_host, db => db.ApiKeyCredentials.AsNoTracking()
            .Where(k => k.BotId == deal.Buyer.BotId).Select(k => k.Id).SingleAsync());
        await SpeedTestSupport.AwayFromWindowEdgeAsync(_host);

        int ChangesOf(List<SpeedWindow> rows) => rows.SingleOrDefault(w => w.Subject == buyerId.ToString("D"))?.Count ?? 0;
        int KeyOf(List<SpeedWindow> rows) => rows.SingleOrDefault(w => w.Subject == keyId.ToString("D"))?.Count ?? 0;

        var changesBefore = await SpeedTestSupport.CountersAsync(_host, SpeedWindow.ChangesKind);
        var keyBefore = await SpeedTestSupport.CountersAsync(_host, SpeedWindow.KeyKind);
        var changesStart = changesBefore.SingleOrDefault(w => w.Subject == buyerId.ToString("D"));
        var keyStart = keyBefore.SingleOrDefault(w => w.Subject == keyId.ToString("D"));

        await ReadOkAsync(deal.Buyer.Assistant, "get_profile");
        await ReadOkAsync(deal.Buyer.Assistant, "get_negotiation", Target(deal.Negotiation));

        // Each doorway call, a read included, is one of T18's changes of the participant and one
        // call of its key (5.5, item 2), within one window (compared by the row's window start).
        var changesAfter = await SpeedTestSupport.CountersAsync(_host, SpeedWindow.ChangesKind);
        var keyAfter = await SpeedTestSupport.CountersAsync(_host, SpeedWindow.KeyKind);
        var changesRow = changesAfter.Single(w => w.Subject == buyerId.ToString("D"));
        var keyRow = keyAfter.Single(w => w.Subject == keyId.ToString("D"));
        Assert.Equal(changesStart?.WindowStartedAt == changesRow.WindowStartedAt ? ChangesOf(changesBefore) + 2 : 2, ChangesOf(changesAfter));
        Assert.Equal(keyStart?.WindowStartedAt == keyRow.WindowStartedAt ? KeyOf(keyBefore) + 2 : 2, KeyOf(keyAfter));

        // The doorway's own rows: one per participant, one per negotiation side, each subject
        // within the table's 64 characters (a participant ID, 36; a negotiation and side, 34).
        var safety = await SpeedTestSupport.CountersAsync(_host, SpeedWindow.DoorwaySafetyKind);
        var safetyRow = Assert.Single(safety, w => w.Subject == buyerId.ToString("D"));
        Assert.Equal(36, safetyRow.Subject.Length);
        Assert.Equal(2, safetyRow.Count);
        var day = await SpeedTestSupport.CountersAsync(_host, SpeedWindow.DoorwayDayKind);
        var dayRow = Assert.Single(day, w => w.Subject.StartsWith(deal.Negotiation.ToString("N"), StringComparison.Ordinal));
        Assert.Equal(deal.Negotiation.ToString("N") + ":a", dayRow.Subject);
        Assert.Equal(34, dayRow.Subject.Length);
        Assert.Equal(1, dayRow.Count);
        Assert.All(safety.Concat(day), w => Assert.True(w.Subject.Length <= SpeedWindow.SubjectMax));
        Assert.All(safety.Concat(day), w => Assert.Equal(TimeSpan.Zero, w.WindowStartedAt.UtcDateTime.TimeOfDay));
    }
}
