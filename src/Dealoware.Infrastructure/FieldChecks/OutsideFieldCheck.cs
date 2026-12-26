using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Speed;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (E1.8, PRD decision 88, task document 2.4, "Limits"): an outside adapter as the runner sees
/// it: one company's service (<see cref="IFieldCheckProvider"/>) behind the engine's limits. One for
/// each service and copy.
/// <list type="bullet">
/// <item><b>Time.</b> The runner gives what is left of the write's time; the counters are inside it.
/// Past it every text is not sure, <c>timeout</c>. There is no second try.</item>
/// <item><b>The pause.</b> After <see cref="FailuresToPause"/> failures in a row, met by at least
/// <see cref="CallersToPause"/> callers, the service is not asked for <see cref="Pause"/> on this copy
/// (not sure, <c>error</c>), so a dead service does not slow every write. Then a failure of a caller
/// who had none in the row pauses it again, and one answer ends the row. Failures of one participant,
/// however many, pause nothing: his own texts can be what fails, and the others keep the check. An
/// answer the model stopped early is not a failure of the service, and neither is a caller who left.</item>
/// <item><b>The daily cap</b>, counted before the call by T18's counter, for all copies and the UTC
/// day; and before it one participant's share of it, so that nobody can use the day up for the
/// others. Past either, <c>capped</c>. When the counter cannot be reached there is no call.</item>
/// </list>
/// It writes one line for each call: the adapter, the kinds, the answers, the time and the tokens.
/// Never a text, a word, a key or a participant.
/// </summary>
public sealed class OutsideFieldCheck : IOutsideFieldCheck
{
    public const int FailuresToPause = 5;

    /// <summary>So many different callers have failed before a pause: a dead service fails for everybody.</summary>
    public const int CallersToPause = 3;

    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(60);

    /// <summary>One participant's calls a day: this part of the daily cap, and never less than <see cref="SmallestShare"/>.</summary>
    public const int SharesOfTheCap = 20;

    public const int SmallestShare = 10;

    private readonly IFieldCheckProvider _provider;
    private readonly ISpeedCounter _counter;
    private readonly FieldCheckWarnings _warnings;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutsideFieldCheck> _logger;

    /// <summary>The operator's own edit has no participant and is one caller.</summary>
    private const string Operator = "operator";

    private readonly Lock _state = new();
    private int _failures;

    /// <summary>
    /// Whose calls failed in the present row. In memory only and never logged. It stays small: once
    /// there was a pause, every new caller in it brings the next one.
    /// </summary>
    private readonly HashSet<string> _failedCallers = new(StringComparer.Ordinal);

    /// <summary>The end of the row's last pause; the smallest time while the row had none.</summary>
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public OutsideFieldCheck(
        IFieldCheckProvider provider,
        ISpeedCounter counter,
        FieldCheckWarnings warnings,
        TimeProvider clock,
        ILogger<OutsideFieldCheck> logger)
    {
        _provider = provider;
        _counter = counter;
        _warnings = warnings;
        _clock = clock;
        _logger = logger;
    }

    public string Name => _provider.Name;

    /// <summary>The calls one participant may cause in a day, at this daily cap.</summary>
    public static int ShareOf(int dailyCalls) => Math.Max(SmallestShare, dailyCalls / SharesOfTheCap);

    public async Task<OutsideFieldAnswer> AskAsync(OutsideFieldCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.TimeLimit <= TimeSpan.Zero)
            return AllNotSure(call, FieldCheckReasons.Timeout);
        if (IsPaused())
            return AllNotSure(call, FieldCheckReasons.Error);
        if (call.DailyCalls <= 0)
            return AllNotSure(call, FieldCheckReasons.Capped);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(call.TimeLimit);

        try
        {
            if (!await MayCallAsync(call, limit.Token))
                return AllNotSure(call, FieldCheckReasons.Capped);
        }
        catch (Exception ex) when (ex is SpeedCounterUnavailableException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Not counted, so not asked; the service has done nothing wrong.
            _warnings.AdapterFailed(Name, "counter");
            return AllNotSure(call, FieldCheckReasons.Error);
        }

        var started = _clock.GetTimestamp();
        try
        {
            var answer = await _provider.AskAsync(call.Texts, call.AskAboutContactDetails, limit.Token).WaitAsync(limit.Token);
            Worked();
            Log(call, answer.Findings, answer.Outcome, started, answer.InputTokens, answer.OutputTokens);
            return new OutsideFieldAnswer(answer.Findings, answer.Proposal);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Failed(call, FieldCheckReasons.Timeout, FieldCheckReasons.Timeout, started);
        }
        catch (Exception ex)
        {
            return Failed(call, FieldCheckReasons.Error, ex is FieldCheckProviderException known ? known.Failure : ex.GetType().Name, started);
        }
    }

    /// <summary>
    /// Counts the call before it is made: first in the participant's share, and only within it in the
    /// platform's day. The operator's own edit has no participant and takes only the second.
    /// </summary>
    private async Task<bool> MayCallAsync(OutsideFieldCall call, CancellationToken cancellationToken)
    {
        if (call.ParticipantId is { } participant
            && await TakeAsync(SpeedWindow.FieldCheckWhoKind, SpeedWindow.FieldCheckWhoSubject(participant), cancellationToken) > ShareOf(call.DailyCalls))
        {
            return false;
        }

        return await TakeAsync(SpeedWindow.FieldCheckDayKind, Name, cancellationToken) <= call.DailyCalls;
    }

    private async Task<int> TakeAsync(string kind, string subject, CancellationToken cancellationToken)
        => (await _counter.TakeAsync([new SpeedTake(kind, subject, SpeedWindow.DaySeconds)], cancellationToken).WaitAsync(cancellationToken))[0].Count;

    private bool IsPaused()
    {
        lock (_state)
            return _clock.GetUtcNow() < _pausedUntil;
    }

    private void Worked()
    {
        lock (_state)
        {
            _failures = 0;
            _failedCallers.Clear();
            _pausedUntil = DateTimeOffset.MinValue;
        }
    }

    private OutsideFieldAnswer Failed(OutsideFieldCall call, string reason, string failure, long started)
    {
        lock (_state)
        {
            _failures++;
            var isNewCaller = _failedCallers.Add(call.ParticipantId ?? Operator);
            var hadAPause = _pausedUntil != DateTimeOffset.MinValue;
            if (hadAPause ? isNewCaller : _failures >= FailuresToPause && _failedCallers.Count >= CallersToPause)
                _pausedUntil = _clock.GetUtcNow() + Pause;
        }

        _warnings.AdapterFailed(Name, failure);
        var answer = AllNotSure(call, reason);
        Log(call, answer.Findings, failure, started, 0, 0);
        return answer;
    }

    private static OutsideFieldAnswer AllNotSure(OutsideFieldCall call, string reason)
        => new(Enumerable.Repeat(FieldFinding.NotSure(reason), call.Texts.Count).ToList());

    private void Log(OutsideFieldCall call, IReadOnlyList<FieldFinding> findings, string outcome, long started, long inputTokens, long outputTokens)
        => _logger.LogInformation(
            "[FieldCheck] Asked {Adapter}: {Outcome}; kinds {Kinds}; answers {Answers}; {Milliseconds} ms; {InputTokens} tokens in, {OutputTokens} out.",
            Name,
            outcome,
            Counts(call.Texts.Select(t => t.Kind)),
            Counts(findings.Select(f => f.Reason)),
            (long)_clock.GetElapsedTime(started).TotalMilliseconds,
            inputTokens,
            outputTokens);

    private static string Counts(IEnumerable<string> words)
        => string.Join(", ", words.GroupBy(w => w, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
}
