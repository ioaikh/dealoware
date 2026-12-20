using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;

namespace Dealoware.Api.Tests;

/// <summary>T23: a prohibited term holds a listing, and a photo is hidden until the check passes.</summary>
[Collection("WebAppTests")]
public class PhotoListingTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public PhotoListingTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task AProhibitedTerm_HoldsTheListing_AndACategoryBlocksIt()
    {
        var owner = await ClientAsync();
        var held = await owner.PostAsJsonAsync("/artifacts", Listing("A stolen bicycle"));
        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        Assert.Equal("Held", (await Json(held)).GetProperty("status").GetString());

        var blocked = await owner.PostAsJsonAsync("/artifacts", Listing("Weapons for sale"));
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
    }

    [Fact]
    public async Task APassedPhoto_CanBeRead_AndAContactInTheFile_Cannot()
    {
        var owner = await ClientAsync();
        var created = await owner.PostAsJsonAsync("/artifacts", Listing("Plain camera"));
        var id = (await Json(created)).GetProperty("id").GetGuid();

        var grant = await owner.PostAsync($"/artifacts/{id}/photos", null);
        Assert.Equal(HttpStatusCode.Created, grant.StatusCode);
        var granted = await Json(grant);
        var photoId = granted.GetProperty("id").GetGuid();
        var token = granted.GetProperty("uploadToken").GetString()!;

        var png = TinyPng();
        using var passed = new HttpRequestMessage(HttpMethod.Put, $"/artifacts/{id}/photos/{photoId}")
        {
            Content = new ByteArrayContent(png)
        };
        passed.Headers.Add("X-Dealoware-Upload", token);
        var uploaded = await owner.SendAsync(passed);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        Assert.Equal("passed", (await Json(uploaded)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/artifacts/{id}/photos/{photoId}")).StatusCode);

        var second = await Json(await owner.PostAsync($"/artifacts/{id}/photos", null));
        var planted = png.Concat(Encoding.ASCII.GetBytes(" contact owner@example.test")).ToArray();
        using var held = new HttpRequestMessage(HttpMethod.Put, $"/artifacts/{id}/photos/{second.GetProperty("id").GetGuid()}")
        {
            Content = new ByteArrayContent(planted)
        };
        held.Headers.Add("X-Dealoware-Upload", second.GetProperty("uploadToken").GetString()!);
        var hidden = await owner.SendAsync(held);
        Assert.Equal("hold", (await Json(hidden)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/artifacts/{id}/photos/{second.GetProperty("id").GetGuid()}")).StatusCode);
    }

    private static byte[] TinyPng()
        => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static CreateArtifactRequest Listing(string name) => new()
    {
        Entities = [new CreateSubjectEntityDto { Name = name, Description = "Listed" }],
        Intent = "sell"
    };

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = $"p-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return client;
    }
}
