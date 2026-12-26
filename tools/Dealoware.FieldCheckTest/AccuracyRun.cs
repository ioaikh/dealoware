using System.Diagnostics;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>One text with what was answered.</summary>
internal sealed record AnsweredText(SetText Text, FieldFinding Finding)
{
    public bool IsRight => Finding.Answer == Text.RightAnswer;
}

/// <summary>One call as it went. <see cref="Failure"/> is the adapter's code when it failed; its texts are then not sure.</summary>
internal sealed record MadeCall(string CaseId, bool IsListing, double Milliseconds, string? Failure);

/// <summary>What a run gathered.</summary>
internal sealed record RunResult(
    IReadOnlyList<AnsweredText> Texts,
    IReadOnlyList<MadeCall> Calls,
    IReadOnlyList<string> Models,
    long InputTokens,
    long OutputTokens,
    int Sendings,
    string? Stopped);

/// <summary>The run's waits and limits. The defaults are the live run's; the tests wait for nothing.</summary>
internal sealed record RunPace
{
    /// <summary>From one call's start to the next: at most 45 calls a minute, which a new account may make.</summary>
    public TimeSpan Between { get; init; } = TimeSpan.FromSeconds(60.0 / 45);

    /// <summary>The wait before a call the service was too busy for (429, 529) is sent again.</summary>
    public TimeSpan Busy { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often one call is sent again for that reason.</summary>
    public int BusyAgain { get; init; } = 3;

    /// <summary>The longest one call may take. The engine's own limit is shorter; later answers are counted as late.</summary>
    public TimeSpan CallLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>So many failures in a row stop the run, as they pause the engine.</summary>
    public int FailuresToStop { get; init; } = OutsideFieldCheck.FailuresToPause;

    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    public static RunPace Offline => new() { Between = TimeSpan.Zero };
}

/// <summary>
/// T61 (task document 5): sends the set once, one call after another, each case in one call, through
/// the engine's own adapter. A failed call leaves its texts not sure, as in the engine.
/// </summary>
internal static class AccuracyRun
{
    public static async Task<RunResult> RunAsync(IFieldCheckProvider provider, ExampleSet set, RunPace pace, CancellationToken cancellationToken)
    {
        var texts = new List<AnsweredText>();
        var calls = new List<MadeCall>();
        var models = new SortedSet<string>(StringComparer.Ordinal);
        var (input, output, sendings, failures) = (0L, 0L, 0, 0);
        foreach (var call in set.Calls)
        {
            if (failures == pace.FailuresToStop)
                return new RunResult(texts, calls, [.. models], input, output, sendings, $"{failures} calls failed one after another");

            for (var again = 0; ; again++)
            {
                if (sendings == set.Manifest.CallsAtMost)
                    return new RunResult(texts, calls, [.. models], input, output, sendings, $"{sendings} calls were made, the most of one run");

                sendings++;
                var watch = Stopwatch.StartNew();
                var (answer, failure) = await AskAsync(provider, call, pace.CallLimit, cancellationToken);
                watch.Stop();
                if (pace.Between > watch.Elapsed)
                    await pace.Wait(pace.Between - watch.Elapsed, cancellationToken);
                if (failure is "http-429" or "http-529" && again < pace.BusyAgain)
                {
                    await pace.Wait(pace.Busy, cancellationToken);
                    continue;
                }

                calls.Add(new MadeCall(call.CaseId, call.IsListing, watch.Elapsed.TotalMilliseconds, failure));
                if (answer is null)
                {
                    failures++;
                    texts.AddRange(call.Texts.Select(t => new AnsweredText(t, FieldFinding.NotSure(FieldCheckReasons.Error))));
                }
                else
                {
                    failures = 0;
                    models.Add(answer.Model);
                    input += answer.InputTokens;
                    output += answer.OutputTokens;
                    texts.AddRange(call.Texts.Zip(answer.Findings, (t, finding) => new AnsweredText(t, finding)));
                }

                break;
            }
        }

        return new RunResult(texts, calls, [.. models], input, output, sendings, null);
    }

    private static async Task<(ProviderAnswer? Answer, string? Failure)> AskAsync(
        IFieldCheckProvider provider, SetCall call, TimeSpan callLimit, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(callLimit);
        try
        {
            var answer = await provider.AskAsync(call.Texts.Select(t => t.Text).ToList(), askAboutContactDetails: true, limit.Token);
            // An answer the model stopped early has a finding for each text, all not sure.
            return (answer, answer.Outcome == ProviderAnswer.Answered ? null : answer.Outcome);
        }
        catch (FieldCheckProviderException ex)
        {
            return (null, ex.Failure);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, ex is OperationCanceledException ? FieldCheckReasons.Timeout : ex.GetType().Name);
        }
    }
}
