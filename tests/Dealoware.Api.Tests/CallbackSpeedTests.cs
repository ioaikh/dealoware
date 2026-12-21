using System.Net;
using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.CallbackTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-27 (task document 2.10): T17's routes with T18. Add, challenge and prove check the
/// credential afresh; T17's own add and challenge limits answer 429 in the shared body of every
/// 429; every T17 route passes the counting step, <c>GET /events/keys</c> per address.
/// </summary>
public sealed class CallbackSpeedTests
{
    [Fact]
    public async Task T18_27_AKeyCancelledByAnotherCopy_IsRefusedAtOnceByAddChallengeAndProve_WhileAKeptCheckStillServesAList()
    {
        await using var factory = new SpeedWebApplicationFactory();
        await using var env = CallbackEnvironment.Start(factory);
        var owner = await ListingTestHarness.RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("fresh"));
        using (var listed = await owner.Client.GetAsync("/callbacks"))
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);

        // Another copy cancels the key: this copy has not heard of it.
        var participant = Guid.Parse(owner.Sub["participant:".Length..]);
        await ListingTestHarness.ReadAsync(env.Host, db => db.ApiKeyCredentials.Where(k => k.ParticipantId == participant)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, DateTimeOffset.UtcNow)));

        // A read within the kept check's 50 seconds is still served (task document 2.8's bound)...
        using (var stillListed = await owner.Client.GetAsync("/callbacks"))
            Assert.Equal(HttpStatusCode.OK, stillListed.StatusCode);

        // ...but the three routes that check afresh refuse at once, and change nothing.
        using (var add = await AddAsync(owner.Client, UrlFor("after")))
            await AssertEmptyAsync(add, HttpStatusCode.Unauthorized);
        using (var challenge = await ChallengeAsync(owner.Client, id))
            await AssertEmptyAsync(challenge, HttpStatusCode.Unauthorized);
        using (var prove = await ProveAsync(owner.Client, id, "000000"))
            await AssertEmptyAsync(prove, HttpStatusCode.Unauthorized);
        Assert.Equal(1, await ListingTestHarness.ReadAsync(env.Host, db => db.CallbackAddresses.CountAsync(c => c.OwnerSub == owner.Sub)));
        Assert.Empty(env.Receiver.Requests);
    }

    [Fact]
    public async Task T18_27_TheAddLimit_And_TheChallengeLimit_Answer429InTheSharedBody()
    {
        await using var factory = new SpeedWebApplicationFactory();
        await using var env = CallbackEnvironment.Start(factory);
        var owner = await ListingTestHarness.RegisterAsync(env.Host, "owner");

        var id = await AddedAsync(owner.Client, UrlFor("limit"));
        for (var i = 0; i < CallbackAddress.ChallengesPerAddress; i++)
            await ChallengedAsync(owner.Client, id);
        using (var challenge = await ChallengeAsync(owner.Client, id))
            await AssertRateLimitedAsync(challenge);

        using (var removed = await RemoveCallbackAsync(owner.Client, id))
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        for (var i = 1; i < CallbackAddress.AddsPerParticipant; i++)
        {
            var added = await AddedAsync(owner.Client, UrlFor($"churn{i}"));
            using var gone = await RemoveCallbackAsync(owner.Client, added);
            Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        }

        using var add = await AddAsync(owner.Client, UrlFor("one-too-many"));
        await AssertRateLimitedAsync(add);
    }

    [Fact]
    public async Task T18_27_TheCallbackRoutes_PassThePerKeyLimit_AndTheEventKeys_ThePerAddressLimit()
    {
        await using var factory = new SpeedWebApplicationFactory(SpeedTestSupport.Limits(key: 3, address: 6));
        await using var env = CallbackEnvironment.Start(factory);
        await SpeedTestSupport.AwayFromWindowEdgeAsync(factory);
        var owner = await ListingTestHarness.RegisterAsync(env.Host, "owner");

        for (var i = 0; i < 3; i++)
        {
            using var listed = await owner.Client.GetAsync("/callbacks");
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        }

        using (var refused = await owner.Client.GetAsync("/callbacks"))
            await SpeedTestSupport.AssertRateLimitedAsync(refused);

        // No sign-in: counted per address only. The register and the four calls above came from
        // the same address, so one more passes and the next is refused.
        using var anonymous = env.Host.CreateClient();
        using (var keys = await anonymous.GetAsync(Dealoware.Api.Endpoints.EventKeysEndpoints.KeysPath))
            Assert.Equal(HttpStatusCode.OK, keys.StatusCode);
        using (var over = await anonymous.GetAsync(Dealoware.Api.Endpoints.EventKeysEndpoints.KeysPath))
            await SpeedTestSupport.AssertRateLimitedAsync(over);
    }
}
