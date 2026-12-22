using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Speed;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-15 and T18-16 (NEG-9, task document §2.5): the daily start limit, counted in the start's
/// transaction. In CI's PostgreSQL list by name.
/// </summary>
public sealed class StartLimitTests
{
    private const int Day = 24 * 60 * 60;

    private static async Task<List<Guid>> ListingsAsync(SpeedParty owner, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
            ids.Add(await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Start limit item " + i)));
        return ids;
    }

    private static Task<List<Guid>> StartsOfAsync(SpeedWebApplicationFactory host, SpeedParty caller)
        => host.ReadAsync(db => db.Negotiations.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.PartyAParticipantId == caller.Sub).OrderBy(n => n.CreatedAt).Select(n => n.Id).ToListAsync());

    private static Task SetStartedAtAsync(SpeedWebApplicationFactory host, Guid negotiation, DateTimeOffset at)
        => host.ReadAsync(db => db.Negotiations.IgnoreQueryFilters().Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, at)));

    private static async Task<int> AssertStartLimitedAsync(HttpResponseMessage response)
    {
        var seconds = await AssertRateLimitedAsync(response, most: Day, error: SpeedLimited.StartLimitError);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(SpeedLimited.StartLimitMessage, body.GetProperty("message").GetString());
        return seconds;
    }

    [Fact]
    public async Task T18_15_AtTheLimit_429StartLimit_RetryAfterToTheOldestStartsDay_RefusedNotCounted_RemovedCounted_404First()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(starts: 3));
        var owner = await RegisterAsync(host, peer: "198.51.100.81");
        var caller = await RegisterAsync(host, peer: "198.51.100.82");
        var listings = await ListingsAsync(owner, 5);

        for (var i = 0; i < 3; i++)
            await NegotiationStartHelper.StartIdAsync(caller.Client, listings[i]);
        var starts = await StartsOfAsync(host, caller);
        Assert.Equal(3, starts.Count);
        var now = DateTimeOffset.UtcNow;
        await SetStartedAtAsync(host, starts[0], now.AddHours(-10));
        await SetStartedAtAsync(host, starts[1], now.AddHours(-5));
        await SetStartedAtAsync(host, starts[2], now.AddHours(-1));

        // At the limit: 429 start_limit, Retry-After to the oldest start's 24 hours (14 hours).
        using (var refused = await NegotiationStartHelper.StartAsync(caller.Client, listings[3]))
        {
            var seconds = await AssertStartLimitedAsync(refused);
            Assert.InRange(seconds, 14 * 3600 - 60, 14 * 3600 + 1);
        }

        // A refused start is not counted (nothing stored).
        Assert.Equal(3, (await StartsOfAsync(host, caller)).Count);

        // A paused listing would answer 409: at the limit the start limit answers first.
        await ListingTestHarness.SetStatusAsync(host, listings[4], ListingStatus.Paused);
        using (var paused = await NegotiationStartHelper.StartAsync(caller.Client, listings[4]))
            await AssertStartLimitedAsync(paused);

        // A listing that does not exist: still 404.
        using (var missing = await NegotiationStartHelper.StartAsync(caller.Client, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // A removed negotiation still counts.
        await host.ReadAsync(db => db.Negotiations.IgnoreQueryFilters().Where(n => n.Id == starts[2])
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        using (var stillRefused = await NegotiationStartHelper.StartAsync(caller.Client, listings[3]))
            await AssertStartLimitedAsync(stillRefused);

        // The oldest start 24 hours and one second ago: the next start passes, and only one.
        await SetStartedAtAsync(host, starts[0], DateTimeOffset.UtcNow.AddHours(-24).AddSeconds(-1));
        await NegotiationStartHelper.StartIdAsync(caller.Client, listings[3]);
        using (var again = await NegotiationStartHelper.StartAsync(caller.Client, listings[0]))
            await AssertStartLimitedAsync(again);
        Assert.Equal(4, (await StartsOfAsync(host, caller)).Count);
    }

    [Fact]
    public async Task T18_15_TheLimitLoweredFrom5To3_With5StartsCounted_RetryAfterRunsToTheThirdOldestStartsDay()
    {
        await using var host = new SpeedSettingsWebApplicationFactory(Limits(starts: 5));
        await ClearSpeedSettingsAsync(host);
        try
        {
            var owner = await RegisterAsync(host, peer: "198.51.100.83");
            var caller = await RegisterAsync(host, peer: "198.51.100.84");
            var listings = await ListingsAsync(owner, 6);
            for (var i = 0; i < 5; i++)
                await NegotiationStartHelper.StartIdAsync(caller.Client, listings[i]);
            var starts = await StartsOfAsync(host, caller);
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 5; i++)
                await SetStartedAtAsync(host, starts[i], now.AddHours(-10 + 2 * i)); // -10, -8, -6, -4, -2 hours

            using (var atFive = await NegotiationStartHelper.StartAsync(caller.Client, listings[5]))
                Assert.InRange(await AssertStartLimitedAsync(atFive), 14 * 3600 - 60, 14 * 3600 + 1);

            // The operator lowers the limit to 3; the copy reads it within a minute.
            await SetSpeedSettingAsync(host, SpeedLimit.StartsPerDayKey, "3");
            host.Clock.Move(TimeSpan.FromSeconds(61));
            using var atThree = await NegotiationStartHelper.StartAsync(caller.Client, listings[5]);
            Assert.InRange(await AssertStartLimitedAsync(atThree), 18 * 3600 - 60, 18 * 3600 + 1);
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }

    [Fact]
    public async Task T18_16_AReplayOfAStartAtTheDailyLimit_GetsItsStored201_AndCountsAsACall()
    {
        await using var host = new SpeedWebApplicationFactory(Limits(starts: 1));
        var owner = await RegisterAsync(host, peer: "198.51.100.85");
        var caller = await RegisterAsync(host, peer: "198.51.100.86");
        var listings = await ListingsAsync(owner, 2);
        var retryKey = "start-" + TestIds.Letters(16);

        async Task<HttpResponseMessage> SendAsync(Guid listing, string? key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { artifactId = listing, callerIntent = "buy" })
            };
            if (key is not null)
                request.Headers.Add(DealIdempotency.HeaderName, key);
            return await caller.Client.SendAsync(request);
        }

        using var first = await SendAsync(listings[0], retryKey);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var replay = await SendAsync(listings[0], retryKey);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(
            JsonDocument.Parse(firstText).RootElement.GetProperty("id").GetGuid(),
            JsonDocument.Parse(await replay.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid());

        using (var other = await SendAsync(listings[1], "start-" + TestIds.Letters(16)))
            await AssertStartLimitedAsync(other);
        Assert.Single(await StartsOfAsync(host, caller));

        // The three were counted as changing calls of the caller, the replay included.
        var changes = await CountersAsync(host, SpeedWindow.ChangesKind);
        var callers = changes.Where(c => c.Subject == caller.Id.ToString("D")).ToList();
        Assert.Equal(3, callers.Sum(c => c.Count));
    }
}
