using System.Net;
using System.Net.Http.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>T18: a key's speed limit, the daily start limit, and a caller check that is not repeated.</summary>
[Collection("WebAppTests")]
public class SpeedLimitTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public SpeedLimitTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task TheThirdCall_InAWindowOfTwo_IsToldWhenToRetry()
    {
        var client = await ClientAsync("paced");
        await SetAsync(SpeedLimit.KeyPerMinuteKey, "2");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/artifacts")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/artifacts")).StatusCode);
            var refused = await client.GetAsync("/artifacts");
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            var retry = refused.Headers.RetryAfter?.Delta
                ?? (refused.Headers.TryGetValues("Retry-After", out var values) && int.TryParse(values.First(), out var parsed)
                    ? TimeSpan.FromSeconds(parsed)
                    : TimeSpan.Zero);
            Assert.True(retry.TotalSeconds >= 1);
        }
        finally
        {
            await ClearAsync(SpeedLimit.KeyPerMinuteKey);
        }
    }

    [Fact]
    public async Task ASecondStart_OverTheDailyLimit_IsRefused()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        await SetAsync(SpeedLimit.StartsPerDayKey, "1");
        try
        {
            var first = await seller.PostAsJsonAsync("/artifacts", Listing("One"));
            var second = await seller.PostAsJsonAsync("/artifacts", Listing("Two"));
            var one = await first.Content.ReadFromJsonAsync<ArtifactResponse>();
            var two = await second.Content.ReadFromJsonAsync<ArtifactResponse>();
            var started = await NegotiationStartHelper.StartAsync(buyer, one!.Id, "buy");
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);
            var refused = await NegotiationStartHelper.StartAsync(buyer, two!.Id, "buy");
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.True(refused.Headers.Contains("Retry-After"));
        }
        finally
        {
            await ClearAsync(SpeedLimit.StartsPerDayKey);
        }
    }

    [Fact]
    public async Task ASecondCall_DoesNotLookTheKeyUpAgain()
    {
        var client = await ClientAsync("cached");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/artifacts")).StatusCode);
        _factory.CommandCounter.Reset();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/artifacts")).StatusCode);
        Assert.DoesNotContain(
            _factory.CommandCounter.Statements,
            s => s.Contains("ApiKeyCredentials", StringComparison.Ordinal));
    }

    private static CreateArtifactRequest Listing(string name) => new()
    {
        Entities = [new CreateSubjectEntityDto { Name = name, Description = "Listed" }],
        Intent = "sell"
    };

    private async Task SetAsync(string key, string value)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var row = await db.EngineSettings.SingleOrDefaultAsync(s => s.Key == key);
        if (row is null)
            db.EngineSettings.Add(EngineSetting.Create(Guid.NewGuid(), key, value, DateTimeOffset.UtcNow));
        else
            row.Edit(value, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
    }

    private async Task ClearAsync(string key)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
    }

    private async Task<HttpClient> ClientAsync(string name)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"{name}-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return client;
    }
}
