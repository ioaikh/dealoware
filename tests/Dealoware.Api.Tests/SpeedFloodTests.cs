using System.Net;
using Dealoware.Domain.Speed;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-09 (task document §2.4, review B1): a flood from one address stops at the copy. On SQLite
/// and, in the PostgreSQL job, on PostgreSQL.
/// </summary>
public sealed class SpeedFloodTests
{
    private const string Flooder = "198.51.100.150";

    [Fact]
    public async Task T18_09_AFloodFromOneAddress_MakesAtMostTheLimitPlusOneCounterWrites_ThenIsRefusedFromMemory_WithNoCredentialLookup()
    {
        const int limit = 50;
        const int requests = 2000;
        await using var host = new SpeedWebApplicationFactory(Limits(address: limit));
        var party = await RegisterAsync(host, peer: "198.51.100.151");
        using var warm = host.ClientFrom("198.51.100.152");
        using (await warm.GetAsync("/health/ready")) { }
        await AwayFromWindowEdgeAsync(host, secondsLeft: 30);

        var statementsBefore = host.Counter.Statements;
        using var client = host.ClientFrom(Flooder);
        var answers = await Task.WhenAll(Enumerable.Range(0, requests).Select(async _ =>
        {
            using var response = await client.GetAsync("/health/ready");
            return response.StatusCode;
        }));

        Assert.Equal(limit, answers.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(requests - limit, answers.Count(s => s == HttpStatusCode.TooManyRequests));
        var writes = host.Counter.Statements - statementsBefore;
        Assert.InRange(writes, limit, limit + 1);

        // Later requests: refused from the copy's memory, with no database statement at all and
        // no credential lookup, and the seconds to the window's end on the database's clock.
        host.CommandCounter.Reset();
        var statements = host.Counter.Statements;
        using var signedIn = Bearer(host, party.ApiKey, Flooder);
        using var refused = await signedIn.GetAsync("/negotiations");
        var seconds = await AssertRateLimitedAsync(refused);
        Assert.Equal(statements, host.Counter.Statements);
        Assert.Empty(host.CommandCounter.Statements);
        var now = await DatabaseNowAsync(host);
        var left = 60 - (int)(now.ToUnixTimeSeconds() % 60);
        Assert.InRange(seconds, left - 2, left + 1);

        var counter = Assert.Single((await CountersAsync(host, SpeedWindow.AddressKind)).Where(c => c.Count > limit));
        Assert.Equal(limit + 1, counter.Count);
    }
}
