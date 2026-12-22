using System.Net;
using System.Net.Http.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Application.Auth.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-04 (E6.2, task document 2.4, 3.4): with open sign-up off, register answers 403 and makes
/// nothing, and is still counted against its address (the 11th call in a minute is 429); on, it
/// answers 201 as today.
/// </summary>
public class OpenSignUpTests
{
    [Fact]
    public async Task T20_04_Off_RegisterIs403_NothingMade_StillCountedPerAddress()
    {
        // Production's sign-up limit (the test hosts run as Development, which raises it).
        await using var host = new PlatformTestHost(more: SpeedTestSupport.Limits(register: 10));
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host);
        var before = await host.ReadAsync(db => db.Participants.CountAsync());
        const string peer = "198.51.100.40";
        using var client = host.ClientFrom(peer);

        for (var i = 0; i < 10; i++)
        {
            using var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "closed" });
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains(AuthEndpoints.SignUpClosed, text);
        }

        using var eleventh = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "closed" });
        Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);
        Assert.Equal(before, await host.ReadAsync(db => db.Participants.CountAsync()));
        Assert.Equal(0, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.CreatedAt >= host.Started)));
    }

    [Fact]
    public async Task T20_04_OffWithNoIdentity_RegisterIs403()
    {
        await using var host = PlatformTestHost.WithoutIdentity(openSignUp: "off");

        using var client = host.ClientFrom();
        using var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "frozen" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{AuthEndpoints.SignUpClosed}\"}}", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("on")]
    public async Task T20_04_On_RegisterIs201AsToday(string? openSignUp)
    {
        await using var host = PlatformTestHost.WithoutIdentity(openSignUp);

        var party = await SpeedTestSupport.RegisterAsync(host);

        Assert.StartsWith("participant:", party.Sub);
        Assert.StartsWith("dlw_", party.ApiKey);
    }
}
