using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>T24: a report hides the reporter, a suspension shows its reason and leaves search, and a block stops a start.</summary>
[Collection("WebAppTests")]
public class ReportBlockTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public ReportBlockTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task AReport_DoesNotNameTheReporter()
    {
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        var listingId = await ListAsync(seller.Client, "Reported item");
        var filed = await buyer.Client.PostAsJsonAsync("/reports", new { subjectKind = "listing", subjectId = listingId.ToString(), reason = "Not as described" });
        var body = await filed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, filed.StatusCode);
        Assert.DoesNotContain(buyer.Sub, body);
        Assert.DoesNotContain("reporter", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ASuspendedAccount_IsToldTheReason_AndLeavesSearch()
    {
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        var word = "qxsuspend" + Guid.NewGuid().ToString("N")[..8];
        await ListAsync(seller.Client, word);
        var found = await buyer.Client.GetAsync("/search/artifacts?q=" + word);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Contains(word, await found.Content.ReadAsStringAsync());

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            var participant = await db.Participants.SingleAsync(p => p.Sub == seller.Sub);
            participant.Suspend("Listings were not as described.", DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }
        CallerCheck.Forget(seller.Key);

        var refused = await seller.Client.GetAsync("/artifacts");
        var refusedBody = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, refused.StatusCode + " " + refusedBody);
        Assert.Contains("not as described", refusedBody);

        var gone = await buyer.Client.GetAsync("/search/artifacts?q=" + word);
        Assert.Equal(0, (await Json(gone)).GetProperty("results").GetArrayLength());
    }

    [Fact]
    public async Task ABlock_StopsANegotiationFromStarting()
    {
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        var listingId = await ListAsync(seller.Client, "Blocked item");
        Assert.Equal(HttpStatusCode.OK, (await seller.Client.PostAsJsonAsync("/blocks", new { participantId = buyer.Sub })).StatusCode);
        var start = await NegotiationStartHelper.StartAsync(buyer.Client, listingId, "buy");
        Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
    }

    private async Task<Guid> ListAsync(HttpClient client, string name)
    {
        var listing = await client.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = name, Description = "Listed" }],
            Intent = "sell"
        });
        Assert.Equal(HttpStatusCode.Created, listing.StatusCode);
        return (await Json(listing)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<Party> PartyAsync()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = $"r-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return new Party(client, participant.Sub, participant.ApiKey);
    }

    private sealed record Party(HttpClient Client, string Sub, string Key);
}
