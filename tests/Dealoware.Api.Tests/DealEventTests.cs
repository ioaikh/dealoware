using System.Net;
using System.Net.Http.Json;
using Dealoware.Api.Events;
using Dealoware.Api.Negotiations;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>T17: a place records an event with no contact, and an accept stores a signed deal.</summary>
[Collection("WebAppTests")]
public class DealEventTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DealEventTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Place_RecordsAnEvent_WithNoContactEmail()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        await seller.PatchAsJsonAsync("/profile", new { contactEmail = "seller@contact.example" });
        var artifact = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Item", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var start = await NegotiationStartHelper.StartAsync(buyer, created!.Id, "buy");
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();
        var placed = await seller.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 20m, Currency = "USD", Terms = "Net 30" });
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var events = await db.EngineEvents.AsNoTracking().Where(e => e.NegotiationId == negotiation.Id).ToListAsync();
        Assert.Contains(events, e => e.Type == "negotiation-started");
        Assert.Contains(events, e => e.Type == "offer-placed");
        var json = System.Text.Json.JsonSerializer.Serialize(events);
        Assert.DoesNotContain("seller@contact.example", json);
    }

    [Fact]
    public async Task Accept_StoresASignedDeal_WithoutACallbackAddress()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        await seller.PatchAsJsonAsync("/profile", new { contactEmail = "seller@contact.example" });
        await buyer.PatchAsJsonAsync("/profile", new { contactEmail = "buyer@contact.example" });
        var artifact = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Item", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var start = await NegotiationStartHelper.StartAsync(buyer, created!.Id, "buy");
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();
        var placed = await seller.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 20m, Currency = "USD", Terms = "Net 30" });
        var offer = await placed.Content.ReadFromJsonAsync<OfferResponse>();
        var accepted = await buyer.PostAsync($"/offers/{offer!.Id}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var deal = await db.DealRecords.AsNoTracking().SingleAsync(d => d.NegotiationId == negotiation.Id);
        Assert.Contains("seller@contact.example", deal.Body);
        Assert.Contains("buyer@contact.example", deal.Body);
        Assert.Contains("Item", deal.Body);
        Assert.Contains("Listed", deal.Body);
        Assert.DoesNotContain("callback", deal.Body, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(deal.Signature));
        var types = await db.EngineEvents.AsNoTracking().Where(e => e.NegotiationId == negotiation.Id).Select(e => e.Type).ToListAsync();
        Assert.Contains("deal", types);
    }

    [Fact]
    public async Task Remove_RecordsListingRemoved()
    {
        var seller = await ClientAsync("seller");
        var artifact = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Gone", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var removed = await seller.DeleteAsync($"/artifacts/{created!.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var types = await db.EngineEvents.AsNoTracking().Where(e => e.ArtifactId == created.Id).Select(e => e.Type).ToListAsync();
        Assert.Contains("listing-removed", types);
    }

    [Fact]
    public async Task EndingWithinADay_IsWarnedOnce()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        var artifact = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Soon", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var start = await NegotiationStartHelper.StartAsync(buyer, created!.Id, "buy");
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var when = DateTimeOffset.UtcNow.AddHours(12);
        await db.Negotiations.Where(n => n.Id == negotiation!.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, when));
        await NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow);
        await NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow);
        var warnings = await db.EngineEvents.AsNoTracking()
            .CountAsync(e => e.NegotiationId == negotiation!.Id && e.Type == "negotiation-expiring-within-24h");
        Assert.Equal(1, warnings);
    }

    [Fact]
    public async Task ALaterEvent_WaitsUntilTheEarlierOneIsDelivered()
    {
        var seller = await ClientAsync("seller");
        var buyer = await ClientAsync("buyer");
        var artifact = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Ordered", Description = "Listed" }],
            Intent = "sell"
        });
        var created = await artifact.Content.ReadFromJsonAsync<ArtifactResponse>();
        var start = await NegotiationStartHelper.StartAsync(buyer, created!.Id, "buy");
        var negotiation = await start.Content.ReadFromJsonAsync<NegotiationResponse>();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var now = DateTimeOffset.UtcNow;
        var row = await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation!.Id);
        foreach (var pending in await db.EngineEvents.Where(e => e.NegotiationId == row.Id).ToListAsync())
            pending.MarkDelivered(now);

        var (address, challenge) = CallbackAddress.Create(row.PartyAParticipantId, new Uri("https://example.com/hook"), now);
        Assert.True(address.Prove(challenge, now));
        db.CallbackAddresses.Add(address);
        var earlier = EngineEvent.Record("offer-placed", now.AddMinutes(-2), "engine", row.Id, artifactId: row.ArtifactId);
        var later = EngineEvent.Record("negotiation-closed", now.AddMinutes(-1), "engine", row.Id, artifactId: row.ArtifactId);
        db.EngineEvents.AddRange(earlier, later);
        await db.SaveChangesAsync();

        await EventDeliveryPass.RunAsync(db, new RefusingProbe(), now.AddMinutes(1));
        Assert.Equal(1, earlier.AttemptCount);
        Assert.Equal(0, later.AttemptCount);
        Assert.Null(later.DeliveredAt);
    }

    private sealed class RefusingProbe : ICallbackProbe
    {
        public Task<string?> GetAsync(Uri url, IPAddress address, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<int?> PostAsync(Uri url, IPAddress address, string body, string signature, string keyId, CancellationToken cancellationToken = default)
            => Task.FromResult<int?>(500);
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
}
