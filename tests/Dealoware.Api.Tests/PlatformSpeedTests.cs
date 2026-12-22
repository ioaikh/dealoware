using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-25 (task document 2.10): the Platform's speed count. A signed call is counted against the
/// one subject <c>platform</c>, not its address, under <c>speed-platform-per-minute</c>; a call
/// with a bad Platform header is counted against its address; a pass counts its <c>jti</c> as the
/// key, and its participant. The setting is read, changed and audited on the engine settings page
/// as T18's five, and refused below the address setting's minimum. Runs on SQLite and in CI's
/// PostgreSQL job.
/// </summary>
public class PlatformSpeedTests
{
    [Fact]
    public async Task T20_25_ASignedCall_IsCountedAgainstPlatform_NotItsAddress_PastTheAddressLimit()
    {
        await using var host = new PlatformTestHost(more: Limits(address: 3));
        await AwayFromWindowEdgeAsync(host);
        const string peer = "198.51.100.90";
        var platformBefore = await CountOfAsync(host, SpeedWindow.PlatformKind, SpeedWindow.PlatformSubject);

        // The address allows 3 a minute; five signed calls from it all pass.
        for (var i = 0; i < 5; i++)
        {
            using var response = await SendAsync(host, Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() }), peer);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        Assert.Equal(platformBefore + 5, await CountOfAsync(host, SpeedWindow.PlatformKind, SpeedWindow.PlatformSubject));
        Assert.Empty(await CountersAsync(host, SpeedWindow.AddressKind));

        // An unsigned call from that address is counted there as ever: the address still has its
        // whole limit of 3 (the signed calls took none of it), and the 4th unsigned call is 429.
        using var client = host.ClientFrom(peer);
        for (var i = 0; i < 3; i++)
        {
            using var unsigned = await client.GetAsync(Dealoware.Api.Endpoints.EventKeysEndpoints.KeysPath);
            Assert.Equal(HttpStatusCode.OK, unsigned.StatusCode);
        }

        Assert.Single(await CountersAsync(host, SpeedWindow.AddressKind));
        using var fourth = await client.GetAsync(Dealoware.Api.Endpoints.EventKeysEndpoints.KeysPath);
        await AssertRateLimitedAsync(fourth);
    }

    [Fact]
    public async Task T20_25_SpeedPlatformPerMinute_RefusesWithT18s429()
    {
        var limits = Limits();
        limits[$"{SpeedLimit.DefaultsSection}:{SpeedLimit.PlatformPerMinuteKey}"] = "2";
        await using var host = new PlatformTestHost(more: limits);
        await AwayFromWindowEdgeAsync(host);
        if (await CountOfAsync(host, SpeedWindow.PlatformKind, SpeedWindow.PlatformSubject) > 0)
            await MoveWindowsBackAsync(host, w => w.Kind == SpeedWindow.PlatformKind, TimeSpan.FromMinutes(2));

        for (var i = 0; i < 2; i++)
        {
            using var ok = await SignedAsync(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() });
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        var platformRef = NewRef();
        using var refused = await SignedAsync(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = NewEmail() });
        await AssertRateLimitedAsync(refused);
        Assert.False(await host.ReadAsync(db => db.Participants.AnyAsync(p => p.PlatformRef == platformRef)));
    }

    [Fact]
    public async Task T20_25_ACallWithABadPlatformHeader_IsCountedAgainstItsAddress()
    {
        await using var host = new PlatformTestHost();
        await AwayFromWindowEdgeAsync(host);
        var platformBefore = await CountOfAsync(host, SpeedWindow.PlatformKind, SpeedWindow.PlatformSubject);

        using var response = await SendAsync(host, Sign(host, HttpMethod.Post, "/platform/participants",
            new { platformRef = NewRef(), contactEmail = NewEmail() }, secret: PlatformTestHost.NewSecret()), "198.51.100.91");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var address = Assert.Single(await CountersAsync(host, SpeedWindow.AddressKind));
        Assert.Equal(1, address.Count);
        Assert.Equal(platformBefore, await CountOfAsync(host, SpeedWindow.PlatformKind, SpeedWindow.PlatformSubject));
    }

    [Fact]
    public async Task T20_25_APass_CountsItsJti_AsTheKey_AndItsParticipant()
    {
        await using var host = new PlatformTestHost();
        await AwayFromWindowEdgeAsync(host);
        var (sub, id) = await CreateParticipantAsync(host);
        var pass = await IssuePassAsync(host, sub, NewSession());
        var jti = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(pass).Id;

        using var response = await WithPassAsync(host, pass, HttpMethod.Patch, "/profile", new { displayName = "Counted" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await CountOfAsync(host, SpeedWindow.KeyKind, jti));
        Assert.Equal(1, await CountOfAsync(host, SpeedWindow.ChangesKind, id.ToString("D")));
    }

    [Fact]
    public async Task T20_25_TheSetting_IsReadChangedAndAudited_OnTheEngineSettingsPage_AndRefusedBelowTheAddressMinimum()
    {
        await using var host = new SpeedSettingsWebApplicationFactory();
        await ClearSpeedSettingsAsync(host);
        try
        {
            var key = SpeedLimit.PlatformPerMinuteKey;
            var path = AdminEngineSettingsEndpoints.SpeedPaths[key];
            var session = await AdminSessionAsync(host);

            using var read = await AdminSendAsync(host, HttpMethod.Get, path, session);
            var readText = await read.Content.ReadAsStringAsync();
            Assert.True(read.StatusCode == HttpStatusCode.OK, $"{(int)read.StatusCode}: {readText}");
            var body = JsonDocument.Parse(readText).RootElement;
            Assert.Equal(SpeedLimit.PlatformPerMinuteDefault, body.GetProperty("value").GetInt32());
            Assert.Equal(SpeedLimit.RowIds[key], body.GetProperty("id").GetGuid());
            var etag = read.Headers.ETag!.ToString();

            var minimum = SpeedLimit.MinOf(SpeedLimit.AddressPerMinuteKey);
            Assert.Equal(minimum, SpeedLimit.MinOf(key));
            using (var low = await AdminSendAsync(host, HttpMethod.Patch, path, session, body: $$"""{"value":{{minimum - 1}}}""",
                       headers: new Dictionary<string, string> { ["If-Match"] = etag }))
            {
                var text = await low.Content.ReadAsStringAsync();
                Assert.True(low.StatusCode == HttpStatusCode.BadRequest, $"{(int)low.StatusCode}: {text}");
                Assert.Contains(AdminEditCopy.SpeedLimitInvalid(key), text);
            }

            var started = DateTimeOffset.UtcNow.AddSeconds(-5);
            using (var saved = await AdminSendAsync(host, HttpMethod.Patch, path, session, body: """{"value":45000}""",
                       headers: new Dictionary<string, string> { ["If-Match"] = etag }))
            {
                var text = await saved.Content.ReadAsStringAsync();
                Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {text}");
            }

            Assert.Equal("45000", (await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key))).Value);
            Assert.Single(await host.ReadAsync(db => db.AdminAuditLog.AsNoTracking()
                .Where(a => a.EntityId == SpeedLimit.RowIds[key] && a.Timestamp >= started).ToListAsync()));

            using var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
            var html = await page.Content.ReadAsStringAsync();
            Assert.Contains($"data-api=\"{path}\"", html, StringComparison.Ordinal);
            Assert.Contains(System.Net.WebUtility.HtmlEncode(AdminConsoleCopy.SpeedLimitName(key)), html, StringComparison.Ordinal);
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }

    private static Task<int> CountOfAsync(SpeedWebApplicationFactory host, string kind, string subject)
        => host.ReadAsync(async db => await db.SpeedWindows.AsNoTracking()
            .Where(w => w.Kind == kind && w.Subject == subject)
            .Select(w => (int?)w.Count)
            .FirstOrDefaultAsync() ?? 0);
}
