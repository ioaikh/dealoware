using System.Net;
using System.Net.Http.Json;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Speed;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-07 and T18-08 (E6.5, NFR-8, task document §2.4): the limits are shared by every copy of the
/// engine, through the one database, and their windows follow the database's clock. Three hosts on
/// one database stand for three copies. In CI's PostgreSQL list by name; the parallel burst runs on
/// PostgreSQL only, where the statements overlap.
/// </summary>
public sealed class SpeedLimitPostgresTests
{
    [PostgresOnlyFact("Sixty parallel statements on one row are settled by PostgreSQL's row lock; DB_HOST is not set.")]
    public async Task T18_07_ThreeHostsOnOneDatabase_60ParallelRequestsAgainstALimitOf25_Exactly25Pass()
    {
        await using var first = new SpeedWebApplicationFactory(Limits(key: 25));
        await using var second = new SpeedWebApplicationFactory(first);
        await using var third = new SpeedWebApplicationFactory(first);
        var party = await RegisterAsync(first);
        var hosts = new[] { first, second, third };
        var clients = hosts.Select(h => Bearer(h, party.ApiKey)).ToArray();
        try
        {
            // Warm each host (its first request sets up its counter and settings) without the key.
            foreach (var host in hosts)
                Assert.Equal(HttpStatusCode.OK, (await host.ClientFrom("198.51.100.70").GetAsync("/health/ready")).StatusCode);

            // Early in a database-clock minute (at most 40 seconds into it), so the burst stays in one window.
            await AwayFromWindowEdgeAsync(first, secondsLeft: 20);
            var statuses = await Task.WhenAll(Enumerable.Range(0, 60).Select(async i =>
            {
                using var response = await clients[i % 3].GetAsync("/negotiations");
                return response.StatusCode;
            }));

            Assert.Equal(25, statuses.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(35, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
            var key = Assert.Single(await CountersAsync(first, SpeedWindow.KeyKind));
            // Each copy sends at most the limit plus one statements for the key in the window.
            Assert.InRange(key.Count, 26, 3 * 26);
        }
        finally
        {
            foreach (var client in clients)
                client.Dispose();
        }
    }

    [Fact]
    public async Task T18_07_TheRegisterAndTokenLimits_HoldAcrossHosts()
    {
        await using var first = new SpeedWebApplicationFactory(Limits(register: 4, token: 5));
        await using var second = new SpeedWebApplicationFactory(first);
        await using var third = new SpeedWebApplicationFactory(first);
        var hosts = new[] { first, second, third };
        const string peer = "198.51.100.71";
        var party = await RegisterAsync(first, peer: "198.51.100.72");
        await AwayFromWindowEdgeAsync(first, secondsLeft: 20);

        var registers = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            using var client = hosts[i % 3].ClientFrom(peer);
            using var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "speed-" + TestIds.Letters(8) });
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                await AssertRateLimitedAsync(response);
            return response.StatusCode;
        }));
        Assert.Equal(4, registers.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(8, registers.Count(s => s == HttpStatusCode.TooManyRequests));

        var tokens = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            using var client = hosts[i % 3].ClientFrom(peer);
            using var response = await client.PostAsJsonAsync("/auth/token", new TokenRequest { ApiKey = party.ApiKey });
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                await AssertRateLimitedAsync(response);
            return response.StatusCode;
        }));
        Assert.Equal(5, tokens.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(7, tokens.Count(s => s == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task T18_08_TheWindowFollowsTheDatabasesClock_AndRetryAfterIsTheSecondsToItsEnd()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(key: 1));
        var party = await RegisterAsync(host);
        await AwayFromWindowEdgeAsync(host, secondsLeft: 10);
        // The copy's own clock is half a minute off: the window does not follow it.
        host.Clock.Move(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.OK, (await party.Client.GetAsync("/negotiations")).StatusCode);
        using var refused = await party.Client.GetAsync("/negotiations");
        var seconds = await AssertRateLimitedAsync(refused);
        var now = await DatabaseNowAsync(host);
        var left = 60 - now.ToUnixTimeSeconds() % 60;
        Assert.InRange(seconds, left - 1, left + 1);

        var key = Assert.Single(await CountersAsync(host, SpeedWindow.KeyKind));
        Assert.Equal(0, key.WindowStartedAt.ToUnixTimeSeconds() % 60);
        Assert.InRange(now - key.WindowStartedAt, TimeSpan.Zero, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task T18_08_AWindowOf7Seconds_AlignsToItsOwnMultiples_AndTheNextWindowPasses()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(token: 2, window: 7));
        var party = await RegisterAsync(host, peer: "198.51.100.73");
        await AwayFromWindowEdgeAsync(host, windowSeconds: 7, secondsLeft: 5);

        using var client = host.ClientFrom("198.51.100.74");
        for (var i = 0; i < 2; i++)
        {
            using var ok = await client.PostAsJsonAsync("/auth/token", new TokenRequest { ApiKey = party.ApiKey });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using (var refused = await client.PostAsJsonAsync("/auth/token", new TokenRequest { ApiKey = party.ApiKey }))
        {
            var seconds = await AssertRateLimitedAsync(refused, most: 7);
            var counter = Assert.Single(await CountersAsync(host, SpeedWindow.TokenKind), c => c.Count > 2);
            Assert.Equal(0, counter.WindowStartedAt.ToUnixTimeSeconds() % 7);
            await Task.Delay(TimeSpan.FromSeconds(seconds) + TimeSpan.FromMilliseconds(300));
        }

        using var next = await client.PostAsJsonAsync("/auth/token", new TokenRequest { ApiKey = party.ApiKey });
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }
}
