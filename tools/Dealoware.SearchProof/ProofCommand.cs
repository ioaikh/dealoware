using System.Diagnostics;
using System.Globalization;

namespace Dealoware.SearchProof;

/// <summary>
/// The tool's command line (plan §7, plan §8). One mode a call, in the order of the proof:
/// <list type="table">
/// <item><term>make</term><description>The data maker (spec §13.3). <c>--listings</c> (10,000,000), <c>--seed</c>.</description></item>
/// <item><term>count</term><description>T11-47's counts.</description></item>
/// <item><term>cursors</term><description>The cursors of N14 and B3, read once before the run. <c>--engine</c>.</description></item>
/// <item><term>run</term><description>The interleaved rounds over HTTP, then every answer checked. <c>--engine</c>, <c>--rounds</c> (200).</description></item>
/// <item><term>plans</term><description>Each search's statement 2 under <c>EXPLAIN (ANALYZE, BUFFERS)</c>, in a transaction under the engine's search settings. <c>--work-mem</c> (MB, default 32).</description></item>
/// <item><term>writes</term><description>The write timings of spec §13.8, item 7. <c>--engine</c>.</description></item>
/// <item><term>machine</term><description>The machine, the container and PostgreSQL's settings. <c>--disk</c>, <c>--cache</c>, <c>--shm</c>, <c>--container</c>, <c>--tool-commit</c>, <c>--engine-commit</c>, <c>--engine-search</c>.</description></item>
/// <item><term>report</term><description>The record's tables, <c>record.md</c>, checked to hold nothing private.</description></item>
/// </list>
/// Every mode takes <c>--out</c> (the output folder, <c>proof-out</c> by default). The scratch
/// database's connection string is read from <c>PROOF_DB</c>, never from the command line.
/// </summary>
public static class ProofCommand
{
    public static readonly IReadOnlyList<string> Modes = ["make", "count", "cursors", "run", "plans", "writes", "machine", "report"];

    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || !Modes.Contains(args[0]))
        {
            await output.WriteLineAsync($"Usage: Dealoware.SearchProof <{string.Join("|", Modes)}> [--out <folder>] [options]; PROOF_DB holds the connection string.");
            return 2;
        }

        Dictionary<string, string> options;
        try
        {
            options = Options(args.Skip(1).ToArray());
        }
        catch (ArgumentException ex)
        {
            await output.WriteLineAsync(ex.Message);
            return 2;
        }

        var watch = Stopwatch.StartNew();
        try
        {
            var files = new ProofFiles(options.GetValueOrDefault("out", "proof-out"));
            await RunModeAsync(args[0], options, files, output, cancellationToken);
            await output.WriteLineAsync($"{args[0]}: done in {watch.Elapsed:hh\\:mm\\:ss}.");
            return 0;
        }
        catch (ProofException ex)
        {
            await output.WriteLineAsync($"{args[0]} failed: {ex.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type only: a database message could hold a statement's values.
            await output.WriteLineAsync($"{args[0]} failed: {ex.GetType().Name}");
            return 1;
        }
    }

    private static async Task RunModeAsync(string mode, Dictionary<string, string> options, ProofFiles files, TextWriter output, CancellationToken cancellationToken)
    {
        var words = ProofWords.Load(options.GetValueOrDefault("words"));
        switch (mode)
        {
            case "make":
            {
                var listings = long.Parse(options.GetValueOrDefault("listings", ProofDataSpec.Listings.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
                var seed = ulong.Parse(options.GetValueOrDefault("seed", ProofDataSpec.DefaultSeed.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
                await DataMaker.MakeAsync(ProofDatabase.FromEnvironment(), words, seed, listings, files, output, cancellationToken);
                break;
            }

            case "count":
                await DataCounter.CountAsync(ProofDatabase.FromEnvironment(), words, await files.ReadAsync<MakeResult>(ProofFiles.Make), files, output, cancellationToken);
                break;

            case "cursors":
            {
                var counts = await files.ReadAsync<CountResult>(ProofFiles.Counts);
                var made = await files.ReadAsync<MakeResult>(ProofFiles.Make);
                using var runner = new SearchRunner(Engine(options), await KeyAsync(files));
                var cursors = await runner.ReadCursorsAsync(new ProofSearches(words, counts.MostMatchedStart, made.FewUnderFilter), output, cancellationToken);
                await files.WriteAsync(ProofFiles.Cursors, cursors);
                break;
            }

            case "run":
                await RunAndCheckAsync(words, options, files, output, cancellationToken);
                break;

            case "plans":
            {
                var counts = await files.ReadAsync<CountResult>(ProofFiles.Counts);
                var cursors = await files.ReadAsync<CursorsResult>(ProofFiles.Cursors);
                var made = await files.ReadAsync<MakeResult>(ProofFiles.Make);
                var workMem = options.TryGetValue("work-mem", out var w) && !string.IsNullOrWhiteSpace(w)
                    ? int.Parse(w, NumberStyles.None, CultureInfo.InvariantCulture)
                    : PlanCapture.ProofWorkMemMegabytes;
                await PlanCapture.CaptureAsync(ProofDatabase.FromEnvironment(), made,
                    new ProofSearches(words, counts.MostMatchedStart, made.FewUnderFilter, cursors.Cursors), files, output, cancellationToken, workMem);
                break;
            }

            case "writes":
                await WriteTimer.TimeAsync(ProofDatabase.FromEnvironment(), words, await files.ReadAsync<MakeResult>(ProofFiles.Make),
                    Engine(options), files, output, cancellationToken);
                break;

            case "machine":
                await MachineInfo.ReadAsync(ProofDatabase.FromEnvironment(), options, files, cancellationToken);
                break;

            case "report":
            {
                // Required, so that the record is searched for every part of the connection too.
                var database = ProofDatabase.FromEnvironment();
                var inputs = new ProofInputs(
                    await files.ReadAsync<MakeResult>(ProofFiles.Make),
                    await files.ReadAsync<CountResult>(ProofFiles.Counts),
                    await files.ReadIfExistsAsync<CursorsResult>(ProofFiles.Cursors),
                    await files.ReadIfExistsAsync<RunResult>(ProofFiles.Run),
                    await files.ReadIfExistsAsync<PlansResult>(ProofFiles.Plans),
                    await files.ReadIfExistsAsync<WritesResult>(ProofFiles.Writes),
                    await files.ReadIfExistsAsync<MachineResult>(ProofFiles.Machine));
                await ProofRecord.WriteAsync(inputs, files, database.ConnectionString);
                await output.WriteLineAsync($"Wrote {ProofFiles.Record}.");
                break;
            }
        }
    }

    /// <summary>The timed run, then the check of every answer, then each search's summary and the time limit.</summary>
    private static async Task RunAndCheckAsync(ProofWords words, Dictionary<string, string> options, ProofFiles files, TextWriter output, CancellationToken cancellationToken)
    {
        var made = await files.ReadAsync<MakeResult>(ProofFiles.Make);
        var counts = await files.ReadAsync<CountResult>(ProofFiles.Counts);
        var cursors = await files.ReadAsync<CursorsResult>(ProofFiles.Cursors);
        var rounds = int.Parse(options.GetValueOrDefault("rounds", ProofSearches.Rounds.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
        var searches = new ProofSearches(words, counts.MostMatchedStart, made.FewUnderFilter, cursors.Cursors);
        var database = ProofDatabase.FromEnvironment();

        DateTimeOffset started;
        double minutes;
        PrimingCall priming;
        List<CallResult> calls;
        using (var runner = new SearchRunner(Engine(options), await KeyAsync(files)))
        {
            priming = await runner.PrimeAsync(cancellationToken);
            started = DateTimeOffset.UtcNow;
            var watch = Stopwatch.StartNew();
            calls = await runner.RunAsync(searches, rounds, output, cancellationToken);
            minutes = watch.Elapsed.TotalMinutes;
        }

        // The raw calls, kept before anything else is done with them.
        await files.WriteAsync(ProofFiles.Calls, calls);

        await output.WriteLineAsync("Checking every answer.");
        var checker = new AnswerChecker(database, made.CallerSub);
        var wrong = await checker.CheckAsync(calls, c => searches.CallFor(c.Search, c.Round), output, cancellationToken);

        var result = Summarize(searches, calls, rounds, started, minutes, wrong) with
        {
            Priming = priming,
            BeforeRun = options.GetValueOrDefault("before-run")
        };
        await files.WriteAsync(ProofFiles.Run, result);
        var judged = result.Searches.Where(s => s.Judged).ToList();
        await output.WriteLineAsync($"Judged searches passed: {judged.Count(s => s.Pass == true)} of {judged.Count}; wrong answers: {wrong}.");
    }

    /// <summary>Each search's summary over its calls, and the time limit against the slowest newest-first call.</summary>
    public static RunResult Summarize(ProofSearches searches, List<CallResult> calls, int rounds, DateTimeOffset started, double minutes, int wrong)
    {
        var summaries = ProofSearches.All
            .Select(s => ProofStats.Summarize(s, PlanCapture.Describe(searches.CallFor(s.Id, 0)), calls.Where(c => c.Search == s.Id).ToList()))
            .ToList();
        var newest = calls.Where(c => ProofSearches.Find(c.Search).Sort == "newest").MaxBy(c => c.Milliseconds)!;
        return new RunResult
        {
            Rounds = rounds,
            StartedAt = started,
            RunMinutes = Math.Round(minutes, 2),
            Order = ProofSearches.RoundOrder().ToList(),
            Searches = summaries,
            TimeLimit = ProofStats.TimeLimit(newest.Milliseconds, newest.Search),
            WrongAnswers = wrong,
            Calls = calls
        };
    }

    private static Uri Engine(Dictionary<string, string> options)
        => new(options.GetValueOrDefault("engine", "http://127.0.0.1:18080"));

    private static async Task<string> KeyAsync(ProofFiles files)
    {
        if (!files.Exists(ProofFiles.CallerKey))
            throw new ProofException($"{ProofFiles.CallerKey} is missing: run make first.");
        return (await File.ReadAllTextAsync(files.PathOf(ProofFiles.CallerKey))).Trim();
    }

    /// <summary><c>--name value</c> pairs.</summary>
    public static Dictionary<string, string> Options(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException($"Options are --name value pairs; '{args[i]}' is not.");
            options[args[i][2..]] = args[++i];
        }

        return options;
    }
}
