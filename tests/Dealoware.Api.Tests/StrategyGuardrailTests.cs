using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;

namespace Dealoware.Api.Tests;

/// <summary>T21: guardrails on a strategy, and attaching it to a listing or one negotiation.</summary>
[Collection("WebAppTests")]
public class StrategyGuardrailTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyGuardrailTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Guardrails_AreStored_AndABoundWithoutAUnitIsRefused()
    {
        var owner = await ClientAsync("owner");
        var created = await owner.PostAsJsonAsync("/strategies", new
        {
            name = "Floor",
            guardrails = new { lowestValue = 30m, highestValue = 80m, valueCurrency = "usd", maxRounds = 4, acceptNeedsOwner = false, stricterAfterDeal = true }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await Json(created);
        Assert.Equal(30m, body.GetProperty("lowestValue").GetDecimal());
        Assert.Equal("USD", body.GetProperty("valueCurrency").GetString());
        Assert.False(body.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.True(body.GetProperty("stricterAfterDeal").GetBoolean());

        var refused = await owner.PostAsJsonAsync("/strategies", new { name = "No unit", guardrails = new { lowestValue = 1m } });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task AStrategy_AttachesToTheOwnersListing_AndDetaches()
    {
        var owner = await ClientAsync("owner");
        var other = await ClientAsync("other");
        var listing = await owner.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Guarded", Description = "Listed" }],
            Intent = "sell"
        });
        var listingId = (await listing.Content.ReadFromJsonAsync<ArtifactResponse>())!.Id;
        var strategy = await owner.PostAsJsonAsync("/strategies", new { name = "Mine" });
        var strategyId = (await Json(strategy)).GetProperty("id").GetGuid();

        var attached = await owner.PostAsJsonAsync($"/strategies/{strategyId}/attachments", new { artifactId = listingId });
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);
        var again = await owner.PostAsJsonAsync($"/strategies/{strategyId}/attachments", new { artifactId = listingId });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var hidden = await other.PostAsJsonAsync($"/strategies/{strategyId}/attachments", new { artifactId = listingId });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        var attachmentId = (await Json(attached)).GetProperty("attachments")[0].GetProperty("id").GetGuid();
        var detached = await owner.DeleteAsync($"/strategies/{strategyId}/attachments/{attachmentId}");
        Assert.Equal(HttpStatusCode.NoContent, detached.StatusCode);
        var reattached = await owner.PostAsJsonAsync($"/strategies/{strategyId}/attachments", new { artifactId = listingId });
        Assert.Equal(HttpStatusCode.OK, reattached.StatusCode);
    }

    [Fact]
    public async Task AStricterStrategy_TreatsARepeatableListingAsSingle()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        var listing = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Repeatable", Description = "Listed" }],
            Intent = "sell",
            Kind = "repeatable"
        });
        var listingId = (await listing.Content.ReadFromJsonAsync<ArtifactResponse>())!.Id;
        var start = await NegotiationStartHelper.StartAsync(buyer, listingId, "buy");
        var negotiationId = (await Json(start)).GetProperty("id").GetGuid();
        var offer = await seller.PostAsJsonAsync($"/negotiations/{negotiationId}/offers", new { amount = 10m, currency = "USD", terms = "Net 30" });
        var offerId = (await Json(offer)).GetProperty("id").GetGuid();

        var open = await buyer.PostAsync($"/offers/{offerId}/accept", null);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        var stillActive = await seller.GetAsync($"/artifacts/{listingId}");
        Assert.Equal("Active", (await Json(stillActive)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AttachingTheStricterRule_ReservesTheRepeatableListing()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        var listing = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Tight", Description = "Listed" }],
            Intent = "sell",
            Kind = "repeatable"
        });
        var listingId = (await listing.Content.ReadFromJsonAsync<ArtifactResponse>())!.Id;
        var strategy = await seller.PostAsJsonAsync("/strategies", new { name = "Tight", guardrails = new { stricterAfterDeal = true } });
        var strategyId = (await Json(strategy)).GetProperty("id").GetGuid();
        var attached = await seller.PostAsJsonAsync($"/strategies/{strategyId}/attachments", new { artifactId = listingId });
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);

        var start = await NegotiationStartHelper.StartAsync(buyer, listingId, "buy");
        var negotiationId = (await Json(start)).GetProperty("id").GetGuid();
        var offer = await seller.PostAsJsonAsync($"/negotiations/{negotiationId}/offers", new { amount = 10m, currency = "USD", terms = "Net 30" });
        var offerId = (await Json(offer)).GetProperty("id").GetGuid();
        var accepted = await buyer.PostAsync($"/offers/{offerId}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var reserved = await seller.GetAsync($"/artifacts/{listingId}");
        Assert.Equal("Reserved", (await Json(reserved)).GetProperty("status").GetString());
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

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
