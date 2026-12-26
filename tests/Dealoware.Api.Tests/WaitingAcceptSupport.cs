using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayAcceptHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_accepts";
}

/// <summary>
/// A host whose "every accept waits" row is never written: nothing on it changes the setting, so
/// it reads the missing row (point H). A PostgreSQL database of its own.
/// </summary>
public sealed class DoorwayAcceptUnsetHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_accepts_unset";
}

/// <summary>
/// T22f's host for the waiting accepts: the Platform's event address set, with an outbound sender
/// that keeps each call and answers it delivered (as T22g's replay host), so a delivery pass shows
/// who each approval event goes to (2.10, T22-24) without a network.
/// </summary>
public sealed class WaitingAcceptHost : DoorwayHost
{
    public KeptSender Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_waiting_accepts";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(EventDeliverySettings.PlatformUrlSetting, DeliveryTestSupport.PlatformUrl);
        builder.ConfigureTestServices(services => services.AddSingleton<IOutboundSender>(Sent));
    }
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

    /// <summary>
    /// "Every accept waits" set through the console (section 6: never written to the database), as
    /// <see cref="DoorwayMoveSupport.SetRoundLimitAsync"/> sets the round limit: the read for its
    /// version, then the change, skipped when the console already holds the value. No clock move:
    /// the engine reads the setting's one row per accept, so the change acts at once.
    /// </summary>
    public static Task SetEveryAcceptWaitsAsync(SpeedWebApplicationFactory host, bool on)
        => SetSwitchAsync(host, AssistantSetting.EveryAcceptWaitsKey, on);

    /// <summary>One of the assistant's switches, as <see cref="SetEveryAcceptWaitsAsync"/> sets its own (T47: "private additions wait" too).</summary>
    public static async Task SetSwitchAsync(SpeedWebApplicationFactory host, string key, bool on)
    {
        var value = on ? AssistantSetting.On : AssistantSetting.Off;
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        var path = Dealoware.Api.Admin.AdminEngineSettingsEndpoints.AssistantPaths[key];
        string etag;
        using (var read = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, path, session))
        {
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.StatusCode == HttpStatusCode.OK, $"{(int)read.StatusCode}: {text}");
            etag = read.Headers.ETag!.ToString();
            if (JsonDocument.Parse(text).RootElement.GetProperty("value").GetString() == value)
                return;
        }

        using var saved = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Patch, path, session,
            body: JsonSerializer.Serialize(new { value }),
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        var savedText = await saved.Content.ReadAsStringAsync();
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {savedText}");
    }

    /// <summary>
    /// The one-owner events of 2.10, named here by type and reason (not read from
    /// <see cref="Dealoware.Domain.Events.EngineEvent.IsToItsActorOnly"/>, the rule under test):
    /// <c>approval-needed</c>, <c>approval-answered</c>, and <c>doorway-stopped</c> for a side's
    /// daily limit or a participant's safety limit; T63f: <c>parameters-needed</c> (T63 2.10); T49:
    /// <c>deal-feedback</c> (T49 2.6); T47: <c>knowledge-waiting</c> (T47 2.10).
    /// Each goes to its actor alone.
    /// </summary>
    public static bool IsToItsOwnerAlone(string type, string? reason)
        => type is Dealoware.Domain.Events.EngineEvent.ApprovalNeeded or Dealoware.Domain.Events.EngineEvent.ApprovalAnswered
               or Dealoware.Domain.Events.EngineEvent.ParametersNeeded or Dealoware.Domain.Events.EngineEvent.DealFeedback
               or Dealoware.Domain.Events.EngineEvent.KnowledgeWaiting
           || (type == Dealoware.Domain.Events.EngineEvent.DoorwayStopped
               && reason is Dealoware.Domain.Events.EngineEvent.ReasonDailyLimit or Dealoware.Domain.Events.EngineEvent.ReasonSafetyLimit);

    /// <summary>
    /// T22-24: the delivery pass run, then the deliveries of <paramref name="eventId"/>: at least
    /// one, every one to <paramref name="owner"/> (its callback, if any, and the Platform), none
    /// to <paramref name="other"/>, and no body naming the other party.
    /// </summary>
    public static async Task AssertToTheOwnerAloneAsync(PlatformTestHost host, Guid eventId, string owner, string other)
    {
        await DeliveryTestSupport.PassAsync(host, host.Clock.GetUtcNow());
        await ListingTestHarness.ReadAsync(host, DeliveryTestSupport.FreeLeaseAsync);
        var deliveries = await DeliveryTestSupport.DeliveriesOfEventAsync(host, eventId);
        Assert.NotEmpty(deliveries);
        Assert.All(deliveries, d =>
        {
            Assert.Equal(owner, d.RecipientSub);
            Assert.DoesNotContain(other, d.Body, StringComparison.Ordinal);
            Assert.Equal("you", JsonDocument.Parse(d.Body).RootElement.GetProperty("by").GetString());
        });
    }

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
