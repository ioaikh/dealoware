namespace Dealoware.ExitRun;

/// <summary>
/// T19 (task document 2.1): the Stage 1 exit-run tool. A named entry point, not top-level
/// statements, so that the test project, which references both this tool and the engine, sees one
/// <c>Program</c> only: the engine's.
/// </summary>
internal static class ExitRunProgram
{
    public static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        using var engine = EngineClient.LiveHandler();
        using var receiver = EngineClient.LiveHandler();
        return await ExitRunCommand.RunAsync(
            args, Environment.GetEnvironmentVariable, engine, receiver, Console.Out, new RunSettings(), SystemRunClock.Instance, cancel.Token);
    }
}

/// <summary>The tool's command: the arguments, the live guard, then the run.</summary>
internal static class ExitRunCommand
{
    public const int Passed = 0;
    public const int Failed = 1;
    public const int Refused = 2;

    /// <summary>
    /// Runs the tool. Exit code 0: every check passed; 1: the run failed (its record says where);
    /// 2: refused before anything was sent (the arguments or the live guard).
    /// </summary>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        Func<string, string?> environment,
        HttpMessageHandler engineHandler,
        HttpMessageHandler receiverHandler,
        TextWriter output,
        RunSettings settings,
        IRunClock clock,
        CancellationToken cancellationToken,
        string? runId = null,
        string? word = null)
    {
        var (options, error) = RunOptions.Parse(args, environment);
        if (options is null)
        {
            output.WriteLine(error);
            output.WriteLine(RunOptions.Usage);
            return Refused;
        }

        if (LiveGuard.StartRefusal(options) is { } refusal)
        {
            output.WriteLine(refusal);
            return Refused;
        }

        using var run = new ExitRunner(options, settings, clock, engineHandler, receiverHandler, output, runId, word);
        return await run.RunAsync(cancellationToken) ? Passed : Failed;
    }
}
