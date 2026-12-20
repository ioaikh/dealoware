using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Dealoware.Api.Events;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19 (X10, S7): the Stage 1 exit run. No step is done by hand.
/// Two test participants, a listing, search without an owner id, offer, counter,
/// accept, both read the other's contact, a callback receives the signed deal,
/// and a second negotiation is paused and then closed when the listing is completed.
/// It also checks again the requirements no later task rebuilds.
/// </summary>
[Collection("WebAppTests")]
public class Stage1ExitRun
{
    private const string SellerContact = "seller-stage1@contact.test";
    private const string BuyerContact = "buyer-stage1@contact.test";
    private const string OtherContact = "other-stage1@contact.test";
    private const string CallbackUrl = "https://example.com/stage1-exit";

    private readonly IsolatedWebApplicationFactory _factory;
    private readonly ITestOutputHelper _output;

    public Stage1ExitRun(IsolatedWebApplicationFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    [Fact]
    public async Task ACompleteDeal_ThroughTheEngine()
    {
        var probe = new RecordingProbe();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(ICallbackProbe)).ToList())
                services.Remove(descriptor);
            services.AddSingleton<ICallbackProbe>(probe);
        }));

        var word = "qxstage1" + Guid.NewGuid().ToString("N")[..8];
        var seller = await ClientAsync(host, "seller");
        var buyer = await ClientAsync(host, "buyer");
        var other = await ClientAsync(host, "other");
        await PatchContact(seller, SellerContact);
        await PatchContact(buyer, BuyerContact);
        await PatchContact(other, OtherContact);

        var listed = await Send(seller, "list", HttpStatusCode.Created, client => client.PostAsJsonAsync("/artifacts", new CreateArtifactRequest
        {
            Entities =
            [
                new CreateSubjectEntityDto
                {
                    Name = word,
                    Description = "A lamp for the stage 1 exit run",
                    Properties = [new CreatePropertyDto { Name = "color", Type = "text", Value = "brass" }],
                    Facts = ["stands on a table"]
                }
            ],
            Intent = "sell",
            Values = [new CreateValueDto { Amount = 40m, Currency = "USD" }],
            Locations = ["front room"],
            TimePeriods = [new CreateTimePeriodDto { Start = DateTimeOffset.UtcNow, End = DateTimeOffset.UtcNow.AddDays(7) }],
            Category = "goods",
            Location = new CreateLocationDto { State = "NY", City = "Albany", Zip = "12207" }
        }));
        var listingId = Json(listed).GetProperty("id").GetGuid();
        Pass("LST-1 listing created with subject, intent, value, location and time");

        var found = await Send(buyer, "search", HttpStatusCode.OK, client => client.GetAsync("/search/artifacts?q=" + word));
        var results = Json(found).GetProperty("results");
        Assert.True(results.GetArrayLength() >= 1, found);
        Assert.Equal(listingId, results[0].GetProperty("id").GetGuid());
        Assert.DoesNotContain("ownerParticipantId", found, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SellerContact, found, StringComparison.OrdinalIgnoreCase);
        Pass("DSC-7 search found the listing and did not reveal the owner");

        var secondStart = await Send(other, "second start", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync("/negotiations", new { artifactId = listingId, callerIntent = "buy" }));
        var secondId = Json(secondStart).GetProperty("id").GetGuid();

        var started = await Send(buyer, "start", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync("/negotiations", new { artifactId = listingId, callerIntent = "buy" }));
        var startJson = Json(started);
        var negotiationId = startJson.GetProperty("id").GetGuid();
        Assert.Equal(listingId, startJson.GetProperty("artifactId").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(startJson.GetProperty("partyAParticipantId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(startJson.GetProperty("partyBParticipantId").GetString()));
        Assert.DoesNotContain(SellerContact, started, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(BuyerContact, started, StringComparison.OrdinalIgnoreCase);
        Assert.True(startJson.GetProperty("identitySealed").GetBoolean());
        Pass("NEG-3 start from the listing, without an owner id, and sealed");

        var placed = await Send(seller, "place", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync($"/negotiations/{negotiationId}/offers", new { amount = 40m, currency = "USD", terms = "Net 30" }));
        var offerId = Json(placed).GetProperty("id").GetGuid();
        var makerAccept = await seller.PostAsync($"/offers/{offerId}/accept", null);
        Assert.Equal(HttpStatusCode.NotFound, makerAccept.StatusCode);
        Pass("NEG-4 the maker cannot accept their own offer");

        var countered = await Send(buyer, "counter", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync($"/offers/{offerId}/counter", new { amount = 35m, currency = "USD", terms = "Net 15" }));
        var counterId = Json(countered).GetProperty("id").GetGuid();

        var otherOffer = await Send(other, "other offer", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync($"/negotiations/{secondId}/offers", new { amount = 10m, currency = "USD", terms = "Cash" }));
        var declined = await Send(seller, "decline", HttpStatusCode.OK, client =>
            client.PostAsync($"/offers/{Json(otherOffer).GetProperty("id").GetGuid()}/decline", null));
        Assert.Equal("Declined", Json(declined).GetProperty("status").GetString());
        Pass("NEG-4 place, counter, decline");

        var strategy = await Send(seller, "strategy", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync("/strategies", new { name = "Exit", strategyBody = "Do not go below 30" }));
        var strategyId = Json(strategy).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync($"/strategies/{strategyId}")).StatusCode);
        Pass("AST-1 only the owner reads the strategy");

        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync("/chat")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.PostAsync("/checkout", null)).StatusCode);
        Pass("AST-14 no chat, CON-6 no checkout");

        var added = await Send(seller, "callback", HttpStatusCode.Created, client =>
            client.PostAsJsonAsync("/callbacks", new { url = CallbackUrl }));
        var addedJson = Json(added);
        probe.Answer = addedJson.GetProperty("challenge").GetString();
        await Send(seller, "prove", HttpStatusCode.OK, client =>
            client.PostAsync($"/callbacks/{addedJson.GetProperty("id").GetGuid()}/prove", null));

        var before = await Deliver(host, probe);
        Assert.True(before > 0, "events before accept were not delivered");
        Assert.DoesNotContain(probe.Posts, body =>
            body.Contains(SellerContact, StringComparison.OrdinalIgnoreCase)
            || body.Contains(BuyerContact, StringComparison.OrdinalIgnoreCase));
        Pass("S7 events before accept carry no contact");

        await Send(seller, "accept", HttpStatusCode.OK, client => client.PostAsync($"/offers/{counterId}/accept", null));
        var sellerRead = await Send(seller, "seller read", HttpStatusCode.OK, client => client.GetAsync($"/negotiations/{negotiationId}"));
        var buyerRead = await Send(buyer, "buyer read", HttpStatusCode.OK, client => client.GetAsync($"/negotiations/{negotiationId}"));
        Assert.Contains(BuyerContact, sellerRead, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SellerContact, buyerRead, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("loginEmail", sellerRead, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("loginEmail", buyerRead, StringComparison.OrdinalIgnoreCase);
        Pass("both parties read the other's contact");

        probe.Posts.Clear();
        var after = await Deliver(host, probe);
        Assert.True(after > 0, "the deal was not delivered");
        Assert.Contains(probe.Posts, body =>
            body.Contains(SellerContact, StringComparison.OrdinalIgnoreCase)
            && body.Contains(BuyerContact, StringComparison.OrdinalIgnoreCase)
            && body.Contains("signature", StringComparison.OrdinalIgnoreCase)
            && !body.Contains(CallbackUrl, StringComparison.OrdinalIgnoreCase));
        Pass("the callback received the signed deal, without the callback address");

        var paused = await Send(other, "paused read", HttpStatusCode.OK, client => client.GetAsync($"/negotiations/{secondId}"));
        Assert.Equal("Paused", Json(paused).GetProperty("status").GetString());
        await Send(seller, "complete", HttpStatusCode.OK, client => client.PostAsync($"/artifacts/{listingId}/complete", null));
        var closed = await Send(other, "closed read", HttpStatusCode.OK, client => client.GetAsync($"/negotiations/{secondId}"));
        Assert.Equal("Closed", Json(closed).GetProperty("status").GetString());
        var stillAgreed = await seller.PostAsync($"/negotiations/{negotiationId}/close", null);
        Assert.Equal(HttpStatusCode.Conflict, stillAgreed.StatusCode);
        Pass("NEG-6 the second negotiation was paused, then closed; the agreed one cannot be closed");
    }

    private void Pass(string step) => _output.WriteLine("pass: " + step);

    private static async Task<int> Deliver(WebApplicationFactory<Program> host, RecordingProbe probe)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        return await EventDeliveryPass.RunAsync(db, probe, DateTimeOffset.UtcNow);
    }

    private static async Task<string> Send(HttpClient client, string step, HttpStatusCode expected, Func<HttpClient, Task<HttpResponseMessage>> call)
    {
        using var response = await call(client);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{step}: {(int)response.StatusCode} {body}");
        return body;
    }

    private static JsonElement Json(string body) => JsonDocument.Parse(body).RootElement;

    private static async Task PatchContact(HttpClient client, string email)
    {
        using var response = await client.PatchAsJsonAsync("/profile", new { contactEmail = email });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> host, string name)
    {
        var client = host.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"{name}-{Guid.NewGuid():N}" });
        var participant = await response.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return client;
    }

    private sealed class RecordingProbe : ICallbackProbe
    {
        public string? Answer { get; set; }

        public List<string> Posts { get; } = [];

        public Task<string?> GetAsync(Uri url, IPAddress address, CancellationToken cancellationToken = default)
            => Task.FromResult(Answer);

        public Task<int?> PostAsync(Uri url, IPAddress address, string body, string signature, string keyId, CancellationToken cancellationToken = default)
        {
            Posts.Add(body);
            return Task.FromResult<int?>(200);
        }
    }
}
