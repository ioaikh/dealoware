using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18 (E6.5, task document §2.2 to §2.7): the counting step on one engine host, through the real
/// routes. T18-01 to T18-05, T18-11, T18-12 and T18-14. Each test has a host of its own with the
/// limits it needs (the development settings raise every default).
/// </summary>
public sealed class SpeedLimitTests
{
    private const string Peer = "198.51.100.20";

    // ---- T18-01 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_01_OverTheCallsPerKey_Is429_WithRetryAfterAndTheBody_AndTheNextWindowPasses()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(key: 3));
        var party = await RegisterAsync(host);
        await AwayFromWindowEdgeAsync(host);

        for (var i = 0; i < 3; i++)
        {
            using var ok = await party.Client.GetAsync("/negotiations");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using (var refused = await party.Client.GetAsync("/negotiations"))
            await AssertRateLimitedAsync(refused);
        // Refused again, now from the copy's memory, with the same body.
        using (var again = await party.Client.GetAsync("/negotiations"))
            await AssertRateLimitedAsync(again);

        // The next window: the counter's window and the copy's clock both a minute on.
        await MoveWindowsBackAsync(host, w => w.Kind == SpeedWindow.KeyKind && w.ChangedAt >= host.Started, TimeSpan.FromMinutes(1));
        host.Clock.Move(TimeSpan.FromMinutes(1));
        using var next = await party.Client.GetAsync("/negotiations");
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        var key = Assert.Single(await CountersAsync(host, SpeedWindow.KeyKind));
        Assert.Equal(1, key.Count);
    }

    // ---- T18-02 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_02_ChangingCallsAndSearches_AreCountedPerParticipant_AcrossItsKeys_AndAGetIsNoChange()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(changes: 3, searches: 2));
        var party = await RegisterAsync(host);
        await AwayFromWindowEdgeAsync(host);

        // A second key, made by rotate with a token: it revokes nothing (ACC-10). Rotate is one
        // changing call.
        var token = await TokenAsync(host, party.ApiKey);
        using var tokenClient = Bearer(host, token);
        using var rotated = await tokenClient.PostAsync("/auth/rotate-key", null);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var secondKey = (await rotated.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("apiKey").GetString()!;
        using var second = Bearer(host, secondKey);

        // GETs are no changing calls.
        for (var i = 0; i < 4; i++)
        {
            using var read = await second.GetAsync("/negotiations");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        using (var first = await ListingTestHarness.PostJsonAsync(party.Client, "/artifacts", ListingTestHarness.Body("Speed lamp")))
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using (var third = await ListingTestHarness.PostJsonAsync(second, "/artifacts", ListingTestHarness.Body("Speed chair")))
            Assert.Equal(HttpStatusCode.Created, third.StatusCode);
        using (var fourth = await ListingTestHarness.PostJsonAsync(second, "/artifacts", ListingTestHarness.Body("Speed table")))
            await AssertRateLimitedAsync(fourth);
        using (var firstKeyToo = await ListingTestHarness.PostJsonAsync(party.Client, "/artifacts", ListingTestHarness.Body("Speed desk")))
            await AssertRateLimitedAsync(firstKeyToo);

        // Searches: two, one from each key; the third from either is refused.
        using (var s1 = await party.Client.GetAsync("/search/artifacts?q=speed"))
            Assert.Equal(HttpStatusCode.OK, s1.StatusCode);
        using (var s2 = await second.GetAsync("/search/artifacts?q=speed"))
            Assert.Equal(HttpStatusCode.OK, s2.StatusCode);
        using (var s3 = await party.Client.GetAsync("/search/artifacts?q=speed"))
            await AssertRateLimitedAsync(s3);

        var changes = Assert.Single(await CountersAsync(host, SpeedWindow.ChangesKind));
        Assert.Equal(party.Id.ToString("D"), changes.Subject);
        var searches = Assert.Single(await CountersAsync(host, SpeedWindow.SearchesKind));
        Assert.Equal(party.Id.ToString("D"), searches.Subject);
        // Two keys, two key counters.
        Assert.Equal(2, (await CountersAsync(host, SpeedWindow.KeyKind)).Count);
    }

    // ---- T18-03 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_03_TheAddressLimit_HoldsAcrossTwoParticipants_AndRequestsWithNoOrAWrongCredentialCountPerAddressOnly()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(address: 5));
        // Registered from other addresses, so the sign-ups do not count here.
        var a = await RegisterAsync(host, peer: "198.51.100.31");
        var b = await RegisterAsync(host, peer: "198.51.100.32");
        await AwayFromWindowEdgeAsync(host);
        var keysBefore = (await CountersAsync(host, SpeedWindow.KeyKind)).Count;

        using var aHere = Bearer(host, a.ApiKey, Peer);
        using var bHere = Bearer(host, b.ApiKey, Peer);
        using var nobody = host.ClientFrom(Peer);
        using var wrong = Bearer(host, "dlw_wrongprefix_" + TestIds.Letters(), Peer);

        Assert.Equal(HttpStatusCode.OK, (await aHere.GetAsync("/negotiations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bHere.GetAsync("/negotiations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/negotiations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync("/negotiations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await aHere.GetAsync("/negotiations")).StatusCode);
        await AssertRateLimitedAsync(await bHere.GetAsync("/negotiations"));
        await AssertRateLimitedAsync(await nobody.GetAsync("/negotiations"));

        // The two keys were counted (three calls passed with them); nothing for the requests with
        // no credential or a wrong one.
        Assert.Equal(keysBefore + 2, (await CountersAsync(host, SpeedWindow.KeyKind)).Count);
        var addresses = await CountersAsync(host, SpeedWindow.AddressKind);
        Assert.Equal(3, addresses.Count); // the two sign-up addresses and this one
        Assert.Contains(addresses, w => w.Count > 5);
    }

    // ---- T18-04 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_04_ATokenCountsAgainstItsKey_NewTokensDoNotRaiseTheAllowance_AndAnOldTokenCountsUnderItsParticipant()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(key: 3));
        var party = await RegisterAsync(host, peer: "198.51.100.41");
        // Ten tokens naming the key, made directly: since review fix N3 an issue through
        // POST /auth/token counts against the key too.
        var keyId = await host.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == party.Id).Select(k => k.Id).SingleAsync());
        var tokens = new List<string>();
        for (var i = 0; i < 10; i++)
            tokens.Add(TokenWith(host, party.Sub, keyId, DateTimeOffset.UtcNow.AddMinutes(30)));
        await AwayFromWindowEdgeAsync(host);

        var statuses = new List<HttpStatusCode>();
        foreach (var token in tokens)
        {
            using var client = Bearer(host, token, Peer);
            using var response = await client.GetAsync("/negotiations");
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(7, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        var key = Assert.Single(await CountersAsync(host, SpeedWindow.KeyKind));
        Assert.Equal(keyId, Guid.Parse(key.Subject));

        // A token issued before T18 names no key: it passes (the key's counter is not its) and is
        // counted under its participant: every call under the per-key number (review fix N2),
        // its changing call as the participant's.
        using var old = Bearer(host, OldToken(host, party.Sub), Peer);
        using (var read = await old.GetAsync("/negotiations"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var change = await ListingTestHarness.PostJsonAsync(old, "/artifacts", ListingTestHarness.Body("Old token lamp")))
            Assert.Equal(HttpStatusCode.Created, change.StatusCode);
        Assert.Equal(
            new[] { Dealoware.Api.Speed.SpeedLimitMiddleware.OldTokenSubjectPrefix + party.Id.ToString("D"), keyId.ToString("D") }.Order(StringComparer.Ordinal),
            (await CountersAsync(host, SpeedWindow.KeyKind)).Select(c => c.Subject).Order(StringComparer.Ordinal));
        Assert.Equal(party.Id.ToString("D"), Assert.Single(await CountersAsync(host, SpeedWindow.ChangesKind)).Subject);
    }

    // ---- T18-05 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_05_AWrongCredential_MakesNoCounterAndNoKeptCheck()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host, peer: "198.51.100.51");
        var kept = host.CallerCheck.Count;
        var before = await host.ReadAsync(db => db.SpeedWindows.CountAsync());

        foreach (var credential in new[] { "dlw_" + TestIds.Letters(8) + "_" + TestIds.Letters(), "not.a.token", party.ApiKey + "x" })
        {
            using var client = Bearer(host, credential, Peer);
            using var response = await client.GetAsync("/negotiations");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // Only this address's counter is new.
        Assert.Equal(before + 1, await host.ReadAsync(db => db.SpeedWindows.CountAsync()));
        Assert.Equal(kept, host.CallerCheck.Count);
        Assert.Empty((await CountersAsync(host, SpeedWindow.KeyKind)));
    }

    // ---- T18-11 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_11_WhenTheCounterCannotBeWritten_Is503WithRetryAfter5_OneWarningLine_AndHealthStillAnswers()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        // The table is moved away (and back at the end: on PostgreSQL the database is shared).
        await host.ReadAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE \"SpeedWindows\" RENAME TO \"SpeedWindowsAway\""));
        host.LogCollector.Clear();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                using var response = await party.Client.GetAsync("/negotiations");
                var text = await response.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Equal(5, (int)response.Headers.RetryAfter!.Delta!.Value.TotalSeconds);
                Assert.Equal("{\"error\":\"Try again shortly.\"}", text);
            }
        }
        finally
        {
            await host.ReadAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE \"SpeedWindowsAway\" RENAME TO \"SpeedWindows\""));
        }

        var warnings = host.LogCollector.Lines.Where(l => l.Contains("|Warning|", StringComparison.Ordinal)
                                                          && l.Contains("speed counter could not be written", StringComparison.Ordinal)).ToList();
        Assert.Single(warnings);
        Assert.DoesNotContain(party.ApiKey, warnings[0], StringComparison.Ordinal);
        // T67: the statement reached the database, which has no such table (42P01; SQLite has no such codes).
        Assert.Contains("statement sent: True", warnings[0], StringComparison.Ordinal);
        Assert.Contains(
            host.Counter.PostgresDataSource is null ? "(SqliteException, inner none, SqlState none," : "(PostgresException, inner none, SqlState 42P01,",
            warnings[0], StringComparison.Ordinal);

        using var health = await host.ClientFrom().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [PostgresOnlyFact("Holds every one of the counter's 8 connections; DB_HOST is not set.")]
    public async Task T18_11_OnPostgres_NoCounterConnectionFreeWithinOneSecond_Is503()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        using (await CounterHold.AllAsync(host.Counter))
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            using var response = await party.Client.GetAsync("/negotiations");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.InRange(started.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
            Assert.Single(host.LogCollector.Lines, l => l.Contains(
                "could not be written (TimeoutException, inner none, SqlState none, statement sent: False)", StringComparison.Ordinal));
        }

        using var after = await party.Client.GetAsync("/negotiations");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    // ---- T18-12 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_12_HealthIsNeverCounted_HealthReadyIsCountedPerAddress_StaticFilesAreNot_AndTheAdminHostPerAddressOnly()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(address: 2));
        var party = await RegisterAsync(host, peer: "198.51.100.61");
        await AwayFromWindowEdgeAsync(host);

        using var client = host.ClientFrom(Peer);
        for (var i = 0; i < 5; i++)
        {
            using var health = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            using var file = await client.GetAsync("/styles.css");
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        }

        // Nothing was counted for this address.
        Assert.Single(await CountersAsync(host, SpeedWindow.AddressKind));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(2, (await CountersAsync(host, SpeedWindow.AddressKind)).Count);

        // The admin host, with a participant's key in the header: per address only, no key read.
        var admin = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        admin.DefaultRequestHeaders.Add(SpeedWebApplicationFactory.PeerHeader, Peer);
        admin.DefaultRequestHeaders.Host = Dealoware.Infrastructure.Admin.AdminHostOptions.ProductionAdminHost;
        admin.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.ApiKey}");
        using (var signIn = await admin.GetAsync("/admin/sign-in"))
            Assert.NotEqual(HttpStatusCode.TooManyRequests, signIn.StatusCode);
        Assert.Empty(await CountersAsync(host, SpeedWindow.KeyKind));
        using (var over = await admin.GetAsync("/admin/sign-in"))
            await AssertRateLimitedAsync(over);
        // /health is still answered from a refused address.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    // ---- T18-14 ---------------------------------------------------------------------------------

    [Fact]
    public async Task T18_14_OneLogLinePerSubjectAndWindow_WithNoKeyNoTokenAndNoFullAddress()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(key: 1));
        var party = await RegisterAsync(host, peer: "198.51.100.71");
        var token = await TokenAsync(host, party.ApiKey, peer: "198.51.100.72");
        await AwayFromWindowEdgeAsync(host);
        host.LogCollector.Clear();

        using var client = Bearer(host, token, Peer);
        for (var i = 0; i < 5; i++)
            using (await client.GetAsync("/negotiations")) { }

        var lines = host.LogCollector.Lines.Where(l => l.Contains("[SpeedLimits] Limit reached", StringComparison.Ordinal)).ToList();
        var line = Assert.Single(lines);
        Assert.Contains("|Information|", line, StringComparison.Ordinal);
        Assert.Contains(SpeedLimit.KeyPerMinuteKey, line, StringComparison.Ordinal);
        Assert.Contains("198.51.100.0", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Peer, line, StringComparison.Ordinal);
        Assert.DoesNotContain(party.ApiKey, line, StringComparison.Ordinal);
        Assert.DoesNotContain(token, line, StringComparison.Ordinal);
        Assert.Contains("ListNegotiations", line, StringComparison.Ordinal);
    }

    /// <summary>A token as the release before T18 issued it: no <c>dlw_key</c>.</summary>
    private static string OldToken(SpeedWebApplicationFactory host, string sub)
    {
        var settings = host.Services.GetRequiredService<JwtSettings>();
        var now = DateTimeOffset.UtcNow;
        var token = new JwtSecurityToken(
            issuer: JwtService.Issuer,
            audience: JwtService.Audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, sub),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ],
            notBefore: now.UtcDateTime,
            expires: now.AddMinutes(30).UtcDateTime,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SigningKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
