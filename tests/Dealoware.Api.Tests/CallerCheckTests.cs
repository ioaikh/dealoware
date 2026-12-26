using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-18 to T18-20 and T18-22 (E6.6, task document 2.8): the credential read once per request
/// and kept for 50 seconds from the moment its check began, on one host. A route whose own work
/// reads none of the credential tables (<c>GET /callbacks</c>) shows the lookups. Another copy is
/// stood for by a change written straight to the database and the cache's clock moved;
/// <see cref="CallerCheckPostgresTests"/> has two hosts.
/// </summary>
public sealed class CallerCheckTests
{
    private const string Route = "/callbacks";

    private static Task<Guid> KeyIdAsync(SpeedWebApplicationFactory host, SpeedParty party)
        => host.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == party.Id).OrderBy(k => k.CreatedAt).Select(k => k.Id).FirstAsync());

    private static Task CancelKeysElsewhereAsync(SpeedWebApplicationFactory host, SpeedParty party)
        => host.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == party.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, DateTimeOffset.UtcNow)));

    private static string JtiOf(string token) => new JwtSecurityTokenHandler().ReadJwtToken(token).Id;

    [Fact]
    public async Task T18_18_ASecondCallWithTheSameKeyOrToken_MakesNoLookupOfKeysParticipantsOrRevokedTokens()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var token = await TokenAsync(host, party.ApiKey);
        using var bearer = Bearer(host, token);

        foreach (var client in new[] { party.Client, bearer })
        {
            host.CommandCounter.Reset();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Route)).StatusCode);
            Assert.NotEmpty(CredentialLookups(host));

            host.CommandCounter.Reset();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Route)).StatusCode);
            Assert.Empty(CredentialLookups(host));
        }
    }

    [Fact]
    public async Task T18_19_AKeyCancelled_ATokenRevoked_AParticipantDeactivated_AreRefusedAtOnceOnTheCopyThatChangedIt()
    {
        await using var host = new SpeedWebApplicationFactory();

        // A key cancelled by its owner: the key and a token made from it.
        var a = await RegisterAsync(host);
        var tokenOfA = await TokenAsync(host, a.ApiKey);
        using var bearerA = Bearer(host, tokenOfA);
        Assert.Equal(HttpStatusCode.OK, (await a.Client.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bearerA.GetAsync(Route)).StatusCode);
        using (var revoke = await a.Client.PostAsJsonAsync("/auth/revoke", new { apiKey = a.ApiKey }))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Client.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearerA.GetAsync(Route)).StatusCode);

        // A token revoked by its token ID.
        var b = await RegisterAsync(host);
        var tokenOfB = await TokenAsync(host, b.ApiKey);
        using var bearerB = Bearer(host, tokenOfB);
        Assert.Equal(HttpStatusCode.OK, (await bearerB.GetAsync(Route)).StatusCode);
        using (var revoke = await bearerB.PostAsJsonAsync("/auth/revoke", new { tokenJti = JtiOf(tokenOfB) }))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearerB.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.Client.GetAsync(Route)).StatusCode);

        // A participant deactivated by the operator.
        var c = await RegisterAsync(host);
        Assert.Equal(HttpStatusCode.OK, (await c.Client.GetAsync(Route)).StatusCode);
        var session = await AdminSessionAsync(host);
        string etag;
        using (var read = await AdminSendAsync(host, HttpMethod.Get, $"/admin/api/participants/{c.Id}", session))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            etag = read.Headers.ETag!.ToString();
        }

        using (var deactivate = await AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/participants/{c.Id}", session,
                   body: JsonSerializer.Serialize(new { isActive = false, reason = "TEST reason." }), headers: new Dictionary<string, string> { ["If-Match"] = etag }))
        {
            var text = await deactivate.Content.ReadAsStringAsync();
            Assert.True(deactivate.StatusCode == HttpStatusCode.OK, $"{(int)deactivate.StatusCode}: {text}");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.Client.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task T18_19_AKeyCancelledByAnotherCopy_IsServedFromTheEntry_UntilFiftySecondsAfterItsCheckBegan()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        Assert.Equal(HttpStatusCode.OK, (await party.Client.GetAsync(Route)).StatusCode);

        await CancelKeysElsewhereAsync(host, party);
        host.Clock.Move(TimeSpan.FromSeconds(49));
        Assert.Equal(HttpStatusCode.OK, (await party.Client.GetAsync(Route)).StatusCode);
        host.Clock.Move(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await party.Client.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task T18_20_ATokenFromACancelledKey_IsRefusedWithinTheBound()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var token = await TokenAsync(host, party.ApiKey);
        using var bearer = Bearer(host, token);
        Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync(Route)).StatusCode);

        await CancelKeysElsewhereAsync(host, party);
        Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync(Route)).StatusCode);
        host.Clock.Move(CallerCheckKeep);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync(Route)).StatusCode);

        // A token naming a cancelled key is refused on its first check.
        using var fresh = Bearer(host, TokenWith(host, party.Sub, await KeyIdAsync(host, party), DateTimeOffset.UtcNow.AddMinutes(30)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task T18_20_NoEntryServesATokenPastItsExpiry_AndTheExpiredTokenIsRefused()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var keyId = await KeyIdAsync(host, party);

        // Expiring in 2 seconds: kept until then, not after.
        using var soon = Bearer(host, TokenWith(host, party.Sub, keyId, DateTimeOffset.UtcNow.AddSeconds(2)));
        Assert.Equal(HttpStatusCode.OK, (await soon.GetAsync(Route)).StatusCode);
        host.CommandCounter.Reset();
        Assert.Equal(HttpStatusCode.OK, (await soon.GetAsync(Route)).StatusCode);
        Assert.Empty(CredentialLookups(host));
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        host.CommandCounter.Reset();
        await soon.GetAsync(Route);
        Assert.NotEmpty(CredentialLookups(host));

        // Past its expiry (inside the token check's one minute of clock skew, as before T18): no
        // entry is kept, every call checks it in full, and once the skew is over it is refused.
        using var expired = Bearer(host, TokenWith(host, party.Sub, keyId, DateTimeOffset.UtcNow.AddSeconds(-57)));
        Assert.Equal(HttpStatusCode.OK, (await expired.GetAsync(Route)).StatusCode);
        host.CommandCounter.Reset();
        Assert.Equal(HttpStatusCode.OK, (await expired.GetAsync(Route)).StatusCode);
        Assert.NotEmpty(CredentialLookups(host));
        await Task.Delay(TimeSpan.FromSeconds(4));
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task T18_22_TheCacheHoldsAtMostItsSize_KeepsNoNewEntryWhenFull_AndKeepsNoFailure()
    {
        await using var host = new SpeedWebApplicationFactory { CallerCacheCapacity = 3 };
        var parties = new List<SpeedParty>();
        for (var i = 0; i < 4; i++)
            parties.Add(await RegisterAsync(host));

        foreach (var party in parties)
            Assert.Equal(HttpStatusCode.OK, (await party.Client.GetAsync(Route)).StatusCode);
        Assert.Equal(3, host.CallerCheck.Count);

        // The fourth was not kept: its next call checks in full; the first three's do not.
        host.CommandCounter.Reset();
        Assert.Equal(HttpStatusCode.OK, (await parties[3].Client.GetAsync(Route)).StatusCode);
        Assert.NotEmpty(CredentialLookups(host));
        host.CommandCounter.Reset();
        Assert.Equal(HttpStatusCode.OK, (await parties[0].Client.GetAsync(Route)).StatusCode);
        Assert.Empty(CredentialLookups(host));
        Assert.Equal(3, host.CallerCheck.Count);

        // A failed check is never kept (T18-05 shows it on a cache with room).
        using var wrong = Bearer(host, parties[0].ApiKey + "x");
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync(Route)).StatusCode);
        Assert.Equal(3, host.CallerCheck.Count);
    }

    // ---- Review fixes -----------------------------------------------------------------------------

    /// <summary>
    /// Review fix (security S1): a token that names no key (issued before T18) cannot be checked
    /// against its key, so the routes that always check in full refuse it: its key cancelled, it
    /// cannot make itself a new key or a callback address. Other routes still serve it.
    /// </summary>
    [Fact]
    public async Task T18_ReviewS1_ATokenNamingNoKey_IsRefusedOnTheRoutesThatCheckInFull_EvenWithItsKeyCancelled()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        using var old = Bearer(host, TokenWith(host, party.Sub, keyId: null, DateTimeOffset.UtcNow.AddMinutes(30)));

        // Its key still valid: served where a kept check may be used, refused where it may not.
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.PostAsync("/auth/rotate-key", null)).StatusCode);

        await CancelKeysElsewhereAsync(host, party);
        using (var rotate = await old.PostAsync("/auth/rotate-key", null))
            Assert.Equal(HttpStatusCode.Unauthorized, rotate.StatusCode);
        using (var add = await old.PostAsJsonAsync("/callbacks", new { url = "https://receiver.example.com/hook" }))
            Assert.Equal(HttpStatusCode.Unauthorized, add.StatusCode);
        Assert.False(await host.ReadAsync(db => db.ApiKeyCredentials.AnyAsync(k => k.ParticipantId == party.Id && k.RevokedAt == null)));
        Assert.False(await host.ReadAsync(db => db.CallbackAddresses.AnyAsync(c => c.OwnerSub == party.Sub)));
    }

    /// <summary>
    /// Review fix (security N2): every call of a token that names no key counts under its
    /// participant, with the per-key number (task document 2.2), a reading call too.
    /// </summary>
    [Fact]
    public async Task T18_ReviewN2_ATokenNamingNoKey_CountsEveryCallUnderItsParticipant_WithThePerKeyNumber()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(key: 3));
        var party = await RegisterAsync(host);
        using var old = Bearer(host, TokenWith(host, party.Sub, keyId: null, DateTimeOffset.UtcNow.AddMinutes(30)));
        await AwayFromWindowEdgeAsync(host);
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await old.GetAsync(Route)).StatusCode);
        await AssertRateLimitedAsync(await old.GetAsync(Route));

        // A second token of the same participant, naming no key either, shares the count.
        using var other = Bearer(host, TokenWith(host, party.Sub, keyId: null, DateTimeOffset.UtcNow.AddMinutes(30)));
        await AssertRateLimitedAsync(await other.GetAsync(Route));
    }

    /// <summary>
    /// Review fix (security N3): <c>POST /auth/token</c> carries its key in the body; once the key
    /// is checked, the call counts against the key's per-key limit.
    /// </summary>
    [Fact]
    public async Task T18_ReviewN3_ATokenRequest_CountsAgainstItsKey()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(key: 3, token: 1000));
        var party = await RegisterAsync(host);
        await AwayFromWindowEdgeAsync(host);
        for (var i = 0; i < 3; i++)
            await TokenAsync(host, party.ApiKey);
        using var client = host.ClientFrom(null);
        await AssertRateLimitedAsync(await client.PostAsJsonAsync("/auth/token", new Dealoware.Application.Auth.Dtos.TokenRequest { ApiKey = party.ApiKey }));
        // The key's own calls share the count.
        await AssertRateLimitedAsync(await party.Client.GetAsync(Route));
    }

    private static readonly TimeSpan CallerCheckKeep = Dealoware.Api.Auth.CallerCheck.Keep;
}
