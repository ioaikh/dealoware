using System.Diagnostics;
using System.Security.Cryptography;
using Dealoware.Api.Events;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using static Dealoware.Api.Tests.EventSigningTests;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-27 (task document 2.9): outside Development the API refuses to start with a missing
/// signing key, a key that is not a P-256 private key, or no key ID, or with a retired key that
/// repeats an ID; the one-shot commands run before the check; Development makes its own key
/// when none is set, and checks one that is set. No message holds key material. And T17-11:
/// the Platform's address, its form only, a bad form stopping the start.
/// </summary>
[Collection("AdminHostProcessTests")]
public class EventStartupTests
{
    [Fact]
    public void T17_27_OutsideDevelopment_AMissingKey_IsRefused()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => EventSigningKeyValidator.Load(Settings(null, "2026-12"), isDevelopment: false));
        Assert.Contains(EventSigningKeys.KeySetting, ex.Message);
        Assert.Contains("not set", ex.Message);
    }

    public static TheoryData<string> WrongKeys => new()
    {
        "p384", "rsa", "public-only", "ec-private-key-form", "garbage"
    };

    [Theory]
    [MemberData(nameof(WrongKeys))]
    public void T17_27_AKeyThatIsNotAP256PrivateKey_IsRefused_InEveryEnvironment(string which)
    {
        var pem = which switch
        {
            "p384" => ECDsa.Create(ECCurve.NamedCurves.nistP384).ExportPkcs8PrivateKeyPem(),
            "rsa" => RSA.Create(2048).ExportPkcs8PrivateKeyPem(),
            "public-only" => EventSigningKeys.PublicKeyPemOf(EventSigningKeys.NewPrivateKeyPem()),
            "ec-private-key-form" => ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportECPrivateKeyPem(),
            _ => "-----BEGIN PRIVATE KEY-----\nbm90IGEga2V5\n-----END PRIVATE KEY-----"
        };

        foreach (var development in new[] { false, true })
        {
            var ex = Assert.Throws<InvalidOperationException>(
                () => EventSigningKeyValidator.Load(Settings(pem, "2026-12"), development));
            Assert.Contains(EventSigningKeys.KeySetting, ex.Message);
            Assert.DoesNotContain("BEGIN", ex.Message);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("an-id-that-is-far-too-long-for-the-column-it-goes-in")]
    public void T17_27_AKeyWithNoValidId_IsRefused(string? keyId)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => EventSigningKeyValidator.Load(Settings(EventSigningKeys.NewPrivateKeyPem(), keyId), isDevelopment: false));
        Assert.Contains(EventSigningKeys.KeyIdSetting, ex.Message);
    }

    [Theory]
    [InlineData("repeats-current")]
    [InlineData("repeats-itself")]
    [InlineData("not-json")]
    [InlineData("private-half")]
    public void T17_27_ABadRetiredList_IsRefused(string which)
    {
        var other = EventSigningKeys.NewPrivateKeyPem();
        var retired = which switch
        {
            "repeats-current" => EventSigningKeys.RetiredKeysJson(("2026-12", EventSigningKeys.PublicKeyPemOf(other))),
            "repeats-itself" => EventSigningKeys.RetiredKeysJson(
                ("2026-10", EventSigningKeys.PublicKeyPemOf(other)),
                ("2026-10", EventSigningKeys.PublicKeyPemOf(EventSigningKeys.NewPrivateKeyPem()))),
            "not-json" => "[{",
            _ => EventSigningKeys.RetiredKeysJson(("2026-10", "not a key"))
        };

        var ex = Assert.Throws<InvalidOperationException>(
            () => EventSigningKeyValidator.Load(Settings(EventSigningKeys.NewPrivateKeyPem(), "2026-12", retired), isDevelopment: false));
        Assert.Contains(EventSigningKeys.RetiredKeysSetting, ex.Message);
    }

    [Fact]
    public void T17_27_Development_MakesItsOwnKey_WhenNoneIsSet()
    {
        var first = EventSigningKeyValidator.Load(Settings(null, null), isDevelopment: true);
        var second = EventSigningKeyValidator.Load(Settings(null, null), isDevelopment: true);

        Assert.True(first.Generated);
        Assert.StartsWith("dev-", first.CurrentKeyId, StringComparison.Ordinal);
        Assert.NotEqual(first.CurrentKeyId, second.CurrentKeyId);
        Assert.Single(first.Published);

        var set = EventSigningKeyValidator.Load(Settings(EventSigningKeys.NewPrivateKeyPem(), "2026-12"), isDevelopment: true);
        Assert.False(set.Generated);
        Assert.Equal("2026-12", set.CurrentKeyId);
    }

    [Fact]
    public void T17_27_TheOneShotCommands_ReturnBeforeTheKeyIsRead()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Dealoware.Api", "Program.cs"));
        var keyRead = program.IndexOf("EventSigningKeyValidator.Load(", StringComparison.Ordinal);
        Assert.True(keyRead > 0);
        foreach (var command in new[] { "DatabaseMigrateCommand.IsMigrateArgs", "DatabaseRolesCommand.IsDbRolesArgs",
                     "DatabaseCheckCommand.IsDbCheckArgs", "AdminBootstrapLinkCommand.IsBootstrapLinkArgs" })
        {
            var at = program.IndexOf(command, StringComparison.Ordinal);
            Assert.True(at > 0 && at < keyRead, $"{command} must return before the signing key is read.");
        }
    }

    [Fact]
    public void T17_27_Process_Production_NoSigningKey_ExitsWithCode1()
    {
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = "",
            [EventSigningKeys.KeyIdSetting] = ""
        });

        Assert.Equal(1, exitCode);
        Assert.Contains(EventSigningKeys.KeySetting, stderr);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void T17_11_AnEmptyPlatformAddress_TurnsThePlatformOff(string? url)
    {
        var settings = EventDeliverySettings.From(_ => url, []);

        Assert.Null(settings.PlatformUrl);
        Assert.Null(settings.PlatformHost);
    }

    [Theory]
    [InlineData("https://platform.example.com/events", "platform.example.com")]
    [InlineData("https://api.core.dealoware.com/platform/events", "api.core.dealoware.com")]
    [InlineData(" https://Platform.Example.com:443/events ", "platform.example.com")]
    public void T17_11_APlatformAddressOfTheRightForm_IsTaken_DealowaresOwnNamesIncluded(string url, string host)
    {
        var settings = EventDeliverySettings.From(_ => url, []);

        Assert.Equal(host, settings.PlatformHost);
        Assert.Equal($"https://{host}/" + url.Trim().Split('/', 4)[3], settings.PlatformUrl);
    }

    [Theory]
    [InlineData("http://platform.example.com/events")]
    [InlineData("https://10.0.0.5/events")]
    [InlineData("https://platform.example.com:8443/events")]
    [InlineData("https://platform/events")]
    [InlineData("https://name.localhost/events")]
    [InlineData("https://platform.refused.example/events")]
    public void T17_11_APlatformAddressOfTheWrongForm_IsRefused(string url)
    {
        var error = Assert.Throws<InvalidOperationException>(() => EventDeliverySettings.From(_ => url, ["refused.example"]));

        Assert.Equal(EventDeliverySettings.BadPlatformUrl, error.Message);
    }

    [Fact]
    public void T17_11_Process_Production_ABadPlatformAddress_ExitsWithCode1()
    {
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            [EventDeliverySettings.PlatformUrlSetting] = "http://platform.example.com/events"
        });

        Assert.Equal(1, exitCode);
        Assert.Contains(EventDeliverySettings.PlatformUrlSetting, stderr);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The real API process in Production, past the checks before the signing key's.</summary>
    internal static (int ExitCode, string Stderr) RunApiProcess(IReadOnlyDictionary<string, string> settings)
    {
        var apiDll = Path.Combine(AppContext.BaseDirectory, "Dealoware.Api.dll");
        Assert.True(File.Exists(apiDll), $"Expected Api dll next to tests at {apiDll}");
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"exec \"{apiDll}\"",
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment[JwtSigningKeyValidator.EnvironmentVariableName] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        start.Environment["DB_HOST"] = "127.0.0.1";
        start.Environment["DB_NAME"] = "dealoware_test";
        if (TestStartup.TestCertificatePath is { } certPath)
            start.Environment[DatabaseProviderSelector.RdsCertPathEnvVar] = certPath;
        foreach (var (name, value) in settings)
            start.Environment[name] = value;

        using var process = Process.Start(start);
        Assert.NotNull(process);
        process!.StandardInput.Close();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            Assert.Fail("Dealoware.Api should exit promptly when its start is refused.");
        }

        _ = stdoutTask.GetAwaiter().GetResult();
        return (process.ExitCode, stderrTask.GetAwaiter().GetResult());
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
