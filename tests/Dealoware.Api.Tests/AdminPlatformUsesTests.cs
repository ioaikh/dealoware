using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Platform;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-24 (question 7 (a), task document 2.9, 3.3): <c>GET /admin/api/platform-uses</c>. The
/// operator reads the newest 200, optionally of one participant; any other caller is refused as
/// every admin route is (the route is in T08's route table, so <c>AdminRouteDenialTests</c>
/// walks it); a read writes no audit row.
/// </summary>
public class AdminPlatformUsesTests
{
    private const string Path = "/admin/api/platform-uses";

    [Fact]
    public async Task T20_24_TheOperator_ReadsTheUses_NewestFirst_WithTheirFields_AndNoAuditRow()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        host.Clock.Move(TimeSpan.FromSeconds(1));
        using (var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/cancel"))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var (other, _) = await CreateParticipantAsync(host);

        var session = await SpeedTestSupport.AdminSessionAsync(host);
        var audit = await host.ReadAsync(db => db.AdminAuditLog.CountAsync());
        using var response = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, $"{Path}?participant={Uri.EscapeDataString(sub)}", session);
        var body = await JsonOf(response, HttpStatusCode.OK);

        Assert.Equal(audit, await host.ReadAsync(db => db.AdminAuditLog.CountAsync()));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal(
            ["id", "at", "power", "outcome", "participant", "botId", "listingId", "negotiationId", "passJti", "platformKeyId", "requestId"],
            i.EnumerateObject().Select(p => p.Name).ToArray()));
        Assert.Equal([PlatformUse.BotCancel, PlatformUse.BotCreate, PlatformUse.ParticipantCreate], items.Select(i => i.GetProperty("power").GetString()).ToArray());
        Assert.All(items, i => Assert.Equal(sub, i.GetProperty("participant").GetString()));
        Assert.All(items, i => Assert.Equal(PlatformTestHost.KeyId, i.GetProperty("platformKeyId").GetString()));
        Assert.Equal(bot.BotId, items[0].GetProperty("botId").GetGuid());
        Assert.DoesNotContain(other, body.GetRawText());
        Assert.DoesNotContain(bot.ApiKey, body.GetRawText());

        using var all = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, Path, session);
        var allItems = (await JsonOf(all, HttpStatusCode.OK)).GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(allItems, i => i.GetProperty("participant").GetString() == other);
        var times = allItems.Select(i => i.GetProperty("at").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderDescending(), times);
    }

    /// <summary>
    /// T49-07 (T49 task document 2.3, 3.1): a rating's set is listed as <c>rating-set</c> with its
    /// participant, and the bot or the listing it was about; never the score, the level or a reason.
    /// </summary>
    [Fact]
    public async Task T49_07_ARatingsSet_IsListed_WithItsBotOrItsListing_AndNeverTheRating()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        using var owner = KeyClient(host, bot.ApiKey);
        var listing = await ListingTestHarness.CreateIdAsync(owner);
        const string reason = "TEST-reason-of-the-admin-read";
        foreach (var subject in new[] { $"participants/{sub}", $"bots/{bot.BotId}", $"listings/{listing}" })
        {
            host.Clock.Move(TimeSpan.FromSeconds(1));
            using var set = await SignedAsync(host, HttpMethod.Put, $"/platform/{subject}/rating", new { score = 737, level = "trusted", reasons = new[] { reason } });
            Assert.True(set.StatusCode == HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        }

        var session = await SpeedTestSupport.AdminSessionAsync(host);
        using var response = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, $"{Path}?participant={Uri.EscapeDataString(sub)}", session);
        var body = await JsonOf(response, HttpStatusCode.OK);

        var sets = body.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("power").GetString() == PlatformUse.RatingSet).ToList();
        Assert.Equal(3, sets.Count);
        Assert.All(sets, i => Assert.Equal((sub, PlatformUse.Done), (i.GetProperty("participant").GetString(), i.GetProperty("outcome").GetString())));
        // Newest first: the listing, the bot, the participant.
        Assert.Equal([listing, null, null], sets.Select(i => IdOf(i, "listingId")).ToArray());
        Assert.Equal([null, bot.BotId, null], sets.Select(i => IdOf(i, "botId")).ToArray());
        var text = body.GetRawText();
        Assert.DoesNotContain(reason, text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"score\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("trusted", text, StringComparison.Ordinal);

        // The rows of other powers name no listing.
        Assert.All(
            body.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("power").GetString() != PlatformUse.RatingSet),
            i => Assert.Null(IdOf(i, "listingId")));
    }

    private static Guid? IdOf(JsonElement item, string member)
        => item.GetProperty(member) is { ValueKind: JsonValueKind.String } value ? value.GetGuid() : null;

    [Fact]
    public async Task T20_24_AtMost200_AreListed()
    {
        await using var host = new PlatformTestHost();
        await host.ReadAsync(db =>
        {
            var now = DateTimeOffset.UtcNow.AddDays(1);
            for (var i = 0; i < AdminPlatformUseEndpoints.MostListed + 5; i++)
                db.PlatformUses.Add(PlatformUse.Record(PlatformUse.SessionEnd, PlatformUse.Done, "k1", Dealoware.Api.Platform.PlatformSignature.NewNonce(), now.AddSeconds(i)));
            return db.SaveChangesAsync();
        });

        var session = await SpeedTestSupport.AdminSessionAsync(host);
        using var response = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, Path, session);

        var items = (await JsonOf(response, HttpStatusCode.OK)).GetProperty("items");
        Assert.Equal(AdminPlatformUseEndpoints.MostListed, items.GetArrayLength());
    }

    [Fact]
    public async Task T20_24_OnlyTheCoreOwner_MayRead()
    {
        await using var host = new PlatformTestHost();
        await CreateParticipantAsync(host);
        var other = AdminSession.Create("someone-else@test.example", ipHmac: "testhmac-not-an-ip");
        other.MarkTotpVerified();
        await host.ReadAsync(db =>
        {
            db.AdminSessions.Add(other);
            return db.SaveChangesAsync();
        });

        using var refused = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, Path, other.Id);
        using var signedOut = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, Path, Guid.NewGuid());

        // Both with the admin routes' one generic 401 (H-7): a signed-in operator who is not the
        // core owner learns no more than a caller with no session.
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        Assert.Equal(await signedOut.Content.ReadAsStringAsync(), await refused.Content.ReadAsStringAsync());
        foreach (var response in new[] { refused, signedOut })
        {
            Assert.DoesNotContain("items", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }
}
