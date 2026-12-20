using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>T22: the doorway places real offers, refuses what the guardrails forbid, and waits for the owner to accept.</summary>
[Collection("WebAppTests")]
public class DoorwayActionTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DoorwayActionTests(IsolatedWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task ADoorwayPlace_StoresTheOffer_AndReturnsNoNameOrEmail()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var negotiationId = await OpenNegotiationAsync(seller.Client, buyer.Client);

        var placed = await InvokeAsync(seller.Client, "create_offer", new Dictionary<string, object?>
        {
            ["negotiationId"] = negotiationId.ToString(),
            ["amount"] = "90",
            ["currency"] = "USD",
            ["terms"] = "as listed"
        });
        var body = await placed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, placed.StatusCode);
        Assert.DoesNotContain("@", body);
        Assert.DoesNotContain(seller.Name, body);
        Assert.DoesNotContain(buyer.Name, body);
        var tool = Json(body).GetProperty("toolResult");
        Assert.True(tool.GetProperty("success").GetBoolean());

        var read = await seller.Client.GetAsync("/offers");
        Assert.Equal("Open", (await Json(read)).GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnAmountBelowTheFloor_IsRefused_AndNothingChanges()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var negotiationId = await OpenNegotiationAsync(seller.Client, buyer.Client);
        var strategy = await seller.Client.PostAsJsonAsync("/strategies", new
        {
            name = "Floor",
            guardrails = new { lowestValue = 80m, highestValue = 200m, valueCurrency = "USD" }
        });
        var strategyId = (await Json(strategy)).GetProperty("id").GetGuid();
        var listingId = (await Json(await seller.Client.GetAsync($"/negotiations/{negotiationId}"))).GetProperty("artifactId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await seller.Client.PostAsJsonAsync($"/strategies/{strategyId}/attachments", new { artifactId = listingId })).StatusCode);

        var refused = await InvokeAsync(seller.Client, "create_offer", new Dictionary<string, object?>
        {
            ["negotiationId"] = negotiationId.ToString(),
            ["amount"] = "50",
            ["currency"] = "USD",
            ["terms"] = "as listed"
        });
        var tool = (await Json(refused)).GetProperty("toolResult");
        Assert.False(tool.GetProperty("success").GetBoolean());

        var read = await seller.Client.GetAsync("/offers");
        Assert.Equal(0, (await Json(read)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ADoorwayAccept_Waits_AndTheOwnerApprovesIt()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var negotiationId = await OpenNegotiationAsync(seller.Client, buyer.Client);
        var offer = await seller.Client.PostAsJsonAsync($"/negotiations/{negotiationId}/offers", new { amount = 40m, currency = "USD", terms = "as listed" });
        var offerId = (await Json(offer)).GetProperty("id").GetGuid();

        var waiting = await InvokeAsync(buyer.Client, "accept_offer", new Dictionary<string, object?>
        {
            ["offerId"] = offerId.ToString()
        });
        var tool = (await Json(waiting)).GetProperty("toolResult");
        Assert.True(tool.GetProperty("success").GetBoolean());
        var waitingId = tool.GetProperty("allowedFields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "waitingId").GetProperty("value").GetGuid();
        Assert.Equal("Open", (await Json(await buyer.Client.GetAsync($"/offers/{offerId}"))).GetProperty("status").GetString());

        var approved = await buyer.Client.PostAsync($"/assistant/waiting/{waitingId}/approve", null);
        var approvedBody = await approved.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.DoesNotContain("@", approvedBody);
        Assert.DoesNotContain(seller.Name, approvedBody);
        Assert.Equal("Accepted", (await Json(await buyer.Client.GetAsync($"/offers/{offerId}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task TheDoorwayLimit_StopsTheNextAction()
    {
        await SetAsync(DoorwayToolExecutorKey, "1");
        try
        {
            var caller = await PartyAsync("caller");
            var first = await InvokeAsync(caller.Client, "get_profile", null);
            Assert.True((await Json(first)).GetProperty("toolResult").GetProperty("success").GetBoolean());
            var second = await InvokeAsync(caller.Client, "get_profile", null);
            Assert.False((await Json(second)).GetProperty("toolResult").GetProperty("success").GetBoolean());
        }
        finally
        {
            await ClearAsync(DoorwayToolExecutorKey);
        }
    }

    [Fact]
    public async Task RepeatingAmounts_StopTheDoorway()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var negotiationId = await OpenNegotiationAsync(seller.Client, buyer.Client);

        var first = Tool(await Json(await CounterOrPlace(seller.Client, "create_offer", negotiationId, null, "60")));
        var second = Tool(await Json(await CounterOrPlace(buyer.Client, "counter_offer", negotiationId, OfferId(first), "70")));
        var third = Tool(await Json(await CounterOrPlace(seller.Client, "counter_offer", negotiationId, OfferId(second), "60")));
        var fourth = Tool(await Json(await CounterOrPlace(buyer.Client, "counter_offer", negotiationId, OfferId(third), "70")));
        Assert.True(fourth.GetProperty("success").GetBoolean());

        var stopped = Tool(await Json(await CounterOrPlace(seller.Client, "counter_offer", negotiationId, OfferId(fourth), "60")));
        Assert.False(stopped.GetProperty("success").GetBoolean());
    }

    private const string DoorwayToolExecutorKey = "doorway-actions-per-day";

    private async Task<Guid> OpenNegotiationAsync(HttpClient seller, HttpClient buyer)
    {
        var listing = await seller.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities = [new CreateSubjectEntityDto { Name = "Doorway item", Description = "Listed" }],
            Intent = "sell"
        });
        var listingId = (await listing.Content.ReadFromJsonAsync<ArtifactResponse>())!.Id;
        var start = await NegotiationStartHelper.StartAsync(buyer, listingId, "buy");
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        return (await Json(start)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> CounterOrPlace(HttpClient client, string tool, Guid negotiationId, Guid? offerId, string amount)
        => InvokeAsync(client, tool, new Dictionary<string, object?>
        {
            ["negotiationId"] = negotiationId.ToString(),
            ["offerId"] = offerId?.ToString(),
            ["amount"] = amount,
            ["currency"] = "USD",
            ["terms"] = "as listed"
        });

    private static async Task<HttpResponseMessage> InvokeAsync(HttpClient client, string tool, Dictionary<string, object?>? parameters)
        => await client.PostAsJsonAsync("/assistant/invoke", new { toolName = tool, toolParameters = parameters });

    private static Guid OfferId(JsonElement tool)
        => tool.GetProperty("allowedFields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "offerId").GetProperty("value").GetGuid();

    private static JsonElement Tool(JsonElement body) => body.GetProperty("toolResult");

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => Json(await response.Content.ReadAsStringAsync());

    private static JsonElement Json(string body)
        => JsonDocument.Parse(body).RootElement;

    private async Task SetAsync(string key, string value)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var row = await db.EngineSettings.SingleOrDefaultAsync(s => s.Key == key);
        if (row is null)
            db.EngineSettings.Add(EngineSetting.Create(Guid.NewGuid(), key, value, DateTimeOffset.UtcNow));
        else
            row.Edit(value, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
    }

    private async Task ClearAsync(string key)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
    }

    private async Task<Party> PartyAsync(string name)
    {
        var client = _factory.CreateClient();
        var display = $"{name}-{Guid.NewGuid():N}";
        var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = display });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return new Party(client, display);
    }

    private sealed record Party(HttpClient Client, string Name);
}
