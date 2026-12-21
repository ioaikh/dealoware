using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Domain.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// A test receiver, the resolver that leads to it, and a host of the test factory (same
/// database) whose outbound calls go through both.
/// </summary>
public sealed class CallbackEnvironment : IAsyncDisposable
{
    private readonly List<WebApplicationFactory<Program>> _hosts = [];

    private CallbackEnvironment(WebApplicationFactory<Program> factory, string? platformUrl)
    {
        Factory = factory;
        PlatformUrl = platformUrl;
        Receiver = TestReceiver.Start();
        Resolver = TestHostResolver.ForReceiver();
        Host = NewHost();
    }

    public WebApplicationFactory<Program> Factory { get; }

    /// <summary>The Platform's address on this environment's hosts; null when off.</summary>
    public string? PlatformUrl { get; }

    public TestReceiver Receiver { get; }

    public TestHostResolver Resolver { get; }

    public WebApplicationFactory<Program> Host { get; }

    public static CallbackEnvironment Start(WebApplicationFactory<Program> factory, string? platformUrl = null) => new(factory, platformUrl);

    /// <summary>Another copy of the engine on the same database, with its own challenge gate.</summary>
    public WebApplicationFactory<Program> NewHost()
    {
        var host = TestReceiver.HostWith(Factory, Resolver, Receiver, PlatformUrl);
        _hosts.Add(host);
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
            await host.DisposeAsync();
        await Receiver.DisposeAsync();
    }
}

internal static class CallbackTestSupport
{
    public static string UrlFor(string path) => $"https://{TestReceiver.Name}/{path}";

    public static Task<HttpResponseMessage> AddAsync(HttpClient client, string? url)
        => client.PostAsJsonAsync("/callbacks", new { url });

    public static async Task<Guid> AddedAsync(HttpClient client, string url)
    {
        using var response = await AddAsync(client, url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"add: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    public static Task<HttpResponseMessage> ChallengeAsync(HttpClient client, Guid id)
        => client.PostAsync($"/callbacks/{id}/challenge", null);

    public static async Task ChallengedAsync(HttpClient client, Guid id)
    {
        using var response = await ChallengeAsync(client, id);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"challenge: {(int)response.StatusCode} {text}");
    }

    public static Task<HttpResponseMessage> ProveAsync(HttpClient client, Guid id, string? code)
        => client.PostAsJsonAsync($"/callbacks/{id}/prove", new { code });

    public static Task<HttpResponseMessage> RemoveCallbackAsync(HttpClient client, Guid id)
        => client.DeleteAsync($"/callbacks/{id}");

    /// <summary>The address added, challenged and proved with the code its receiver got.</summary>
    public static async Task<Guid> ProvedAsync(CallbackEnvironment env, HttpClient client, string url)
    {
        var id = await AddedAsync(client, url);
        await ChallengedAsync(client, id);
        using var response = await ProveAsync(client, id, CodeSentTo(env.Receiver, id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return id;
    }

    /// <summary>The challenge messages the receiver got for <paramref name="id"/>, oldest first.</summary>
    public static IReadOnlyList<JsonElement> ChallengesTo(TestReceiver receiver, Guid id)
        => receiver.Requests
            .Select(r => JsonDocument.Parse(r.Body).RootElement)
            .Where(b => b.GetProperty("kind").GetString() == "dealoware.challenge" && b.GetProperty("callbackId").GetGuid() == id)
            .ToList();

    /// <summary>The code of the last challenge the receiver got for <paramref name="id"/>.</summary>
    public static string CodeSentTo(TestReceiver receiver, Guid id)
        => ChallengesTo(receiver, id)[^1].GetProperty("code").GetString()!;

    public static Task<CallbackAddress> AddressAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.CallbackAddresses.AsNoTracking().SingleAsync(c => c.Id == id));

    public static Task<CallbackChallengeWindow?> WindowAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => db.CallbackChallengeWindows.AsNoTracking().SingleOrDefaultAsync(w => w.OwnerSub == sub));

    public static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"expected {(int)status}, got {(int)response.StatusCode} {text}");
        Assert.Equal(error, JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
    }

    /// <summary>
    /// T18 (task document 2.10): the add's and the challenge's limits answer 429 in the shared body
    /// of every 429, <c>{"error":"rate_limited","message":...,"retryAfterSeconds":N}</c>, N the <c>Retry-After</c>.
    /// </summary>
    public static async Task AssertRateLimitedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.TooManyRequests, $"expected 429, got {(int)response.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["error", "message", "retryAfterSeconds"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(Dealoware.Api.RateLimiting.AuthRateLimiting.RateLimitedErrorCode, body.GetProperty("error").GetString());
        Assert.Equal(Dealoware.Api.Speed.SpeedLimited.Message, body.GetProperty("message").GetString());
        Assert.Equal((int)response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, body.GetProperty("retryAfterSeconds").GetInt32());
    }

    public static async Task AssertEmptyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The seconds of a <c>Retry-After</c> header.</summary>
    public static int RetryAfterSeconds(HttpResponseMessage response)
    {
        var delta = response.Headers.RetryAfter?.Delta;
        Assert.NotNull(delta);
        return (int)delta.Value.TotalSeconds;
    }
}
