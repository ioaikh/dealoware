using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Speed;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>T22e2: the daily call limit's host, a PostgreSQL database of its own (its settings change).</summary>
public sealed class DoorwayDailyHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_daily";
}

/// <summary>
/// T22e2: the safety limit's host, a PostgreSQL database of its own (its settings change), with
/// the statements that name a table seen (<see cref="Commands"/>) and the doorway's two counters
/// switched off on demand (<see cref="DoorwayCounterDown"/>), while T18's own counters still run.
/// </summary>
public sealed class DoorwaySafetyHost : DoorwayHost
{
    public CommandLog Commands { get; } = new();

    /// <summary>When true, every take or read of a doorway counter fails as an unreachable counter does.</summary>
    public bool DoorwayCounterDown { get; set; }

    /// <summary>The kinds whose takes fail as an unreachable counter does, the others running (review T22E2-C3).</summary>
    public IReadOnlySet<string> DownTakeKinds { get; set; } = new HashSet<string>();

    /// <summary>The kinds whose reads without adding fail as an unreachable counter does (review T22E2-C3).</summary>
    public IReadOnlySet<string> DownPeekKinds { get; set; } = new HashSet<string>();

    /// <summary>Every counter running again.</summary>
    public void CountersUp()
    {
        DoorwayCounterDown = false;
        DownTakeKinds = new HashSet<string>();
        DownPeekKinds = new HashSet<string>();
    }

    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_safety";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Slow, Commands];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
            services.AddSingleton<ISpeedCounter>(provider => new SwitchedCounter(provider.GetRequiredService<SpeedCounter>(), this)));
    }

    private sealed class SwitchedCounter(ISpeedCounter inner, DoorwaySafetyHost host) : ISpeedCounter
    {
        public long Statements => inner.Statements;

        public Task<IReadOnlyList<SpeedCount>> TakeAsync(IReadOnlyList<SpeedTake> takes, CancellationToken cancellationToken)
        {
            var down = host.DownTakeKinds;
            return takes.Any(t => (host.DoorwayCounterDown && SpeedWindow.IsDoorwayKind(t.Kind)) || down.Contains(t.Kind))
                ? throw new SpeedCounterUnavailableException("The test switched the doorway's counters off.")
                : inner.TakeAsync(takes, cancellationToken);
        }

        public Task<int> PeekAsync(string kind, string subject, int windowSeconds, CancellationToken cancellationToken)
            => (host.DoorwayCounterDown && SpeedWindow.IsDoorwayKind(kind)) || host.DownPeekKinds.Contains(kind)
                ? throw new SpeedCounterUnavailableException("The test switched the doorway's counters off.")
                : inner.PeekAsync(kind, subject, windowSeconds, cancellationToken);

        public Task<IReadOnlyDictionary<string, string>> ReadSettingsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
            => inner.ReadSettingsAsync(keys, cancellationToken);
    }
}

/// <summary>Collects, while armed, the text of every statement the engine's context sends.</summary>
public sealed class CommandLog : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> _texts = new();
    private volatile bool _armed;

    public void Start()
    {
        _texts.Clear();
        _armed = true;
    }

    public IReadOnlyList<string> Stop()
    {
        _armed = false;
        return _texts.ToArray();
    }

    private void Seen(DbCommand command)
    {
        if (_armed)
            _texts.Enqueue(command.CommandText);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Seen(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Seen(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Seen(command);
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// T22e2's shared steps for the doorway's two counted limits (task document 2.7, 2.9, 2.10): the
/// limits set through the console, the counts read from T18's table, the 429's checks, and the
/// wait away from a UTC midnight, so a test's day never changes under it.
/// </summary>
internal static class DoorwayLimitSupport
{
    public const string SafetyLimitText = "Your assistants have made the most doorway calls allowed today.";
    public const string DailyLimitText = "Your assistant has made the most calls allowed in this negotiation today.";

    /// <summary>
    /// The assistant setting <paramref name="key"/> set to <paramref name="value"/> through the
    /// console (its version check), and the host's clock moved a minute on so the engine reads it.
    /// </summary>
    public static Task SetLimitAsync(SpeedWebApplicationFactory host, string key, int value)
        => SetSettingAsync(host, Dealoware.Api.Admin.AdminEngineSettingsEndpoints.AssistantPaths[key], value);

    /// <summary>T18's search limit a minute per participant, set as <see cref="SetLimitAsync"/> sets an assistant setting.</summary>
    public static Task SetSearchLimitAsync(SpeedWebApplicationFactory host, int value)
        => SetSettingAsync(host, Dealoware.Api.Admin.AdminEngineSettingsEndpoints.SpeedPaths[Dealoware.Domain.Speed.SpeedLimit.ParticipantSearchesPerMinuteKey], value);

    private static async Task SetSettingAsync(SpeedWebApplicationFactory host, string path, int value)
    {
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        string etag;
        using (var read = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, path, session))
        {
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.StatusCode == HttpStatusCode.OK, $"{(int)read.StatusCode}: {text}");
            etag = read.Headers.ETag!.ToString();
            if (JsonDocument.Parse(text).RootElement.GetProperty("value").GetInt32() == value)
            {
                host.Clock.Move(TimeSpan.FromSeconds(61));
                return;
            }
        }

        using (var saved = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Patch, path, session,
                   body: $$"""{"value":{{value.ToString(CultureInfo.InvariantCulture)}}}""",
                   headers: new Dictionary<string, string> { ["If-Match"] = etag }))
        {
            var text = await saved.Content.ReadAsStringAsync();
            Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {text}");
        }

        host.Clock.Move(TimeSpan.FromSeconds(61));
    }

    /// <summary>Both counted limits set through the console.</summary>
    public static async Task SetLimitsAsync(SpeedWebApplicationFactory host, int daily, int safety)
    {
        await SetLimitAsync(host, AssistantSetting.DailyCallLimitKey, daily);
        await SetLimitAsync(host, AssistantSetting.SafetyLimitKey, safety);
    }

    /// <summary>The database's clock (SQLite's is the machine's), on any host.</summary>
    public static Task<DateTimeOffset> DatabaseNowAsync(WebApplicationFactory<Program> host)
        => ListingTestHarness.ReadAsync(host, async db => db.Database.IsNpgsql()
            ? (await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT now() AS \"Value\"").ToListAsync()).Single()
            : DateTimeOffset.UtcNow);

    /// <summary>
    /// Waits, when the UTC day on the database's clock has less than <paramref name="secondsLeft"/>
    /// to run, until the next day has begun, so the counts a test reads stay in one day.
    /// </summary>
    public static async Task AwayFromMidnightAsync(WebApplicationFactory<Program> host, int secondsLeft = 240)
    {
        var now = await DatabaseNowAsync(host);
        var left = SecondsToMidnight(now);
        if (left < secondsLeft)
            await Task.Delay(TimeSpan.FromSeconds(left + 2));
    }

    public static double SecondsToMidnight(DateTimeOffset now)
        => (new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1) - now).TotalSeconds;

    /// <summary>The participant's ID, from its sub.</summary>
    public static Task<Guid> ParticipantIdAsync(WebApplicationFactory<Program> host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.Participants.AsNoTracking().Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());

    /// <summary>The participant's safety count today, read without adding.</summary>
    public static Task<int> SafetyCountAsync(SpeedWebApplicationFactory host, Guid participantId)
        => host.Counter.PeekAsync(SpeedWindow.DoorwaySafetyKind, SpeedWindow.DoorwaySafetySubject(participantId), SpeedWindow.DaySeconds, CancellationToken.None);

    /// <summary>The side's daily count on the negotiation today, read without adding.</summary>
    public static Task<int> DailyCountAsync(SpeedWebApplicationFactory host, Guid negotiation, string side)
        => host.Counter.PeekAsync(SpeedWindow.DoorwayDayKind, SpeedWindow.DoorwayDaySubject(negotiation, side), SpeedWindow.DaySeconds, CancellationToken.None);

    /// <summary>Whether any doorway-day row names the negotiation, on either side.</summary>
    public static Task<bool> AnyDailyRowAsync(WebApplicationFactory<Program> host, Guid negotiation)
    {
        var prefix = negotiation.ToString("N") + ":";
        return ListingTestHarness.ReadAsync(host, db => db.SpeedWindows.AsNoTracking()
            .AnyAsync(w => w.Kind == SpeedWindow.DoorwayDayKind && w.Subject.StartsWith(prefix)));
    }

    /// <summary>
    /// A 429 of a counted limit: the doorway's refusal shape with its reason and text, and
    /// <c>Retry-After</c> the seconds to the next UTC midnight on the database's clock.
    /// </summary>
    public static async Task AssertLimitedAsync(WebApplicationFactory<Program> host, HttpResponseMessage response, string reason, string text)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.TooManyRequests, $"{(int)response.StatusCode} {body}");
        var answer = JsonDocument.Parse(body).RootElement;
        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Equal("refused", answer.GetProperty("outcome").GetString());
        Assert.Equal(reason, answer.GetProperty("reason").GetString());
        Assert.Equal("REFUSED", answer.GetProperty("errorCode").GetString());
        Assert.Equal(text, answer.GetProperty("errorMessage").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("toolResult").ValueKind);

        var seconds = response.Headers.RetryAfter!.Delta!.Value.TotalSeconds;
        Assert.InRange(seconds, 1, SpeedWindow.DaySeconds);
        var expected = SecondsToMidnight(await DatabaseNowAsync(host));
        Assert.InRange(seconds, expected - 120, expected + 120);
    }

    public static Task AssertSafetyLimitedAsync(WebApplicationFactory<Program> host, HttpResponseMessage response)
        => AssertLimitedAsync(host, response, "safetyLimit", SafetyLimitText);

    public static Task AssertDailyLimitedAsync(WebApplicationFactory<Program> host, HttpResponseMessage response)
        => AssertLimitedAsync(host, response, "dailyLimit", DailyLimitText);

    /// <summary>T18's 503 when a counter cannot be reached: <c>Retry-After: 5</c> and its one member.</summary>
    public static async Task AssertUnavailableAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{(int)response.StatusCode} {text}");
        Assert.Equal(5, (int)response.Headers.RetryAfter!.Delta!.Value.TotalSeconds);
        Assert.Equal("{\"error\":\"Try again shortly.\"}", text);
    }

    /// <summary>Every event staged for the participant's safety limit (named by its actor), oldest first.</summary>
    public static async Task<List<Dealoware.Domain.Events.EngineEvent>> SafetyEventsAsync(WebApplicationFactory<Program> host, string sub)
        => (await ListingTestHarness.ReadAsync(host, db => db.EngineEvents.AsNoTracking()
                .Where(e => e.Type == Dealoware.Domain.Events.EngineEvent.DoorwayStopped
                            && e.Reason == Dealoware.Domain.Events.EngineEvent.ReasonSafetyLimit
                            && e.ActorSub == sub)
                .ToListAsync()))
            .OrderBy(e => e.Sequence).ToList();
}
