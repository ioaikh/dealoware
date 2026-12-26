using System.Diagnostics;
using System.Net;
using System.Reflection;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.FieldChecks;
using Dealoware.Infrastructure.Speed;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-22 (E1.8, PRD decision 88, task document 2.4, "Limits"): what keeps an outside service from
/// slowing or stopping the engine, and from costing more than the operator allows: the time, the
/// pause after five failures in a row of several callers, the daily cap over all copies, one participant's share of it,
/// and no call for a write that will be refused anyway. The counts are the engine's own, in the
/// database. The size of a call is <c>FieldCheckRunnerTests</c>'. Runs on SQLite, and in the
/// PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class FieldCheckLimitTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private const string Ana = "participant:0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string Ben = "participant:7c9e6679-7425-40de-944b-e07fc1f90ae7";
    private const string Cleo = "participant:16fd2706-8baf-433b-82eb-8c7fada847da";
    private const string Dan = "participant:6fa459ea-ee8a-4ca4-894e-db77e160355e";

    private static readonly OutsideFieldText[] Texts =
    [
        new(0, FieldKinds.Subject, "zyxwtext lamp"),
        new(1, FieldKinds.Description, "zyxwtext, made of brass")
    ];

    private static readonly TimeSpan Plenty = TimeSpan.FromSeconds(30);

    private readonly FieldCheckHost _host;
    private readonly CollectingLoggerProvider _logs = new();
    private readonly MovableClock _clock = new();
    private readonly List<SpeedCounter> _counters = [];

    public FieldCheckLimitTests(FieldCheckHost host)
    {
        _host = host;
    }

    public async Task InitializeAsync()
    {
        await ResetAsync(_host);
        await ClearCountsAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var counter in _counters)
            await counter.DisposeAsync();
        await InitializeAsync();
    }

    private Task<int> ClearCountsAsync()
    {
        string[] kinds = [SpeedWindow.FieldCheckDayKind, SpeedWindow.FieldCheckWhoKind];
        return ReadAsync(_host, db => db.SpeedWindows.Where(w => kinds.Contains(w.Kind)).ExecuteDeleteAsync());
    }

    /// <summary>A service in the test's hands: it counts its calls and answers as the test says.</summary>
    private sealed class FakeProvider(string name) : IFieldCheckProvider
    {
        private int _calls;

        public string Name => name;

        public int Calls => Volatile.Read(ref _calls);

        public Func<CancellationToken, Task<ProviderAnswer>> Answers { get; set; } = _ => Task.FromResult(Good());

        public static ProviderAnswer Good(string outcome = ProviderAnswer.Answered)
            => new([FieldFinding.Allow(FieldCheckReasons.Fits), FieldFinding.Deny(FieldCheckReasons.WrongKind)], "a-model", 210, 9, outcome);

        public Task<ProviderAnswer> AskAsync(IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Answers(cancellationToken);
        }
    }

    /// <summary>A counter whose database cannot be reached, or never answers.</summary>
    private sealed class DownCounter(bool hangs) : ISpeedCounter
    {
        public long Statements => 0;

        public Task<IReadOnlyList<SpeedCount>> TakeAsync(IReadOnlyList<SpeedTake> takes, CancellationToken cancellationToken)
            => hangs
                ? new TaskCompletionSource<IReadOnlyList<SpeedCount>>().Task
                : throw new SpeedCounterUnavailableException("The counter cannot be reached.");

        public Task<int> PeekAsync(string kind, string subject, int windowSeconds, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> ReadSettingsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    /// <summary>One copy's adapter over the service: its own pause, and a counter of its own on the shared database.</summary>
    private OutsideFieldCheck Copy(FakeProvider provider, ISpeedCounter? counter = null)
    {
        if (counter is null)
        {
            var own = new SpeedCounter(_host.Services.GetRequiredService<IServiceScopeFactory>());
            _counters.Add(own);
            counter = own;
        }

        var factory = LoggerFactory.Create(l => l.AddProvider(_logs));
        return new OutsideFieldCheck(
            provider, counter, new FieldCheckWarnings(_clock, factory.CreateLogger<FieldCheckWarnings>()), _clock, factory.CreateLogger<OutsideFieldCheck>());
    }

    private static OutsideFieldCall Call(string? who = Ana, int cap = 1_000, TimeSpan? time = null)
        => new(Texts, AskAboutContactDetails: true, who, cap, time ?? Plenty);

    private static async Task<string> ReasonAsync(OutsideFieldCheck copy, OutsideFieldCall call)
    {
        var answer = await copy.AskAsync(call, CancellationToken.None);
        Assert.Equal(Texts.Length, answer.Findings.Count);
        var reasons = answer.Findings.Select(f => f.Reason).ToList();
        if (reasons.SequenceEqual([FieldCheckReasons.Fits, FieldCheckReasons.WrongKind]))
            return "answered";
        Assert.All(answer.Findings, f => Assert.Equal(FieldAnswer.NotSure, f.Answer));
        return Assert.Single(reasons.Distinct());
    }

    private Task<Dictionary<string, int>> CountsAsync() => ReadAsync(_host, db => db.SpeedWindows.AsNoTracking()
        .Where(w => w.Kind == SpeedWindow.FieldCheckDayKind || w.Kind == SpeedWindow.FieldCheckWhoKind)
        .ToDictionaryAsync(w => w.Kind + " " + w.Subject, w => w.Count));

    private static string Day(string adapter) => "field-check-day " + adapter;

    private static string Who(string sub) => "field-check-who " + sub.Split(':')[1];

    // ---- Time ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_22_AServiceThatDoesNotAnswerInTime_IsNotSure_AndNoTimeLeftMeansNoCall()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Jev);
        var copy = Copy(provider);
        // The first call of a counter makes its data source; it is no part of the time measured here.
        Assert.Equal("answered", await ReasonAsync(copy, Call()));

        // One that never answers and does not listen to the limit either.
        provider.Answers = _ => new TaskCompletionSource<ProviderAnswer>().Task;
        var watch = Stopwatch.StartNew();
        Assert.Equal(FieldCheckReasons.Timeout, await ReasonAsync(copy, Call(time: TimeSpan.FromSeconds(2))));
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(20));

        var counted = await CountsAsync();
        Assert.Equal(FieldCheckReasons.Timeout, await ReasonAsync(copy, Call(time: TimeSpan.Zero)));
        Assert.Equal(FieldCheckReasons.Timeout, await ReasonAsync(copy, Call(time: TimeSpan.FromMilliseconds(-3))));
        Assert.Equal(2, provider.Calls);
        Assert.Equal(counted, await CountsAsync());
    }

    /// <summary>Two services that never answer: the write goes on after its two seconds for both, and the end rule decides.</summary>
    [Fact]
    public async Task T61_22_TwoSlowServices_HoldAWriteForItsTwoSecondsOnly()
    {
        var services = new FakeServices { Answer = async (_, limit) => { await Task.Delay(Timeout.Infinite, limit); throw new UnreachableException(); } };
        await using var copy = WithKeys(_host, services);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Jev), Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.JevKey, FieldCheckSetting.On);
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = ClientOf(copy, await RegisterAsync(_host, "owner"));

        var watch = Stopwatch.StartNew();
        var listing = await CreateAsync(owner, Body());
        // At least both limits together, and far from what a client library's own limit and second tries would take.
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(25));
        Assert.Equal("Held", listing.GetProperty("status").GetString());
        var reason = Assert.Single(await HoldsAsync(_host, listing.GetProperty("id").GetGuid())).Reason;
        Assert.Contains(reason, new[] { FieldCheckReasons.Timeout, FieldCheckReasons.Error });
        // One request each at most: no second try.
        Assert.InRange(services.Sent.Count(s => s.IsJev), 0, 1);
        Assert.InRange(services.Sent.Count(s => !s.IsJev), 0, 1);
    }

    // ---- The pause -------------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_22_AfterFiveFailuresInARow_TheServiceIsLeftAloneForAMinute_OnThatCopy()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Jev) { Answers = _ => throw FieldCheckProviderException.OfStatus(529) };
        var copy = Copy(provider);
        string[] callers = [Ana, Ben, Cleo, Ana, Ben];
        foreach (var who in callers.Take(4))
            Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(who)));

        // One answer ends the row, so the next four failures are not the fifth.
        provider.Answers = _ => Task.FromResult(FakeProvider.Good());
        Assert.Equal("answered", await ReasonAsync(copy, Call()));
        provider.Answers = _ => throw new HttpRequestException("zyxwtext");
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(callers[i - 1])));
            Assert.Equal(5 + i, provider.Calls);
        }

        // Paused: not asked and not counted, also once the service works again, until the minute is over.
        provider.Answers = _ => Task.FromResult(FakeProvider.Good());
        var counted = await CountsAsync();
        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call()));
        _clock.Move(TimeSpan.FromSeconds(55));
        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call()));
        Assert.Equal(10, provider.Calls);
        Assert.Equal(counted, await CountsAsync());

        // Another copy has a row of failures of its own.
        Assert.Equal("answered", await ReasonAsync(Copy(provider), Call()));

        // After it one call: a failure of a caller who had none pauses the service again at once, an answer opens it.
        _clock.Move(TimeSpan.FromSeconds(6));
        provider.Answers = _ => throw FieldCheckProviderException.OfStatus(500);
        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(Dan)));
        Assert.Equal(12, provider.Calls);
        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call()));
        Assert.Equal(12, provider.Calls);
        _clock.Move(TimeSpan.FromSeconds(61));
        provider.Answers = _ => Task.FromResult(FakeProvider.Good());
        Assert.Equal("answered", await ReasonAsync(copy, Call()));
        Assert.Equal("answered", await ReasonAsync(copy, Call()));
    }

    /// <summary>
    /// What fails can be the sender's own text, such as one too long for the time. However often one
    /// participant's calls fail, the others are still asked for; two of them pause nothing either.
    /// </summary>
    [Fact]
    public async Task T61_22_OneParticipantsFailures_TurnTheServiceOffForNobody()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Model);
        var copy = Copy(provider);
        for (var i = 1; i <= 12; i++)
        {
            provider.Answers = _ => throw FieldCheckProviderException.OfStatus(500);
            Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call()));
            Assert.Equal(i, provider.Calls);
        }

        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(Ben)));
        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(Ben)));
        provider.Answers = _ => Task.FromResult(FakeProvider.Good());
        Assert.Equal("answered", await ReasonAsync(copy, Call(Ben)));
        Assert.Equal(15, provider.Calls);
    }

    /// <summary>The third caller starts the pause, the operator being one; those who are in the row already do not renew it.</summary>
    [Fact]
    public async Task T61_22_AfterAPause_TheSameCallersFailures_DoNotRenewIt()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Model) { Answers = _ => throw FieldCheckProviderException.OfStatus(500) };
        var copy = Copy(provider);
        async Task FailsAsync(string? who, bool asked)
        {
            var calls = provider.Calls;
            Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(who)));
            Assert.Equal(calls + (asked ? 1 : 0), provider.Calls);
        }

        for (var i = 0; i < 5; i++)
            await FailsAsync(Ana, asked: true);
        await FailsAsync(Ben, asked: true);
        await FailsAsync(who: null, asked: true);
        await FailsAsync(Dan, asked: false);

        _clock.Move(TimeSpan.FromSeconds(61));
        foreach (var who in new[] { Ana, Ana, Ben, null, Ana, Ben })
            await FailsAsync(who, asked: true);

        // Someone new meets the failure too: the service is still down, and is left alone again.
        await FailsAsync(Dan, asked: true);
        await FailsAsync(Cleo, asked: false);
        _clock.Move(TimeSpan.FromSeconds(61));
        await FailsAsync(Dan, asked: true);

        // An answer ends the row for all of them: it takes five failures of three callers again.
        provider.Answers = _ => Task.FromResult(FakeProvider.Good());
        Assert.Equal("answered", await ReasonAsync(copy, Call(Cleo)));
        provider.Answers = _ => throw FieldCheckProviderException.OfStatus(500);
        foreach (var who in new[] { Ana, Ben, Cleo, Dan, Ana })
            await FailsAsync(who, asked: true);
        await FailsAsync(Ben, asked: false);
    }

    /// <summary>A model that stopped early, and a caller who left, say nothing about the service.</summary>
    [Fact]
    public async Task T61_22_AnEarlyStop_AndACallerWhoLeft_AreNoFailuresOfTheService()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Model) { Answers = _ => Task.FromResult(FakeProvider.Good("stopped:refusal")) };
        var copy = Copy(provider);
        string[] callers = [Ana, Ben, Cleo];
        for (var i = 0; i < 6; i++)
            Assert.Equal("answered", await ReasonAsync(copy, Call(callers[i % 3])));

        provider.Answers = async limit => { await Task.Delay(Timeout.Infinite, limit); return FakeProvider.Good(); };
        for (var i = 0; i < 6; i++)
        {
            using var left = new CancellationTokenSource();
            var asking = copy.AskAsync(Call(callers[i % 3]), left.Token);
            while (provider.Calls < 7 + i)
                await Task.Delay(5);
            await left.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        }

        provider.Answers = _ => Task.FromResult(FakeProvider.Good());
        Assert.Equal("answered", await ReasonAsync(copy, Call()));
        Assert.Equal(13, provider.Calls);
    }

    // ---- The daily cap -----------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_22_TheDailyCap_HoldsOverTwoCopies_AndForEachServiceOnItsOwn()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Jev);
        var (one, two) = (Copy(provider), Copy(provider));
        // Ten at once from both, at a cap of four: four calls, whoever is first.
        var reasons = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => ReasonAsync(i % 2 == 0 ? one : two, Call(who: null, cap: 4))));
        Assert.Equal(4, provider.Calls);
        Assert.Equal((4, 6), (reasons.Count(r => r == "answered"), reasons.Count(r => r == FieldCheckReasons.Capped)));

        var model = new FakeProvider(FieldCheckAdapters.Model);
        Assert.Equal("answered", await ReasonAsync(Copy(model), Call(who: null, cap: 4)));

        // The operator raises the cap: the next call goes. At 0 none does, and nothing is counted.
        Assert.Equal(10, (await CountsAsync())[Day("jev")]);
        Assert.Equal("answered", await ReasonAsync(two, Call(who: null, cap: 11)));
        Assert.Equal(FieldCheckReasons.Capped, await ReasonAsync(one, Call(cap: 0)));
        Assert.Equal(5, provider.Calls);
        Assert.Equal(new Dictionary<string, int> { [Day("jev")] = 11, [Day("model")] = 1 }, await CountsAsync());
    }

    /// <summary>A day row that the hourly clean-up took after two hours would start the day again.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(12)]
    [InlineData(23)]
    public async Task T61_22_TheCleanUp_LeavesTheDaysCounts_SoTheCapStillRefuses(int hours)
    {
        var provider = new FakeProvider(FieldCheckAdapters.Jev);
        var copy = Copy(provider);
        Assert.Equal("answered", await ReasonAsync(copy, Call(cap: 1)));
        var windows = await ReadAsync(_host, db => db.SpeedWindows.AsNoTracking()
            .Where(w => w.Kind == SpeedWindow.FieldCheckDayKind || w.Kind == SpeedWindow.FieldCheckWhoKind).ToListAsync());
        Assert.Equal(2, windows.Count);
        var started = Assert.Single(windows.Select(w => w.WindowStartedAt).Distinct());
        Assert.Equal(TimeSpan.Zero, started.ToUniversalTime().TimeOfDay);

        await ReadAsync(_host, db => SpeedCleanup.RunOnceAsync(db, started.AddHours(hours), CancellationToken.None));
        Assert.Equal(2, (await CountsAsync()).Count);
        Assert.Equal(FieldCheckReasons.Capped, await ReasonAsync(copy, Call(cap: 1)));
        Assert.Equal(1, provider.Calls);

        // Two days after the window's start both rows go.
        await ReadAsync(_host, db => SpeedCleanup.RunOnceAsync(db, started.AddDays(2).AddSeconds(1), CancellationToken.None));
        Assert.Empty(await CountsAsync());
    }

    // ---- One participant's share ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 10)]
    [InlineData(100, 10)]
    [InlineData(200, 10)]
    [InlineData(220, 11)]
    [InlineData(1_000, 50)]
    [InlineData(100_000, 5_000)]
    public void T61_22_AShare_IsATwentiethOfTheCap_AndAtLeastTen(int cap, int share)
        => Assert.Equal(share, OutsideFieldCheck.ShareOf(cap));

    [Fact]
    public async Task T61_22_OneParticipantPastTheShare_UsesNothingOfThePlatformsDay_AndNothingOfAnothers()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Jev);
        var (one, two) = (Copy(provider), Copy(provider));
        for (var i = 0; i < 10; i++)
            Assert.Equal("answered", await ReasonAsync(i % 2 == 0 ? one : two, Call(cap: 100)));
        for (var i = 0; i < 5; i++)
            Assert.Equal(FieldCheckReasons.Capped, await ReasonAsync(two, Call(cap: 100)));
        Assert.Equal(10, provider.Calls);

        Assert.Equal("answered", await ReasonAsync(one, Call(Ben, cap: 100)));
        // The operator's own edit has no share; it takes from the day alone.
        Assert.Equal("answered", await ReasonAsync(one, Call(who: null, cap: 100)));
        Assert.Equal(
            new Dictionary<string, int> { [Day("jev")] = 12, [Who(Ana)] = 15, [Who(Ben)] = 1 },
            await CountsAsync());
    }

    // ---- The counter -----------------------------------------------------------------------------------------------

    /// <summary>What cannot be counted is not asked; it is no failure of the service, so nothing pauses.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T61_22_WithTheCounterDown_NoCallIsMade(bool hangs)
    {
        var provider = new FakeProvider(FieldCheckAdapters.Jev);
        var copy = Copy(provider, new DownCounter(hangs));
        string[] callers = [Ana, Ben, Cleo];
        for (var i = 0; i < 6; i++)
            Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call(callers[i % 3], time: hangs ? TimeSpan.FromMilliseconds(50) : Plenty)));
        Assert.Equal(0, provider.Calls);
        Assert.Contains(_logs.Lines, l => l.Contains("The adapter jev failed (counter)", StringComparison.Ordinal));
    }

    // ---- A write that will be refused anyway --------------------------------------------------------------------------

    [Fact]
    public async Task T61_22_ACreateAtTheListingLimit_AndAStartOnAPausedListing_MakeNoCall()
    {
        var services = new FakeServices();
        await using var copy = WithKeys(_host, services);
        foreach (var kind in FieldKinds.All)
            await SetChainAsync(_host, kind, FieldCheckEndRules.Refuse, TermsStep, Step(FieldCheckAdapters.Jev));
        await SetAsync(_host, FieldCheckSetting.JevKey, FieldCheckSetting.On);
        var party = await RegisterAsync(_host, "owner");
        await ReadAsync(_host, db => db.Participants.Where(p => p.Sub == party.Sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ListingLimitOverride, 1)));
        var owner = ClientOf(copy, party);

        var listing = await CreateIdAsync(owner, Body(intent: "hand down"));
        Assert.Single(services.Sent);
        // At the limit: T10's own refusal, and not the end rule's, which would refuse these texts.
        using (var refused = await PostJsonAsync(owner, "/artifacts", Body()))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Single(services.Sent);

        var buyer = ClientOf(copy, await RegisterAsync(_host, "buyer"));
        using (var started = await NegotiationStartHelper.StartAsync(buyer, listing, "share for a while"))
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        Assert.Equal(2, services.Sent.Count);
        await MoveOkAsync(owner, listing, "pause");
        using (var refused = await NegotiationStartHelper.StartAsync(buyer, listing, "share for a while"))
        {
            var text = await refused.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.DoesNotContain("callerIntent", text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(2, services.Sent.Count);
    }

    /// <summary>
    /// T24: a start on a listing whose owner is suspended, or has blocked the caller, is refused in the
    /// words of a paused listing. Its intent is not sent either, and neither the end rule nor a slower
    /// answer tells the three apart. After the unblock the same start is asked about and made.
    /// </summary>
    [Fact]
    public async Task T61_22_AStartOnASuspendedOwnersListing_AndABlockedPersonsStart_MakeNoCall()
    {
        var services = new FakeServices();
        await using var copy = WithKeys(_host, services);
        await SetChainAsync(_host, FieldKinds.Intent, FieldCheckEndRules.Refuse, TermsStep, Step(FieldCheckAdapters.Jev));
        await SetAsync(_host, FieldCheckSetting.JevKey, FieldCheckSetting.On);
        var party = await RegisterAsync(_host, "owner");
        var owner = ClientOf(copy, party);
        var listing = await CreateIdAsync(owner, Body(intent: "hand down"));
        var buyerParty = await RegisterAsync(_host, "buyer");
        var buyer = ClientOf(copy, buyerParty);
        var sent = services.Sent.Count;

        async Task AssertRefusedUnsentAsync()
        {
            using var refused = await NegotiationStartHelper.StartAsync(buyer, listing, "share for a while");
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, Dealoware.Api.Endpoints.NegotiationEndpoints.ListingNotTakingNegotiations);
            Assert.Equal(sent, services.Sent.Count);
        }

        await SuspensionTestSupport.SuspendAsync(_host, party.Sub);
        await AssertRefusedUnsentAsync();
        await SuspensionTestSupport.ReinstateAsync(_host, party.Sub);

        using (var blocked = await PostJsonAsync(party.Client, "/blocks", $$"""{"participantId":"{{buyerParty.Sub}}"}"""))
            Assert.Equal(HttpStatusCode.Created, blocked.StatusCode);
        await AssertRefusedUnsentAsync();
        using (var lifted = await party.Client.DeleteAsync($"/blocks/{buyerParty.Sub}"))
            Assert.Equal(HttpStatusCode.NoContent, lifted.StatusCode);

        using (var started = await NegotiationStartHelper.StartAsync(buyer, listing, "share for a while"))
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        Assert.Equal(sent + 1, services.Sent.Count);
    }

    /// <summary>
    /// The write would have been refused when that was asked, so its texts were not checked in full; by
    /// the transaction it would not be. It is not stored unchecked: 409, and the same request again is
    /// checked and goes.
    /// </summary>
    [Fact]
    public async Task T61_22_AWriteThatIsNoLongerRefused_ButWasNotChecked_IsNotStored()
    {
        var services = new FakeServices();
        var stale = new StaleReads();
        await using var copy = WithKeys(_host, services).WithWebHostBuilder(b => b.ConfigureTestServices(s => stale.PutInFrontOf(s)));
        foreach (var kind in FieldKinds.All)
            await SetChainAsync(_host, kind, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Jev));
        await SetAsync(_host, FieldCheckSetting.JevKey, FieldCheckSetting.On);
        var party = await RegisterAsync(_host, "owner");
        var owner = ClientOf(copy, party);

        stale.Next = nameof(IArtifactRepository.CountTowardListingLimitAsync);
        using (var response = await PostJsonAsync(owner, "/artifacts", Body()))
            await AssertEngineWriteConflictAsync(response);
        Assert.Null(stale.Next);
        Assert.Equal(0, await ReadAsync(_host, db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == party.Sub)));
        Assert.Empty(services.Sent);
        var listing = await CreateIdAsync(owner, Body(intent: "hand down"));
        Assert.Single(services.Sent);

        var buyer = ClientOf(copy, await RegisterAsync(_host, "buyer"));
        stale.Next = nameof(IArtifactRepository.TakesStartOfAsync);
        using (var response = await NegotiationStartHelper.StartAsync(buyer, listing, "share for a while"))
            await AssertEngineWriteConflictAsync(response);
        Assert.Null(stale.Next);
        Assert.Equal(0, await NegotiationCountAsync(_host, listing));
        Assert.Single(services.Sent);
        await NegotiationStartHelper.StartIdAsync(buyer, listing, "share for a while");
        Assert.Equal(2, services.Sent.Count);
    }

    /// <summary>The engine's listing store, whose next call of one read answers as it was a moment ago: at the limit, or not active.</summary>
    private sealed class StaleReads
    {
        public string? Next { get; set; }

        public void PutInFrontOf(IServiceCollection services)
        {
            var built = services.Last(d => d.ServiceType == typeof(IArtifactRepository));
            services.Remove(built);
            services.Add(new ServiceDescriptor(
                typeof(IArtifactRepository),
                provider =>
                {
                    var proxy = DispatchProxy.Create<IArtifactRepository, Proxy>();
                    ((Proxy)(object)proxy).Set(this, (IArtifactRepository)(built.ImplementationFactory?.Invoke(provider)
                        ?? ActivatorUtilities.CreateInstance(provider, built.ImplementationType!)));
                    return proxy;
                },
                built.Lifetime));
        }

        public class Proxy : DispatchProxy
        {
            private StaleReads _reads = null!;
            private IArtifactRepository _built = null!;

            internal void Set(object reads, IArtifactRepository built) => (_reads, _built) = ((StaleReads)reads, built);

            protected override object? Invoke(MethodInfo? method, object?[]? args)
            {
                if (method!.Name == _reads.Next)
                {
                    _reads.Next = null;
                    return method.Name == nameof(IArtifactRepository.CountTowardListingLimitAsync) ? Task.FromResult(1_000_000) : Task.FromResult(false);
                }

                return method.Invoke(_built, args);
            }
        }
    }

    // ---- The log -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_22_EachCall_WritesOneLine_WithNoTextNoWordAndNoParticipant()
    {
        var provider = new FakeProvider(FieldCheckAdapters.Model);
        var copy = Copy(provider);
        Assert.Equal("answered", await ReasonAsync(copy, Call()));
        provider.Answers = _ => throw new InvalidOperationException("zyxwtext");
        Assert.Equal(FieldCheckReasons.Error, await ReasonAsync(copy, Call()));

        var lines = _logs.Lines.Where(l => l.Contains("[FieldCheck]", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, lines.Count);
        Assert.Matches(
            @"\|Information\|\[FieldCheck\] Asked model: answered; kinds description 1, subject 1; answers fits 1, wrong-kind 1; \d+ ms; 210 tokens in, 9 out\.\|",
            lines[0]);
        Assert.Contains("|Warning|[FieldCheck] The adapter model failed (InvalidOperationException); its texts are not sure.", lines[1], StringComparison.Ordinal);
        Assert.Matches(@"Asked model: InvalidOperationException; .*; answers error 2; \d+ ms; 0 tokens in, 0 out\.", lines[2]);
        Assert.DoesNotContain(lines, l => l.Contains("zyxwtext", StringComparison.Ordinal) || l.Contains(Ana.Split(':')[1], StringComparison.Ordinal));
    }
}
