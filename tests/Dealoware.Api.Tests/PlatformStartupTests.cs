using System.Buffers.Text;
using System.Security.Cryptography;
using Dealoware.Api.Platform;
using Dealoware.Infrastructure.Events;
using static Dealoware.Api.Tests.EventStartupTests;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-03 (task document 2.3, 2.4, 3.1): the start-up check. A Platform identity with open
/// sign-up on (set or missing) stops the start with code 1 and one line saying why; so does a
/// malformed <c>DEALOWARE_PLATFORM_KEYS</c> (a short secret, a bad key ID, three entries, a
/// repeat) or a bad <c>DEALOWARE_OPEN_SIGNUP</c>. The start-up line names the key IDs, never a
/// secret. The real process, as <see cref="EventStartupTests"/>.
/// </summary>
[Collection("AdminHostProcessTests")]
public class PlatformStartupTests
{
    private static string Secret(int bytes = 32) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));

    public static TheoryData<string, string?, string> Refused()
    {
        var s1 = Secret();
        return new TheoryData<string, string?, string>
        {
            { $"k1:{Secret()}", "on", "open sign-up is on" },
            { $"k1:{Secret()}", null, "not set, so on" },
            { $"k1:{Secret(31)}", "off", "shorter than 32 bytes" },
            { $"K_1:{Secret()}", "off", "a key ID must be" },
            { $"k1:{Secret()};k2:{Secret()};k3:{Secret()}", "off", "at most 2" },
            { $"k1:{s1};k1:{Secret()}", "off", "given twice" },
            { $"k1:{s1};k2:{s1}", "off", "the secret of another key ID" },
            { "k1", "off", "kid:secret" },
            { "", "maybe", "must be on or off" },
        };
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void T20_03_TheSettings_AreRefused_WithAReason_AndNoSecret(string keys, string? openSignUp, string reason)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(key => key switch
        {
            PlatformSettings.KeysSetting => keys,
            PlatformSettings.OpenSignUpSetting => openSignUp,
            _ => null
        }));

        Assert.Contains(reason, ex.Message);
        foreach (var entry in keys.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var secret = entry.Contains(':') ? entry[(entry.IndexOf(':') + 1)..] : null;
            if (!string.IsNullOrEmpty(secret))
                Assert.DoesNotContain(secret, ex.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void T20_03_Process_TheSettings_ExitWithCode1(string keys, string? openSignUp, string reason)
    {
        var settings = new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            [PlatformSettings.KeysSetting] = keys,
        };
        if (openSignUp is not null)
            settings[PlatformSettings.OpenSignUpSetting] = openSignUp;

        var (exitCode, stderr) = RunApiProcess(settings);

        Assert.Equal(1, exitCode);
        Assert.Contains(reason, stderr);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
        foreach (var entry in keys.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(e => e.Contains(':')))
            Assert.DoesNotContain(entry[(entry.IndexOf(':') + 1)..], stderr);
    }

    [Fact]
    public void T20_03_ASecretThatIsTheTokenSigningKey_IsRefused_AsTextOrAsItsBytes()
    {
        var shared = Secret(48);
        PlatformSettings Read(string keys) => PlatformSettings.Read(key => key switch
        {
            PlatformSettings.KeysSetting => keys,
            PlatformSettings.OpenSignUpSetting => "off",
            _ => null
        }, tokenSigningKey: shared);

        var asText = Assert.Throws<InvalidOperationException>(() => Read($"k1:{shared}"));
        Assert.Contains("the token signing key", asText.Message);
        Assert.DoesNotContain(shared, asText.Message);
        var asBytes = Assert.Throws<InvalidOperationException>(() => Read($"k1:{Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(shared))}"));
        Assert.Contains("the token signing key", asBytes.Message);
        Assert.True(Read($"k1:{Secret()}").IdentitySet);
    }

    [Fact]
    public void T20_03_Process_ASecretThatIsTheTokenSigningKey_ExitsWithCode1()
    {
        var shared = Secret(48);
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            [Dealoware.Infrastructure.Auth.JwtSigningKeyValidator.EnvironmentVariableName] = shared,
            [PlatformSettings.KeysSetting] = $"k1:{shared}",
            [PlatformSettings.OpenSignUpSetting] = "off",
        });

        Assert.Equal(1, exitCode);
        Assert.Contains("the token signing key", stderr);
        Assert.DoesNotContain(shared, stderr);
    }

    [Fact]
    public void T20_03_TheStartUpLine_NamesTheKeyIds_NeverASecret()
    {
        var a = Secret();
        var b = Secret(48);
        var settings = PlatformSettings.Read(key => key switch
        {
            PlatformSettings.KeysSetting => $"a:{a}; b:{b}",
            PlatformSettings.OpenSignUpSetting => "off",
            _ => null
        });

        var line = settings.StartupLine();

        Assert.Equal("[Platform] identity: set (keys: a, b); open sign-up: off; verified-email rule: on", line);
        Assert.DoesNotContain(a, line);
        Assert.DoesNotContain(b, line);
        Assert.False(settings.NoWayToMakeParticipants);
    }

    [Theory]
    [InlineData(null, null, "[Platform] identity: not set; open sign-up: on; verified-email rule: off", false)]
    [InlineData("", "on", "[Platform] identity: not set; open sign-up: on; verified-email rule: off", false)]
    [InlineData(null, "off", "[Platform] identity: not set; open sign-up: off; verified-email rule: off", true)]
    public void T20_03_WithNoIdentity_TheEngineStartsAsToday(string? keys, string? openSignUp, string line, bool noWay)
    {
        var settings = PlatformSettings.Read(key => key switch
        {
            PlatformSettings.KeysSetting => keys,
            PlatformSettings.OpenSignUpSetting => openSignUp,
            _ => null
        });

        Assert.Equal(line, settings.StartupLine());
        Assert.False(settings.IdentitySet);
        Assert.False(settings.VerifiedEmailRuleApplies);
        Assert.Equal(noWay, settings.NoWayToMakeParticipants);
    }

    [Fact]
    public async Task T20_03_TheHost_WritesTheStartUpLine()
    {
        await using var host = new PlatformTestHost();
        _ = host.Services;

        var lines = host.LogCollector.Lines;
        Assert.Contains(lines, l => l.Contains($"[Platform] identity: set (keys: {PlatformTestHost.KeyId}); open sign-up: off; verified-email rule: on", StringComparison.Ordinal));
        Assert.DoesNotContain(Base64Url.EncodeToString(host.Secret), string.Join('\n', lines));
    }

    // ---- T25-23 (the T25 task document (private), section 2.8): the published test-only keys ----

    [Fact]
    public void T25_23_Process_ThePublishedPlatformKey_ExitsWithCode1_OutsideDevelopment()
    {
        var keys = PlatformContract.Keys;
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            [PlatformSettings.KeysSetting] = keys.PlatformSetting,
            [PlatformSettings.OpenSignUpSetting] = "off",
        });

        Assert.Equal(1, exitCode);
        Assert.Contains(PlatformSettings.KeysSetting, stderr);
        Assert.Contains("published test-only key", stderr);
        Assert.DoesNotContain(keys.PlatformSecretText, stderr);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T25_23_Process_ThePublishedEventKey_ExitsWithCode1_OutsideDevelopment(bool retired)
    {
        var keys = PlatformContract.Keys;
        var settings = retired
            ? new Dictionary<string, string>
            {
                [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
                [EventSigningKeys.KeyIdSetting] = "2027-01",
                [EventSigningKeys.RetiredKeysSetting] = EventSigningKeys.RetiredKeysJson(("2026-12", EventSigningKeys.PublicKeyPemOf(keys.EventKeyPem))),
            }
            : new Dictionary<string, string>
            {
                [EventSigningKeys.KeySetting] = keys.EventKeyPem,
                [EventSigningKeys.KeyIdSetting] = "2026-12",
            };

        var (exitCode, stderr) = RunApiProcess(settings);

        Assert.Equal(1, exitCode);
        Assert.Contains(retired ? EventSigningKeys.RetiredKeysSetting : EventSigningKeys.KeySetting, stderr);
        Assert.Contains("published test-only key", stderr);
        Assert.DoesNotContain("PRIVATE KEY", stderr);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }
}
