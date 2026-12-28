using System.Diagnostics;
using System.Text;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Photos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using static Dealoware.Api.Tests.PhotoTestPictures;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-18 and T23-06 (task document 3.5, "The decoder runs apart"): the engine's own program started
/// again to open one file, and what comes of one that crashes, never ends or answers something else.
/// The memory limit, and the engine beside it, are proved in the built image by
/// scripts/photo-proof.sh, in CI's image job. Same collection as the other tests that start the API.
/// </summary>
[Collection("AdminHostProcessTests")]
public class PhotoProcessTests
{
    // By its whole path: the process has no PATH.
    private const string WindowsWaits = @"%SystemRoot%\System32\ping.exe -n 600 127.0.0.1 >nul";

    private static readonly byte[] JpegStart = [0xFF, 0xD8, 0xFF, 0xE0];

    private static PhotoProcess Engine(ILogger<PhotoProcess>? logger = null)
        => new(PhotoProcessCommand.Of(Path.Combine(AppContext.BaseDirectory, "Dealoware.Api.dll")), logger ?? NullLogger<PhotoProcess>.Instance);

    /// <summary>Another program in the decoder's place, by what each system's own command line can do.</summary>
    private static PhotoProcess Instead(string windows, string others, TimeSpan? limit = null, ILogger<PhotoProcess>? logger = null)
        => new(
            OperatingSystem.IsWindows() ? new PhotoProcessCommand("cmd.exe", ["/d", "/c", windows]) : new PhotoProcessCommand("/bin/sh", ["-c", others]),
            logger ?? NullLogger<PhotoProcess>.Instance,
            limit);

    [Fact]
    public async Task T23_18_TheRealProcess_MakesTheTwoPictures()
    {
        var photo = await Engine().ReencodeAsync(WithHiddenData(Jpeg(3_000, 2_000, canvas => Fill(canvas, SKColors.Red, 0, 0, 1_500, 2_000))));

        Assert.Null(photo.Refused);
        Assert.Equal((2_048, 1_365, 480, 320), (photo.Large!.Width, photo.Large.Height, photo.Small!.Width, photo.Small.Height));
        using var bitmap = SKBitmap.Decode(photo.Large.Jpeg);
        Assert.Equal((2_048, 1_365), (bitmap.Width, bitmap.Height));
        Assert.Equal(-1, photo.Large.Jpeg.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Hidden)));
    }

    [Fact]
    public async Task T23_06_TheRealProcess_RefusesACutOffFile_AHugeOneAndANarrowOne()
    {
        var engine = Engine();
        var whole = Jpeg(800, 600, canvas => Fill(canvas, SKColors.Red, 100, 100, 300, 300));

        Assert.Equal(PhotoFileRefusals.NotAnImage, (await engine.ReencodeAsync(whole.AsMemory(0, whole.Length / 2))).Refused);
        Assert.Equal(PhotoFileRefusals.TooLarge, (await engine.ReencodeAsync(JpegClaiming(60_000, 60_000))).Refused);
        Assert.Equal(PhotoFileRefusals.TooSmall, (await engine.ReencodeAsync(Jpeg(10_000, 100))).Refused);
    }

    [Fact]
    public async Task T23_06_AFileOfAnotherKind_OrOverTenMegabytes_StartsNoProcess()
    {
        // A program that is not there: starting it would throw.
        var none = new PhotoProcess(new PhotoProcessCommand("no-such-program-t23c", []), NullLogger<PhotoProcess>.Instance);

        Assert.Equal(PhotoFileRefusals.NotAnImage, (await none.ReencodeAsync("<html>"u8.ToArray())).Refused);
        Assert.Equal(PhotoFileRefusals.NotAnImage, (await none.ReencodeAsync("GIF89a"u8.ToArray())).Refused);
        Assert.Equal(PhotoFileRefusals.TooLarge, (await none.ReencodeAsync(new byte[PhotoLimits.MaxUploadBytes + 1])).Refused);
        // Not the picture's fault, so it may be tried again.
        Assert.Equal("not-started", (await Assert.ThrowsAsync<PhotoReencoderException>(() => none.ReencodeAsync(JpegStart))).Reason);
    }

    [Fact]
    public async Task T23_18_AProcessThatCrashes_IsOneRefusal()
    {
        using var logs = new CollectingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        var photo = await Instead("exit 139", "kill -SEGV $$", logger: factory.CreateLogger<PhotoProcess>()).ReencodeAsync(JpegStart);

        Assert.Equal(PhotoFileRefusals.NotAnImage, photo.Refused);
        Assert.Contains("[Photos] The picture process failed (exit code 139", Assert.Single(logs.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T23_18_AProcessThatNeverEnds_IsStoppedAtItsLimit()
    {
        var clock = Stopwatch.StartNew();

        // It takes none of a file far larger than a pipe holds, and starts one more program itself.
        var photo = await Instead(WindowsWaits, "sleep 600; true", TimeSpan.FromSeconds(1))
            .ReencodeAsync((byte[])[.. JpegStart, .. new byte[5_000_000]]);

        Assert.Equal(PhotoFileRefusals.NotAnImage, photo.Refused);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.9, 30);
        Assert.Equal(TimeSpan.FromSeconds(60), PhotoProcess.TimeLimit);
    }

    [Theory]
    // Nothing, words, and a code that is none of the refusals.
    [InlineData("exit 0", "exit 0")]
    [InlineData("echo hello", "echo hello")]
    [InlineData("echo 9", "printf '\\011'")]
    public async Task T23_18_AProcessThatAnswersSomethingElse_IsOneRefusal(string windows, string others)
        => Assert.Equal(PhotoFileRefusals.NotAnImage, (await Instead(windows, others).ReencodeAsync(JpegStart)).Refused);

    [Fact]
    public async Task T23_18_TheEngineClosingDown_IsNoErrorOfThePicture()
    {
        using var closing = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Instead(WindowsWaits, "sleep 600").ReencodeAsync(JpegStart, closing.Token));
    }

    [Fact]
    public async Task T23_18_APictureLibraryThatDoesNotLoad_IsNoErrorOfThePicture()
        => Assert.Equal(
            "no-library",
            (await Assert.ThrowsAsync<PhotoReencoderException>(() => Instead("exit 3", "exit 3").ReencodeAsync(JpegStart))).Reason);

    [Fact]
    public async Task T23_18_TheProcess_HasNoneOfTheEnginesSettings_AndOnLinuxItsMarks()
    {
        const string name = "DEALOWARE_T23C_TEST_SETTING";
        var file = Path.Combine(Path.GetTempPath(), "t23c-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(name, "sentinel");
        try
        {
            // What the program itself sees.
            await Instead(
                    $"set > {file}",
                    $"cat >/dev/null; {{ env; cat /proc/$$/oom_score_adj; ps -o ni= -p $$; }} > '{file}' 2>/dev/null")
                .ReencodeAsync(JpegStart);

            var seen = await File.ReadAllLinesAsync(file);
            Assert.NotEmpty(seen);
            Assert.DoesNotContain(seen, line => line.Contains("sentinel", StringComparison.Ordinal) || line.StartsWith("DEALOWARE_", StringComparison.Ordinal));
            Assert.Contains("DOTNET_EnableDiagnostics=0", seen);
            if (OperatingSystem.IsLinux())
            {
                Assert.Contains("1000", seen);
                Assert.Contains(seen, line => line.Trim() == "10");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
            File.Delete(file);
        }

        // What it is given: these and no others.
        var given = Engine().StartInfo();
        Assert.Equal(
            ["DOTNET_EnableDiagnostics", "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "DOTNET_TieredPGO", "DOTNET_gcConcurrent", "DOTNET_gcServer"],
            given.Environment.Keys.Where(k => k != "SystemRoot").Order(StringComparer.Ordinal));
        Assert.Equal(["exec", Path.Combine(AppContext.BaseDirectory, "Dealoware.Api.dll"), "photo-decode"], given.ArgumentList);
        Assert.True(given is { RedirectStandardInput: true, RedirectStandardOutput: true, RedirectStandardError: true, UseShellExecute: false });
    }

    [Fact]
    public async Task TheEngine_UsesItsOwnProgram()
    {
        await using var factory = new IsolatedWebApplicationFactory();
        var command = factory.Services.GetRequiredService<PhotoProcessCommand>();

        Assert.Equal(typeof(Program).Assembly.Location, command.Arguments[1]);
        Assert.True(File.Exists(command.FileName));
        Assert.IsType<PhotoProcess>(factory.Services.GetRequiredService<IPhotoReencoder>());
    }
}
