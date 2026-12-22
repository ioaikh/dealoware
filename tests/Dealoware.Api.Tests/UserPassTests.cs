using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Platform;
using Dealoware.Infrastructure.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.CallbackTestSupport;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-14, T20-15 (power 2, task document 2.6, 4.3): the user pass. Issued for a participant the
/// Platform made; acts as that participant only on a signed call; five minutes with 30 seconds of
/// skew; refused at key management and the doorway; ended with its session or by presenting it.
/// </summary>
public class UserPassTests
{
    private static readonly string PassNotHere = $"{{\"error\":\"{CallerScopeGate.PassNotHere}\"}}";

    [Fact]
    public async Task T20_14_APass_ActsAsItsParticipant_OnASignedCall_Only()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);

        using var issued = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session = NewSession() });
        var body = await JsonOf(issued, HttpStatusCode.Created);
        Assert.Equal(["pass", "participant", "expiresAt"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(sub, body.GetProperty("participant").GetString());
        var pass = body.GetProperty("pass").GetString()!;
        var expires = body.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange(expires - host.Clock.GetUtcNow(), TimeSpan.FromMinutes(4.9), TimeSpan.FromMinutes(5.1));
        var token = new JwtSecurityTokenHandler().ReadJwtToken(pass);
        Assert.Equal(JwtService.PassAudience, Assert.Single(token.Audiences));
        Assert.Equal(PlatformEndpoints.SessionHash(NewSession()).Length, token.Claims.Single(c => c.Type == JwtService.SessionClaim).Value.Length);

        using var signed = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
        var profile = await JsonOf(signed, HttpStatusCode.OK);
        Assert.Equal(sub, profile.GetProperty("sub").GetString());

        using var unsigned = SpeedTestSupport.Bearer(host, pass);
        using var refused = await unsigned.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(string.Empty, await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T20_14_APass_SignedOverAnotherAuthorizationValue_Is401()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var pass = await IssuePassAsync(host, sub, NewSession());
        var other = await IssuePassAsync(host, sub, NewSession());

        var call = Sign(host, HttpMethod.Get, "/profile", authorization: $"Bearer {other}") with { Authorization = $"Bearer {pass}" };
        using var response = await SendAsync(host, call);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task T20_14_APass_IsRefused_After5Minutes30Seconds()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var pass = await IssuePassAsync(host, sub, NewSession());

        host.Clock.Move(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(20));
        using (var withinSkew = await WithPassAsync(host, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, withinSkew.StatusCode);

        host.Clock.Move(TimeSpan.FromSeconds(11));
        using var late = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, late.StatusCode);
    }

    [Fact]
    public async Task T20_14_APass_Is403_AtRotateKey_RevokeWithAKey_AndTheDoorway()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var pass = await IssuePassAsync(host, sub, NewSession());
        var keys = await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id));

        using var rotate = await WithPassAsync(host, pass, HttpMethod.Post, "/auth/rotate-key");
        using var revoke = await WithPassAsync(host, pass, HttpMethod.Post, "/auth/revoke", new { apiKey = bot.ApiKey });
        using var invoke = await WithPassAsync(host, pass, HttpMethod.Post, "/assistant/invoke", new { });
        using var capabilities = await WithPassAsync(host, pass, HttpMethod.Get, "/assistant/capabilities");

        foreach (var response in new[] { rotate, revoke, invoke, capabilities })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(PassNotHere, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(keys, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id && k.RevokedAt == null)));
    }

    [Fact]
    public async Task T20_14_APass_IsNotATokenOnAnUnsignedCall_EvenRightAfterASignedUseCachedIt_AndATokenIsNotAPass()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var pass = await IssuePassAsync(host, sub, NewSession());

        using (var signed = await WithPassAsync(host, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        using var unsigned = SpeedTestSupport.Bearer(host, pass);
        using (var refused = await unsigned.GetAsync("/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        using var scope = host.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<JwtService>();
        var token = await SpeedTestSupport.TokenAsync(host, bot.ApiKey);
        Assert.False((await jwt.ValidatePassAsync(token, host.Clock.GetUtcNow(), CancellationToken.None)).IsValid);
        Assert.False((await jwt.ValidateTokenAsync(pass)).IsValid);
        Assert.False(JwtService.LooksLikePass(token));
        Assert.True(JwtService.LooksLikePass(pass));

        // Over HTTP: a token sent signed, as a pass is sent, is checked as a token and answered as
        // one. Its bot's key is not replaced here (not the pass's refusal), and a token that names
        // no key may not revoke a key (where a pass is refused as a pass).
        using (var asToken = await WithPassAsync(host, token, HttpMethod.Get, "/profile"))
            Assert.Equal(sub, (await JsonOf(asToken, HttpStatusCode.OK)).GetProperty("sub").GetString());
        using (var rotate = await WithPassAsync(host, token, HttpMethod.Post, "/auth/rotate-key"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, rotate.StatusCode);
            Assert.Equal($"{{\"error\":\"{Dealoware.Api.Endpoints.AuthEndpoints.BotKeyThroughPlatform}\"}}", await rotate.Content.ReadAsStringAsync());
        }

        var keyless = SpeedTestSupport.TokenWith(host, sub, keyId: null, host.Clock.GetUtcNow().AddMinutes(30));
        using (var revoke = await WithPassAsync(host, keyless, HttpMethod.Post, "/auth/revoke", new { apiKey = bot.ApiKey }))
            Assert.Equal(HttpStatusCode.Unauthorized, revoke.StatusCode);
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId && k.RevokedAt == null)));
    }

    [Fact]
    public async Task T20_14_OnTheFreshCheckRoutes_ASignedPass_AddsChallengesAndProvesACallback_AndRevokesItself()
    {
        await using var factory = new PlatformTestHost();
        await using var env = CallbackEnvironment.Start(factory);
        var (sub, _) = await CreateParticipantAsync(factory);
        var pass = await IssuePassAsync(factory, sub, NewSession());
        using var client = env.Host.CreateClient();

        Task<HttpResponseMessage> Send(HttpMethod method, string target, object? body = null)
            => client.SendAsync(Sign(factory, method, target, body, authorization: $"Bearer {pass}").ToRequest());

        Guid id;
        using (var add = await Send(HttpMethod.Post, "/callbacks", new { url = UrlFor("pass") }))
            id = (await JsonOf(add, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using (var challenge = await Send(HttpMethod.Post, $"/callbacks/{id}/challenge"))
            Assert.Equal(HttpStatusCode.OK, challenge.StatusCode);
        using (var prove = await Send(HttpMethod.Post, $"/callbacks/{id}/prove", new { code = CodeSentTo(env.Receiver, id) }))
            Assert.Equal(HttpStatusCode.OK, prove.StatusCode);
        Assert.Equal(sub, (await AddressAsync(env.Host, id)).OwnerSub);

        var jti = new JwtSecurityTokenHandler().ReadJwtToken(pass).Id;
        using (var revoke = await Send(HttpMethod.Post, "/auth/revoke", new { tokenJti = jti }))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using (var after = await Send(HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);

        // A token with no dlw_key is still refused there, as T18 builds it.
        var oldToken = SpeedTestSupport.TokenWith(factory, sub, keyId: null, factory.Clock.GetUtcNow().AddMinutes(30));
        using var oldClient = env.Host.CreateClient();
        oldClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {oldToken}");
        using var refused = await AddAsync(oldClient, UrlFor("old"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task T20_15_EndingItsSession_RefusesThePassAtOnce_AnotherSessionsPassStillWorks()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var session = NewSession();
        var ended = await IssuePassAsync(host, sub, session);
        var ended2 = await IssuePassAsync(host, sub, session);
        var kept = await IssuePassAsync(host, sub, NewSession());
        foreach (var pass in new[] { ended, ended2, kept })
        {
            using var warm = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        using (var end = await SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session }))
        {
            Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
            Assert.Equal(string.Empty, await end.Content.ReadAsStringAsync());
        }

        using (var a = await WithPassAsync(host, ended, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode);
        using (var b = await WithPassAsync(host, ended2, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, b.StatusCode);
        using (var c = await WithPassAsync(host, kept, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, c.StatusCode);

        // A session with no pass: 204 as well.
        using var none = await SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session = NewSession() });
        Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
    }

    [Fact]
    public async Task T20_15_EndingItsSession_JustPastThePassesExpiry_StillReachesIt_ItsRevokeLastsThroughTheSkew()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var session = NewSession();
        var pass = await IssuePassAsync(host, sub, session);
        var jti = new JwtSecurityTokenHandler().ReadJwtToken(pass).Id;
        var expires = await host.ReadAsync(db => db.PlatformPasses.Where(p => p.Jti == jti).Select(p => p.ExpiresAt).SingleAsync());

        // Ten seconds past its expiry, within the 30 seconds of skew: the pass is still taken.
        host.Clock.Move(expires - host.Clock.GetUtcNow() + TimeSpan.FromSeconds(10));
        using (var still = await WithPassAsync(host, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, still.StatusCode);

        using (var end = await SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session }))
            Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);

        using (var refused = await WithPassAsync(host, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var revoked = await host.ReadAsync(db => db.RevokedTokens.AsNoTracking().SingleAsync(r => r.Jti == jti));
        Assert.Equal(expires + JwtService.PassClockSkew, revoked.ExpiresAt);
    }

    [Fact]
    public async Task T20_15_IssueForADeletedParticipant_Is404_ForOneNotActive_409()
    {
        await using var host = new PlatformTestHost();
        var (deleted, _) = await CreateParticipantAsync(host);
        var (inactive, _) = await CreateParticipantAsync(host);
        await PlatformParticipantTests.SoftDeleteAsync(host, deleted);
        await PlatformParticipantTests.DeactivateAsync(host, inactive);

        using var gone = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = deleted, session = NewSession() });
        using var off = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = inactive, session = NewSession() });

        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Equal($"{{\"error\":\"{PlatformEndpoints.ParticipantNotActive}\"}}", await off.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T20_15_APassForAParticipantDeactivatedLater_IsRefusedWithin50Seconds()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var pass = await IssuePassAsync(host, sub, NewSession());
        using (var warm = await WithPassAsync(host, pass, HttpMethod.Get, "/profile"))
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        await PlatformParticipantTests.DeactivateAsync(host, sub);
        host.Clock.Move(TimeSpan.FromSeconds(51));

        using var refused = await WithPassAsync(host, pass, HttpMethod.Get, "/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("")]
    public async Task T20_15_ABadSession_Is400(string session)
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);

        using var issue = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session });
        using var end = await SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session = session + "\u0001" + new string('s', 20) });

        Assert.Equal(HttpStatusCode.BadRequest, issue.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, end.StatusCode);
    }
}
