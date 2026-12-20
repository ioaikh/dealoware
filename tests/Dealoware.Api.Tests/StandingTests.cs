using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Dealoware.Api.Tests;

/// <summary>T49: the Platform writes a standing, a bot cannot outrank its owner, and feedback is private.</summary>
[Collection("WebAppTests")]
public class StandingTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StandingTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task ANewParticipant_ReadsNew_AndNotAScore()
    {
        var client = await ClientAsync();
        var mine = await client.GetAsync("/standings/me");
        var body = await mine.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal("New", (await Json(mine)).GetProperty("level").GetString());
        Assert.DoesNotContain("score", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ABot_CannotStandHigherThanItsParticipant()
    {
        await using var hosted = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Platform:Key", "platform-test-key");
            builder.UseSetting("Platform:OpenSignUp", "false");
        });
        var platform = hosted.CreateClient();
        platform.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Platform platform-test-key");
        var owner = await platform.PostAsJsonAsync("/platform/participants", new { displayName = "Owner" });
        var ownerSub = (await Json(owner)).GetProperty("sub").GetString();
        var bot = await platform.PostAsJsonAsync($"/platform/participants/{ownerSub}/bots", new { name = "Helper", scope = "assistant" });
        var botId = (await Json(bot)).GetProperty("id").GetGuid();

        var tooHigh = await platform.PutAsJsonAsync("/platform/standings", new { subjectKind = "bot", subjectId = botId.ToString(), level = "Trusted" });
        Assert.Equal(HttpStatusCode.Conflict, tooHigh.StatusCode);

        var same = await platform.PutAsJsonAsync("/platform/standings", new { subjectKind = "bot", subjectId = botId.ToString(), level = "New", reasons = "Starts here." });
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
    }

    [Fact]
    public async Task Feedback_IsFiledOnce_AndTheOtherPartyCannotReadIt()
    {
        var seller = await ClientAsync();
        var buyer = await ClientAsync();
        var listing = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Rated item", Description = "Listed" }],
            Intent = "sell"
        });
        var listingId = (await Json(listing)).GetProperty("id").GetGuid();
        var start = await NegotiationStartHelper.StartAsync(buyer, listingId, "buy");
        var negotiationId = (await Json(start)).GetProperty("id").GetGuid();
        var offer = await seller.PostAsJsonAsync($"/negotiations/{negotiationId}/offers", new { amount = 10m, currency = "USD", terms = "as listed" });
        var offerId = (await Json(offer)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync($"/offers/{offerId}/accept", null)).StatusCode);

        var filed = await buyer.PostAsJsonAsync($"/negotiations/{negotiationId}/feedback", new { wentThrough = true, thumb = "up" });
        Assert.Equal(HttpStatusCode.OK, filed.StatusCode);
        var again = await buyer.PostAsJsonAsync($"/negotiations/{negotiationId}/feedback", new { wentThrough = false, thumb = "down" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var sellerRead = await seller.GetAsync($"/negotiations/{negotiationId}/feedback");
        Assert.Equal(HttpStatusCode.NotFound, sellerRead.StatusCode);
        var buyerRead = await Json(await buyer.GetAsync($"/negotiations/{negotiationId}/feedback"));
        Assert.Equal("up", buyerRead.GetProperty("thumb").GetString());
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = $"s-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return client;
    }
}
