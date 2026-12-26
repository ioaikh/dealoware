using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-19 and T18-21 (E6.6, task document 2.8) with two engine hosts on one database, as two
/// copies: what one copy changes, the other honours within 50 seconds of the check that filled
/// its entry (the cache's clock moved), and at once on the routes that check afresh. On both
/// databases; in CI's PostgreSQL list by name.
/// </summary>
public sealed class CallerCheckPostgresTests
{
    private const string Route = "/callbacks";

    [Fact]
    public async Task T18_19_AKeyCancelledOnOneCopy_IsRefusedByTheOther_Within50SecondsOfItsCheck()
    {
        await using var first = new SpeedWebApplicationFactory();
        await using var second = new SpeedWebApplicationFactory(first);
        var party = await RegisterAsync(first);
        using var onSecond = Bearer(second, party.ApiKey);
        var token = await TokenAsync(first, party.ApiKey);
        using var tokenOnSecond = Bearer(second, token);
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tokenOnSecond.GetAsync(Route)).StatusCode);

        using (var revoke = await party.Client.PostAsJsonAsync("/auth/revoke", new { apiKey = party.ApiKey }))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await party.Client.GetAsync(Route)).StatusCode);

        // The other copy still has its entries, for at most 50 seconds from the check that filled them.
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);
        second.Clock.Move(Dealoware.Api.Auth.CallerCheck.Keep);
        Assert.Equal(HttpStatusCode.Unauthorized, (await onSecond.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tokenOnSecond.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task T18_19_ATokenRevokedOnOneCopy_IsRefusedByTheOther_Within50SecondsOfItsCheck()
    {
        await using var first = new SpeedWebApplicationFactory();
        await using var second = new SpeedWebApplicationFactory(first);
        var party = await RegisterAsync(first);
        var token = await TokenAsync(first, party.ApiKey);
        using var onFirst = Bearer(first, token);
        using var onSecond = Bearer(second, token);
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);

        var jti = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Id;
        using (var revoke = await onFirst.PostAsJsonAsync("/auth/revoke", new { tokenJti = jti }))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await onFirst.GetAsync(Route)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);
        second.Clock.Move(Dealoware.Api.Auth.CallerCheck.Keep);
        Assert.Equal(HttpStatusCode.Unauthorized, (await onSecond.GetAsync(Route)).StatusCode);
    }

    /// <summary>Review fix (nit 5): the operator's deactivation on one copy, honoured by the other within the bound.</summary>
    [Fact]
    public async Task T18_19_AParticipantDeactivatedByTheOperatorOnOneCopy_IsRefusedByTheOther_Within50SecondsOfItsCheck()
    {
        await using var first = new SpeedWebApplicationFactory();
        await using var second = new SpeedWebApplicationFactory(first);
        var party = await RegisterAsync(first);
        using var onSecond = second.ClientFrom();
        onSecond.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.ApiKey}");
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);

        var session = await AdminSessionAsync(first);
        string etag;
        using (var read = await AdminSendAsync(first, HttpMethod.Get, $"/admin/api/participants/{party.Id}", session))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            etag = read.Headers.ETag!.ToString();
        }

        using (var deactivate = await AdminSendAsync(first, HttpMethod.Patch, $"/admin/api/participants/{party.Id}", session,
                   body: System.Text.Json.JsonSerializer.Serialize(new { isActive = false, reason = "TEST reason." }), headers: new Dictionary<string, string> { ["If-Match"] = etag }))
        {
            var text = await deactivate.Content.ReadAsStringAsync();
            Assert.True(deactivate.StatusCode == HttpStatusCode.OK, $"{(int)deactivate.StatusCode}: {text}");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await party.Client.GetAsync(Route)).StatusCode);
        // The other copy serves its entry for at most 50 seconds from the check that filled it.
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);
        second.Clock.Move(Dealoware.Api.Auth.CallerCheck.Keep);
        Assert.Equal(HttpStatusCode.Unauthorized, (await onSecond.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task T18_21_RotateAndRevoke_WithAKeyCancelledOnAnotherHost_Are401AtOnce_AndNoNewKeyIsMade()
    {
        await using var first = new SpeedWebApplicationFactory();
        await using var second = new SpeedWebApplicationFactory(first);
        var party = await RegisterAsync(first);
        using var onSecond = second.ClientFrom();
        onSecond.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.ApiKey}");
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);

        // Cancelled on the first copy, by the operator's view of it: straight in the database.
        await first.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == party.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, DateTimeOffset.UtcNow)));
        var keysBefore = await first.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == party.Id));

        // A read on the second copy is still served from its entry...
        Assert.Equal(HttpStatusCode.OK, (await onSecond.GetAsync(Route)).StatusCode);
        // ...but rotate and revoke check afresh.
        using (var rotate = await onSecond.PostAsync("/auth/rotate-key", null))
            Assert.Equal(HttpStatusCode.Unauthorized, rotate.StatusCode);
        using (var revoke = await onSecond.PostAsJsonAsync("/auth/revoke", new { tokenJti = Guid.NewGuid().ToString() }))
            Assert.Equal(HttpStatusCode.Unauthorized, revoke.StatusCode);
        Assert.Equal(keysBefore, await first.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == party.Id)));
    }
}
