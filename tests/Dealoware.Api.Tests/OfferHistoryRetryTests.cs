using System.Net;
using System.Net.Http.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// T16: a repeated offer write with the same key changes nothing, and the
/// offer history keeps each decision.
/// </summary>
[Collection("WebAppTests")]
public class OfferHistoryRetryTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public OfferHistoryRetryTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task TheSameKey_ReturnsTheFirstOffer_AndDoesNotPlaceAnother()
    {
        var (seller, buyer, negotiation) = await OpenNegotiationAsync();
        var first = await PostOfferAsync(seller, negotiation, "retry-1");
        var again = await PostOfferAsync(seller, negotiation, "retry-1");

        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal(HttpStatusCode.Created, again.Status);
        Assert.Equal(first.Id, again.Id);

        var page = await seller.Client.GetFromJsonAsync<PartyListResponse<OfferResponse>>("/offers");
        Assert.Single(page!.Items);

        var history = await buyer.Client.GetFromJsonAsync<List<HistoryRow>>($"/negotiations/{negotiation}/history");
        Assert.Equal(["placed"], history!.Select(h => h.Action).ToArray());
        Assert.Equal(40m, history[0].Amount);
    }

    [Fact]
    public async Task AWithdraw_IsInTheHistory_AndTheOriginalTermsStay()
    {
        var (seller, buyer, negotiation) = await OpenNegotiationAsync();
        var placed = await PostOfferAsync(seller, negotiation, null);
        var withdrawn = await seller.Client.PostAsync($"/offers/{placed.Id}/withdraw", null);
        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);

        var history = await buyer.Client.GetFromJsonAsync<List<HistoryRow>>($"/negotiations/{negotiation}/history");
        Assert.Equal(["placed", "withdrawn"], history!.Select(h => h.Action).ToArray());
        Assert.Equal("Net 30", history[0].Terms);
        Assert.Equal("Net 30", history[1].Terms);

        var stranger = await ClientAsync("stranger");
        var hidden = await stranger.GetAsync($"/negotiations/{negotiation}/history");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task TheSameKey_OnADifferentCall_IsRefused()
    {
        var (seller, _, negotiation) = await OpenNegotiationAsync();
        await PostOfferAsync(seller, negotiation, "once");
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/negotiations/{negotiation}/close");
        message.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, "once");
        var reused = await seller.Client.SendAsync(message);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
    }

    private async Task<(Party Seller, Party Buyer, Guid NegotiationId)> OpenNegotiationAsync()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var artifact = await seller.Client.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Item", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var start = await NegotiationStartHelper.StartAsync(buyer.Client, created!.Id, "buy");
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();
        return (seller, buyer, negotiation!.Id);
    }

    private async Task<Placed> PostOfferAsync(Party seller, Guid negotiation, string? key)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/negotiations/{negotiation}/offers")
        {
            Content = JsonContent.Create(new CreateOfferRequest { Amount = 40m, Currency = "USD", Terms = "Net 30" })
        };
        if (key is not null)
            message.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, key);
        var response = await seller.Client.SendAsync(message);
        var body = await response.Content.ReadFromJsonAsync<OfferResponse>();
        return new Placed(response.StatusCode, body?.Id ?? Guid.Empty);
    }

    private async Task<HttpClient> ClientAsync(string name) => (await PartyAsync(name)).Client;

    private async Task<Party> PartyAsync(string name)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"{name}-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return new Party(client, participant.Sub);
    }

    private sealed record Party(HttpClient Client, string Sub);

    private sealed record Placed(HttpStatusCode Status, Guid Id);

    private sealed record HistoryRow(string Action, decimal? Amount, string? Terms);
}
