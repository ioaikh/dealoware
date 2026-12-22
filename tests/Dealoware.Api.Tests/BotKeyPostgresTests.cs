using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-08, T20-09 (task document 2.5, 4.4), PostgreSQL: the bot's row held by replace and cancel,
/// so parallel replaces leave exactly one live key and a replace racing a cancel leaves none; the
/// database's own refusal of a second live key; a bot create against the operator's delete of the
/// participant, in both orders; and a second copy of the engine refusing a replaced or cancelled
/// key, and its token, within 50 seconds.
/// </summary>
public class BotKeyPostgresTests
{
    private const string Reason = "Needs PostgreSQL's row locks.";

    [PostgresOnlyFact(Reason)]
    public async Task T20_08_TenReplacesAtOnce_LeaveExactlyOneLiveKey()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);

        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");
            return (response.StatusCode, Text: await response.Content.ReadAsStringAsync());
        }));

        Assert.All(answers, a => Assert.True(a.StatusCode == HttpStatusCode.OK, $"{(int)a.StatusCode} {a.Text}"));
        Assert.Equal(1, await LiveKeysAsync(host, bot.BotId));
        Assert.Equal(11, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId)));
        var keys = answers.Select(a => JsonDocument.Parse(a.Text).RootElement.GetProperty("apiKey").GetString()!).ToList();
        var working = 0;
        foreach (var key in keys)
        {
            using var client = KeyClient(host, key);
            using var profile = await client.GetAsync("/profile");
            if (profile.StatusCode == HttpStatusCode.OK)
                working++;
        }

        Assert.Equal(1, working);
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08_AReplaceRacingACancel_LeavesNoLiveKey()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);

        for (var round = 0; round < 5; round++)
        {
            var bot = await CreateBotAsync(host, sub);
            var replace = SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");
            var cancel = SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/cancel");
            using var replaced = await replace;
            using var cancelled = await cancel;

            Assert.Contains(replaced.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            Assert.Equal(0, await LiveKeysAsync(host, bot.BotId));
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08_TheDatabase_RefusesASecondLiveKeyForOneBot_WrittenDirectly()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var made = await CreateBotAsync(host, sub);
        var bot = await host.ReadAsync(db => db.Bots.AsNoTracking().SingleAsync(b => b.Id == made.BotId));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => host.ReadAsync(db =>
        {
            db.ApiKeyCredentials.Add(ApiKeyCredential.CreateForBot(bot).Credential);
            return db.SaveChangesAsync();
        }));

        Assert.True(DatabaseErrors.IsUniqueViolationOfIndex(error, "IX_ApiKeyCredentials_BotId", "ApiKeyCredentials.BotId"));
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08_ABotCreate_WaitingOnTheOperatorsDelete_Is404_AndMakesNoBot()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);

        // The operator's delete holds the participant's row (its transaction not yet committed).
        // A stand-in for the admin console's delete: that delete is the participant's soft delete
        // (DeletedAt set and Version raised) through the entity, so this raw update makes the same
        // row change, held open in a transaction so the bot create is seen to wait on it.
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        DateTimeOffset? now = DateTimeOffset.UtcNow;
        await db.Participants.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.DeletedAt, now)
            .SetProperty(p => p.Version, p => p.Version + 1u));

        var create = SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "Late", scope = "full" });
        await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(host);
        await tx.CommitAsync();
        using var response = await create;

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await host.ReadAsync(d => d.Bots.CountAsync(b => b.ParticipantId == id)));
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08_TheOperatorsDelete_AfterABotCreate_LeavesTheBotsKeyRefusedByAFullCheck()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        using var client = KeyClient(host, bot.ApiKey);
        using (var warm = await client.GetAsync("/profile"))
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        await AdminDeleteParticipantAsync(host, id);

        // A full check (a route that always checks afresh) refuses it at once; so does every read.
        using var add = await client.PostAsync("/callbacks", new StringContent("""{"url":"https://receiver.test.example/x"}""", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, add.StatusCode);
        using var read = await client.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_08_BotCreatesAndTheOperatorsDeleteAtOnce_NeverDeadlock_AndNoBotFollowsTheDelete()
    {
        await using var host = new PlatformTestHost();
        for (var round = 0; round < 5; round++)
        {
            var (sub, id) = await CreateParticipantAsync(host);
            var creates = Enumerable.Range(0, 3).Select(_ => SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots",
                new { platformRef = NewRef("bot"), name = "Racer", scope = "full" })).ToList();
            var delete = AdminDeleteParticipantAsync(host, id);
            var answers = await Task.WhenAll(creates);
            await delete;

            var madeKeys = new List<string>();
            foreach (var answer in answers)
            {
                Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.NotFound });
                if (answer.StatusCode == HttpStatusCode.Created)
                    madeKeys.Add(JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement.GetProperty("apiKey").GetString()!);
                answer.Dispose();
            }

            Assert.NotNull(await host.ReadAsync(db => db.Participants.Where(p => p.Id == id).Select(p => p.DeletedAt).SingleAsync()));
            // Each create ran wholly before the delete (201) or after it (404): no bot is made
            // once the participant is deleted, and every key it has is refused.
            var bots = await host.ReadAsync(db => db.Bots.AsNoTracking().Where(b => b.ParticipantId == id).Select(b => b.Id).ToListAsync());
            Assert.Equal(bots.Count, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
            var keys = await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id));
            Assert.Equal(bots.Count, keys);
            foreach (var key in madeKeys)
            {
                using var client = KeyClient(host, key);
                using var add = await client.PostAsync("/callbacks", new StringContent("""{"url":"https://receiver.test.example/x"}""", System.Text.Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.Unauthorized, add.StatusCode);
            }
        }
    }

    [PostgresOnlyFact(Reason)]
    public async Task T20_09_AReplaceOrCancelOnHostA_IsRefusedByHostB_Within50Seconds_TheKeysTokenToo()
    {
        await using var hostA = new PlatformTestHost();
        await using var hostB = new PlatformTestHost(hostA);
        var (sub, _) = await CreateParticipantAsync(hostA);
        var replaced = await CreateBotAsync(hostA, sub);
        var cancelled = await CreateBotAsync(hostA, sub);
        var replacedToken = await SpeedTestSupport.TokenAsync(hostB, replaced.ApiKey);
        var cancelledToken = await SpeedTestSupport.TokenAsync(hostB, cancelled.ApiKey);

        var clients = new[]
        {
            KeyClient(hostB, replaced.ApiKey), KeyClient(hostB, cancelled.ApiKey),
            SpeedTestSupport.Bearer(hostB, replacedToken), SpeedTestSupport.Bearer(hostB, cancelledToken),
        };
        foreach (var client in clients)
        {
            using var warm = await client.GetAsync("/profile");
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        using (var r = await SignedAsync(hostA, HttpMethod.Post, $"/platform/bots/{replaced.BotId}/key"))
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var c = await SignedAsync(hostA, HttpMethod.Post, $"/platform/bots/{cancelled.BotId}/cancel"))
            Assert.Equal(HttpStatusCode.OK, c.StatusCode);

        // Host B's cache entry for each lasts 50 seconds from the start of its check.
        hostB.Clock.Move(TimeSpan.FromSeconds(50));
        foreach (var client in clients)
        {
            using var refused = await client.GetAsync("/profile");
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            client.Dispose();
        }
    }

    private static Task<int> LiveKeysAsync(SpeedWebApplicationFactory host, Guid botId)
        => host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == botId && k.RevokedAt == null));

    /// <summary>The operator's delete of a participant through the admin console's intent and delete.</summary>
    internal static async Task AdminDeleteParticipantAsync(SpeedWebApplicationFactory host, Guid participantId)
    {
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        string token;
        using (var intent = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Post, $"/admin/api/participants/{participantId}/delete-intent", session))
        {
            var text = await intent.Content.ReadAsStringAsync();
            Assert.True(intent.StatusCode == HttpStatusCode.OK, $"delete intent: {(int)intent.StatusCode} {text}");
            token = JsonDocument.Parse(text).RootElement.GetProperty("confirmToken").GetString()!;
        }

        using var delete = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Delete, $"/admin/api/participants/{participantId}", session,
            headers: new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });
        var deleteText = await delete.Content.ReadAsStringAsync();
        Assert.True(delete.IsSuccessStatusCode, $"delete: {(int)delete.StatusCode} {deleteText}");
    }
}
