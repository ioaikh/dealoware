using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Dealoware.Domain.Photos;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.Photos;

/// <summary>What the engine starts to open one file, and with which arguments.</summary>
public sealed record PhotoProcessCommand(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>
    /// <see cref="PhotoDecodeCommand"/> of the same image: the engine's own program, run by the .NET
    /// that runs the engine now.
    /// </summary>
    public static PhotoProcessCommand Of(string engineProgram)
    {
        ArgumentException.ThrowIfNullOrEmpty(engineProgram);
        // .../shared/Microsoft.NETCore.App/{version}/ of the .NET folder.
        var host = Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        return new PhotoProcessCommand(File.Exists(host) ? host : "dotnet", ["exec", engineProgram, PhotoDecodeCommand.CommandName]);
    }
}

/// <summary>
/// T23 (E1.5, task document 3.5, "The decoder runs apart"): opens an uploaded file in a process of its
/// own, so that a file built to break the decoder or to fill the memory costs that photo and not the
/// engine. The process gets none of the engine's settings or keys, a low priority, and the mark that
/// makes Linux stop it first when memory runs out, all before it gets a byte of the file. It has
/// <see cref="TimeLimit"/>. A process that is stopped, crashes or answers something else is an error of
/// the picture, which is refused. That only one photo is opened at a time is up to the caller.
/// </summary>
public sealed class PhotoProcess : IPhotoReencoder
{
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(20);

    /// <summary>How long a stopped process is waited for: it has no say in its end, only the system has.</summary>
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Everything in the process's environment beside what Windows needs. They only keep .NET small
    /// and to itself: no diagnostic socket, one small heap, no language data.
    /// </summary>
    private static readonly (string Name, string Value)[] Settings =
    [
        ("DOTNET_EnableDiagnostics", "0"),
        ("DOTNET_gcServer", "0"),
        ("DOTNET_gcConcurrent", "0"),
        ("DOTNET_TieredPGO", "0"),
        ("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1")
    ];

    private readonly PhotoProcessCommand _command;
    private readonly ILogger<PhotoProcess> _logger;
    private readonly TimeSpan _timeLimit;

    public PhotoProcess(PhotoProcessCommand command, ILogger<PhotoProcess> logger, TimeSpan? timeLimit = null)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeLimit = timeLimit ?? TimeLimit;
    }

    public async Task<ReencodedPhoto> ReencodeAsync(ReadOnlyMemory<byte> original, CancellationToken cancellationToken = default)
    {
        if (original.Length > PhotoLimits.MaxUploadBytes)
            return ReencodedPhoto.Refuse(PhotoFileRefusals.TooLarge);
        // By the first bytes, before any process and any library: only the three kinds go on.
        if (PhotoHeader.TypeOf(original.Span) is null)
            return ReencodedPhoto.Refuse(PhotoFileRefusals.NotAnImage);
        cancellationToken.ThrowIfCancellationRequested();

        var clock = Stopwatch.StartNew();
        using var process = new Process { StartInfo = StartInfo() };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new PhotoReencoderException("not-started");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        try
        {
            Mark(process);
            var feeding = FeedAsync(process, original, limit.Token);
            var errors = DropAsync(process.StandardError.BaseStream, limit.Token);
            var answering = AwsCall.ReadAsync(process.StandardOutput.BaseStream, PhotoPipe.MaxBytes, limit.Token);
            Forget(feeding, errors, answering);

            // The wait ends at the limit even where a read of a pipe does not watch its token.
            var answer = await answering.WaitAsync(limit.Token).ConfigureAwait(false);
            if (answer is null)
                return Refuse("answered too much", exitCode: null, clock);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (process.ExitCode == PhotoDecodeCommand.NoLibrary)
                throw new PhotoReencoderException("no-library");
            if (process.ExitCode != 0)
                return Refuse("failed", process.ExitCode, clock);
            return PhotoPipe.Read(answer) ?? Refuse("answered something else", process.ExitCode, clock);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Refuse("ran out of time", exitCode: null, clock, PhotoFileRefusals.TookTooLong);
        }
        catch (IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Refuse("broke off", exitCode: null, clock);
        }
        finally
        {
            await StopAsync(process).ConfigureAwait(false);
        }
    }

    /// <summary>How the process is started: pipes only, and an environment of its own.</summary>
    internal ProcessStartInfo StartInfo()
    {
        var info = new ProcessStartInfo(_command.FileName, _command.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        info.Environment.Clear();
        foreach (var (name, value) in Settings)
            info.Environment[name] = value;
        // Windows loads parts of itself through it.
        if (OperatingSystem.IsWindows())
            info.Environment["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
        return info;
    }

    /// <summary>
    /// Low priority, and on Linux the first to be stopped when memory runs out. Without either the
    /// picture is still made: the engine only loses a precaution, which it says.
    /// </summary>
    private void Mark(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            if (OperatingSystem.IsLinux())
                File.WriteAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{process.Id}/oom_score_adj"), "1000");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // A process that is over already has nothing to be marked.
            if (!process.HasExited)
                _logger.LogWarning("[Photos] The picture process could not be given its low priority and its mark ({Error})", ex.GetType().Name);
        }
    }

    private static async Task FeedAsync(Process process, ReadOnlyMemory<byte> original, CancellationToken cancellationToken)
    {
        await using var input = process.StandardInput.BaseStream;
        await input.WriteAsync(original, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads what .NET says when it crashes, so that the pipe never fills, and drops it.</summary>
    private static async Task DropAsync(Stream errors, CancellationToken cancellationToken)
        => await errors.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// A process that ends early breaks its pipes; what it answered and its exit code say the rest.
    /// </summary>
    private static void Forget(params Task[] tasks)
    {
        foreach (var task in tasks)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Ends the process and what it started, and waits until it is gone, so that its memory is free
    /// before the next photo is opened.
    /// </summary>
    private async Task StopAsync(Process process)
    {
        try
        {
            if (process.HasExited)
                return;
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or AggregateException)
        {
            // It ended meanwhile, or the wait below says that it did not.
        }

        using var limit = new CancellationTokenSource(StopLimit);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("[Photos] The picture process was stopped and is not gone after {Seconds} seconds", StopLimit.TotalSeconds);
        }
    }

    private ReencodedPhoto Refuse(string how, int? exitCode, Stopwatch clock, string reason = PhotoFileRefusals.NotAnImage)
    {
        _logger.LogWarning(
            "[Photos] The picture process {How} (exit code {ExitCode}, {Milliseconds} ms); the photo is refused",
            how, exitCode, clock.ElapsedMilliseconds);
        return ReencodedPhoto.Refuse(reason);
    }
}
