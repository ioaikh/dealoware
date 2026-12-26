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
/// T47-16 (task document 2.9; A6, E9.4): "private additions wait", the assistant's second switch.
/// A missing row reads on; only the exact text <c>off</c> is off; the operator changes it by its own
/// form on the engine settings page, with the page's version check and an audit row; a change is read
/// at once, by one row read on the caller's own context; the two switches never move each other.
/// That a change acts on the next private addition is proved with the tool that makes one. Who may
/// call its routes is walked with every admin route (<see cref="AdminRouteTable"/>). On the speed
/// settings' PostgreSQL database, as <see cref="AdminAssistantSettingsTests"/>; in CI's PostgreSQL
/// list by name.
/// </summary>
public sealed class AdminKnowledgeSettingTests
{
    private const string Key = AssistantSetting.PrivateAdditionsWaitKey;

    private static readonly Guid RowId = AssistantSetting.RowIds[Key];

    private static readonly string X = AdminEngineSettingsPage.AssistantSuffix(Key);

    private static async Task WithHostAsync(Func<SpeedSettingsWebApplicationFactory, Guid, Task> test)
    {
        await using var host = new SpeedSettingsWebApplicationFactory();
        await ClearAsync(host);
        try
        {
            await test(host, await AdminSessionAsync(host));
        }
        finally
        {
            await ClearAsync(host);
        }
    }

    private static Task ClearAsync(SpeedWebApplicationFactory host)
    {
        var keys = AssistantSetting.Keys.ToArray();
        return host.ReadAsync(db => db.EngineSettings.Where(s => keys.Contains(s.Key)).ExecuteDeleteAsync());
    }

    private static Task WriteByHandAsync(SpeedWebApplicationFactory host, string key, string value)
        => host.ReadAsync(async db =>
        {
            await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
            var row = EngineSetting.Unsaved(AssistantSetting.RowIds[key], key);
            row.Edit(value, DateTimeOffset.UtcNow);
            db.EngineSettings.Add(row);
            return await db.SaveChangesAsync();
        });

    private static async Task<(string Value, int Version, string ETag)> ReadOkAsync(SpeedWebApplicationFactory host, Guid session, string key = Key)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, AdminEngineSettingsEndpoints.AssistantPaths[key], session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal((AssistantSetting.RowIds[key], key), (body.GetProperty("id").GetGuid(), body.GetProperty("key").GetString()));
        return (body.GetProperty("value").GetString()!, body.GetProperty("version").GetInt32(), response.Headers.ETag!.ToString());
    }

    private static Task<HttpResponseMessage> PatchAsync(SpeedWebApplicationFactory host, Guid session, string json, string etag, string key = Key)
        => AdminSendAsync(host, HttpMethod.Patch, AdminEngineSettingsEndpoints.AssistantPaths[key], session, body: $$"""{"value":{{json}}}""",
            headers: new Dictionary<string, string> { ["If-Match"] = etag });

    private static async Task<string> PageAsync(SpeedWebApplicationFactory host, Guid session)
    {
        using var page = await AdminSendAsync(host, HttpMethod.Get, AdminSignedInPage.EngineSettings, session);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        return await page.Content.ReadAsStringAsync();
    }

    /// <summary>Both switches as the doorway reads them: private additions wait, every accept waits.</summary>
    private static async Task<(bool Additions, bool Accepts)> SwitchesAsync(SpeedWebApplicationFactory host)
    {
        using var scope = host.Services.CreateScope();
        var rows = scope.ServiceProvider.GetRequiredService<IEngineSettingRepository>();
        var settings = host.Services.GetRequiredService<AssistantSettings>();
        return (await settings.PrivateAdditionsWaitAsync(rows, CancellationToken.None), await settings.EveryAcceptWaitsAsync(rows, CancellationToken.None));
    }

    private static Task<List<Dealoware.Domain.Admin.AdminAuditEntry>> AuditsAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == RowId).ToListAsync());

    private static int WarningsNaming(SpeedWebApplicationFactory host, string key)
        => host.LogCollector.Lines.Count(l => l.Contains("|Warning|", StringComparison.Ordinal) && l.Contains(key, StringComparison.Ordinal));

    [Fact]
    public void T47_16_TheRow_AndTheSwitches()
    {
        Assert.Equal("assistant-private-additions-wait", Key);
        Assert.Equal(new Guid("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100d00"), RowId);
        Assert.Equal(AssistantSetting.RowIds.Count, AssistantSetting.RowIds.Values.Distinct().Count());
        Assert.Equal(AssistantSetting.Keys.Order(StringComparer.Ordinal), AssistantSetting.RowIds.Keys.Order(StringComparer.Ordinal));

        // Every setting is a switch or a limit, and never both.
        Assert.Equal([AssistantSetting.EveryAcceptWaitsKey, Key], AssistantSetting.Keys.Where(AssistantSetting.IsSwitch).ToArray());
        Assert.All(AssistantSetting.Keys, key => Assert.NotEqual(AssistantSetting.IsSwitch(key), AssistantSetting.IsLimitKey(key)));
        Assert.False(AssistantSetting.IsSwitch(EngineSetting.ListingLimitKey));
    }

    [Fact]
    public Task T47_16_WithNoRow_ItIsOn_AndThePageOffersItsOwnForm() => WithHostAsync(async (host, session) =>
    {
        var (value, version, _) = await ReadOkAsync(host, session);
        Assert.Equal(("on", 0), (value, version));
        Assert.Equal((true, true), await SwitchesAsync(host));

        var html = await PageAsync(host, session);
        var heading = html.IndexOf("<h2 id=\"assistant-heading\">The assistant</h2>", StringComparison.Ordinal);
        var record = html.IndexOf($"id=\"record{X}\"", StringComparison.Ordinal);
        Assert.True(heading > 0 && record > heading, "The form is not under \"The assistant\".");
        Assert.Contains($"<p id=\"assistant-missing{X}\" class=\"hint\">No setting is stored, so the default, on, is in use. Saving a value stores it.</p>", html, StringComparison.Ordinal);
        Assert.Contains("<dt>Private additions wait</dt><dd><div class=\"view\">On</div>", html[record..], StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Edit private additions wait\"", html[record..], StringComparison.Ordinal);
        Assert.Contains($"<fieldset id=\"edit-value{X}\" class=\"edit-choice\" data-key=\"value\"><legend>Private additions wait</legend>", html, StringComparison.Ordinal);
        Assert.Contains(AdminSignedOutPage.Encode(AdminConsoleCopy.AssistantSettingHint(Key)), html, StringComparison.Ordinal);
        Assert.Contains($"id=\"edit-value-on{X}\" name=\"value{X}\" value=\"on\" checked", html, StringComparison.Ordinal);
        Assert.Contains($"id=\"edit-value-off{X}\" name=\"value{X}\" value=\"off\" aria-describedby", html, StringComparison.Ordinal);
    });

    [Fact]
    public Task T47_16_TurnedOffAndOnAgain_WithTheVersionCheck_EachAudited_ReadAtOnce() => WithHostAsync(async (host, session) =>
    {
        // The class's PostgreSQL database keeps earlier tests' audit rows.
        var earlier = (await AuditsAsync(host)).Select(a => a.Id).ToHashSet();
        var (_, _, first) = await ReadOkAsync(host, session);

        using (var off = await PatchAsync(host, session, "\"off\"", first))
            Assert.True(off.StatusCode == HttpStatusCode.OK, $"{(int)off.StatusCode}: {await off.Content.ReadAsStringAsync()}");
        // Read by one row read, with no minute's wait; every accept still waits.
        Assert.Equal((false, true), await SwitchesAsync(host));

        // The page read before the change is stale: refused, and it stays off.
        using (var stale = await PatchAsync(host, session, "\"on\"", first))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var (value, version, second) = await ReadOkAsync(host, session);
        Assert.Equal(("off", 1), (value, version));
        var html = await PageAsync(host, session);
        Assert.Contains("<dt>Private additions wait</dt><dd><div class=\"view\">Off</div>", html, StringComparison.Ordinal);
        Assert.Contains($"id=\"edit-value-off{X}\" name=\"value{X}\" value=\"off\" checked", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"id=\"assistant-missing{X}\"", html, StringComparison.Ordinal);

        using (var on = await PatchAsync(host, session, "\"on\"", second))
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal((true, true), await SwitchesAsync(host));

        var row = await host.ReadAsync(db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Key == Key));
        Assert.Equal((RowId, "on", 2u), (row.Id, row.Value, row.Version));
        var audits = (await AuditsAsync(host)).Where(a => !earlier.Contains(a.Id)).ToList();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Equal(AdminEngineSettingsEndpoints.AuditEntityType, a.EntityType));
        Assert.Single(audits, a => Holds(a.AfterSnapshot, "off") && !Holds(a.BeforeSnapshot, "on"));
        Assert.Single(audits, a => Holds(a.AfterSnapshot, "on") && Holds(a.BeforeSnapshot, "off"));

        static bool Holds(string? snapshot, string text) => snapshot is not null && snapshot.Contains($"\"{text}\"", StringComparison.Ordinal);
    });

    [Fact]
    public Task T47_16_TheOtherSwitch_DoesNotMoveIt() => WithHostAsync(async (host, session) =>
    {
        var (_, _, etag) = await ReadOkAsync(host, session, AssistantSetting.EveryAcceptWaitsKey);
        using (var off = await PatchAsync(host, session, "\"off\"", etag, AssistantSetting.EveryAcceptWaitsKey))
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal((true, false), await SwitchesAsync(host));
        Assert.Equal("on", (await ReadOkAsync(host, session)).Value);
    });

    [Theory]
    [InlineData("\"OFF\"")]
    [InlineData("\" off\"")]
    [InlineData("\"no\"")]
    [InlineData("\"\"")]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("null")]
    public Task T47_16_AnyOtherValue_Is400_NothingStored(string json) => WithHostAsync(async (host, session) =>
    {
        var earlier = (await AuditsAsync(host)).Count;
        var (_, _, etag) = await ReadOkAsync(host, session);
        using var refused = await PatchAsync(host, session, json, etag);
        var text = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{(int)refused.StatusCode}: {text}");
        var field = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject());
        Assert.Equal(("value", "Private additions wait must be on or off."), (field.Name, field.Value.GetString()));
        Assert.False(await host.ReadAsync(db => db.EngineSettings.AnyAsync(s => s.Key == Key)));
        Assert.Equal(earlier, (await AuditsAsync(host)).Count);
    });

    [Fact]
    public Task T47_16_ARowHoldingNeither_IsOn_AndSaidOnceAMinuteForEachSwitch() => WithHostAsync(async (host, session) =>
    {
        foreach (var value in new[] { "OFF", "off ", "no", "0", "" })
        {
            await WriteByHandAsync(host, Key, value);
            Assert.Equal((true, true), await SwitchesAsync(host));
            Assert.Equal("on", (await ReadOkAsync(host, session)).Value);
        }

        // Once a minute, and one switch's line does not silence the other's.
        Assert.Equal(1, WarningsNaming(host, Key));
        await WriteByHandAsync(host, AssistantSetting.EveryAcceptWaitsKey, "OFF");
        Assert.Equal((true, true), await SwitchesAsync(host));
        Assert.Equal((1, 1), (WarningsNaming(host, Key), WarningsNaming(host, AssistantSetting.EveryAcceptWaitsKey)));
        host.Clock.Move(TimeSpan.FromSeconds(61));
        Assert.Equal((true, true), await SwitchesAsync(host));
        Assert.Equal((2, 2), (WarningsNaming(host, Key), WarningsNaming(host, AssistantSetting.EveryAcceptWaitsKey)));

        // off, exactly, is off, and says nothing.
        await WriteByHandAsync(host, Key, "off");
        host.Clock.Move(TimeSpan.FromSeconds(61));
        Assert.False((await SwitchesAsync(host)).Additions);
        Assert.Equal(2, WarningsNaming(host, Key));
    });

    [Fact]
    public Task T47_16_ItIsReadInTheCallersOwnTransaction() => WithHostAsync(async (host, _) =>
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Dealoware.Infrastructure.Persistence.DealowareDbContext>();
        var rows = scope.ServiceProvider.GetRequiredService<IEngineSettingRepository>();
        var settings = host.Services.GetRequiredService<AssistantSettings>();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var row = EngineSetting.Unsaved(RowId, Key);
            row.Edit("off", DateTimeOffset.UtcNow);
            db.EngineSettings.Add(row);
            await db.SaveChangesAsync();
            // Not committed, so only this transaction sees it.
            Assert.False(await settings.PrivateAdditionsWaitAsync(rows, CancellationToken.None));
            await transaction.RollbackAsync();
        }

        Assert.True(await settings.PrivateAdditionsWaitAsync(rows, CancellationToken.None));
    });
}
