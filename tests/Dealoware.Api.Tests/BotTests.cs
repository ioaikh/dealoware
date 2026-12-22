using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Platform;
using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-07, T20-10 (E6.3, task document 2.5, 3.2 to 3.4): bots and their keys. Create, replace and
/// cancel through the Platform; the key shown once, only its hash stored; the cap of 50; a bot's
/// key never renewed through <c>/auth/rotate-key</c>.
/// </summary>
public class BotTests
{
    [Theory]
    [InlineData("full")]
    [InlineData("assistant")]
    public async Task T20_07_Create_ShowsTheKeyOnce_AndStoresOnlyItsHash(string scope)
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var platformRef = NewRef("bot");

        using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots",
            new { platformRef, name = "  Price watcher  ", scope });
        var body = await JsonOf(response, HttpStatusCode.Created);

        Assert.Equal(["botId", "participant", "name", "scope", "apiKey", "apiKeyPrefix", "createdAt"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(sub, body.GetProperty("participant").GetString());
        Assert.Equal("Price watcher", body.GetProperty("name").GetString());
        Assert.Equal(scope, body.GetProperty("scope").GetString());
        var key = body.GetProperty("apiKey").GetString()!;
        var botId = body.GetProperty("botId").GetGuid();

        var stored = await host.ReadAsync(db => db.ApiKeyCredentials.AsNoTracking().SingleAsync(k => k.BotId == botId));
        Assert.Equal(id, stored.ParticipantId);
        Assert.Equal(scope, stored.Scope);
        Assert.Equal(ApiKeyCredential.HashKey(key), stored.KeyHash);
        Assert.DoesNotContain(key, stored.KeyHash);
        var bot = await host.ReadAsync(db => db.Bots.AsNoTracking().SingleAsync(b => b.Id == botId));
        Assert.Equal(platformRef, bot.PlatformRef);
        Assert.Equal(id, bot.ParticipantId);

        using var client = KeyClient(host, key);
        using var profile = await client.GetAsync(scope == "full" ? "/profile" : "/assistant/capabilities");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    [Fact]
    public async Task T20_07_Replace_KeepsIdNameAndScope_AndStopsTheOldKeyAtOnce()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub, scope: "full", name: "Keeper");
        using var oldClient = KeyClient(host, bot.ApiKey);
        using (var warm = await oldClient.GetAsync("/profile"))
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode); // now in the caller check's cache

        using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");
        var body = await JsonOf(response, HttpStatusCode.OK);

        Assert.Equal(["botId", "apiKey", "apiKeyPrefix", "replacedKeyPrefix"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(bot.BotId, body.GetProperty("botId").GetGuid());
        Assert.Equal(bot.Prefix, body.GetProperty("replacedKeyPrefix").GetString());
        var stored = await host.ReadAsync(db => db.Bots.AsNoTracking().SingleAsync(b => b.Id == bot.BotId));
        Assert.Equal("Keeper", stored.Name);
        Assert.Equal("full", stored.Scope);
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId && k.RevokedAt == null)));

        using var stale = await oldClient.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        using var fresh = KeyClient(host, body.GetProperty("apiKey").GetString()!);
        using var works = await fresh.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.OK, works.StatusCode);
    }

    [Fact]
    public async Task T20_07_Cancel_StopsTheKey_LeavesTheOtherBotWorking_AndARepeatAnswersTheSame()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var cancelled = await CreateBotAsync(host, sub);
        var other = await CreateBotAsync(host, sub);
        using var cancelledClient = KeyClient(host, cancelled.ApiKey);
        using (var warm = await cancelledClient.GetAsync("/profile"))
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        using var first = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{cancelled.BotId}/cancel");
        var firstBody = await JsonOf(first, HttpStatusCode.OK);
        host.Clock.Move(TimeSpan.FromSeconds(3));
        using var again = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{cancelled.BotId}/cancel");
        var againBody = await JsonOf(again, HttpStatusCode.OK);

        Assert.Equal(["botId", "cancelledAt"], firstBody.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(firstBody.GetProperty("cancelledAt").GetDateTimeOffset(), againBody.GetProperty("cancelledAt").GetDateTimeOffset());
        Assert.Equal(firstBody.GetProperty("botId").GetGuid(), againBody.GetProperty("botId").GetGuid());

        using var stopped = await cancelledClient.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, stopped.StatusCode);
        using var otherClient = KeyClient(host, other.ApiKey);
        using var works = await otherClient.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.OK, works.StatusCode);

        var uses = await host.ReadAsync(db => db.PlatformUses.AsNoTracking().Where(u => u.BotId == cancelled.BotId && u.Power == "bot-cancel").Select(u => u.Outcome).ToListAsync());
        Assert.Equal(["done", "repeat"], uses.Order().ToArray());
    }

    [Fact]
    public async Task T20_07_ReplaceOfACancelledBot_Is409()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        using (var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/cancel"))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{PlatformEndpoints.BotCancelled}\"}}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId && k.RevokedAt == null)));
    }

    [Fact]
    public async Task T20_07_ABotOfADeletedParticipant_IsNotReplaced_404_ButIsCancelled_200()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        await PlatformParticipantTests.SoftDeleteAsync(host, sub);
        var version = await host.ReadAsync(db => db.Bots.Where(b => b.Id == bot.BotId).Select(b => b.Version).SingleAsync());

        using var replace = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");
        Assert.Equal(HttpStatusCode.NotFound, replace.StatusCode);
        Assert.Equal(version, await host.ReadAsync(db => db.Bots.Where(b => b.Id == bot.BotId).Select(b => b.Version).SingleAsync()));
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId)));

        using var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/cancel");
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(0, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId && k.RevokedAt == null)));
    }

    [Theory]
    [InlineData("key")]
    [InlineData("cancel")]
    public async Task T20_07_AnUnknownBot_Is404(string action)
    {
        await using var host = new PlatformTestHost();

        using var unknown = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{Guid.NewGuid()}/{action}");
        using var notAnId = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/not-an-id/{action}");

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notAnId.StatusCode);
    }

    [Fact]
    public async Task T20_07_The51stBot_Is409_UntilOneIsCancelled()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        await AddBotsAsync(host, id, Bot.MostPerParticipant);

        using var refused = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "One too many", scope = "full" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal($"{{\"error\":\"{PlatformEndpoints.MostBots}\"}}", await refused.Content.ReadAsStringAsync());

        var first = await host.ReadAsync(db => db.Bots.Where(b => b.ParticipantId == id).Select(b => b.Id).FirstAsync());
        using (var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{first}/cancel"))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        await CreateBotAsync(host, sub);
    }

    [Fact]
    public async Task T20_07_AReusedPlatformRef_Is409_WithTheBotsId()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var platformRef = NewRef("bot");
        var bot = await CreateBotAsync(host, sub, platformRef: platformRef);

        using var again = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef, name = "Again", scope = "assistant" });

        var body = await JsonOf(again, HttpStatusCode.Conflict);
        Assert.Equal(PlatformEndpoints.BotPlatformRefUsed, body.GetProperty("error").GetString());
        Assert.Equal(bot.BotId, body.GetProperty("botId").GetGuid());
        Assert.Equal(1, await host.ReadAsync(db => db.Bots.CountAsync(b => b.PlatformRef == platformRef)));
    }

    [Fact]
    public async Task T20_07_ANotActiveParticipant_GetsNoBot_409()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        await PlatformParticipantTests.DeactivateAsync(host, sub);

        using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "B", scope = "full" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{PlatformEndpoints.ParticipantNotActive}\"}}", await response.Content.ReadAsStringAsync());
    }

    public static TheoryData<string> BadBotBodies => new()
    {
        """{"platformRef":"bot-1","name":"   ","scope":"full"}""",
        $$"""{"platformRef":"bot-1","name":"{{new string('n', 101)}}","scope":"full"}""",
        """{"platformRef":"bot-1","name":"a\u0007b","scope":"full"}""",
        """{"platformRef":"bot-1","name":"B","scope":"admin"}""",
        """{"platformRef":"bot 1","name":"B","scope":"full"}""",
        """{"name":"B","scope":"full"}""",
    };

    [Theory]
    [MemberData(nameof(BadBotBodies))]
    public async Task T20_07_ABadBotBody_Is400(string body)
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);

        using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", System.Text.Encoding.UTF8.GetBytes(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- T20-10: rotate-key refuses a bot's key and its token ----

    [Theory]
    [InlineData("full", false)]
    [InlineData("full", true)]
    [InlineData("assistant", false)]
    [InlineData("assistant", true)]
    public async Task T20_10_RotateKey_WithABotKeyOrItsToken_Is403_AndMakesNoKey(string scope, bool token)
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub, scope);
        using var client = token
            ? SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, bot.ApiKey))
            : KeyClient(host, bot.ApiKey);
        var keys = await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id));

        using var response = await client.PostAsync("/auth/rotate-key", null);

        // A full bot reaches the route and is refused there; an assistant bot is refused by the
        // scope gate before it.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var refusal = scope == "full" ? AuthEndpoints.BotKeyThroughPlatform : Dealoware.Api.Auth.CallerScopeGate.AssistantOnlyAtDoorway;
        Assert.Equal($"{{\"error\":\"{refusal}\"}}", await response.Content.ReadAsStringAsync());
        Assert.Equal(keys, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id)));
        Assert.Equal(0, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.ParticipantId == id && k.BotId == null)));

        // The refusal revoked nothing: the bot's key, and the token, still work.
        Assert.Equal(1, await host.ReadAsync(db => db.ApiKeyCredentials.CountAsync(k => k.BotId == bot.BotId && k.RevokedAt == null)));
        using var still = await client.GetAsync(scope == "full" ? "/profile" : "/assistant/capabilities");
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
    }

    [Fact]
    public async Task T20_10_RotateKey_WithAParticipantKey_WorksAsToday()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var party = await SpeedTestSupport.RegisterAsync(host);

        using var response = await party.Client.PostAsync("/auth/rotate-key", null);

        var body = await JsonOf(response, HttpStatusCode.OK);
        Assert.StartsWith("dlw_", body.GetProperty("apiKey").GetString());
    }

    /// <summary>Bots added straight to the store, each with its key (the cap's test needs 50).</summary>
    internal static Task AddBotsAsync(SpeedWebApplicationFactory host, Guid participantId, int count)
        => host.ReadAsync(db =>
        {
            for (var i = 0; i < count; i++)
            {
                var bot = Bot.Create(participantId, NewRef("bot"), $"Bot {i}", Bot.ScopeFull, DateTimeOffset.UtcNow);
                db.Bots.Add(bot);
                db.ApiKeyCredentials.Add(ApiKeyCredential.CreateForBot(bot).Credential);
            }

            return db.SaveChangesAsync();
        });
}
