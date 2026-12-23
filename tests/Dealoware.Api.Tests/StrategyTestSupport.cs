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

    // ---- T21b: the copies on a target -----------------------------------------------------------

    /// <summary>The address of the caller's copy on a listing.</summary>
    public static string OnListing(Guid listing) => $"/artifacts/{listing}/strategy";

    /// <summary>The address of the caller's copy on its side of a negotiation.</summary>
    public static string OnNegotiation(Guid negotiation) => $"/negotiations/{negotiation}/strategy";

    /// <summary>Attaches an original (<c>PUT .../strategy</c>), the answer whatever it is.</summary>
    public static Task<HttpResponseMessage> AttachAsync(HttpClient client, string target, Guid strategyId)
        => SendAsync(client, HttpMethod.Put, target, JsonSerializer.Serialize(new { strategyId }));

    /// <summary>Edits the caller's copy (<c>PATCH .../strategy</c>), the answer whatever it is.</summary>
    public static Task<HttpResponseMessage> EditCopyAsync(HttpClient client, string target, string json)
        => SendAsync(client, HttpMethod.Patch, target, json);

    public static Task<HttpResponseMessage> DetachAsync(HttpClient client, string target)
        => SendAsync(client, HttpMethod.Delete, target);

    /// <summary>The copy in a target's answer: <c>copy</c> on a listing, <c>attached</c> on a negotiation.</summary>
    public static JsonElement CopyIn(JsonElement answer)
        => answer.TryGetProperty("copy", out var copy) ? copy : answer.GetProperty("attached");

    /// <summary>Attaches; 200 or the test fails. The copy answered.</summary>
    public static async Task<JsonElement> AttachOkAsync(HttpClient client, string target, Guid strategyId)
    {
        using var response = await AttachAsync(client, target, strategyId);
        return CopyIn(await JsonOfAsync(response, HttpStatusCode.OK));
    }

    /// <summary>Edits the copy; 200 or the test fails. The copy answered.</summary>
    public static async Task<JsonElement> EditCopyOkAsync(HttpClient client, string target, string json)
    {
        using var response = await EditCopyAsync(client, target, json);
        return CopyIn(await JsonOfAsync(response, HttpStatusCode.OK));
    }

    /// <summary>Reads the target's answer (<c>GET .../strategy</c>); 200 or the test fails.</summary>
    public static async Task<JsonElement> ReadTargetAsync(HttpClient client, string target)
    {
        using var response = await client.GetAsync(target);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    /// <summary>A 404 with no body, the answer for a target that is not the caller's.</summary>
    public static async Task AssertBare404Async(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"expected 404, got {(int)response.StatusCode}: {text}");
        Assert.Equal(string.Empty, text);
    }

    /// <summary>An answer of <paramref name="status"/> whose body is exactly <c>{ "error": message }</c> (and the version, when given).</summary>
    public static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string message, uint? version = null)
    {
        var body = await JsonOfAsync(response, status);
        Assert.Equal(message, body.GetProperty("error").GetString());
        if (version is { } v)
        {
            Assert.Equal(["error", "version"], body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(v, body.GetProperty("version").GetUInt32());
        }
        else
        {
            Assert.Equal(["error"], body.EnumerateObject().Select(p => p.Name).ToArray());
        }
    }

    /// <summary>Every copy row of a participant, oldest first, as stored.</summary>
    public static Task<List<AttachedStrategy>> CopyRowsAsync(WebApplicationFactory<Program> host, string sub)
        => ReadAsync(host, db => db.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == sub)
            .OrderBy(a => a.AttachedAt).ThenBy(a => a.Version).ThenBy(a => a.Id)
            .ToListAsync());

    /// <summary>The copy rows of one side on one target, by version.</summary>
    public static Task<List<AttachedStrategy>> SideRowsAsync(WebApplicationFactory<Program> host, string sub, Guid target)
        => ReadAsync(host, db => db.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == sub && a.TargetId == target)
            .OrderBy(a => a.Version)
            .ToListAsync());

    /// <summary>Every member of a copy row, as one string: two equal strings mean the row was not written.</summary>
    public static string RowOf(AttachedStrategy a)
        => string.Join('|', a.Id, a.OwnerParticipantId, a.TargetKind, a.TargetId, a.SourceStrategyId, a.SourceVersion, a.Name, a.StrategyBody,
            a.LowestValue, a.HighestValue, a.Currency, a.MaxRounds, a.LatestEndAt?.UtcTicks, a.AcceptNeedsOwner, a.AcceptedTermsJson,
            a.StricterAfterDeal, a.Version, a.AttachedAt.UtcTicks, a.UpdatedAt?.UtcTicks, a.DetachedAt?.UtcTicks, a.DetachReason);

    /// <summary>The name, body and guardrails of an answer (an original or a copy), as one JSON text.</summary>
    public static string ContentOf(JsonElement strategyOrCopy)
        => JsonSerializer.Serialize(new
        {
            name = strategyOrCopy.GetProperty("name").GetString(),
            strategyBody = strategyOrCopy.GetProperty("strategyBody").GetString(),
            guardrails = strategyOrCopy.GetProperty("guardrails")
        });

    /// <summary>Writes <paramref name="count"/> originals for <paramref name="sub"/> straight to the store.</summary>
    public static Task SeedAsync(WebApplicationFactory<Program> host, string sub, int count)
        => ReadAsync(host, async db =>
        {
            for (var i = 0; i < count; i++)
                db.Strategies.Add(Strategy.Create(sub, $"Seeded {i}").Strategy!);
            return await db.SaveChangesAsync();
        });

    // ---- T62: negotiations started before T62 --------------------------------------------------

    /// <summary>
    /// T62 (task document 2.3, T62-24): makes the negotiation read as one a release before T62
    /// started: its marker false in the store, nothing else changed. There, and only there, the
    /// seller's listing copy still applies when the seller has none on the negotiation (T21's rule
    /// 3), so T21's tests of that rule run on such a negotiation.
    /// </summary>
    public static Task UnmarkAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, async db =>
        {
            Assert.Equal(1, await db.Negotiations.Where(n => n.Id == negotiation)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.StrategyCopiedAtStart, false)));
            return 0;
        });

    /// <summary>Whether the negotiation's start ran T62's copy step (its marker), as stored.</summary>
    public static Task<bool> MarkedAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.Negotiations.AsNoTracking().Where(n => n.Id == negotiation).Select(n => n.StrategyCopiedAtStart).SingleAsync());

    // ---- T21d: what the stricter after-deal rule leaves after an accept -----------------------

    /// <summary>
    /// The rule said yes: one reservation, for the agreed negotiation and its offer, reason
    /// <c>AfterDealRule</c>; the listing Reserved; the other negotiation Paused; and since
    /// <paramref name="mark"/> the events of T17's single path: <c>listing-reserved</c> and the
    /// other's <c>negotiation-paused</c>.
    /// </summary>
    public static async Task AssertReservedByTheRuleAsync(WebApplicationFactory<Program> host, NegotiationDealHelper.Deal deal, NegotiationDealHelper.Side other, long mark, Guid? offer = null)
    {
        var reservation = Assert.Single(await NegotiationDealHelper.ReservationsAsync(host, deal.Listing));
        Assert.Equal((deal.Negotiation, offer ?? deal.Offer, Dealoware.Domain.Negotiations.ReservationReason.AfterDealRule), (reservation.NegotiationId, reservation.OfferId, reservation.Reason));
        Assert.Null(reservation.ReleasedAt);
        Assert.Equal(Dealoware.Domain.Artifacts.ListingStatus.Reserved, (await ListingTestHarness.ListingAsync(host, deal.Listing)).StoredStatus);
        Assert.Equal(Dealoware.Domain.Negotiations.NegotiationStatus.Agreed, (await ListingTestHarness.NegotiationAsync(host, deal.Negotiation)).Status);
        Assert.Equal(Dealoware.Domain.Negotiations.NegotiationStatus.Paused, (await ListingTestHarness.NegotiationAsync(host, other.Negotiation)).Status);
        var moves = await MovesAsync(host, deal.Listing, mark);
        Assert.Equal([(Dealoware.Domain.Events.EngineEvent.ListingReserved, (Guid?)null), (Dealoware.Domain.Events.EngineEvent.NegotiationPaused, other.Negotiation)], moves);
    }

    /// <summary>The rule said no: no reservation, the listing Active, the other negotiation Open, no reserve or pause event since <paramref name="mark"/>.</summary>
    public static async Task AssertNotReservedAsync(WebApplicationFactory<Program> host, NegotiationDealHelper.Deal deal, NegotiationDealHelper.Side other, long mark)
    {
        Assert.Empty(await NegotiationDealHelper.ReservationsAsync(host, deal.Listing));
        Assert.Equal(Dealoware.Domain.Artifacts.ListingStatus.Active, (await ListingTestHarness.ListingAsync(host, deal.Listing)).StoredStatus);
        Assert.Equal(Dealoware.Domain.Negotiations.NegotiationStatus.Agreed, (await ListingTestHarness.NegotiationAsync(host, deal.Negotiation)).Status);
        Assert.Equal(Dealoware.Domain.Negotiations.NegotiationStatus.Open, (await ListingTestHarness.NegotiationAsync(host, other.Negotiation)).Status);
        Assert.Empty(await MovesAsync(host, deal.Listing, mark));
    }

    /// <summary>The <c>listing-reserved</c> and <c>negotiation-paused</c> events of the listing since <paramref name="mark"/>, with the negotiation each names.</summary>
    public static async Task<List<(string Type, Guid? Negotiation)>> MovesAsync(WebApplicationFactory<Program> host, Guid listing, long mark)
        => (await EventTestSupport.EventsOfListingAsync(host, listing, mark))
            .Where(e => e.Type is Dealoware.Domain.Events.EngineEvent.ListingReserved or Dealoware.Domain.Events.EngineEvent.NegotiationPaused)
            .Select(e => (e.Type, e.NegotiationId))
            .ToList();
}
