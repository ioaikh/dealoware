using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Profile.Dtos;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T14 (E4.3): after accept, either party can read the other's contact email
/// on a later read of the negotiation and of the accepted offer. Nothing is
/// returned before accept. The login email is never returned. An offer that
/// was not accepted stays sealed.
/// </summary>
[Collection("WebAppTests")]
public class ContactRereadTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly IsolatedWebApplicationFactory _factory;

    public ContactRereadTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AfterAccept_BothParties_ReadTheOthersContact_OnTheNegotiationAndTheAcceptedOffer()
    {
        var (seller, _, _) = await RegisterAsync("seller");
        var (buyer, _, _) = await RegisterAsync("buyer");
        await SetContactAsync(seller, "seller@contact.example", "seller@login.example");
        await SetContactAsync(buyer, "buyer@contact.example", "buyer@login.example");

        var negotiationId = await StartAsync(seller, buyer);
        var first = await PlaceAsync(seller, negotiationId, 1000m);
        var counter = await CounterAsync(buyer, first, 800m);
        var accept = await seller.PostAsync($"/offers/{counter}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        await AssertReads(seller, negotiationId, counter, "buyer@contact.example", "seller@contact.example", "seller@login.example", "buyer@login.example");
        await AssertReads(buyer, negotiationId, counter, "seller@contact.example", "buyer@contact.example", "seller@login.example", "buyer@login.example");

        var superseded = await seller.GetAsync($"/offers/{first}");
        var supersededJson = await superseded.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, superseded.StatusCode);
        Assert.DoesNotContain("buyer@contact.example", supersededJson);
        Assert.DoesNotContain("seller@contact.example", supersededJson);
        Assert.DoesNotContain("counterpartyContactEmail", supersededJson, StringComparison.OrdinalIgnoreCase);
        var supersededOffer = JsonSerializer.Deserialize<OfferResponse>(supersededJson, Json);
        Assert.True(supersededOffer!.IdentitySealed);
        Assert.False(supersededOffer.IncludesContactEmail);

        foreach (var client in new[] { seller, buyer })
        {
            foreach (var path in new[] { "/negotiations", "/offers" })
            {
                var listJson = await client.GetStringAsync(path);
                Assert.DoesNotContain("seller@contact.example", listJson);
                Assert.DoesNotContain("buyer@contact.example", listJson);
                Assert.DoesNotContain("counterpartyContactEmail", listJson, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task AfterAccept_ARivalNegotiationOnTheSameSingleItem_PausedByTheAccept_StaysSealed()
    {
        var (seller, _, _) = await RegisterAsync("seller-rival");
        var (buyer, _, _) = await RegisterAsync("buyer-rival");
        var (rival, _, _) = await RegisterAsync("rival");
        await SetContactAsync(seller, "seller@contact.example", "seller@login.example");
        await SetContactAsync(buyer, "buyer@contact.example", "buyer@login.example");
        await SetContactAsync(rival, "rival@contact.example", "rival@login.example");

        var listing = await CreateListingAsync(seller);
        var deal = await StartOnAsync(buyer, listing);
        var rivalNegotiation = await StartOnAsync(rival, listing);
        var rivalOffer = await PlaceAsync(seller, rivalNegotiation, 900m);
        var dealOffer = await PlaceAsync(seller, deal, 1000m);
        var accept = await buyer.PostAsync($"/offers/{dealOffer}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        var paused = await ReadNegotiationAsync(rival, rivalNegotiation);
        Assert.Equal("Paused", paused.Status);

        // The rival and the seller both read the rival's negotiation and offer:
        // neither holds a grant on it, so nothing is released to either.
        foreach (var client in new[] { rival, seller })
        {
            var negotiationJson = await client.GetStringAsync($"/negotiations/{rivalNegotiation}");
            var offerJson = await client.GetStringAsync($"/offers/{rivalOffer}");
            foreach (var json in new[] { negotiationJson, offerJson })
            {
                Assert.DoesNotContain("contact.example", json);
                Assert.DoesNotContain("login.example", json);
                Assert.DoesNotContain("counterpartyContactEmail", json, StringComparison.OrdinalIgnoreCase);
            }
            Assert.True(JsonSerializer.Deserialize<NegotiationResponse>(negotiationJson, Json)!.IdentitySealed);
            Assert.True(JsonSerializer.Deserialize<OfferResponse>(offerJson, Json)!.IdentitySealed);
        }

        // The rival is not a party to the deal: it cannot read it at all.
        Assert.Equal(HttpStatusCode.NotFound, (await rival.GetAsync($"/negotiations/{deal}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rival.GetAsync($"/offers/{dealOffer}")).StatusCode);
    }

    [Fact]
    public async Task AfterAccept_ADeletedOtherParty_LeavesTheReadSealed_AsTheAcceptAnswerDoes()
    {
        var (seller, sellerSub, _) = await RegisterAsync("seller-deleted");
        var (buyer, _, _) = await RegisterAsync("buyer-deleted");
        await SetContactAsync(seller, "seller@contact.example", "seller@login.example");
        await SetContactAsync(buyer, "buyer@contact.example", "buyer@login.example");

        var negotiationId = await StartAsync(seller, buyer);
        var offerId = await PlaceAsync(seller, negotiationId, 700m);
        var accept = await buyer.PostAsync($"/offers/{offerId}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        Assert.Equal("seller@contact.example", (await ReadNegotiationAsync(buyer, negotiationId)).CounterpartyContactEmail);

        await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == sellerSub)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));

        var negotiationJson = await buyer.GetStringAsync($"/negotiations/{negotiationId}");
        var offerJson = await buyer.GetStringAsync($"/offers/{offerId}");
        foreach (var json in new[] { negotiationJson, offerJson })
        {
            Assert.DoesNotContain("seller@contact.example", json);
            Assert.DoesNotContain("counterpartyContactEmail", json, StringComparison.OrdinalIgnoreCase);
        }
        var negotiation = JsonSerializer.Deserialize<NegotiationResponse>(negotiationJson, Json)!;
        Assert.True(negotiation.IdentitySealed);
        Assert.False(negotiation.IncludesContactEmail);
        Assert.True(JsonSerializer.Deserialize<OfferResponse>(offerJson, Json)!.IdentitySealed);
    }

    [Fact]
    public async Task AfterAccept_ALaterChangeOfContactEmail_IsWhatTheOtherPartyReads()
    {
        var (seller, _, _) = await RegisterAsync("seller-later");
        var (buyer, _, _) = await RegisterAsync("buyer-later");
        await SetContactAsync(seller, "seller@contact.example", "seller@login.example");
        await SetContactAsync(buyer, "buyer@contact.example", "buyer@login.example");

        var negotiationId = await StartAsync(seller, buyer);
        var offerId = await PlaceAsync(seller, negotiationId, 500m);
        var accept = await buyer.PostAsync($"/offers/{offerId}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        await SetContactAsync(seller, "seller-new@contact.example", "seller@login.example");

        var read = await ReadNegotiationAsync(buyer, negotiationId);
        Assert.Equal("seller-new@contact.example", read.CounterpartyContactEmail);
        Assert.DoesNotContain("seller@login.example", read.CounterpartyContactEmail);
    }

    [Fact]
    public async Task BeforeAccept_AReadHasNoContact()
    {
        var (seller, _, _) = await RegisterAsync("seller-before");
        var (buyer, _, _) = await RegisterAsync("buyer-before");
        await SetContactAsync(seller, "seller@contact.example", "seller@login.example");
        await SetContactAsync(buyer, "buyer@contact.example", "buyer@login.example");

        var negotiationId = await StartAsync(seller, buyer);
        var offerId = await PlaceAsync(seller, negotiationId, 100m);

        foreach (var client in new[] { seller, buyer })
        {
            var negotiationJson = await client.GetStringAsync($"/negotiations/{negotiationId}");
            var offerJson = await client.GetStringAsync($"/offers/{offerId}");
            Assert.DoesNotContain("contact.example", negotiationJson);
            Assert.DoesNotContain("login.example", negotiationJson);
            Assert.DoesNotContain("counterpartyContactEmail", negotiationJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("contact.example", offerJson);
            Assert.DoesNotContain("counterpartyContactEmail", offerJson, StringComparison.OrdinalIgnoreCase);
            Assert.True(JsonSerializer.Deserialize<NegotiationResponse>(negotiationJson, Json)!.IdentitySealed);
            Assert.True(JsonSerializer.Deserialize<OfferResponse>(offerJson, Json)!.IdentitySealed);
        }
    }

    private async Task AssertReads(
        HttpClient client,
        Guid negotiationId,
        Guid acceptedOfferId,
        string expectedEmail,
        string ownEmail,
        string sellerLogin,
        string buyerLogin)
    {
        var negotiation = await ReadNegotiationAsync(client, negotiationId);
        Assert.False(negotiation.IdentitySealed);
        Assert.True(negotiation.IncludesContactEmail);
        Assert.Equal(expectedEmail, negotiation.CounterpartyContactEmail);
        var offers = negotiation.Offers ?? [];
        var accepted = offers.Single(o => o.Status == "Accepted");
        Assert.False(accepted.IdentitySealed);
        Assert.Equal(expectedEmail, accepted.CounterpartyContactEmail);
        Assert.All(offers.Where(o => o.Status != "Accepted"), o =>
        {
            Assert.True(o.IdentitySealed);
            Assert.Null(o.CounterpartyContactEmail);
        });

        var offerJson = await client.GetStringAsync($"/offers/{acceptedOfferId}");
        Assert.Contains(expectedEmail, offerJson);
        Assert.DoesNotContain(ownEmail, offerJson);
        Assert.DoesNotContain(sellerLogin, offerJson);
        Assert.DoesNotContain(buyerLogin, offerJson);
        Assert.DoesNotContain("loginEmail", offerJson, StringComparison.OrdinalIgnoreCase);
        var offer = JsonSerializer.Deserialize<OfferResponse>(offerJson, Json);
        Assert.False(offer!.IdentitySealed);
        Assert.True(offer.IncludesContactEmail);
        Assert.Equal(expectedEmail, offer.CounterpartyContactEmail);
    }

    private static async Task<NegotiationResponse> ReadNegotiationAsync(HttpClient client, Guid negotiationId)
    {
        var json = await client.GetStringAsync($"/negotiations/{negotiationId}");
        Assert.DoesNotContain("login.example", json);
        Assert.DoesNotContain("loginEmail", json, StringComparison.OrdinalIgnoreCase);
        return JsonSerializer.Deserialize<NegotiationResponse>(json, Json)!;
    }

    private async Task<(HttpClient Client, string Sub, string ApiKey)> RegisterAsync(string suffix)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"participant-{suffix}-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return (client, participant.Sub, participant.ApiKey);
    }

    private static async Task SetContactAsync(HttpClient client, string contactEmail, string loginEmail)
    {
        var response = await client.PatchAsJsonAsync("/profile", new UpdateProfileRequest
        {
            ContactEmail = contactEmail,
            LoginEmail = loginEmail
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> StartAsync(HttpClient seller, HttpClient buyer)
        => await StartOnAsync(buyer, await CreateListingAsync(seller));

    private static async Task<Guid> CreateListingAsync(HttpClient seller)
    {
        var artifactResponse = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Test Item", Description = "A negotiable item" }],
            Intent = "sell"
        });
        Assert.Equal(HttpStatusCode.Created, artifactResponse.StatusCode);
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();
        return artifact!.Id;
    }

    private static async Task<Guid> StartOnAsync(HttpClient buyer, Guid listing)
    {
        var start = await NegotiationStartHelper.StartAsync(buyer, listing, "buy");
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();
        return negotiation!.Id;
    }

    private static async Task<Guid> PlaceAsync(HttpClient client, Guid negotiationId, decimal amount)
    {
        var response = await client.PostAsJsonAsync($"/negotiations/{negotiationId}/offers",
            new CreateOfferRequest { Amount = amount, Currency = "USD" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var offer = await response.Content.ReadFromJsonAsync<OfferResponse>();
        return offer!.Id;
    }

    private static async Task<Guid> CounterAsync(HttpClient client, Guid offerId, decimal amount)
    {
        var response = await client.PostAsJsonAsync($"/offers/{offerId}/counter",
            new CounterOfferRequest { Amount = amount, Currency = "USD" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var offer = await response.Content.ReadFromJsonAsync<OfferResponse>();
        return offer!.Id;
    }
}
