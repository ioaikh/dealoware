using System.Globalization;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>
/// T61 (task document 5): the tool's entry point. A named one, not top-level statements, so that the
/// test project, which references the tools and the engine, sees one <c>Program</c> only: the engine's.
/// </summary>
internal static class FieldCheckTestProgram
{
    public static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = !cancel.IsCancellationRequested;
            cancel.Cancel();
        };
        return await FieldCheckTestCommand.RunAsync(
            args, Environment.GetEnvironmentVariable, new FieldCheckTransport(), null, null, ExampleSet.DefaultFolder, Console.Out, new RunPace(), cancel.Token);
    }
}

/// <summary>The tool's command: the arguments, the set, then the run.</summary>
internal static class FieldCheckTestCommand
{
    public const int Passed = 0;
    public const int Failed = 1;
    public const int Refused = 2;

    public const string LiveMode = "live";
    public const string OfflineMode = "offline";

    /// <summary>
    /// Runs the tool. Exit code 0: the pass mark is met, or a run without one is done; 1: it is not
    /// met, or the run stopped; 2: refused before anything was sent.
    /// </summary>
    /// <param name="args">The arguments, <see cref="TestOptions.Usage"/>.</param>
    /// <param name="environment">The environment variables; a key is read from here only.</param>
    /// <param name="network">The way out of a live run.</param>
    /// <param name="offline">The way out of an offline run; null for the set's own right answers.</param>
    /// <param name="engine">The way to the engine <c>--timing</c> measures; null for the network.</param>
    /// <param name="setFolder">The example set.</param>
    /// <param name="output">Where the tool writes what it does; never a key.</param>
    /// <param name="pace">The live run's waits and limits.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        Func<string, string?> environment,
        FieldCheckTransport network,
        FieldCheckTransport? offline,
        HttpMessageHandler? engine,
        string setFolder,
        TextWriter output,
        RunPace pace,
        CancellationToken cancellationToken)
    {
        var (options, error) = TestOptions.Parse(args);
        if (options is null)
        {
            output.WriteLine(error);
            output.WriteLine(TestOptions.Usage);
            return Refused;
        }

        try
        {
            return options.Timing
                ? await ListingTiming.RunAsync(options, environment, engine, output, cancellationToken)
                : await TestAsync(options, environment, network, offline, setFolder, output, pace, cancellationToken);
        }
        catch (SetException ex)
        {
            output.WriteLine(ex.Message + " Nothing was sent.");
            return Refused;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("Stopped. There is no record of this run.");
            return Failed;
        }
    }

    private static async Task<int> TestAsync(
        TestOptions options,
        Func<string, string?> environment,
        FieldCheckTransport network,
        FieldCheckTransport? offline,
        string setFolder,
        TextWriter output,
        RunPace pace,
        CancellationToken cancellationToken)
    {
        var set = ExampleSet.Read(setFolder);
        var adapter = options.Adapter!;
        var access = FieldCheckAccess.Read(environment);
        var isJev = adapter == FieldCheckAdapters.Jev;
        var model = adapter == FieldCheckAdapters.Terms ? "none" : isJev ? access.JevModel : access.Model;
        output.WriteLine($"Set v{set.Manifest.Version}: {set.Texts.Count} texts in {set.Calls.Count} calls. Adapter: {adapter}. Model: {model}.");

        if (adapter != FieldCheckAdapters.Terms)
        {
            var (input, outputTokens) = Prices.MostTokens(set, adapter, model);
            output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"A live run costs at most {Records.Dollars(Prices.Cost(model, input, outputTokens))} (at most {input:N0} tokens in and {outputTokens:N0} out)."));
        }

        var key = "offline";
        if (options.Live)
        {
            foreach (var problem in access.Problems)
                output.WriteLine(problem);
            if ((isJev ? access.JevKey : access.ModelKey) is not { } given)
            {
                output.WriteLine($"No key. Put the test key in {(isJev ? FieldCheckAccess.JevKeyVariable : FieldCheckAccess.ModelKeyVariable)} in this shell. Nothing was sent.");
                return Refused;
            }

            key = given;
            output.WriteLine("Sending the set. It takes about three minutes.");
        }

        var started = DateTimeOffset.UtcNow;
        var transport = options.Live ? network : offline ?? new OfflineServices(set);
        IFieldCheckProvider provider = adapter switch
        {
            FieldCheckAdapters.Jev => new JevFieldCheck(key, model, transport),
            FieldCheckAdapters.Model => new ModelFieldCheck(key, model, transport),
            _ => new EngineRules()
        };
        RunResult run;
        using (provider as IDisposable)
            run = await AccuracyRun.RunAsync(provider, set, options.Live ? pace : pace with { Between = TimeSpan.Zero }, cancellationToken);

        var record = Records.Of(
            set, adapter, options.Live, model, run, AccuracyScore.Of(set, run), started, DateTimeOffset.UtcNow, hasMark: adapter != FieldCheckAdapters.Terms);
        output.WriteLine(Records.Say(record));
        try
        {
            output.WriteLine($"Record: {Records.Write(options.RecordFolder, $"field-check-{adapter}-{record.Mode}", started, record)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            output.WriteLine($"The record could not be written ({ex.GetType().Name}). The figures above are the run's.");
            return Failed;
        }

        return record.Passed == false ? Failed : Passed;
    }
}
