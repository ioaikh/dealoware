using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Api.Endpoints;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Admin;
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
internal static partial class ListingTestHarness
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

    // ---- T10b: the owner's edit, offers on a listing, and the admin console ----------------

    /// <summary>The terms every offer of these tests is sent with: not ASCII, so "as sent" is shown on the bytes.</summary>
    public const string TermsAsSent = "Net 30 — «as sent» ✓ 12½ % · naïve";

    /// <summary>A version as the ETag gives it: <c>"3"</c>.</summary>
    public static string Tag(uint version) => $"\"{version}\"";

    /// <summary>The owner's edit, <c>PUT /artifacts/{id}</c>, with the given <c>If-Match</c> (none when null).</summary>
    public static Task<HttpResponseMessage> EditAsync(HttpClient owner, Guid id, string json, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/artifacts/{id}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return owner.SendAsync(request);
    }

    /// <summary>The owner's edit with the version given; 200 or the test fails. The answer's body.</summary>
    public static async Task<JsonElement> EditOkAsync(HttpClient owner, Guid id, string json, uint version)
    {
        using var response = await EditAsync(owner, id, json, Tag(version));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"edit: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Starts a negotiation through the real call; 201 or the test fails. Its id.</summary>
    public static async Task<Guid> StartIdAsync(HttpClient caller, Guid artifactId, string counterpartySub)
    {
        using var response = await StartAsync(caller, artifactId, counterpartySub);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"start: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    public static Task<HttpResponseMessage> PlaceAsync(HttpClient party, Guid negotiationId, decimal amount)
        => party.PostAsJsonAsync($"/negotiations/{negotiationId}/offers", new { amount, currency = "USD", terms = TermsAsSent });

    public static Task<HttpResponseMessage> CounterAsync(HttpClient party, Guid offerId, decimal amount)
        => party.PostAsJsonAsync($"/offers/{offerId}/counter", new { amount, currency = "USD", terms = TermsAsSent });

    public static Task<HttpResponseMessage> AcceptAsync(HttpClient party, Guid offerId)
        => party.PostAsync($"/offers/{offerId}/accept", null);

    public static Task<HttpResponseMessage> DeclineAsync(HttpClient party, Guid offerId)
        => party.PostAsync($"/offers/{offerId}/decline", null);

    /// <summary>The id from a 201 answer; the test fails on any other.</summary>
    public static async Task<Guid> CreatedIdAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>A 200 answer; the test fails on any other.</summary>
    public static async Task OkAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
    }

    /// <summary>The engine's answer to a write that lost to another: 409, its one fixed sentence, nothing else.</summary>
    public static async Task AssertEngineWriteConflictAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(EngineWriteConflictMiddleware.Message, body.GetProperty("error").GetString());
        Assert.Single(body.EnumerateObject());
    }

    public static Task<Offer> OfferAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Offers.AsNoTracking().SingleAsync(o => o.Id == id));

    /// <summary>Every offer row of every negotiation on the listing, deleted or not, by id.</summary>
    public static Task<List<Offer>> OffersOfListingAsync(WebApplicationFactory<Program> host, Guid artifactId)
        => ReadAsync(host, db => db.Offers.AsNoTracking()
            .Where(o => db.Negotiations.Any(n => n.Id == o.NegotiationId && n.ArtifactId == artifactId))
            .OrderBy(o => o.Id)
            .ToListAsync());

    public static Task<int> AcceptGrantCountAsync(WebApplicationFactory<Program> host, Guid offerId)
        => ReadAsync(host, db => db.AcceptGrants.CountAsync(g => g.OfferId == offerId));

    /// <summary>The listing with its content rows, as stored.</summary>
    public static Task<Artifact> ListingWithContentAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Artifacts.AsNoTracking()
            .Include(a => a.Entities).ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .SingleAsync(a => a.Id == id));

    /// <summary>The ids of the listing's content rows as stored, sorted: they are new after an edit that changes something.</summary>
    public static async Task<string> ContentRowIdsAsync(WebApplicationFactory<Program> host, Guid id)
    {
        var listing = await ListingWithContentAsync(host, id);
        return string.Join(
            ',',
            listing.Entities.Select(e => e.Id)
                .Concat(listing.Entities.SelectMany(e => e.Properties).Select(p => p.Id))
                .Concat(listing.Values.Select(v => v.Id))
                .Concat(listing.TimePeriods.Select(t => t.Id))
                .Order());
    }

    /// <summary>
    /// T10-37 (spec §11.2, R5): every Open offer on the listing carries the
    /// listing's content version. An offer made against older content was
    /// cancelled, or never stored.
    /// </summary>
    public static async Task AssertEveryOpenOfferHasTheContentVersionAsync(WebApplicationFactory<Program> host, Guid artifactId)
    {
        var contentVersion = (await ListingAsync(host, artifactId)).ContentVersion;
        foreach (var offer in (await OffersOfListingAsync(host, artifactId)).Where(o => o.Status == OfferStatus.Open && o.DeletedAt == null))
        {
            Assert.True(
                offer.ArtifactVersion == contentVersion,
                $"Open offer {offer.Id} records content version {offer.ArtifactVersion?.ToString() ?? "null"}; the listing is at {contentVersion}.");
        }
    }

    /// <summary>
    /// One offer row as stored: every column a cancel must leave alone, as one
    /// string (the terms as UTF-8 bytes in hex), and apart from it the three a
    /// cancel may change (status, version, time of last change).
    /// </summary>
    public static (string AsSent, OfferStatus Status, uint Version, DateTimeOffset? UpdatedAt) RowOf(Offer o)
        => (string.Join(
                '|',
                o.Id.ToString("N"),
                o.NegotiationId.ToString("N"),
                o.FromParticipantId,
                o.ToParticipantId,
                o.Amount?.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                o.Currency ?? "(null)",
                o.Terms is null ? "(null)" : Convert.ToHexString(Encoding.UTF8.GetBytes(o.Terms)),
                o.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
                o.CreatedAt.Offset.Ticks.ToString(CultureInfo.InvariantCulture),
                o.DeletedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                o.ArtifactVersion?.ToString(CultureInfo.InvariantCulture) ?? "(null)"),
            o.Status,
            o.Version,
            o.UpdatedAt);

    /// <summary>
    /// A signed-in admin session of the host's Core owner, second factor
    /// done, as the admin tests seed it.
    /// </summary>
    public static async Task<Guid> AdminSessionAsync(WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<FakeAdminClock>();
        var session = AdminSession.Create(TestCoreOwner.Email, "testhmac-not-an-ip", clock.UtcNow);
        session.MarkTotpVerified();
        db.AdminSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    /// <summary>A request to the admin console: its host, the session cookie, the Origin and the anti-forgery token.</summary>
    public static async Task<HttpResponseMessage> AdminSendAsync(
        WebApplicationFactory<Program> host,
        HttpMethod method,
        string path,
        Guid session,
        string? body = null,
        string? ifMatch = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Remove("Origin");

        var request = new HttpRequestMessage(method, path);
        request.Headers.Host = AdminHostOptions.ProductionAdminHost;
        var cookies = new List<string> { $"{AdminSessionCookie.Name}={session:D}" };
        if (method != HttpMethod.Get)
        {
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            cookies.Add($"{AdminAntiForgeryCookie.Name}={nonce}");
            request.Headers.TryAddWithoutValidation(
                AdminAntiForgeryCookie.HeaderName,
                host.Services.GetRequiredService<AdminAntiForgeryService>().ComputeRequestToken(nonce));
        }

        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        request.Headers.TryAddWithoutValidation("Origin", AdminHostOptions.ProductionAdminOrigin);
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(name, value);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    /// <summary>The admin console's edit token of a listing, from its detail read.</summary>
    public static async Task<string> AdminETagAsync(WebApplicationFactory<Program> host, Guid session, Guid artifactId)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, $"/admin/api/artifacts/{artifactId}", session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("ETag", out var values), "The admin read has no ETag.");
        return Assert.Single(values!);
    }

    /// <summary>The admin console's edit of a listing's only subject name (E3).</summary>
    public static Task<HttpResponseMessage> AdminRenameAsync(
        WebApplicationFactory<Program> host, Guid session, Guid artifactId, string name, string ifMatch)
        => AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/artifacts/{artifactId}", session,
            JsonSerializer.Serialize(new { name }), ifMatch);
}
