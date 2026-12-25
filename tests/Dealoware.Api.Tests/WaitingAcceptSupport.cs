using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayAcceptHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_accepts";
}

public sealed class WaitingAcceptHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_waiting_accepts";
}

/// <summary>T22f's shared steps: the doorway accept, the waiting accepts and their routes.</summary>
internal static class WaitingAcceptSupport
{
    public const string NoLongerWaiting = "This accept is no longer waiting.";

    public const string OwnerRejectedText = "Your owner rejected accepting this offer.";

    /// <summary>A copy that never asks the owner, with no price: its accept takes effect once the setting is off.</summary>
    public const string FreeOriginal =
        """{"name":"TEST free","strategyBody":"Take a fair offer.","guardrails":{"acceptNeedsOwner":false,"acceptedTerms":["Pick-up only"]}}""";

    /// <summary>A priced copy that never asks the owner: 70 to 1,250.5 USD.</summary>
    public const string PricedOriginal =
        """{"name":"TEST priced free","strategyBody":"Between seventy and the top.","guardrails":{"lowestValue":70,"highestValue":1250.5,"currency":"USD","acceptNeedsOwner":false}}""";

    /// <summary>"Every accept waits", written to its row as the console would (one row read per accept, so at once).</summary>
    public static Task SetEveryAcceptWaitsAsync(SpeedWebApplicationFactory host, bool on)
        => host.ReadAsync(async db =>
        {
            var key = AssistantSetting.EveryAcceptWaitsKey;
            await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
            var row = EngineSetting.Unsaved(AssistantSetting.RowIds[key], key);
            row.Edit(on ? AssistantSetting.On : AssistantSetting.Off, DateTimeOffset.UtcNow);
            db.EngineSettings.Add(row);
            return await db.SaveChangesAsync();
        });

    /// <summary>
    /// A negotiation on the owner's listing, the buyer's side with <paramref name="buyersOriginal"/>
    /// (none when null), and the owner's open offer to the buyer.
    /// </summary>
    public static async Task<(Deal Deal, Guid Offer)> OfferToBuyerAsync(
        PlatformTestHost host,
        string? buyersOriginal = FreeOriginal,
        decimal? amount = 100m,
        string? terms = null)
    {
        var deal = await DealAsync(host, NeutralOriginal, buyersOriginal);
        var offer = await OfferByHandAsync(deal.Owner, deal.Negotiation, amount, terms: terms);
        return (deal, offer);
    }

    /// <summary>An offer placed by hand (the party's full bot key); its ID.</summary>
    public static Task<Guid> OfferByHandAsync(DoorwayParty party, Guid negotiation, decimal? amount, string currency = "USD", string? terms = null)
        => ListingTestHarness.CreatedIdAsync(party.Client.PostAsJsonAsync(
            $"/negotiations/{negotiation}/offers",
            amount is null ? (object)new { terms } : new { amount, currency, terms }));

    public static Task<HttpResponseMessage> AcceptAsync(DoorwayParty party, Guid offer)
        => InvokeAsync(party.Assistant, "accept_offer", Offer(offer));

    public static Task<List<WaitingAccept>> RowsOfOfferAsync(PlatformTestHost host, Guid offer)
        => ListingTestHarness.ReadAsync(host, db => db.WaitingAccepts.AsNoTracking().Where(w => w.OfferId == offer).ToListAsync());

    public static Task<WaitingAccept> RowAsync(PlatformTestHost host, Guid id)
        => ListingTestHarness.ReadAsync(host, db => db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == id));

    public static Task<HttpResponseMessage> ApproveAsync(HttpClient client, Guid id, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/waiting-accepts/{id}/approve");
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> RejectAsync(HttpClient client, Guid id)
        => client.PostAsync($"/waiting-accepts/{id}/reject", null);

    /// <summary><c>GET /waiting-accepts/{id}</c>, 200; the answer.</summary>
    public static async Task<JsonElement> ReadWaitingAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/waiting-accepts/{id}");
        return await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);
    }

    /// <summary><c>GET /waiting-accepts</c>, 200; the items' IDs, in order.</summary>
    public static async Task<List<Guid>> ListWaitingAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/waiting-accepts");
        var body = await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);
        return body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
    }

    public static async Task<string> StatusOfAsync(HttpClient client, Guid id)
        => (await ReadWaitingAsync(client, id)).GetProperty("status").GetString()!;

    /// <summary>A 409 with the route's text.</summary>
    public static async Task AssertConflictAsync(HttpResponseMessage response, string text)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode} {body}");
        Assert.Equal(text, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }

    /// <summary>An accept that took effect: 200, <c>done</c>, the offer's fields and <c>negotiationStatus</c> <c>Agreed</c>.</summary>
    public static async Task<JsonElement> AcceptedAsync(HttpResponseMessage response)
    {
        var answer = await MovedAsync(response, "accept_offer");
        Assert.Equal(
            ["offerId", "negotiationId", "amount", "currency", "terms", "status", "negotiationStatus"],
            FieldsOf(answer).Select(f => f.Name).ToArray());
        var fields = ByName(answer);
        Assert.Equal("Accepted", fields["status"].Value.GetString());
        Assert.Equal("Agreed", fields["negotiationStatus"].Value.GetString());
        return answer;
    }

    public static Task<Dealoware.Domain.Negotiations.NegotiationStatus> NegotiationStatusAsync(PlatformTestHost host, Guid negotiation)
        => ListingTestHarness.ReadAsync(host, db => db.Negotiations.AsNoTracking().Where(n => n.Id == negotiation).Select(n => n.Status).SingleAsync());

    public static Task<Dealoware.Domain.Negotiations.OfferStatus> OfferStatusAsync(PlatformTestHost host, Guid offer)
        => ListingTestHarness.ReadAsync(host, db => db.Offers.AsNoTracking().Where(o => o.Id == offer).Select(o => o.Status).SingleAsync());
}
