using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>A participant registered through the engine, with a client that signs in with its key.</summary>
public sealed record ListingParty(HttpClient Client, string Sub, string ApiKey);

/// <summary>
/// The shared steps of the T10 listing tests: participants, listings made
/// through the real create call, and the statuses that no T10 call reaches
/// yet, set directly in the database.
/// </summary>
internal static class ListingTestHarness
{
    /// <summary>A create body of the previous release: none of the T10 fields.</summary>
    public const string PreviousReleaseBody = """
        {
          "entities": [
            {
              "name": "Road bike",
              "description": "A steel frame, 56 cm",
              "properties": [ { "name": "color", "type": "string", "value": "green" } ],
              "facts": [ "Serviced in May", "New tyres" ]
            }
          ],
          "intent": "sell",
          "values": [ { "amount": 450.25, "currency": "USD" } ],
          "locations": [ "Austin", "near the river" ],
          "timePeriods": [ { "start": "2027-01-01T00:00:00+00:00", "end": "2027-02-01T00:00:00+00:00" } ]
        }
        """;

    public static async Task<ListingParty> RegisterAsync(WebApplicationFactory<Program> host, string role)
    {
        var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/auth/register",
            new RegisterRequest { DisplayName = $"{role}-{Guid.NewGuid():N}" });
        Assert.True(response.IsSuccessStatusCode, $"register: {(int)response.StatusCode}");
        var registered = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {registered!.ApiKey}");
        return new ListingParty(client, registered.Sub, registered.ApiKey);
    }

    /// <summary>The same participant, through another host of the same store.</summary>
    public static HttpClient ClientOf(WebApplicationFactory<Program> host, ListingParty party)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.ApiKey}");
        return client;
    }

    /// <summary>A create body with one entity named <paramref name="name"/>, and the extra JSON members given.</summary>
    public static string Body(string name = "Listing item", string intent = "sell", string extra = "")
        => $$"""
            {
              "entities": [ { "name": {{JsonSerializer.Serialize(name)}}, "description": "A listed item" } ],
              "intent": {{JsonSerializer.Serialize(intent)}}{{(extra.Length == 0 ? string.Empty : ", " + extra)}}
            }
            """;

    public static Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string path, string json)
        => client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

    /// <summary>Creates a listing through the real call; 201 or the test fails.</summary>
    public static async Task<JsonElement> CreateAsync(HttpClient owner, string json)
    {
        using var response = await PostJsonAsync(owner, "/artifacts", json);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"create: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<Guid> CreateIdAsync(HttpClient owner, string? json = null)
        => (await CreateAsync(owner, json ?? Body())).GetProperty("id").GetGuid();

    /// <summary>Starts a negotiation on the listing, the caller selling and the counterparty buying.</summary>
    public static Task<HttpResponseMessage> StartAsync(HttpClient caller, Guid artifactId, string counterpartySub)
        => caller.PostAsJsonAsync("/negotiations", new
        {
            artifactId,
            counterpartyParticipantId = counterpartySub,
            callerIntent = "sell",
            counterpartyIntent = "buy"
        });

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    public static async Task<T> ReadAsync<T>(WebApplicationFactory<Program> host, Func<DealowareDbContext, Task<T>> read)
    {
        using var scope = host.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    public static Task<Artifact> ListingAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Artifacts.AsNoTracking().SingleAsync(a => a.Id == id));

    public static Task<int> NegotiationCountAsync(WebApplicationFactory<Program> host, Guid artifactId)
        => ReadAsync(host, db => db.Negotiations.CountAsync(n => n.ArtifactId == artifactId));

    /// <summary>
    /// Puts a listing in a status that no T10a call reaches, in the Status
    /// column, as the listing checks (Held) and the deal (Reserved, Completed)
    /// will. Nothing else on the row changes.
    /// </summary>
    public static Task SetStatusAsync(WebApplicationFactory<Program> host, Guid id, ListingStatus status)
    {
        Assert.NotEqual(ListingStatus.Removed, status);
        return ReadAsync(host, db => db.Artifacts
            .Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.StoredStatus, status)));
    }

    /// <summary>Marks a listing removed, as a soft delete does: DeletedAt only.</summary>
    public static Task SetRemovedAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Artifacts
            .Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, DateTimeOffset.UtcNow)));

    /// <summary>
    /// Returns once PostgreSQL shows a connection of this database waiting on
    /// a lock: the second writer has reached the row the first one holds.
    /// </summary>
    public static async Task WaitUntilARequestWaitsOnARowLockAsync(WebApplicationFactory<Program> host)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var waiting = await ReadAsync(host, db => db.Database
                .SqlQueryRaw<int>(
                    "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity "
                    + "WHERE datname = current_database() AND wait_event_type = 'Lock'")
                .SingleAsync());
            if (waiting > 0)
                return;
            await Task.Delay(50);
        }

        Assert.Fail("No writer came to wait on the row the other transaction holds.");
    }
}
