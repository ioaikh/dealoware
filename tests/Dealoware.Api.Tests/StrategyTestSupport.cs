using System.Collections.Concurrent;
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
    /// <summary>
    /// The eight guardrail members, in the order every copy's answer carries them (task document
    /// 3.2); T63d (T63 task document 3.2, T63-28): then <c>notSet</c>, empty on every copy that
    /// is not a default copy.
    /// </summary>
    public static readonly string[] GuardrailMembers =
    [
        "lowestValue", "highestValue", "currency", "maxRounds", "latestEndAt",
        "acceptNeedsOwner", "acceptedTerms", "stricterAfterDeal", "notSet"
    ];

    /// <summary>
    /// T62 (task document 3.2): an original's guardrail members, in the order its answers carry
    /// them: the end time's default as a duration and the "no limit" defaults in place of the date.
    /// </summary>
    public static readonly string[] OriginalGuardrailMembers =
    [
        "lowestValue", "highestValue", "currency", "maxRounds", "endsAfterMinutes", "noLimit",
        "acceptNeedsOwner", "acceptedTerms", "stricterAfterDeal"
    ];

    /// <summary>
    /// T62 (T62-24): the guardrails of every original the helpers created or edited, by ID, as
    /// last answered; the attach helpers send, as the parameters, "no limit" for each parameter
    /// the original has no default for, so a copy holds exactly what T21 copied (a guardrail the
    /// original leaves out has no limit).
    /// </summary>
    private static readonly ConcurrentDictionary<Guid, JsonElement> KnownOriginals = new();

    public static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? json = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string json)
        => RememberingAsync(SendAsync(client, HttpMethod.Post, "/strategies", json));

    public static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid id, string json)
        => RememberingAsync(SendAsync(client, HttpMethod.Put, $"/strategies/{id}", json));

    public static Task<HttpResponseMessage> PatchAsync(HttpClient client, Guid id, string json)
        => RememberingAsync(SendAsync(client, HttpMethod.Patch, $"/strategies/{id}", json));

    /// <summary>Keeps the guardrails of an original answered with 200 or 201 (the answer's content is buffered, so the test reads it again).</summary>
    private static async Task<HttpResponseMessage> RememberingAsync(Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
        {
            var text = await response.Content.ReadAsStringAsync();
            Remember(JsonDocument.Parse(text).RootElement);
        }

        return response;
    }

    /// <summary>T62: keeps an original's guardrails, from any answer of it.</summary>
    public static void Remember(JsonElement original)
    {
        if (original.ValueKind == JsonValueKind.Object
            && original.TryGetProperty("id", out var id)
            && original.TryGetProperty("guardrails", out var guardrails)
            && guardrails.ValueKind == JsonValueKind.Object)
            KnownOriginals[id.GetGuid()] = guardrails.Clone();
    }

    /// <summary>
    /// T62 (T62-24): the <c>parameters</c> that keep T21's meaning for an original the helpers
    /// know: "no limit" for each parameter it has no default for; null when it has a default for
    /// each, or is not known (then nothing is sent).
    /// </summary>
    public static object? NeutralParameters(Guid strategyId)
    {
        if (!KnownOriginals.TryGetValue(strategyId, out var g))
            return null;

        var named = g.TryGetProperty("noLimit", out var n) && n.ValueKind == JsonValueKind.Array
            ? n.EnumerateArray().Select(e => e.GetString()).ToHashSet()
            : [];
        var noLimit = new List<string>();
        if (!named.Contains("endTime") && (!g.TryGetProperty("endsAfterMinutes", out var end) || end.ValueKind == JsonValueKind.Null))
            noLimit.Add("endTime");
        if (!named.Contains("lowestValue") && g.GetProperty("lowestValue").ValueKind == JsonValueKind.Null)
            noLimit.Add("lowestValue");
        if (!named.Contains("highestValue") && g.GetProperty("highestValue").ValueKind == JsonValueKind.Null)
            noLimit.Add("highestValue");
        return noLimit.Count == 0 ? null : new { noLimit };
    }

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
        var answer = await JsonOfAsync(response, HttpStatusCode.OK);
        Remember(answer);
        return answer;
    }

    /// <summary>The faults a 400 lists (<c>errors.errors</c>, the validation shape <c>main</c> uses).</summary>
    public static async Task<string[]> FaultsOfAsync(HttpResponseMessage response)
    {
        var body = await JsonOfAsync(response, HttpStatusCode.BadRequest);
        return body.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    /// <summary>
    /// A guardrails body of every member at its default, as the answers carry it: a copy's eight,
    /// or (T62) an original's, with no end-time default and no "no limit" default.
    /// </summary>
    public static void AssertDefaults(JsonElement guardrails)
    {
        if (guardrails.TryGetProperty("noLimit", out var noLimit))
        {
            Assert.Equal(OriginalGuardrailMembers, guardrails.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("endsAfterMinutes").ValueKind);
            Assert.Equal(0, noLimit.GetArrayLength());
        }
        else
        {
            Assert.Equal(GuardrailMembers, guardrails.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("latestEndAt").ValueKind);
            Assert.Equal(0, guardrails.GetProperty("notSet").GetArrayLength());
        }

        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("lowestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("highestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("currency").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("maxRounds").ValueKind);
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

    /// <summary>
    /// Attaches an original (<c>PUT .../strategy</c>), the answer whatever it is. T62 (T62-24): with
    /// <paramref name="parameters"/> when given, else the original's neutral parameters
    /// (<see cref="NeutralParameters"/>).
    /// </summary>
    public static Task<HttpResponseMessage> AttachAsync(HttpClient client, string target, Guid strategyId, object? parameters = null)
        => SendAsync(client, HttpMethod.Put, target, AttachBody(strategyId, parameters ?? NeutralParameters(strategyId)));

    /// <summary>T62: an attach's body: the original, and the parameters when there are any.</summary>
    public static string AttachBody(Guid strategyId, object? parameters, bool? saveAsMyDefaults = null)
        => parameters is null && saveAsMyDefaults is null
            ? JsonSerializer.Serialize(new { strategyId })
            : JsonSerializer.Serialize(new { strategyId, parameters, saveAsMyDefaults });

    /// <summary>Edits the caller's copy (<c>PATCH .../strategy</c>), the answer whatever it is.</summary>
    public static Task<HttpResponseMessage> EditCopyAsync(HttpClient client, string target, string json)
        => SendAsync(client, HttpMethod.Patch, target, json);

    public static Task<HttpResponseMessage> DetachAsync(HttpClient client, string target)
        => SendAsync(client, HttpMethod.Delete, target);

    /// <summary>The copy in a target's answer: <c>copy</c> on a listing, <c>attached</c> on a negotiation.</summary>
    public static JsonElement CopyIn(JsonElement answer)
        => answer.TryGetProperty("copy", out var copy) ? copy : answer.GetProperty("attached");

    /// <summary>Attaches; 200 or the test fails. The copy answered.</summary>
    public static async Task<JsonElement> AttachOkAsync(HttpClient client, string target, Guid strategyId, object? parameters = null)
    {
        using var response = await AttachAsync(client, target, strategyId, parameters);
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

    /// <summary>
    /// The name, body and guardrails of an answer (an original or a copy), as one JSON text. T62:
    /// an original's guardrails in a copy's shape, as a copy made from it with "no limit" for each
    /// parameter it has no default for holds them (the end time none; an original with an
    /// end-time default is not compared this way). T63d: with a copy's <c>notSet</c>, empty.
    /// </summary>
    public static string ContentOf(JsonElement strategyOrCopy)
    {
        var guardrails = strategyOrCopy.GetProperty("guardrails");
        if (guardrails.TryGetProperty("noLimit", out _))
        {
            Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("endsAfterMinutes").ValueKind);
            guardrails = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement>
            {
                ["lowestValue"] = guardrails.GetProperty("lowestValue"),
                ["highestValue"] = guardrails.GetProperty("highestValue"),
                ["currency"] = guardrails.GetProperty("currency"),
                ["maxRounds"] = guardrails.GetProperty("maxRounds"),
                ["latestEndAt"] = JsonSerializer.SerializeToElement<object?>(null),
                ["acceptNeedsOwner"] = guardrails.GetProperty("acceptNeedsOwner"),
                ["acceptedTerms"] = guardrails.GetProperty("acceptedTerms"),
                ["stricterAfterDeal"] = guardrails.GetProperty("stricterAfterDeal"),
                // T63d: a copy made from it by attaching has nothing not set.
                ["notSet"] = JsonSerializer.SerializeToElement(Array.Empty<string>()),
            });
        }

        return JsonSerializer.Serialize(new
        {
            name = strategyOrCopy.GetProperty("name").GetString(),
            strategyBody = strategyOrCopy.GetProperty("strategyBody").GetString(),
            guardrails
        });
    }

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
    /// started: its marker false in the store. There, and only there, the seller's listing copy
    /// still applies when the seller has none on the negotiation (T21's rule 3), so T21's tests of
    /// that rule run on such a negotiation. T63f (T63 task document 2.13, T63-28): a release before
    /// T62 is one before T63 too, so its start made no default copy and no goal row, and left T63's
    /// marker false: the default copies the start made, and its goal rows, are removed in the
    /// store (<see cref="WithoutDefaultCopiesAsync"/>), and the new marker set false. Call it right
    /// after the start, before any attach on the negotiation.
    /// </summary>
    public static async Task UnmarkAsync(WebApplicationFactory<Program> host, Guid negotiation)
    {
        await WithoutDefaultCopiesAsync(host, negotiation);
        await ReadAsync(host, async db =>
        {
            await db.NegotiationSideGoals.Where(g => g.NegotiationId == negotiation).ExecuteDeleteAsync();
            Assert.Equal(1, await db.Negotiations.Where(n => n.Id == negotiation)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(n => n.StrategyCopiedAtStart, false)
                    .SetProperty(n => n.StrategyDefaultsGiven, false)));
            return 0;
        });
    }

    /// <summary>
    /// T63f (T63 task document 2.2, 2.14, T63-13, T63-28): a side with no copy, written to the
    /// store: every default copy on the negotiation (live, or replaced or detached since) removed,
    /// as the previous release's start or detach would have left the sides that got one, with no
    /// row for them. Nothing else changed: copies that are not default copies stay. The tests of the
    /// rules for a side with no copy (T21's resolver, T62's start copy and fill, T22's fallback) set
    /// their negotiation up so, right after the start.
    /// </summary>
    public static Task WithoutDefaultCopiesAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.AttachedStrategies
            .Where(a => a.TargetKind == StrategyTargetKind.Negotiation
                        && a.TargetId == negotiation
                        && a.DefaultKind != StrategyDefaultKind.None)
            .ExecuteDeleteAsync());

    /// <summary>
    /// T63f (T63-28): the party's only copy row is the default copy its start gave on the
    /// negotiation: the platform's (the party marked none), version 0, still live. Where a T21 or
    /// T62 test asserted a party had no copy at all after a refused write.
    /// </summary>
    public static async Task AssertOnlyTheStartDefaultAsync(WebApplicationFactory<Program> host, string sub, Guid negotiation)
    {
        var row = Assert.Single(await CopyRowsAsync(host, sub));
        Assert.Equal(
            (StrategyTargetKind.Negotiation, negotiation, StrategyDefaultKind.Platform, 0u, (DateTimeOffset?)null),
            (row.TargetKind, row.TargetId, row.DefaultKind, row.Version, row.DetachedAt));
    }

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
