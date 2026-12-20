using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20: the Platform creates participants and bots, sets the verified mark,
/// issues a pass only for a signed-in user, and open sign-up stays on until it is switched off.
/// </summary>
[Collection("WebAppTests")]
public class PlatformCallerTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public PlatformCallerTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task OpenSignUp_StaysOn_UntilItIsSwitchedOff()
    {
        var client = _factory.CreateClient();
        var open = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "open-" + Guid.NewGuid().ToString("N") });
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);

        await using var hosted = Host();
        var closed = await hosted.CreateClient().PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "closed" });
        Assert.Equal(HttpStatusCode.Forbidden, closed.StatusCode);
    }

    [Fact]
    public async Task ThePlatform_CreatesAParticipant_AndAVerifiedEmailIsRequiredToStart()
    {
        await using var hosted = Host();
        var platform = Platform(hosted);
        var seller = await Create(platform, "seller@verified.test");
        var buyer = await Create(platform, "buyer@verified.test");

        using var sellerClient = KeyClient(hosted, seller.Key);
        var artifact = await sellerClient.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Verified lamp", Description = "Listed" }],
            Intent = "sell"
        });
        Assert.Equal(HttpStatusCode.Created, artifact.StatusCode);
        var listingId = (await artifact.Content.ReadFromJsonAsync<ArtifactResponse>())!.Id;

        using var buyerClient = KeyClient(hosted, buyer.Key);
        var refused = await buyerClient.PostAsJsonAsync("/negotiations", new { artifactId = listingId, callerIntent = "buy" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        await Verify(platform, seller.Sub, "seller@verified.test");
        await Verify(platform, buyer.Sub, "buyer@verified.test");
        var started = await buyerClient.PostAsJsonAsync("/negotiations", new { artifactId = listingId, callerIntent = "buy" });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
    }

    [Fact]
    public async Task AnAssistantKey_IsRefused_ExceptAtTheDoorway_AndAPassActsForTheUser()
    {
        await using var hosted = Host();
        var platform = Platform(hosted);
        var owner = await Create(platform, null);
        var bot = await platform.PostAsJsonAsync($"/platform/participants/{owner.Sub}/bots", new { name = "Helper", scope = "assistant" });
        Assert.Equal(HttpStatusCode.Created, bot.StatusCode);
        var botJson = await Json(bot);
        var assistantKey = botJson.GetProperty("apiKey").GetString()!;

        using var assistant = KeyClient(hosted, assistantKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.GetAsync("/artifacts")).StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await assistant.GetAsync("/assistant/capabilities")).StatusCode);

        using var ownerClient = KeyClient(hosted, owner.Key);
        var full = await ownerClient.GetAsync("/artifacts");
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);

        var passRequest = new HttpRequestMessage(HttpMethod.Post, "/platform/passes");
        passRequest.Headers.TryAddWithoutValidation("Authorization", "Platform platform-test-key");
        passRequest.Headers.TryAddWithoutValidation("X-Dealoware-User", "ApiKey " + owner.Key);
        var pass = await platform.SendAsync(passRequest);
        Assert.Equal(HttpStatusCode.OK, pass.StatusCode);
        var token = (await Json(pass)).GetProperty("token").GetString();
        using var passed = hosted.CreateClient();
        passed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + token);
        Assert.Equal(HttpStatusCode.OK, (await passed.GetAsync("/artifacts")).StatusCode);

        var events = await platform.GetAsync("/platform/events");
        Assert.Equal(HttpStatusCode.OK, events.StatusCode);
    }

    [Fact]
    public async Task CancellingOneBot_LeavesTheOther()
    {
        await using var hosted = Host();
        var platform = Platform(hosted);
        var owner = await Create(platform, null);
        var first = await Bot(platform, owner.Sub, "One", "full");
        var second = await Bot(platform, owner.Sub, "Two", "full");
        var cancel = await platform.PostAsync($"/platform/bots/{first.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        using var gone = KeyClient(hosted, first.Key);
        using var stays = KeyClient(hosted, second.Key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await gone.GetAsync("/artifacts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stays.GetAsync("/artifacts")).StatusCode);
    }

    private WebApplicationFactory<Program> Host()
        => _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Platform:Key", "platform-test-key");
            builder.UseSetting("Platform:OpenSignUp", "false");
        });

    private static HttpClient Platform(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Platform platform-test-key");
        return client;
    }

    private static HttpClient KeyClient(WebApplicationFactory<Program> host, string key)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "ApiKey " + key);
        return client;
    }

    private static async Task<(string Sub, string Key)> Create(HttpClient platform, string? email)
    {
        var response = await platform.PostAsJsonAsync("/platform/participants", new { displayName = "P", contactEmail = email });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await Json(response);
        return (json.GetProperty("sub").GetString()!, json.GetProperty("apiKey").GetString()!);
    }

    private static async Task Verify(HttpClient platform, string sub, string email)
    {
        var response = await platform.PostAsJsonAsync($"/platform/participants/{sub}/verify", new { contactEmail = email });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<(Guid Id, string Key)> Bot(HttpClient platform, string sub, string name, string scope)
    {
        var response = await platform.PostAsJsonAsync($"/platform/participants/{sub}/bots", new { name, scope });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await Json(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("apiKey").GetString()!);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
}
