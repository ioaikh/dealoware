using System.Net;
using System.Text.Json;
using Dealoware.Api.Platform;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Platform;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-08a (task document 2.3, 2.5, 2.7, review R1 and R3), PostgreSQL: creates that race. Two
/// participant creates with one <c>platformRef</c> make one participant and both answers name it;
/// two bot creates with one <c>platformRef</c> make one bot and the other is 409 with its ID; at
/// 49 bots, five creates at once make exactly one more; two power calls with one nonce at once run
/// once. The overlap is also forced: a transaction holds the competing row (a use of the same key
/// ID and nonce, a participant with the same <c>platformRef</c>, a bot with the same
/// <c>platformRef</c> under another participant) until the call waits on it, then commits (the
/// call is answered as the loser) or rolls back (the call goes on).
/// </summary>
public class PlatformCreatePostgresTests
{
    private const string Reason = "Needs PostgreSQL's row locks and unique-index waits.";

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_TwoParticipantCreates_WithOnePlatformRef_MakeOneParticipant_BothAnswersNameIt()
    {
        await using var host = new PlatformTestHost();
        for (var round = 0; round < 5; round++)
        {
            var body = new { platformRef = NewRef(), contactEmail = NewEmail(), displayName = "Twin" };
            var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants", body);
                return (response.StatusCode, Text: await response.Content.ReadAsStringAsync());
            }));

            Assert.Equal(
                new[] { HttpStatusCode.OK, HttpStatusCode.Created },
                answers.Select(a => a.StatusCode).Order().ToArray());
            var subs = answers.Select(a => JsonDocument.Parse(a.Text).RootElement.GetProperty("participant").GetString()).Distinct().ToList();
            Assert.Single(subs);
            Assert.Equal(1, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == body.platformRef)));
            // T64-10 (E6.4): neither create makes a row of the September counter.
            Assert.Equal(0, await host.ReadAsync(db => db.ParticipantBudgets.CountAsync(b => b.ParticipantSub == subs[0])));
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_TwoBotCreates_WithOnePlatformRef_MakeOneBot_TheOtherIs409WithItsId()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        for (var round = 0; round < 5; round++)
        {
            var body = new { platformRef = NewRef("bot"), name = "Twin bot", scope = "full" };
            var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", body);
                return (response.StatusCode, Text: await response.Content.ReadAsStringAsync());
            }));

            Assert.Equal(
                new[] { HttpStatusCode.Created, HttpStatusCode.Conflict },
                answers.Select(a => a.StatusCode).Order().ToArray());
            var made = JsonDocument.Parse(answers.Single(a => a.StatusCode == HttpStatusCode.Created).Text).RootElement.GetProperty("botId").GetGuid();
            var refused = JsonDocument.Parse(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict).Text).RootElement;
            Assert.Equal(PlatformEndpoints.BotPlatformRefUsed, refused.GetProperty("error").GetString());
            Assert.Equal(made, refused.GetProperty("botId").GetGuid());
            Assert.Equal(1, await host.ReadAsync(db => db.Bots.CountAsync(b => b.PlatformRef == body.platformRef)));
            Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == made)));
        }

        Assert.Equal(5, await host.ReadAsync(db => db.Bots.CountAsync(b => b.ParticipantId == id)));
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_At49Bots_FiveCreatesAtOnce_MakeExactlyOneMore_TheOthersAre409()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        await BotTests.AddBotsAsync(host, id, Bot.MostPerParticipant - 1);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(async i =>
        {
            using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots",
                new { platformRef = NewRef("bot"), name = $"Racer {i}", scope = "full" });
            return (response.StatusCode, Text: await response.Content.ReadAsStringAsync());
        }));

        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        Assert.All(
            answers.Where(a => a.StatusCode != HttpStatusCode.Created),
            a => Assert.Equal((HttpStatusCode.Conflict, $"{{\"error\":\"{PlatformEndpoints.MostBots}\"}}"), (a.StatusCode, a.Text)));
        Assert.Equal(Bot.MostPerParticipant, await host.ReadAsync(db => db.Bots.CountAsync(b => b.ParticipantId == id)));
        var made = JsonDocument.Parse(answers.Single(a => a.StatusCode == HttpStatusCode.Created).Text).RootElement.GetProperty("botId").GetGuid();
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == made && k.RevokedAt == null)));
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_TwoPowerCallsWithOneNonce_AtOnce_RunOnce()
    {
        await using var host = new PlatformTestHost();

        // A participant create: one 201, the twin 401, one participant and one row.
        var create = Sign(host, HttpMethod.Post, "/platform/participants",
            new { platformRef = NewRef(), contactEmail = NewEmail(), displayName = "Once" });
        var creates = await SendTwiceAsync(host, create);
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Unauthorized }, creates);
        var nonce = NonceOf(create);
        Assert.Equal(1, await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.Nonce == nonce)));

        // A key replace (no body): one 200, the twin 401, exactly one new key.
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var replace = Sign(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");
        var replaces = await SendTwiceAsync(host, replace);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized }, replaces);
        Assert.Equal(2, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId)));
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId && k.RevokedAt == null)));
        var replaceNonce = NonceOf(replace);
        Assert.Equal(1, await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.Nonce == replaceNonce)));
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_ACall_WaitingOnAHeldUseOfItsNonce_Is401WhenItCommits_GoesOnWhenItRollsBack()
    {
        await using var host = new PlatformTestHost();
        foreach (var commit in new[] { true, false })
        {
            var platformRef = NewRef();
            var call = Sign(host, HttpMethod.Post, "/platform/participants",
                new { platformRef, contactEmail = NewEmail(), displayName = "Held" });
            var nonce = NonceOf(call);
            await using var held = await HoldAsync(host, db => db.PlatformUses.Add(PlatformUse.Record(
                PlatformUse.ParticipantCreate, PlatformUse.Done, host.Keys[0].KeyId, nonce, host.Clock.GetUtcNow())));

            using var response = await SendHeldAsync(host, call, held, commit);

            if (commit)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal(PlatformSignature.Challenge, response.Headers.WwwAuthenticate.ToString());
                Assert.Equal(0, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == platformRef)));
            }
            else
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                Assert.Equal(1, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == platformRef)));
            }

            Assert.Equal(1, await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.Nonce == nonce)));
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_AParticipantCreate_WaitingOnAHeldParticipantWithItsPlatformRef_Is200NamingItWhenItCommits_201WhenItRollsBack()
    {
        await using var host = new PlatformTestHost();
        foreach (var commit in new[] { true, false })
        {
            var platformRef = NewRef();
            var other = Participant.CreateForPlatform(platformRef, NewEmail(), "Held", host.Clock.GetUtcNow());
            await using var held = await HoldAsync(host, db => db.Participants.Add(other));

            var call = Sign(host, HttpMethod.Post, "/platform/participants",
                new { platformRef, contactEmail = NewEmail(), displayName = "Late" });
            using var response = await SendHeldAsync(host, call, held, commit);

            var body = await JsonOf(response, commit ? HttpStatusCode.OK : HttpStatusCode.Created);
            if (commit)
            {
                Assert.Equal(other.Sub, body.GetProperty("participant").GetString());
                Assert.True(body.GetProperty("repeat").GetBoolean());
            }
            else
            {
                Assert.NotEqual(other.Sub, body.GetProperty("participant").GetString());
            }

            Assert.Equal(1, await host.ReadAsync(db => db.Participants.CountAsync(p => p.PlatformRef == platformRef)));
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08a_ABotCreate_WaitingOnAHeldBotWithItsPlatformRef_UnderAnotherParticipant_Is409WithItsIdWhenItCommits_201WhenItRollsBack()
    {
        await using var host = new PlatformTestHost();
        var (_, firstId) = await CreateParticipantAsync(host);
        var (secondSub, secondId) = await CreateParticipantAsync(host);
        foreach (var commit in new[] { true, false })
        {
            var platformRef = NewRef("bot");
            var other = Bot.Create(firstId, platformRef, "Held bot", "full", host.Clock.GetUtcNow());
            await using var held = await HoldAsync(host, db => db.Bots.Add(other));

            var call = Sign(host, HttpMethod.Post, $"/platform/participants/{secondSub}/bots",
                new { platformRef, name = "Late bot", scope = "full" });
            using var response = await SendHeldAsync(host, call, held, commit);

            var body = await JsonOf(response, commit ? HttpStatusCode.Conflict : HttpStatusCode.Created);
            var botId = body.GetProperty("botId").GetGuid();
            if (commit)
            {
                Assert.Equal(PlatformEndpoints.BotPlatformRefUsed, body.GetProperty("error").GetString());
                Assert.Equal(other.Id, botId);
                Assert.Equal(firstId, await host.ReadAsync(db => db.Bots.Where(b => b.PlatformRef == platformRef).Select(b => b.ParticipantId).SingleAsync()));
            }
            else
            {
                Assert.NotEqual(other.Id, botId);
                Assert.Equal(secondId, await host.ReadAsync(db => db.Bots.Where(b => b.PlatformRef == platformRef).Select(b => b.ParticipantId).SingleAsync()));
                Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == botId && k.RevokedAt == null)));
            }
        }
    }

    /// <summary>A transaction that has written a competing row and holds it, not yet committed.</summary>
    private sealed class Held(AsyncServiceScope scope, IDbContextTransaction transaction) : IAsyncDisposable
    {
        public IDbContextTransaction Transaction { get; } = transaction;

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await scope.DisposeAsync();
        }
    }

    private static async Task<Held> HoldAsync(PlatformTestHost host, Action<DealowareDbContext> write)
    {
        var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var transaction = await db.Database.BeginTransactionAsync();
        write(db);
        await db.SaveChangesAsync();
        return new Held(scope, transaction);
    }

    /// <summary>The call sent; once it waits on the held row, the hold committed or rolled back; its answer.</summary>
    private static async Task<HttpResponseMessage> SendHeldAsync(PlatformTestHost host, SignedCall call, Held held, bool commit)
    {
        var send = SendAsync(host, call);
        await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host);
        if (commit)
            await held.Transaction.CommitAsync();
        else
            await held.Transaction.RollbackAsync();
        return await send;
    }

    private static async Task<HttpStatusCode[]> SendTwiceAsync(PlatformTestHost host, SignedCall call)
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            using var response = await SendAsync(host, call);
            return response.StatusCode;
        }));
        return answers.Order().ToArray();
    }

    private static string NonceOf(SignedCall call)
        => call.Header.Split(',').Select(p => p.Trim()).Single(p => p.StartsWith("n=", StringComparison.Ordinal))[2..];
}
