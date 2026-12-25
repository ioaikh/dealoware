using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22e2 (task document 2.7, 2.10, 2.12; E5.7, E6.4): the doorway's two counters on T18's table,
/// each taken by one statement outside any transaction (<see cref="ISpeedCounter.TakeAsync"/>),
/// in place of the Stage C usage counter.
/// <list type="bullet">
/// <item><b>The safety limit</b>: a participant's doorway calls in a UTC day, all tools and all its
/// assistant keys (kind <c>doorway-safety</c>, subject the participant's ID), taken in the handler
/// once the body names a tool, before anything else is checked; for <c>list_artifacts</c>, T18's
/// search counter in the same statement (point J). Past it, 429 <c>safetyLimit</c> until the next
/// UTC midnight, and the participant is told once a day.</item>
/// <item><b>The daily call limit</b>: a side's assistant's doorway calls on one negotiation in a
/// UTC day (kind <c>doorway-day</c>, subject <c>{negotiationId:N}:{side}</c>), taken once the
/// target is found and, for a move, after T16's replay. Past it, 429 <c>dailyLimit</c> until the
/// next UTC midnight, and that side's owner is told once a day.</item>
/// </list>
/// A counter that cannot be reached refuses the call as T18 does (503, <c>Retry-After: 5</c>,
/// <c>{"error":"Try again shortly."}</c>): the engine fails closed (NFR-8). Each limit is read
/// with T18's speed settings, at most a minute old (2.9).
/// </summary>
public sealed class DoorwayLimits
{
    public const string SafetyLimitReason = "safetyLimit";
    public const string DailyLimitReason = "dailyLimit";

    public const string SafetyLimitText = "Your assistants have made the most doorway calls allowed today.";
    public const string DailyLimitText = "Your assistant has made the most calls allowed in this negotiation today.";

    private const string DedupeIndex = EngineEvent.DedupeIndexName;

    private readonly ISpeedCounter _counter;
    private readonly AssistantSettings _assistantSettings;
    private readonly SpeedSettings _speedSettings;
    private readonly INegotiationRepository _negotiations;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly IEngineEventLog _eventLog;
    private readonly DealowareDbContext _db;
    private readonly ILogger _logger;

    public DoorwayLimits(
        ISpeedCounter counter,
        AssistantSettings assistantSettings,
        SpeedSettings speedSettings,
        INegotiationRepository negotiations,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        DealowareDbContext db,
        ILoggerFactory loggerFactory)
    {
        _counter = counter;
        _assistantSettings = assistantSettings;
        _speedSettings = speedSettings;
        _negotiations = negotiations;
        _unitOfWork = unitOfWork;
        _eventLog = eventLog;
        _db = db;
        _logger = loggerFactory.CreateLogger(Endpoints.AssistantEndpoints.DoorwayLogCategory);
    }

    /// <summary>T18's answer when a counter cannot be reached (3.4): 503, <c>Retry-After: 5</c>.</summary>
    public static ToolRefusal Unavailable { get; } = ToolRefusal.WithText(
        StatusCodes.Status503ServiceUnavailable,
        Speed.SpeedLimitMiddleware.Unavailable) with { Wait = TimeSpan.FromSeconds(Speed.SpeedLimitMiddleware.UnavailableRetryAfterSeconds) };

    /// <summary>The 429 of a counted limit: its reason, its fixed text, <c>Retry-After</c> to the next UTC midnight.</summary>
    public static ToolRefusal Limited(string reason, string text, int secondsLeft)
        => new(reason, StatusCodes.Status429TooManyRequests, text, TimeSpan.FromSeconds(Math.Max(1, secondsLeft)), ToolRefusal.RefusedCode);

    /// <summary>
    /// What the safety count decided: nothing (the call goes on), the doorway's refusal (the safety
    /// limit, or the counter unreachable), or T18's search limit, answered as T18 answers a search.
    /// </summary>
    public sealed record SafetyTake(ToolRefusal? Refusal, int? SearchRetryAfterSeconds)
    {
        public static SafetyTake Passed { get; } = new(null, null);
    }

    /// <summary>
    /// The safety counter of <paramref name="participantId"/>, and T18's search counter for a
    /// search (<paramref name="search"/>), in one statement. Past the safety limit (checked first):
    /// 429 <c>safetyLimit</c>, and the participant told once a day; else past the search limit:
    /// T18's 429.
    /// </summary>
    public async Task<SafetyTake> TakeSafetyAsync(Guid participantId, string sub, bool search, CancellationToken cancellationToken)
    {
        var safety = new SpeedTake(SpeedWindow.DoorwaySafetyKind, SpeedWindow.DoorwaySafetySubject(participantId), SpeedWindow.DaySeconds);
        var takes = new List<SpeedTake> { safety };
        if (search)
            takes.Add(new SpeedTake(SpeedWindow.SearchesKind, participantId.ToString("D"), Speed.SpeedLimitMiddleware.MinuteSeconds));

        int safetyLimit;
        int searchLimit;
        IReadOnlyList<SpeedCount> counts;
        try
        {
            safetyLimit = (await _assistantSettings.LimitsAsync(cancellationToken)).SafetyLimit;
            searchLimit = (await _speedSettings.CurrentAsync(cancellationToken)).SearchesPerMinute;
            counts = await _counter.TakeAsync(takes, cancellationToken);
        }
        catch (SpeedCounterUnavailableException exception)
        {
            LogUnavailable(exception);
            return new SafetyTake(Unavailable, null);
        }

        var safetyCount = counts.Single(c => c.Kind == safety.Kind && c.Subject == safety.Subject);
        if (safetyCount.Count > safetyLimit)
        {
            await TellSafetyAsync(participantId, sub, DateOnly.FromDateTime(safetyCount.WindowStartedAt.UtcDateTime), cancellationToken);
            return new SafetyTake(Limited(SafetyLimitReason, SafetyLimitText, safetyCount.SecondsLeft), null);
        }

        if (search && counts.Single(c => c.Kind == SpeedWindow.SearchesKind) is { } searches && searches.Count > searchLimit)
            return new SafetyTake(null, searches.SecondsLeft);

        return SafetyTake.Passed;
    }

    /// <summary>A side's stop by its daily call limit, to be told to that side's owner (2.10).</summary>
    public sealed record DailyStop(Guid NegotiationId, string Side, string Sub, DateOnly UtcDate);

    /// <summary>
    /// The daily counter of the caller's side on <paramref name="negotiation"/> (the caller a
    /// party to it). Null when the call goes on; otherwise the refusal and, past the limit, the
    /// stop to tell (<see cref="TellDailyAsync"/>; a move tells it only when no committed twin
    /// answers for it, 2.2, step 6).
    /// </summary>
    public async Task<(ToolRefusal Refusal, DailyStop? Stop)?> TakeDailyAsync(Negotiation negotiation, string sub, CancellationToken cancellationToken)
    {
        var side = DoorwayGuard.SideOf(negotiation, sub);
        var take = new SpeedTake(SpeedWindow.DoorwayDayKind, SpeedWindow.DoorwayDaySubject(negotiation.Id, side), SpeedWindow.DaySeconds);
        int limit;
        SpeedCount count;
        try
        {
            limit = (await _assistantSettings.LimitsAsync(cancellationToken)).DailyCallLimit;
            count = (await _counter.TakeAsync([take], cancellationToken)).Single();
        }
        catch (SpeedCounterUnavailableException exception)
        {
            LogUnavailable(exception);
            return (Unavailable, null);
        }

        if (count.Count <= limit)
            return null;

        return (Limited(DailyLimitReason, DailyLimitText, count.SecondsLeft),
            new DailyStop(negotiation.Id, side, sub, DateOnly.FromDateTime(count.WindowStartedAt.UtcDateTime)));
    }

    /// <summary>
    /// Tells a side's owner once a day that its daily call limit stopped its assistant (2.7,
    /// 2.12): the dedupe key read first with no lock; only when it is absent, a transaction of its
    /// own that takes the negotiation's row (<c>HoldAnyStatusAsync</c>), reads the key again and
    /// stages <c>doorway-stopped</c> with reason <c>daily-limit</c>, its actor that side's sub. A
    /// lost race on the key's unique index is caught and ignored.
    /// </summary>
    public async Task TellDailyAsync(DailyStop stop, CancellationToken cancellationToken)
    {
        var dedupeKey = EngineEvent.DailyLimitKey(stop.NegotiationId, stop.Side, stop.UtcDate);
        if (await _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, cancellationToken))
            return;

        try
        {
            await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await _negotiations.HoldAnyStatusAsync(stop.NegotiationId, ct) != 1)
                        return false;
                    if (await _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, ct))
                        return false;
                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, stop.Sub, negotiationId: stop.NegotiationId,
                        reason: EngineEvent.ReasonDailyLimit, dedupeKey: dedupeKey));
                    return true;
                },
                cancellationToken);
        }
        catch (Exception exception) when (DatabaseErrors.IsUniqueViolationOfIndex(exception, DedupeIndex, EngineEvent.DedupeSqliteColumns))
        {
            // Another refused call of the same side told it first: told once a day.
        }
    }

    /// <summary>
    /// Tells a participant once a day that the safety limit stopped its assistants (2.7, 2.10,
    /// 2.12): a transaction of its own reads the dedupe key and stages <c>doorway-stopped</c> with
    /// reason <c>safety-limit</c>, naming no negotiation and no listing, its actor the participant
    /// and its order group the participant's (<c>p:</c>). The refused calls after the first read
    /// the key with no lock first and open no transaction; the key's unique index decides a race.
    /// </summary>
    private async Task TellSafetyAsync(Guid participantId, string sub, DateOnly utcDate, CancellationToken cancellationToken)
    {
        var dedupeKey = EngineEvent.SafetyLimitKey(participantId, utcDate);
        if (await _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, cancellationToken))
            return;

        try
        {
            await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, ct))
                        return false;
                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.DoorwayStopped, DateTimeOffset.UtcNow, sub,
                        reason: EngineEvent.ReasonSafetyLimit, dedupeKey: dedupeKey, participantId: participantId));
                    return true;
                },
                cancellationToken);
        }
        catch (Exception exception) when (DatabaseErrors.IsUniqueViolationOfIndex(exception, DedupeIndex, EngineEvent.DedupeSqliteColumns))
        {
            // Another refused call of the participant told it first: told once a day.
        }
    }

    /// <summary>The safety allowance of a participant for the current UTC day (2.2, 2.7; 3.2's <c>get_profile</c>).</summary>
    public sealed record Allowance(int Limit, int Used, DateTimeOffset ResetsAt)
    {
        public int Remaining => Math.Max(0, Limit - Used);

        /// <summary>True once the next call would pass the limit.</summary>
        public bool IsExhausted => Used >= Limit;

        /// <summary>The day's use as a whole percentage of the limit, at most 100.</summary>
        public int Percentage => Limit > 0 ? (int)Math.Min(100, (long)Used * 100 / Limit) : 100;
    }

    /// <summary>
    /// The safety limit of the current UTC day: the setting, the day's count read by
    /// <see cref="ISpeedCounter.PeekAsync"/> (which adds nothing), and the next UTC midnight.
    /// Throws <see cref="SpeedCounterUnavailableException"/> when the count cannot be read.
    /// </summary>
    public async Task<Allowance> AllowanceAsync(Guid participantId, CancellationToken cancellationToken)
    {
        var limit = (await _assistantSettings.LimitsAsync(cancellationToken)).SafetyLimit;
        var used = await _counter.PeekAsync(
            SpeedWindow.DoorwaySafetyKind, SpeedWindow.DoorwaySafetySubject(participantId), SpeedWindow.DaySeconds, cancellationToken);
        return new Allowance(limit, used, NextUtcMidnight(DateTimeOffset.UtcNow));
    }

    /// <summary>The start of the next UTC day after <paramref name="now"/>.</summary>
    public static DateTimeOffset NextUtcMidnight(DateTimeOffset now)
        => new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1);

    private void LogUnavailable(SpeedCounterUnavailableException exception)
        => _logger.LogWarning(
            "Doorway counter could not be reached ({FaultType}); the call is answered 503.",
            (exception.InnerException ?? exception).GetType().Name);
}
