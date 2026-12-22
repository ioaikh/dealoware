using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21: the shared steps of the strategy tests: requests with a JSON body, the answer's members,
/// the validation answer's list of faults, and rows read or written in the store directly.
/// </summary>
internal static class StrategyTestSupport
{
    /// <summary>The eight guardrail members, in the order every answer carries them (task document 3.2).</summary>
    public static readonly string[] GuardrailMembers =
    [
        "lowestValue", "highestValue", "currency", "maxRounds", "latestEndAt",
        "acceptNeedsOwner", "acceptedTerms", "stricterAfterDeal"
    ];

    public static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? json = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string json)
        => SendAsync(client, HttpMethod.Post, "/strategies", json);

    public static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid id, string json)
        => SendAsync(client, HttpMethod.Put, $"/strategies/{id}", json);

    public static Task<HttpResponseMessage> PatchAsync(HttpClient client, Guid id, string json)
        => SendAsync(client, HttpMethod.Patch, $"/strategies/{id}", json);

    /// <summary>The answer's JSON, after checking its status.</summary>
    public static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Creates a strategy through the real call; 201 or the test fails.</summary>
    public static async Task<JsonElement> CreateAsync(HttpClient client, string json)
    {
        using var response = await PostAsync(client, json);
        return await JsonOfAsync(response, HttpStatusCode.Created);
    }

    public static async Task<Guid> CreateIdAsync(HttpClient client, string json = """{"name":"TEST strategy","strategyBody":"Open at the asking price."}""")
        => (await CreateAsync(client, json)).GetProperty("id").GetGuid();

    public static async Task<JsonElement> GetAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/strategies/{id}");
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    /// <summary>The faults a 400 lists (<c>errors.errors</c>, the validation shape <c>main</c> uses).</summary>
    public static async Task<string[]> FaultsOfAsync(HttpResponseMessage response)
    {
        var body = await JsonOfAsync(response, HttpStatusCode.BadRequest);
        return body.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    /// <summary>A guardrails body of every member at its default, as the answers carry it.</summary>
    public static void AssertDefaults(JsonElement guardrails)
    {
        Assert.Equal(GuardrailMembers, guardrails.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("lowestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("highestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("currency").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("maxRounds").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("latestEndAt").ValueKind);
        Assert.True(guardrails.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.Equal(0, guardrails.GetProperty("acceptedTerms").GetArrayLength());
        Assert.False(guardrails.GetProperty("stricterAfterDeal").GetBoolean());
    }

    public static async Task<T> ReadAsync<T>(WebApplicationFactory<Program> host, Func<DealowareDbContext, Task<T>> read)
    {
        using var scope = host.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    public static Task<Strategy?> StoredAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Strategies.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id));

    public static Task<int> KeptCountAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => db.Strategies.CountAsync(s => s.OwnerParticipantId == sub && s.IsActive));

    /// <summary>Writes <paramref name="count"/> originals for <paramref name="sub"/> straight to the store.</summary>
    public static Task SeedAsync(WebApplicationFactory<Program> host, string sub, int count)
        => ReadAsync(host, async db =>
        {
            for (var i = 0; i < count; i++)
                db.Strategies.Add(Strategy.Create(sub, $"Seeded {i}").Strategy!);
            return await db.SaveChangesAsync();
        });
}
