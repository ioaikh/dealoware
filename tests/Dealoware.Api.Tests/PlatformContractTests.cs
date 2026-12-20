using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Dealoware.Api.Tests;

/// <summary>
/// T25 (X13): the contract the Platform calls. The four powers, a pass, an assistant key, and events.
/// </summary>
[Collection("WebAppTests")]
public class PlatformContractTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public PlatformContractTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task TheContract_CoversTheFourPowers_ThePass_TheAssistantKey_AndEvents()
    {
        await using var hosted = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Platform:Key", "platform-test-key");
            builder.UseSetting("Platform:OpenSignUp", "false");
        });
        var platform = hosted.CreateClient();
        platform.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Platform platform-test-key");

        var created = await platform.PostAsJsonAsync("/platform/participants", new { displayName = "Contract" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await Json(created);
        var sub = body.GetProperty("sub").GetString()!;
        var key = body.GetProperty("apiKey").GetString()!;

        var verified = await platform.PostAsJsonAsync($"/platform/participants/{sub}/verify", new { contactEmail = "contract@example.test" });
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);

        var bot = await platform.PostAsJsonAsync($"/platform/participants/{sub}/bots", new { name = "Helper", scope = "assistant" });
        Assert.Equal(HttpStatusCode.Created, bot.StatusCode);
        var assistantKey = (await Json(bot)).GetProperty("apiKey").GetString()!;

        using var assistant = hosted.CreateClient();
        assistant.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "ApiKey " + assistantKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.GetAsync("/artifacts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await assistant.GetAsync("/assistant/capabilities")).StatusCode);

        using var user = hosted.CreateClient();
        user.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "ApiKey " + key);
        var pass = hosted.CreateClient();
        pass.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Platform platform-test-key");
        pass.DefaultRequestHeaders.TryAddWithoutValidation("X-Dealoware-User", "ApiKey " + key);
        var issued = await pass.PostAsync("/platform/passes", null);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);

        var standing = await platform.PutAsJsonAsync("/platform/standings", new { subjectKind = "participant", subjectId = sub, level = "Known", reasons = "Contract." });
        Assert.Equal(HttpStatusCode.OK, standing.StatusCode);
        var mine = await Json(await user.GetAsync("/standings/me"));
        Assert.Equal("Known", mine.GetProperty("level").GetString());
        Assert.False(mine.TryGetProperty("score", out _));

        var events = await platform.GetAsync("/platform/events");
        Assert.Equal(HttpStatusCode.OK, events.StatusCode);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
}
