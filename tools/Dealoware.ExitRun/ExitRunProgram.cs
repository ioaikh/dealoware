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
        // The first Ctrl+C stops the steps and lets clean-up run (keys revoked, addresses and, on a
        // failed run, the listing removed); a second one ends the process at once, clean-up or not.
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (cancel.IsCancellationRequested)
                return;
            e.Cancel = true;
            Console.Error.WriteLine("Stopping: clean-up runs now. A second Ctrl+C ends the tool at once and may leave test data and working keys behind.");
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
        string? word = null,
        Action<ExitRunner>? setUp = null)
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

        if (RecordFolderRefusal(options.RecordFolder) is { } inRepository)
        {
            output.WriteLine(inRepository);
            return Refused;
        }

        ExitRunner run;
        try
        {
            run = new ExitRunner(options, settings, clock, engineHandler, receiverHandler, output, runId, word);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            output.WriteLine($"The record folder cannot be made ({ex.GetType().Name}). Nothing was sent.");
            return Refused;
        }

        using (run)
        {
            setUp?.Invoke(run);
            return await run.RunAsync(cancellationToken) ? Passed : Failed;
        }
    }

    /// <summary>
    /// The record names the run's live IDs and holds the signed deal: it belongs in the private
    /// operations records, never in a git work tree (the engine's repository is public).
    /// </summary>
    internal static string? RecordFolderRefusal(string folder)
    {
        string full;
        try
        {
            full = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return "--record is not a usable folder path. Nothing was sent.";
        }

        // The folder as written, and as it really is once every junction or symbolic link on its
        // way is followed: inside a work tree by either path is refused.
        string resolved;
        try
        {
            resolved = Resolved(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "--record cannot be followed to the folder it names. Nothing was sent.";
        }

        foreach (var path in new[] { full, resolved }.Distinct(StringComparer.Ordinal))
        {
            for (var at = new DirectoryInfo(path); at is not null; at = at.Parent)
            {
                var git = Path.Combine(at.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git))
                    return "--record is inside a git work tree; the record names live IDs and must stay out of every repository. Choose a folder outside it, and copy the record into the private operations records afterwards. Nothing was sent.";
            }
        }

        return null;
    }

    /// <summary>The path with each existing part that is a junction or symbolic link replaced by its final target, from the root down.</summary>
    internal static string Resolved(string full)
    {
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, part);
            if (Directory.Exists(next) && new DirectoryInfo(next).LinkTarget is not null)
                next = new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
            current = next;
        }

        return current;
    }
}
