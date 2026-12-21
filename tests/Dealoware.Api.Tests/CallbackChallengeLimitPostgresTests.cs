using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.CallbackTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-19 (task document 2.7): the challenge limits. 5 per address and 10 per participant per
/// hour, removed addresses counted; 4 calls at once per copy of the engine. The limits one at a
/// time and the gate run on every database; the parallel races run on PostgreSQL, against
/// several copies of the engine on one database, so the copies' gates do not stand in for the
/// counts. In the PostgreSQL job's filter.
/// </summary>
[Collection("WebAppTests")]
public class CallbackChallengeLimitPostgresTests
{
    private const int Rounds = 4;

    private readonly IsolatedWebApplicationFactory _factory;

    public CallbackChallengeLimitPostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_19_FiveChallengesPerAddressPerHour_ThenA429WithRetryAfter()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));

        for (var i = 0; i < CallbackAddress.ChallengesPerAddress; i++)
            await ChallengedAsync(owner.Client, id);

        using var refused = await ChallengeAsync(owner.Client, id);
        await AssertErrorAsync(refused, HttpStatusCode.TooManyRequests, CallbackEndpoints.TooManyChallenges);
        Assert.InRange(RetryAfterSeconds(refused), 3500, 3600);
        Assert.Equal(CallbackAddress.ChallengesPerAddress, env.Receiver.Requests.Count);
        Assert.Equal(CallbackAddress.ChallengesPerAddress, (await AddressAsync(_factory, id)).Challenges);
        Assert.Equal(CallbackAddress.ChallengesPerAddress, (await WindowAsync(_factory, owner.Sub))!.Challenges);

        // The window is a fixed hour: once it is over, a new one opens.
        await ReadAsync(_factory, db => db.CallbackAddresses.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ChallengeWindowStart, DateTimeOffset.UtcNow.AddMinutes(-61))));
        await ChallengedAsync(owner.Client, id);
        Assert.Equal(1, (await AddressAsync(_factory, id)).Challenges);
    }

    [Fact]
    public async Task T17_19_TenChallengesPerParticipantPerHour_RemovedAddressesCounted()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");

        // Five on one address, then remove it and use others: removing gives no more calls.
        var first = await AddedAsync(owner.Client, UrlFor("first"));
        for (var i = 0; i < 5; i++)
            await ChallengedAsync(owner.Client, first);
        using (var removed = await RemoveCallbackAsync(owner.Client, first))
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        for (var a = 0; a < 3; a++)
        {
            var id = await AddedAsync(owner.Client, UrlFor($"next{a}"));
            for (var i = 0; i < (a < 2 ? 2 : 1); i++)
                await ChallengedAsync(owner.Client, id);
        }

        var last = await AddedAsync(owner.Client, UrlFor("last"));
        using var refused = await ChallengeAsync(owner.Client, last);
        await AssertErrorAsync(refused, HttpStatusCode.TooManyRequests, CallbackEndpoints.TooManyChallenges);
        Assert.InRange(RetryAfterSeconds(refused), 1, 3600);

        Assert.Equal(CallbackAddress.ChallengesPerParticipant, env.Receiver.Requests.Count);
        Assert.Equal(CallbackAddress.ChallengesPerParticipant, (await WindowAsync(_factory, owner.Sub))!.Challenges);
        // Refused by the participant's limit: the address's own count is not taken either.
        Assert.Equal(0, (await AddressAsync(_factory, last)).Challenges);
        Assert.Null((await AddressAsync(_factory, last)).CodeHash);

        // Another participant has its own count.
        var other = await RegisterAsync(env.Host, "other");
        await ChallengedAsync(other.Client, await AddedAsync(other.Client, UrlFor("first")));
    }

    [Fact]
    public async Task T17_17_FourAddLookupsAtOncePerCopy_TheFifthIs503_AndNotCounted()
    {
        // Re-check S2: the add's lookup has its own per-copy gate, as the challenge's call has.
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        for (var i = 0; i <= CallbackAddGate.MostAtOnce; i++)
            env.Resolver.Hold($"held{i}.{TestReceiver.Name}", release.Task);

        var held = Enumerable.Range(0, CallbackAddGate.MostAtOnce)
            .Select(i => AddAsync(owner.Client, $"https://held{i}.{TestReceiver.Name}/hook"))
            .ToList();
        await WaitUntilAsync(() => Enumerable.Range(0, CallbackAddGate.MostAtOnce)
            .All(i => env.Resolver.LookupsOf($"held{i}.{TestReceiver.Name}") == 1));

        var last = $"held{CallbackAddGate.MostAtOnce}.{TestReceiver.Name}";
        using (var refused = await AddAsync(owner.Client, $"https://{last}/hook"))
        {
            await AssertErrorAsync(refused, HttpStatusCode.ServiceUnavailable, CallbackEndpoints.TryAgainShortly);
            Assert.Equal(5, RetryAfterSeconds(refused));
        }

        Assert.Equal(0, env.Resolver.LookupsOf(last));
        Assert.Equal(CallbackAddGate.MostAtOnce, (await WindowAsync(_factory, owner.Sub))!.Adds);

        release.SetResult();
        foreach (var answer in await Task.WhenAll(held))
        {
            using (answer)
                Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        }

        using var fifth = await AddAsync(owner.Client, $"https://{last}/hook");
        Assert.Equal(HttpStatusCode.Created, fifth.StatusCode);
    }

    [Fact]
    public async Task T17_19_FourCallsAtOncePerCopy_TheFifthIs503_AndNotCounted()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var ids = new List<Guid>();
        for (var i = 0; i < CallbackChallengeGate.MostAtOnce + 1; i++)
            ids.Add(await AddedAsync(owner.Client, UrlFor($"hook{i}")));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Receiver.Answer = _ => new ReceiverAnswer.Wait(release.Task);

        var held = ids.Take(CallbackChallengeGate.MostAtOnce).Select(id => ChallengeAsync(owner.Client, id)).ToList();
        await WaitUntilAsync(() => env.Receiver.Requests.Count == CallbackChallengeGate.MostAtOnce);

        using (var refused = await ChallengeAsync(owner.Client, ids[^1]))
        {
            await AssertErrorAsync(refused, HttpStatusCode.ServiceUnavailable, CallbackEndpoints.TryAgainShortly);
            Assert.Equal(5, RetryAfterSeconds(refused));
        }

        Assert.Equal(0, (await AddressAsync(_factory, ids[^1])).Challenges);
        Assert.Equal(CallbackChallengeGate.MostAtOnce, (await WindowAsync(_factory, owner.Sub))!.Challenges);

        // Another copy of the engine has its own four.
        var copy = env.NewHost();
        using (var elsewhere = ClientOf(copy, owner))
        {
            var fifth = ChallengeAsync(elsewhere, ids[^1]);
            await WaitUntilAsync(() => env.Receiver.Requests.Count == CallbackChallengeGate.MostAtOnce + 1);
            release.SetResult();
            using var answered = await fifth;
            Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        }

        foreach (var answer in await Task.WhenAll(held))
        {
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            answer.Dispose();
        }

        // The slots are given back.
        await ChallengedAsync(owner.Client, ids[0]);
    }

    [PostgresOnlyFact]
    public async Task T17_19_TenParallelChallengesOnOneAddress_TakeFive()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var copies = new[] { env.Host, env.NewHost(), env.NewHost() };
        for (var round = 0; round < Rounds; round++)
        {
            var owner = await RegisterAsync(env.Host, "owner");
            var id = await AddedAsync(owner.Client, UrlFor("hook"));
            var sentBefore = env.Receiver.Requests.Count;
            var clients = copies.Select(c => ClientOf(c, owner)).ToList();

            // At most four per copy at once, so no copy's gate answers for the count.
            var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => ChallengeAsync(clients[i % 3], id)));

            Assert.Equal(5, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
            Assert.Equal(5, answers.Count(a => a.StatusCode == HttpStatusCode.TooManyRequests));
            Assert.Equal(CallbackAddress.ChallengesPerAddress, (await AddressAsync(_factory, id)).Challenges);
            Assert.Equal(CallbackAddress.ChallengesPerAddress, (await WindowAsync(_factory, owner.Sub))!.Challenges);
            Assert.Equal(5, env.Receiver.Requests.Count - sentBefore);
            foreach (var answer in answers)
                answer.Dispose();
            foreach (var client in clients)
                client.Dispose();
        }
    }

    [PostgresOnlyFact]
    public async Task T17_19_ParallelChallengesUnderAddAndRemoveChurn_TakeTenPerParticipant()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var copies = new[] { env.Host, env.NewHost(), env.NewHost() };
        for (var round = 0; round < Rounds; round++)
        {
            var owner = await RegisterAsync(env.Host, "owner");
            var ids = new List<Guid>();
            for (var i = 0; i < CallbackAddress.MostPerParticipant; i++)
                ids.Add(await AddedAsync(owner.Client, UrlFor($"hook{i}")));
            var clients = copies.Select(c => ClientOf(c, owner)).ToList();

            // Twelve challenges over the five addresses (no address over its own five), while
            // the last two addresses are removed; two new ones are added after.
            var challenges = Enumerable.Range(0, 12).Select(i => ChallengeAsync(clients[i % 3], ids[i % 5])).ToList();
            var churn = new List<Task<HttpResponseMessage>>
            {
                RemoveCallbackAsync(owner.Client, ids[4]),
                RemoveCallbackAsync(owner.Client, ids[3])
            };
            var answers = await Task.WhenAll(challenges);
            foreach (var removal in await Task.WhenAll(churn))
            {
                Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
                removal.Dispose();
            }

            var taken = answers.Count(a => a.StatusCode == HttpStatusCode.OK);
            Assert.All(answers, a => Assert.Contains(a.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.NotFound }));
            Assert.InRange(taken, 1, CallbackAddress.ChallengesPerParticipant);
            Assert.Equal(taken, (await WindowAsync(_factory, owner.Sub))!.Challenges);

            // New addresses get only what is left of the ten.
            var fresh = await AddedAsync(owner.Client, UrlFor("fresh"));
            var fresher = await AddedAsync(owner.Client, UrlFor("fresher"));
            var more = 0;
            foreach (var id in new[] { fresh, fresh, fresh, fresh, fresh, fresher, fresher, fresher, fresher, fresher })
            {
                using var answer = await ChallengeAsync(owner.Client, id);
                if (answer.StatusCode == HttpStatusCode.OK)
                    more++;
                else
                    Assert.Equal(HttpStatusCode.TooManyRequests, answer.StatusCode);
            }

            Assert.Equal(CallbackAddress.ChallengesPerParticipant, taken + more);
            Assert.Equal(CallbackAddress.ChallengesPerParticipant, (await WindowAsync(_factory, owner.Sub))!.Challenges);
            var perAddress = await ReadAsync(_factory, db => db.CallbackAddresses.AsNoTracking()
                .Where(c => c.OwnerSub == owner.Sub).SumAsync(c => c.Challenges));
            Assert.Equal(CallbackAddress.ChallengesPerParticipant, perAddress);
            foreach (var answer in answers)
                answer.Dispose();
            foreach (var client in clients)
                client.Dispose();
        }
    }

    /// <summary>
    /// T17-18 (review D1): guesses at one code sent at once, through three copies of the engine,
    /// count five tries at most, and after them the right code is refused too. On PostgreSQL, where
    /// the tries really run at once; on SQLite the database's one writer runs them in turn.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T17_18_ParallelGuesses_CannotPassTheLimitOfFive()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var copies = new[] { env.Host, env.NewHost(), env.NewHost() };
        for (var round = 0; round < Rounds; round++)
        {
            var owner = await RegisterAsync(env.Host, "owner");
            var id = await AddedAsync(owner.Client, UrlFor("hook"));
            await ChallengedAsync(owner.Client, id);
            var code = CodeSentTo(env.Receiver, id);
            var clients = copies.Select(c => ClientOf(c, owner)).ToList();

            var answers = await Task.WhenAll(Enumerable.Range(0, 16)
                .Select(i => ProveAsync(clients[i % 3], id, CallbackAddress.NewCode())));

            Assert.All(answers, a => Assert.Equal((HttpStatusCode)422, a.StatusCode));
            Assert.Equal(CallbackAddress.MostWrongCodes, (await AddressAsync(_factory, id)).WrongCodes);
            await AssertErrorAsync(await ProveAsync(owner.Client, id, code), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
            Assert.Equal(CallbackAddress.Pending, (await AddressAsync(_factory, id)).Status);
            foreach (var answer in answers)
                answer.Dispose();
            foreach (var client in clients)
                client.Dispose();
        }
    }

    [PostgresOnlyFact]
    public async Task T17_19_TwoFirstChallengesAtOnce_MakeOneWindowRow_WithBothCounted()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var copy = env.NewHost();
        for (var round = 0; round < Rounds * 2; round++)
        {
            var owner = await RegisterAsync(env.Host, "owner");
            var a = await AddedAsync(owner.Client, UrlFor("a"));
            var b = await AddedAsync(owner.Client, UrlFor("b"));
            using var elsewhere = ClientOf(copy, owner);

            var answers = await Task.WhenAll(ChallengeAsync(owner.Client, a), ChallengeAsync(elsewhere, b));

            Assert.All(answers, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            Assert.Equal(1, await ReadAsync(_factory, db => db.CallbackChallengeWindows.CountAsync(w => w.OwnerSub == owner.Sub)));
            Assert.Equal(2, (await WindowAsync(_factory, owner.Sub))!.Challenges);
            foreach (var answer in answers)
                answer.Dispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "timed out waiting");
            await Task.Delay(20);
        }
    }
}
