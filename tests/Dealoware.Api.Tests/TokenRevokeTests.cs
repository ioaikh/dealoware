using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-23 (task document 2.8, owner's decision 7 (b)): <c>POST /auth/revoke</c> with a token ID
/// revokes only the caller's own token, and answers 204 with no body for every token ID. In CI's
/// PostgreSQL list by name.
/// </summary>
public sealed class TokenRevokeTests
{
    private const string Route = "/callbacks";

    private static string JtiOf(string token) => new JwtSecurityTokenHandler().ReadJwtToken(token).Id;

    private static Task<bool> IsRevokedAsync(SpeedWebApplicationFactory host, string jti)
        => host.ReadAsync(db => db.RevokedTokens.AnyAsync(r => r.Jti == jti));

    private static async Task AssertNoContentAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T18_23_TheCallersOwnRecordedToken_IsRevoked_204_AndItsEntryDroppedOnThisCopy()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var token = await TokenAsync(host, party.ApiKey);
        using var bearer = Bearer(host, token);
        Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync(Route)).StatusCode);
        Assert.True(await host.ReadAsync(db => db.IssuedTokens.AnyAsync(t => t.Jti == JtiOf(token) && t.ParticipantId == party.Id)));

        // Revoked with the key, not the token itself: recorded as issued to the caller.
        using (var revoke = await party.Client.PostAsJsonAsync("/auth/revoke", new { tokenJti = JtiOf(token) }))
            await AssertNoContentAsync(revoke);
        Assert.True(await IsRevokedAsync(host, JtiOf(token)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync(Route)).StatusCode);

        // Already revoked: 204 again, nothing changes.
        var rows = await host.ReadAsync(db => db.RevokedTokens.CountAsync(r => r.Jti == JtiOf(token)));
        using (var again = await party.Client.PostAsJsonAsync("/auth/revoke", new { tokenJti = JtiOf(token) }))
            await AssertNoContentAsync(again);
        Assert.Equal(rows, await host.ReadAsync(db => db.RevokedTokens.CountAsync(r => r.Jti == JtiOf(token))));
    }

    [Fact]
    public async Task T18_23_ThePresentedTokensOwnId_WithNoRecord_IsRevoked_204()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        // A token with no record (made outside POST /auth/token), naming its key.
        var keyId = await host.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == party.Id).Select(k => k.Id).SingleAsync());
        var unrecorded = TokenWith(host, party.Sub, keyId, DateTimeOffset.UtcNow.AddMinutes(30));
        Assert.False(await host.ReadAsync(db => db.IssuedTokens.AnyAsync(t => t.Jti == JtiOf(unrecorded))));
        using var bearer = Bearer(host, unrecorded);
        Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync(Route)).StatusCode);

        using (var revoke = await bearer.PostAsJsonAsync("/auth/revoke", new { tokenJti = JtiOf(unrecorded) }))
            await AssertNoContentAsync(revoke);
        Assert.True(await IsRevokedAsync(host, JtiOf(unrecorded)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync(Route)).StatusCode);

        // Review fix (security S1): a token issued before T18 names no key, so the revoke route,
        // which always checks in full, refuses it (401); it expires within 61 minutes.
        var old = TokenWith(host, party.Sub, keyId: null, DateTimeOffset.UtcNow.AddMinutes(30));
        using var oldBearer = Bearer(host, old);
        using (var refused = await oldBearer.PostAsJsonAsync("/auth/revoke", new { tokenJti = JtiOf(old) }))
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.False(await IsRevokedAsync(host, JtiOf(old)));
    }

    [Fact]
    public async Task T18_23_AnotherParticipantsTokenId_AndAnUnknownOne_Are204_WithNothingRevoked()
    {
        await using var host = new SpeedWebApplicationFactory();
        var caller = await RegisterAsync(host);
        var other = await RegisterAsync(host);
        var othersToken = await TokenAsync(host, other.ApiKey);
        var callersToken = await TokenAsync(host, caller.ApiKey);
        using var callerBearer = Bearer(host, callersToken);

        foreach (var client in new[] { caller.Client, callerBearer })
        {
            using (var foreign = await client.PostAsJsonAsync("/auth/revoke", new { tokenJti = JtiOf(othersToken) }))
                await AssertNoContentAsync(foreign);
            using (var unknown = await client.PostAsJsonAsync("/auth/revoke", new { tokenJti = Guid.NewGuid().ToString() }))
                await AssertNoContentAsync(unknown);
        }

        Assert.False(await IsRevokedAsync(host, JtiOf(othersToken)));
        Assert.False(await IsRevokedAsync(host, JtiOf(callersToken)));
        using var othersBearer = Bearer(host, othersToken);
        Assert.Equal(HttpStatusCode.OK, (await othersBearer.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await callerBearer.GetAsync(Route)).StatusCode);
    }
}
