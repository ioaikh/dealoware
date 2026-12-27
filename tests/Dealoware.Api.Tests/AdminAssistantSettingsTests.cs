using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-25 (task document 2.9; A6, E5.5), the part T22c builds: the assistant's settings on the
/// engine settings page, under "The assistant", and their admin routes; T47-16 adds the fifth,
/// "private additions wait", whose own tests are <see cref="AdminKnowledgeSettingTests"/>. No row is seeded: the read
/// gives the default, the first change stores the row, each change with the page's version check
/// and an audit row. A value outside its range is refused; a missing or broken row is read as the
/// default (the broken one said once a minute); "every accept waits" is off only for <c>off</c>; a
/// change of a limit acts within a minute. The clauses of the setting acting on the next doorway
/// accept and of <c>everyAcceptWaits</c> on the copy answers are T22f's. On the speed settings'
/// PostgreSQL database of their own (a row here changes the engine's limits for every class); in
/// CI's PostgreSQL list by name.
/// </summary>
public sealed class AdminAssistantSettingsTests
{
    private static string PathOf(string key) => AdminEngineSettingsEndpoints.AssistantPaths[key];

    private static async Task<(JsonElement Body, string ETag)> ReadOkAsync(SpeedWebApplicationFactory host, Guid session, string key)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, PathOf(key), session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return (JsonDocument.Parse(text).RootElement.Clone(), response.Headers.ETag!.ToString());
    }

    private static Task<HttpResponseMessage> PatchAsync(SpeedWebApplicationFactory host, Guid session, string key, string json, string etag)
        => AdminSendAsync(host, HttpMethod.Patch, PathOf(key), session, body: $$"""{"value":{{json}}}""",
            headers: new Dictionary<string, string> { ["If-Match"] = etag });

    private static async Task<SpeedSettingsWebApplicationFactory> HostAsync()
    {
        var host = new SpeedSettingsWebApplicationFactory();
        await ClearAsync(host);
        return host;
    }

    /// <summary>Removes every assistant setting's row (a test on its own database leaves none behind).</summary>
    private static Task ClearAsync(SpeedWebApplicationFactory host)
    {
        var keys = AssistantSetting.Keys.ToArray();
        return host.ReadAsync(db => db.EngineSettings.Where(s => keys.Contains(s.Key)).ExecuteDeleteAsync());
    }

    /// <summary>A row written by hand, as no console change can write one the setting does not allow.</summary>
    private static Task WriteByHandAsync(SpeedWebApplicationFactory host, string key, string value)
        => host.ReadAsync(async db =>
        {
            await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
            var row = EngineSetting.Unsaved(AssistantSetting.RowIds[key], key);
            row.Edit(value, DateTimeOffset.UtcNow);
            db.EngineSettings.Add(row);
            return await db.SaveChangesAsync();
        });

    /// <summary>"Every accept waits" as a doorway accept reads it: one row read on a context of its own.</summary>
    private static async Task<bool> EveryAcceptWaitsAsync(SpeedWebApplicationFactory host)
    {
        using var scope = host.Services.CreateScope();
        return await host.Services.GetRequiredService<AssistantSettings>()
            .EveryAcceptWaitsAsync(scope.ServiceProvider.GetRequiredService<IEngineSettingRepository>(), CancellationToken.None);
    }

    private static ValueTask<AssistantLimits> LimitsAsync(SpeedWebApplicationFactory host)
        => host.Services.GetRequiredService<AssistantSettings>().LimitsAsync(CancellationToken.None);

    private static List<string> WarningsNaming(SpeedWebApplicationFactory host, string key)
        => host.LogCollector.Lines.Where(l => l.Contains("|Warning|", StringComparison.Ordinal) && l.Contains(key, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// The ids of the audit rows already stored for a setting's row. The class's PostgreSQL database
    /// is shared by its hosts and keeps the audit rows of earlier tests, all stamped by a frozen admin
    /// clock, so a test tells its own rows by id, not by time (as NegotiationDealAdminTests does).
    /// </summary>
    private static Task<HashSet<Guid>> AuditIdsAsync(SpeedWebApplicationFactory host, Guid id)
        => host.ReadAsync(async db => (await db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == id).Select(a => a.Id).ToListAsync()).ToHashSet());

    /// <summary>The audit rows stored for a setting's row since <paramref name="earlier"/> was taken.</summary>
    private static async Task<List<Dealoware.Domain.Admin.AdminAuditEntry>> AuditsSinceAsync(SpeedWebApplicationFactory host, Guid id, HashSet<Guid> earlier)
        => (await host.ReadAsync(db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == id).ToListAsync()))
            .Where(a => !earlier.Contains(a.Id)).ToList();

    private static int LimitOf(AssistantLimits limits, string key) => key switch
    {
        AssistantSetting.RoundLimitKey => limits.RoundLimit,
        AssistantSetting.DailyCallLimitKey => limits.DailyCallLimit,
        AssistantSetting.SafetyLimitKey => limits.SafetyLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null)
    };

    /// <summary>The audit of a change from <paramref name="before"/> to <paramref name="after"/>, told by its snapshots, not by its place.</summary>
    private static bool IsChange(Dealoware.Domain.Admin.AdminAuditEntry audit, string? before, string after)
        => audit.AfterSnapshot.Contains($"\"{after}\"", StringComparison.Ordinal)
           && (before is null || (audit.BeforeSnapshot ?? string.Empty).Contains($"\"{before}\"", StringComparison.Ordinal))
           && !(audit.BeforeSnapshot ?? string.Empty).Contains($"\"{after}\"", StringComparison.Ordinal);

    [Fact]
    public void T22_25_TheFiveSettings_KeysRowIdsDefaultsAndRanges()
    {
        Assert.Equal(
            ["assistant-every-accept-waits", "assistant-rounds-per-negotiation", "assistant-calls-per-negotiation-per-day", "assistant-calls-per-participant-per-day", "assistant-private-additions-wait"],
            AssistantSetting.Keys.ToArray());
        Assert.Equal(new Guid("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100900"), AssistantSetting.RowIds[AssistantSetting.EveryAcceptWaitsKey]);
        Assert.Equal(new Guid("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100a00"), AssistantSetting.RowIds[AssistantSetting.RoundLimitKey]);
        Assert.Equal(new Guid("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100b00"), AssistantSetting.RowIds[AssistantSetting.DailyCallLimitKey]);
        Assert.Equal(new Guid("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100c00"), AssistantSetting.RowIds[AssistantSetting.SafetyLimitKey]);
        Assert.Equal(new Guid("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100d00"), AssistantSetting.RowIds[AssistantSetting.PrivateAdditionsWaitKey]);
        Assert.All(AssistantSetting.Keys, key => Assert.True(key.Length <= EngineSetting.MaxKeyLength, key));

        // No row of another setting shares a key or a row id with them.
        Assert.Empty(AssistantSetting.Keys.Intersect(Dealoware.Domain.Speed.SpeedLimit.Keys));
        Assert.Empty(AssistantSetting.RowIds.Values.Intersect(Dealoware.Domain.Speed.SpeedLimit.RowIds.Values));
        Assert.DoesNotContain(EngineSetting.ListingLimitId, AssistantSetting.RowIds.Values);
        Assert.DoesNotContain(EngineSetting.PauseLimitId, AssistantSetting.RowIds.Values);

        Assert.Equal((20, 1, 100), (AssistantSetting.DefaultOf(AssistantSetting.RoundLimitKey), AssistantSetting.MinOf(AssistantSetting.RoundLimitKey), AssistantSetting.MaxOf(AssistantSetting.RoundLimitKey)));
        Assert.Equal((100, 1, 10_000), (AssistantSetting.DefaultOf(AssistantSetting.DailyCallLimitKey), AssistantSetting.MinOf(AssistantSetting.DailyCallLimitKey), AssistantSetting.MaxOf(AssistantSetting.DailyCallLimitKey)));
        Assert.Equal((1_000, 1, 1_000_000), (AssistantSetting.DefaultOf(AssistantSetting.SafetyLimitKey), AssistantSetting.MinOf(AssistantSetting.SafetyLimitKey), AssistantSetting.MaxOf(AssistantSetting.SafetyLimitKey)));

        // The sets' settings fall inside the ranges (task document 2.9): limitTestSettings and qualitySettings.
        Assert.True(AssistantSetting.IsLimit(AssistantSetting.RoundLimitKey, 3) && AssistantSetting.IsLimit(AssistantSetting.RoundLimitKey, 10));
        Assert.True(AssistantSetting.IsLimit(AssistantSetting.DailyCallLimitKey, 15) && AssistantSetting.IsLimit(AssistantSetting.DailyCallLimitKey, 60));
        Assert.True(AssistantSetting.IsLimit(AssistantSetting.SafetyLimitKey, 500));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("on", true)]
    [InlineData("off", false)]
    [InlineData("OFF", true)]
    [InlineData("Off", true)]
    [InlineData(" off", true)]
    [InlineData("off ", true)]
    [InlineData("", true)]
    [InlineData("no", true)]
    [InlineData("false", true)]
    [InlineData("0", true)]
    public void T22_25_ASwitch_IsOffOnlyForTheExactTextOff(string? stored, bool on)
        => Assert.Equal(on, AssistantSetting.SwitchFrom(stored));

    [Theory]
    [InlineData(AssistantSetting.RoundLimitKey, null, 20)]
    [InlineData(AssistantSetting.RoundLimitKey, "0", 20)]
    [InlineData(AssistantSetting.RoundLimitKey, "1", 1)]
    [InlineData(AssistantSetting.RoundLimitKey, "100", 100)]
    [InlineData(AssistantSetting.RoundLimitKey, "101", 20)]
    [InlineData(AssistantSetting.RoundLimitKey, "12abc", 20)]
    [InlineData(AssistantSetting.RoundLimitKey, " 5", 20)]
    [InlineData(AssistantSetting.RoundLimitKey, "-5", 20)]
    [InlineData(AssistantSetting.DailyCallLimitKey, "10000", 10_000)]
    [InlineData(AssistantSetting.DailyCallLimitKey, "10001", 100)]
    [InlineData(AssistantSetting.SafetyLimitKey, "1000000", 1_000_000)]
    [InlineData(AssistantSetting.SafetyLimitKey, "1000001", 1_000)]
    [InlineData(AssistantSetting.SafetyLimitKey, "1,000", 1_000)]
    public void T22_25_ALimitsStoredText_IsReadAsTheLimit_OrTheDefault(string key, string? stored, int expected)
        => Assert.Equal(expected, AssistantSetting.LimitFrom(key, stored));

    [Fact]
    public async Task T22_25_WithNoRow_EachReadsItsDefault_AtVersion0_AndThePageShowsTheFiveUnderTheAssistant()
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            foreach (var key in new[] { AssistantSetting.EveryAcceptWaitsKey, AssistantSetting.PrivateAdditionsWaitKey })
            {
                var (waits, _) = await ReadOkAsync(host, session, key);
                Assert.Equal(AssistantSetting.RowIds[key], waits.GetProperty("id").GetGuid());
                Assert.Equal(key, waits.GetProperty("key").GetString());
                Assert.Equal("on", waits.GetProperty("value").GetString());
                Assert.Equal(0, waits.GetProperty("version").GetInt32());
            }

            foreach (var (key, value) in new[] { (AssistantSetting.RoundLimitKey, 20), (AssistantSetting.DailyCallLimitKey, 100), (AssistantSetting.SafetyLimitKey, 1000) })
            {
                var (body, _) = await ReadOkAsync(host, session, key);
                Assert.Equal(AssistantSetting.RowIds[key], body.GetProperty("id").GetGuid());
                Assert.Equal(key, body.GetProperty("key").GetString());
                Assert.Equal(value, body.GetProperty("value").GetInt32());
                Assert.Equal(0, body.GetProperty("version").GetInt32());
            }

            Assert.True(await EveryAcceptWaitsAsync(host));
            host.Clock.Move(TimeSpan.FromSeconds(61));
            Assert.Equal(new AssistantLimits(20, 100, 1000), await LimitsAsync(host));

            using var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
            var html = await page.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var heading = html.IndexOf("<h2 id=\"assistant-heading\">The assistant</h2>", StringComparison.Ordinal);
            Assert.True(heading > 0, "No heading \"The assistant\" on the page.");
            // The heading comes after every speed limit's record, and the five come after it, in order.
            foreach (var speedKey in Dealoware.Domain.Speed.SpeedLimit.Keys)
                Assert.True(html.IndexOf($"id=\"details{AdminEngineSettingsPage.SpeedSuffix(speedKey)}\"", StringComparison.Ordinal) < heading, speedKey);
            var at = heading;
            foreach (var key in AssistantSetting.Keys)
            {
                var x = AdminEngineSettingsPage.AssistantSuffix(key);
                var record = html.IndexOf($"id=\"record{x}\"", StringComparison.Ordinal);
                Assert.True(record > at, $"{key} is not under the heading, in order.");
                at = record;
                Assert.Contains($"id=\"assistant-missing{x}\"", html, StringComparison.Ordinal);
                Assert.Contains($"data-api=\"{PathOf(key)}\"", html, StringComparison.Ordinal);
                Assert.Contains($"<dt>{AdminSignedOutPage.Encode(AdminConsoleCopy.AssistantSettingName(key))}</dt>", html, StringComparison.Ordinal);
                Assert.Contains(AdminSignedOutPage.Encode(AdminConsoleCopy.AssistantSettingHint(key)), html, StringComparison.Ordinal);
            }

            Assert.Contains(AdminSignedOutPage.Encode(AdminConsoleCopy.SwitchSettingMissing(on: true)), html, StringComparison.Ordinal);
            Assert.Contains(AdminSignedOutPage.Encode(AdminConsoleCopy.SpeedLimitSettingMissing(1000)), html, StringComparison.Ordinal);
            foreach (var key in new[] { AssistantSetting.EveryAcceptWaitsKey, AssistantSetting.PrivateAdditionsWaitKey })
            {
                var waitsX = AdminEngineSettingsPage.AssistantSuffix(key);
                Assert.Contains($"<fieldset id=\"edit-value{waitsX}\" class=\"edit-choice\" data-key=\"value\">", html, StringComparison.Ordinal);
                Assert.Contains($"id=\"edit-value-on{waitsX}\" name=\"value{waitsX}\" value=\"on\" checked", html, StringComparison.Ordinal);
                Assert.Contains($"id=\"edit-value-off{waitsX}\" name=\"value{waitsX}\" value=\"off\" aria-describedby", html, StringComparison.Ordinal);
            }

            Assert.Contains("<div class=\"view\">On</div>", html, StringComparison.Ordinal);
            Assert.Contains("<div class=\"view\">1,000</div>", html, StringComparison.Ordinal);
        }
        finally
        {
            await ClearAsync(host);
        }
    }

    [Theory]
    [InlineData(AssistantSetting.RoundLimitKey, 6, 100)]
    [InlineData(AssistantSetting.DailyCallLimitKey, 15, 10_000)]
    [InlineData(AssistantSetting.SafetyLimitKey, 500, 1_000_000)]
    public async Task T22_25_ALimitsChanges_AreStored_EachAudited_WithTheVersionCheck_AndTheLimitActsWithinAMinute(string key, int firstValue, int secondValue)
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            var id = AssistantSetting.RowIds[key];
            var fallback = AssistantSetting.DefaultOf(key);
            host.Clock.Move(TimeSpan.FromSeconds(61));
            Assert.Equal(fallback, LimitOf(await LimitsAsync(host), key));
            var (_, first) = await ReadOkAsync(host, session, key);
            var earlier = await AuditIdsAsync(host, id);

            using (var saved = await PatchAsync(host, session, key, firstValue.ToString(System.Globalization.CultureInfo.InvariantCulture), first))
            {
                var text = await saved.Content.ReadAsStringAsync();
                Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {text}");
                var body = JsonDocument.Parse(text).RootElement;
                Assert.Equal(firstValue, body.GetProperty("value").GetInt32());
                Assert.Equal(1, body.GetProperty("version").GetInt32());
            }

            var row = await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key));
            Assert.Equal((firstValue.ToString(System.Globalization.CultureInfo.InvariantCulture), 1u, id), (row.Value, row.Version, row.Id));

            // The version-0 token again, with a value the limit allows: stale.
            using (var stale = await PatchAsync(host, session, key, (firstValue + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), first))
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            // A second change with the token of the read after the first; that token is then stale too.
            var (_, second) = await ReadOkAsync(host, session, key);
            using (var again = await PatchAsync(host, session, key, secondValue.ToString(System.Globalization.CultureInfo.InvariantCulture), second))
                Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            using (var staleAgain = await PatchAsync(host, session, key, (firstValue + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), second))
                Assert.Equal(HttpStatusCode.Conflict, staleAgain.StatusCode);
            row = await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key));
            Assert.Equal((secondValue.ToString(System.Globalization.CultureInfo.InvariantCulture), 2u, id), (row.Value, row.Version, row.Id));

            // Two audit rows on the setting's row id, one a change: the refused ones wrote none.
            var audits = await AuditsSinceAsync(host, id, earlier);
            Assert.Equal(2, audits.Count);
            Assert.All(audits, a => Assert.Equal(AdminEngineSettingsEndpoints.AuditEntityType, a.EntityType));
            var firstText = firstValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var secondText = secondValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.Single(audits, a => IsChange(a, null, firstText));
            Assert.Single(audits, a => IsChange(a, firstText, secondText));

            // The copy holds the limits it read for up to a minute, then reads the change; the others keep their defaults.
            Assert.Equal(fallback, LimitOf(await LimitsAsync(host), key));
            host.Clock.Move(TimeSpan.FromSeconds(61));
            var limits = await LimitsAsync(host);
            foreach (var other in new[] { AssistantSetting.RoundLimitKey, AssistantSetting.DailyCallLimitKey, AssistantSetting.SafetyLimitKey })
                Assert.Equal(other == key ? secondValue : AssistantSetting.DefaultOf(other), LimitOf(limits, other));

            using var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
            var html = await page.Content.ReadAsStringAsync();
            var x = AdminEngineSettingsPage.AssistantSuffix(key);
            Assert.DoesNotContain($"id=\"assistant-missing{x}\"", html, StringComparison.Ordinal);
            var details = html.IndexOf($"id=\"details{x}\"", StringComparison.Ordinal);
            Assert.True(details > 0, key);
            Assert.Contains($"<div class=\"view\">{secondValue.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}</div>", html[details..html.IndexOf("</dl>", details, StringComparison.Ordinal)], StringComparison.Ordinal);
        }
        finally
        {
            await ClearAsync(host);
        }
    }

    [Fact]
    public async Task T22_25_EveryAcceptWaits_TurnedOffAndOnAgain_OnTheConsole_IsReadAtOnce_EachChangeAudited()
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            var key = AssistantSetting.EveryAcceptWaitsKey;
            var id = AssistantSetting.RowIds[key];
            var (_, etag) = await ReadOkAsync(host, session, key);
            var earlier = await AuditIdsAsync(host, id);

            using (var off = await PatchAsync(host, session, key, "\"off\"", etag))
            {
                var text = await off.Content.ReadAsStringAsync();
                Assert.True(off.StatusCode == HttpStatusCode.OK, $"{(int)off.StatusCode}: {text}");
                Assert.Equal("off", JsonDocument.Parse(text).RootElement.GetProperty("value").GetString());
            }

            // The version-0 token again: stale, and the row stays off.
            using (var stale = await PatchAsync(host, session, key, "\"on\"", etag))
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal(("off", 1u), await host.ReadAsync(async db =>
            {
                var r = await db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key);
                return (r.Value, r.Version);
            }));

            // Read by one row read: no minute's wait.
            Assert.False(await EveryAcceptWaitsAsync(host));
            using (var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session))
            {
                var html = await page.Content.ReadAsStringAsync();
                var x = AdminEngineSettingsPage.AssistantSuffix(key);
                Assert.Contains("<div class=\"view\">Off</div>", html, StringComparison.Ordinal);
                Assert.Contains($"id=\"edit-value-off{x}\" name=\"value{x}\" value=\"off\" checked", html, StringComparison.Ordinal);
                Assert.DoesNotContain($"id=\"assistant-missing{x}\"", html, StringComparison.Ordinal);
            }

            (_, etag) = await ReadOkAsync(host, session, key);
            using (var on = await PatchAsync(host, session, key, "\"on\"", etag))
                Assert.Equal(HttpStatusCode.OK, on.StatusCode);
            Assert.True(await EveryAcceptWaitsAsync(host));

            var row = await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == key));
            Assert.Equal(("on", 2u, id), (row.Value, row.Version, row.Id));
            var audits = await AuditsSinceAsync(host, id, earlier);
            Assert.Equal(2, audits.Count);
            Assert.All(audits, a => Assert.Equal(AdminEngineSettingsEndpoints.AuditEntityType, a.EntityType));
            Assert.Single(audits, a => IsChange(a, null, "off"));
            Assert.Single(audits, a => IsChange(a, "off", "on"));

            // Saving the value already stored is the edit's "No changes" (400), and writes no audit row.
            (_, etag) = await ReadOkAsync(host, session, key);
            using (var same = await PatchAsync(host, session, key, "\"on\"", etag))
            {
                Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
                Assert.Contains(AdminEditCopy.NoChanges, await same.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.Equal(2, (await AuditsSinceAsync(host, id, earlier)).Count);
        }
        finally
        {
            await ClearAsync(host);
        }
    }

    [Theory]
    [InlineData(AssistantSetting.RoundLimitKey, "0")]
    [InlineData(AssistantSetting.RoundLimitKey, "101")]
    [InlineData(AssistantSetting.RoundLimitKey, "-1")]
    [InlineData(AssistantSetting.RoundLimitKey, "1.5")]
    [InlineData(AssistantSetting.RoundLimitKey, "\"20\"")]
    [InlineData(AssistantSetting.RoundLimitKey, "null")]
    [InlineData(AssistantSetting.DailyCallLimitKey, "0")]
    [InlineData(AssistantSetting.DailyCallLimitKey, "10001")]
    [InlineData(AssistantSetting.SafetyLimitKey, "0")]
    [InlineData(AssistantSetting.SafetyLimitKey, "1000001")]
    [InlineData(AssistantSetting.SafetyLimitKey, "true")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "\"OFF\"")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "\"Off\"")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "\" off\"")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "\"yes\"")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "\"\"")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "false")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "0")]
    [InlineData(AssistantSetting.EveryAcceptWaitsKey, "null")]
    public async Task T22_25_AValueOutsideItsRange_Is400WithTheMessage_NothingStored(string key, string json)
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            var (_, etag) = await ReadOkAsync(host, session, key);
            var earlier = await AuditIdsAsync(host, AssistantSetting.RowIds[key]);

            using var refused = await PatchAsync(host, session, key, json, etag);
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{(int)refused.StatusCode}: {text}");
            var field = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject());
            var message = key == AssistantSetting.EveryAcceptWaitsKey ? "Every accept waits must be on or off." : AdminEditCopy.AssistantLimitInvalid(key);
            Assert.Equal(("value", message), (field.Name, field.Value.GetString()));
            Assert.False(await host.ReadAsync(db => db.EngineSettings.AnyAsync(s => s.Key == key)));
            Assert.Empty(await AuditsSinceAsync(host, AssistantSetting.RowIds[key], earlier));
        }
        finally
        {
            await ClearAsync(host);
        }
    }

    [Fact]
    public void T22_25_TheRefusals_NameEachLimitsRange()
    {
        Assert.Equal("This limit must be a whole number from 1 to 100.", AdminEditCopy.AssistantLimitInvalid(AssistantSetting.RoundLimitKey));
        Assert.Equal("This limit must be a whole number from 1 to 10,000.", AdminEditCopy.AssistantLimitInvalid(AssistantSetting.DailyCallLimitKey));
        Assert.Equal("This limit must be a whole number from 1 to 1,000,000.", AdminEditCopy.AssistantLimitInvalid(AssistantSetting.SafetyLimitKey));
    }

    [Fact]
    public async Task T22_25_ABrokenRow_IsReadAsTheDefault_AndSaidOnceAMinute()
    {
        await using var host = await HostAsync();
        try
        {
            var session = await AdminSessionAsync(host);
            await WriteByHandAsync(host, AssistantSetting.RoundLimitKey, "12abc");
            await WriteByHandAsync(host, AssistantSetting.DailyCallLimitKey, "0");
            await WriteByHandAsync(host, AssistantSetting.SafetyLimitKey, "1000001");
            await WriteByHandAsync(host, AssistantSetting.EveryAcceptWaitsKey, "OFF");
            host.LogCollector.Clear();

            // The limits: the defaults, and one Warning line per setting a read (a read a minute).
            host.Clock.Move(TimeSpan.FromSeconds(61));
            Assert.Equal(new AssistantLimits(20, 100, 1000), await LimitsAsync(host));
            Assert.Equal(new AssistantLimits(20, 100, 1000), await LimitsAsync(host));
            foreach (var (key, fallback) in new[] { (AssistantSetting.RoundLimitKey, 20), (AssistantSetting.DailyCallLimitKey, 100), (AssistantSetting.SafetyLimitKey, 1000) })
            {
                var warning = Assert.Single(WarningsNaming(host, key));
                Assert.Contains($"the default {fallback} is used", warning, StringComparison.Ordinal);
            }

            host.Clock.Move(TimeSpan.FromSeconds(61));
            Assert.Equal(new AssistantLimits(20, 100, 1000), await LimitsAsync(host));
            Assert.Equal(2, WarningsNaming(host, AssistantSetting.RoundLimitKey).Count);

            // "Every accept waits": on, read at every accept, said at most once a minute.
            Assert.True(await EveryAcceptWaitsAsync(host));
            Assert.True(await EveryAcceptWaitsAsync(host));
            Assert.True(await EveryAcceptWaitsAsync(host));
            Assert.Single(WarningsNaming(host, AssistantSetting.EveryAcceptWaitsKey));
            host.Clock.Move(TimeSpan.FromSeconds(61));
            Assert.True(await EveryAcceptWaitsAsync(host));
            Assert.Equal(2, WarningsNaming(host, AssistantSetting.EveryAcceptWaitsKey).Count);

            // The console shows the setting in force: the defaults, and on.
            var (waits, _) = await ReadOkAsync(host, session, AssistantSetting.EveryAcceptWaitsKey);
            Assert.Equal("on", waits.GetProperty("value").GetString());
            var (rounds, _) = await ReadOkAsync(host, session, AssistantSetting.RoundLimitKey);
            Assert.Equal(20, rounds.GetProperty("value").GetInt32());

            // A row holding on, or off, says nothing.
            await WriteByHandAsync(host, AssistantSetting.EveryAcceptWaitsKey, "on");
            host.LogCollector.Clear();
            host.Clock.Move(TimeSpan.FromSeconds(61));
            Assert.True(await EveryAcceptWaitsAsync(host));
            Assert.Empty(WarningsNaming(host, AssistantSetting.EveryAcceptWaitsKey));
        }
        finally
        {
            await ClearAsync(host);
        }
    }
}
