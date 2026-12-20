using System.Net;
using System.Net.Http.Json;
using Dealoware.Api.Negotiations;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// T15: paged lists, withdraw, terms checks, the open-offer slot, and expiry
/// that does not run when a list is read.
/// </summary>
[Collection("WebAppTests")]
public class PartyListTermsWithdrawTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public PartyListTermsWithdrawTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Terms_OverTheLengthOrWithContact_AreRefused_AndOrdinaryTermsAreKept()
    {
        var (seller, buyer, negotiation) = await OpenNegotiationAsync();
        var tooLong = new string('a', OfferTerms.MaxLength + 1);

        foreach (var terms in new[] { tooLong, "write me at seller@contact.example", "see https://example.com/deal", "call 555-123-4567" })
        {
            var refused = await seller.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
                new CreateOfferRequest { Amount = 10m, Currency = "USD", Terms = terms });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        var kept = await seller.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 10m, Currency = "USD", Terms = "Net 30, inspection on delivery" });
        Assert.Equal(HttpStatusCode.Created, kept.StatusCode);
        var offer = await kept.Content.ReadFromJsonAsync<OfferResponse>();
        Assert.Equal("Net 30, inspection on delivery", offer!.Terms);

        var again = await seller.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 11m, Currency = "USD" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task Withdraw_IsTheMakers_AndFreesThePlaceForAnotherOffer()
    {
        var (seller, buyer, negotiation) = await OpenNegotiationAsync();
        var placed = await seller.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 40m, Currency = "USD" });
        var offer = (await placed.Content.ReadFromJsonAsync<OfferResponse>())!;

        var buyerWithdraw = await buyer.PostAsync($"/offers/{offer.Id}/withdraw", null);
        Assert.Equal(HttpStatusCode.NotFound, buyerWithdraw.StatusCode);

        var withdrawn = await seller.PostAsync($"/offers/{offer.Id}/withdraw", null);
        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        Assert.Equal("Withdrawn", (await withdrawn.Content.ReadFromJsonAsync<OfferResponse>())!.Status);

        var again = await seller.PostAsync($"/offers/{offer.Id}/withdraw", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var next = await seller.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 41m, Currency = "USD" });
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [Fact]
    public async Task Lists_ArePages_FilteredByStatus_AndAReadDoesNotExpire()
    {
        var (seller, buyer, negotiation) = await OpenNegotiationAsync();
        await seller.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 15m, Currency = "USD" });

        var openPage = await buyer.GetFromJsonAsync<PartyListResponse<NegotiationResponse>>("/negotiations?status=Open&limit=10");
        Assert.Contains(openPage!.Items, n => n.Id == negotiation);
        Assert.Null(openPage.NextCursor);

        var agreedPage = await buyer.GetFromJsonAsync<PartyListResponse<NegotiationResponse>>("/negotiations?status=Agreed");
        Assert.DoesNotContain(agreedPage!.Items, n => n.Id == negotiation);

        var bad = await buyer.GetAsync("/negotiations?status=nope");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var badCursor = await buyer.GetAsync("/negotiations?cursor=not-a-cursor");
        Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);

        await SetEndsAtAsync(negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
        var before = await VersionAsync(negotiation);
        var list = await buyer.GetAsync("/negotiations");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(before, await VersionAsync(negotiation));

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var ended = await NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow);
        Assert.True(ended >= 1);
        Assert.Equal(NegotiationStatus.Expired, await StatusAsync(negotiation));
    }

    private async Task<(HttpClient Seller, HttpClient Buyer, Guid NegotiationId)> OpenNegotiationAsync()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        var artifact = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Item", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var start = await NegotiationStartHelper.StartAsync(buyer, created!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();
        return (seller, buyer, negotiation!.Id);
    }

    private async Task<HttpClient> ClientAsync(string name)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"{name}-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return client;
    }

    private async Task SetEndsAtAsync(Guid id, DateTimeOffset endsAt)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await db.Negotiations.Where(n => n.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, endsAt));
    }

    private async Task<uint> VersionAsync(Guid id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        return await db.Negotiations.Where(n => n.Id == id).Select(n => n.Version).SingleAsync();
    }

    private async Task<NegotiationStatus> StatusAsync(Guid id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        return await db.Negotiations.Where(n => n.Id == id).Select(n => n.Status).SingleAsync();
    }
}
