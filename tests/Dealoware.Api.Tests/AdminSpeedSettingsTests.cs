using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-24 (task document 2.12): the five speed limits on the engine settings page and their admin
/// routes. No row is seeded: the read gives the default, the first change stores the row, audited.
/// Out-of-range values are refused; a bad row is read as the default with one Warning line; a
/// change applies within a minute. On a PostgreSQL database of its own (the rows would change
/// every other class's limits); in CI's PostgreSQL list by name.
/// </summary>
public sealed class AdminSpeedSettingsTests
{
    private static string PathOf(string key) => AdminEngineSettingsEndpoints.SpeedPaths[key];

    private static async Task<(JsonElement Body, string ETag)> ReadOkAsync(SpeedWebApplicationFactory host, Guid session, string key)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, PathOf(key), session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return (JsonDocument.Parse(text).RootElement.Clone(), response.Headers.ETag!.ToString());
    }

    private static Task<HttpResponseMessage> PatchAsync(SpeedWebApplicationFactory host, Guid session, string key, string value, string etag)
        => AdminSendAsync(host, HttpMethod.Patch, PathOf(key), session, body: $$"""{"value":{{value}}}""",
            headers: new Dictionary<string, string> { ["If-Match"] = etag });

    private static async Task<SpeedSettingsWebApplicationFactory> HostAsync(IReadOnlyDictionary<string, string?>? settings = null)
    {
        var host = new SpeedSettingsWebApplicationFactory(settings);
        await ClearSpeedSettingsAsync(host);
        return host;
    }

    [Fact]
    public async Task T18_24_WithNoRow_EachReadsItsDefault_AtVersion0_AndThePageShowsTheFiveWithTheirDefaults()
    {
        await using var host = await HostAsync(Limits(key: 600, address: 3000, changes: 120, searches: 30, starts: 100));
        try
        {
            var session = await AdminSessionAsync(host);
            var expected = new Dictionary<string, int>
            {
                [SpeedLimit.KeyPerMinuteKey] = 600, [SpeedLimit.AddressPerMinuteKey] = 3000,
                [SpeedLimit.ParticipantChangesPerMinuteKey] = 120, [SpeedLimit.ParticipantSearchesPerMinuteKey] = 30,
                [SpeedLimit.StartsPerDayKey] = 100,
            };
            foreach (var (key, value) in expected)
            {
                var (body, _) = await ReadOkAsync(host, session, key);
                Assert.Equal(SpeedLimit.RowIds[key], body.GetProperty("id").GetGuid());
                Assert.Equal(key, body.GetProperty("key").GetString());
                Assert.Equal(value, body.GetProperty("value").GetInt32());
                Assert.Equal(0, body.GetProperty("version").GetInt32());
            }

            using var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
            var html = await page.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            foreach (var (key, value) in expected)
            {
                Assert.Contains($"id=\"speed-missing-{key}\"", html, StringComparison.Ordinal);
                Assert.Contains(System.Net.WebUtility.HtmlEncode(AdminConsoleCopy.SpeedLimitSettingMissing(value)), html, StringComparison.Ordinal);
                Assert.Contains($"data-api=\"{PathOf(key)}\"", html, StringComparison.Ordinal);
                Assert.Contains($"<dt>{System.Net.WebUtility.HtmlEncode(AdminConsoleCopy.SpeedLimitName(key))}</dt>", html, StringComparison.Ordinal);
            }
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }

    [Fact]
    public async Task T18_24_TheFirstChange_StoresTheRow_Audited_AndTheNextReadAndThePageShowIt_AndAStaleTokenIs409()
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            var key = SpeedLimit.ParticipantSearchesPerMinuteKey;
            var (_, etag) = await ReadOkAsync(host, session, key);
            var started = DateTimeOffset.UtcNow.AddSeconds(-5);

            using (var saved = await PatchAsync(host, session, key, "45", etag))
            {
                var text = await saved.Content.ReadAsStringAsync();
                Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {text}");
                var body = JsonDocument.Parse(text).RootElement;
                Assert.Equal(45, body.GetProperty("value").GetInt32());
                Assert.Equal(1, body.GetProperty("version").GetInt32());
            }

            var row = await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key));
            Assert.Equal(("45", 1u, SpeedLimit.RowIds[key]), (row.Value, row.Version, row.Id));
            var audit = Assert.Single(await host.ReadAsync(db => db.AdminAuditLog.AsNoTracking()
                .Where(a => a.EntityId == SpeedLimit.RowIds[key] && a.Timestamp >= started).ToListAsync()));
            Assert.Equal(AdminEngineSettingsEndpoints.AuditEntityType, audit.EntityType);
            Assert.Contains("45", audit.AfterSnapshot, StringComparison.Ordinal);
            Assert.DoesNotContain("45", audit.BeforeSnapshot ?? string.Empty, StringComparison.Ordinal);

            // The version-0 token again: the row is stored now, so it is stale.
            using (var stale = await PatchAsync(host, session, key, "46", etag))
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal("45", (await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key))).Value);

            var (after, _) = await ReadOkAsync(host, session, key);
            Assert.Equal(45, after.GetProperty("value").GetInt32());
            using var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
            var html = await page.Content.ReadAsStringAsync();
            Assert.DoesNotContain($"id=\"speed-missing-{key}\"", html, StringComparison.Ordinal);
            Assert.Contains($"<div class=\"view\">45</div>", html, StringComparison.Ordinal);
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1000001")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("\"60\"")]
    [InlineData("null")]
    public async Task T18_24_AValueOutOfRange_Is400WithTheMessage_NothingStored(string value)
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            var key = SpeedLimit.KeyPerMinuteKey;
            var (_, etag) = await ReadOkAsync(host, session, key);
            var started = DateTimeOffset.UtcNow.AddSeconds(-5);

            using var refused = await PatchAsync(host, session, key, value, etag);
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{(int)refused.StatusCode}: {text}");
            var body = JsonDocument.Parse(text).RootElement;
            var field = Assert.Single(body.GetProperty("fields").EnumerateObject());
            Assert.Equal(("value", AdminEditCopy.SpeedLimitInvalid), (field.Name, field.Value.GetString()));
            Assert.False(await host.ReadAsync(db => db.EngineSettings.AnyAsync(s => s.Key == key)));
            Assert.False(await host.ReadAsync(db => db.AdminAuditLog.AnyAsync(a => a.EntityId == SpeedLimit.RowIds[key] && a.Timestamp >= started)));
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }

    [Fact]
    public async Task T18_24_AChangeAppliesWithinAMinute_AndABadRowIsReadAsTheDefault_WithOneWarningLine()
    {
        await using var host = await HostAsync(Limits(key: 50, changes: 40));
        try
        {
            var party = await RegisterAsync(host);
            var session = await AdminSessionAsync(host);
            await AwayFromWindowEdgeAsync(host);
            for (var i = 0; i < 3; i++)
                Assert.Equal(HttpStatusCode.OK, (await party.Client.GetAsync("/negotiations")).StatusCode);

            // The operator lowers the per-key limit to 2: the copy holds its limits for up to a minute.
            var (_, etag) = await ReadOkAsync(host, session, SpeedLimit.KeyPerMinuteKey);
            using (var saved = await PatchAsync(host, session, SpeedLimit.KeyPerMinuteKey, "2", etag))
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await party.Client.GetAsync("/negotiations")).StatusCode);
            host.Clock.Move(TimeSpan.FromSeconds(61));
            await AssertRateLimitedAsync(await party.Client.GetAsync("/negotiations"));

            // A row that is not a limit (written by hand): the default, and one Warning line a read.
            await host.ReadAsync(db => db.EngineSettings.Where(s => s.Key == SpeedLimit.KeyPerMinuteKey)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "12abc")));
            host.LogCollector.Clear();
            host.Clock.Move(TimeSpan.FromSeconds(61));
            var other = await RegisterAsync(host, peer: "198.51.100.120");
            Assert.Equal(HttpStatusCode.OK, (await other.Client.GetAsync("/negotiations")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await other.Client.GetAsync("/negotiations")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await other.Client.GetAsync("/negotiations")).StatusCode);
            var warnings = host.LogCollector.Lines.Where(l => l.Contains("|Warning|", StringComparison.Ordinal)
                                                              && l.Contains(SpeedLimit.KeyPerMinuteKey, StringComparison.Ordinal)).ToList();
            Assert.Single(warnings);
            Assert.Contains("the default 50 is used", warnings[0], StringComparison.Ordinal);
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }
}
