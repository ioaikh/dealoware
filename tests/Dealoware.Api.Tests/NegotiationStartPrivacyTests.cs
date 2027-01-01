using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Artifacts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §3.5 ("What no refusal holds"), §9 and E3's finish line (T12-15 to T12-17): no
/// answer of the start tells the caller anything of the owner; a start from a search result
/// works with neither side knowing the other's ID first; and the start is the one door that
/// makes a negotiation. From T67 the assistant doorway's <c>start_negotiation</c> is that same
/// start, through the code of the route.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartPrivacyTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationStartPrivacyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T12-15 ----

    [Fact]
    public async Task T12_15_NoAnswerOfTheStart_HoldsAMarkerOfAnyParticipant_AndNoRefusalHoldsTheOwnersId()
    {
        var marker = $"MarkerT12x{Guid.NewGuid():N}";
        var owner = await MarkedAsync("owner", marker);
        var buyer = await MarkedAsync("buyer", marker);
        var markers = new[] { marker, $"login-owner-{marker}", $"contact-owner-{marker}", $"login-buyer-{marker}", $"contact-buyer-{marker}" };

        var listing = await CreateIdAsync(owner.Client);
        var paused = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, paused);
        var removed = await CreateIdAsync(owner.Client);
        await RemoveOkAsync(owner.Client, removed);
        var startsAt = DateTimeOffset.UtcNow.AddDays(1);

        var refusals = new List<(string Row, string Body)>();
        async Task<string> SendAsync(string row, Task<HttpResponseMessage> sending, HttpStatusCode status)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == status, $"{row}: {(int)response.StatusCode}: {text}");
            refusals.Add((row, text));
            return text;
        }

        await SendAsync("row 2", PostJsonAsync(buyer.Client, "/negotiations",
            $$"""{ "artifactId": "{{listing}}", "callerIntent": "buy", "counterpartyParticipantId": {{JsonSerializer.Serialize(owner.Sub)}}, "counterpartyIntent": "sell" }"""),
            HttpStatusCode.BadRequest);
        await SendAsync("row 3", StartAsync(buyer.Client, listing, " "), HttpStatusCode.BadRequest);
        await SendAsync("row 4", StartAsync(buyer.Client, listing, "b\0uy"), HttpStatusCode.BadRequest);
        await SendAsync("row 5", StartAsync(buyer.Client, listing, new string('b', 51)), HttpStatusCode.BadRequest);
        await SendAsync("row 6", StartAsync(buyer.Client, listing, "buy", startsAt, startsAt), HttpStatusCode.BadRequest);
        await SendAsync("row 7", StartAsync(buyer.Client, removed), HttpStatusCode.NotFound);
        var row8 = await SendAsync("row 8", StartAsync(buyer.Client, paused), HttpStatusCode.Conflict);
        await SendAsync("row 9", StartAsync(owner.Client, listing, "buy"), HttpStatusCode.Conflict);
        await SendAsync("row 11", StartAsync(buyer.Client, listing, "lend"), HttpStatusCode.BadRequest);

        using (var created = await StartAsync(buyer.Client, listing, "buy"))
        {
            var text = await created.Content.ReadAsStringAsync();
            Assert.True(created.StatusCode == HttpStatusCode.Created, $"{(int)created.StatusCode}: {text}");
            foreach (var m in markers)
                Assert.DoesNotContain(m, text, StringComparison.OrdinalIgnoreCase);
        }

        await SendAsync("row 12", StartAsync(buyer.Client, listing, "buy"), HttpStatusCode.Conflict);

        // Row 10 comes before row 12, so the listing on which the buyer is live serves.
        await SetActiveAsync(owner.Sub, false);
        var row10 = await SendAsync("row 10", StartAsync(buyer.Client, listing), HttpStatusCode.Conflict);
        Assert.Equal(row8, row10);

        Assert.Equal(11, refusals.Count);
        foreach (var (row, body) in refusals)
        {
            foreach (var m in markers)
                Assert.False(body.Contains(m, StringComparison.OrdinalIgnoreCase), $"{row} holds a marker: {body}");
            if (row != "row 9")
                Assert.False(body.Contains(owner.Sub, StringComparison.OrdinalIgnoreCase), $"{row} holds the owner's ID: {body}");
            Assert.False(body.Contains(owner.Sub["participant:".Length..], StringComparison.OrdinalIgnoreCase), $"{row} holds the owner's ID: {body}");
        }
    }

    // ---- T12-16: from search, as GP's Stage 1 exit test runs it ----

    [Fact]
    public async Task T12_16_FromASearchResult_TheSecondParticipantStartsWithThePartnerOfItsIntent_AndTheOwnerIsPartyB()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var name = $"Searchable{Guid.NewGuid():N}";
        await CreateIdAsync(owner.Client, Body(name: name, intent: "Rent Out"));

        using var search = await searcher.Client.GetAsync($"/search/artifacts?q={name}");
        var searchText = await search.Content.ReadAsStringAsync();
        Assert.True(search.StatusCode == HttpStatusCode.OK, $"{(int)search.StatusCode}: {searchText}");
        var result = Assert.Single(JsonDocument.Parse(searchText).RootElement.GetProperty("results").EnumerateArray());

        // The result holds no owner: the searcher does not learn the owner's ID.
        Assert.DoesNotContain(owner.Sub, searchText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(owner.Sub["participant:".Length..], searchText, StringComparison.OrdinalIgnoreCase);
        var listing = result.GetProperty("id").GetGuid();
        var intent = result.GetProperty("intent").GetString()!;
        var partner = Dealoware.Domain.Negotiations.IntentComplement.PartnersOf(intent)[0];

        using var response = await StartAsync(searcher.Client, listing, partner);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(searcher.Sub, body.GetProperty("partyAParticipantId").GetString());
        Assert.Equal(owner.Sub, body.GetProperty("partyBParticipantId").GetString());
        Assert.Equal("rent", body.GetProperty("partyAIntent").GetString());
        Assert.Equal("rent out", body.GetProperty("partyBIntent").GetString());

        // The owner, who was never given the searcher's ID, sees the negotiation in their list.
        using var mine = await owner.Client.GetAsync("/negotiations");
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var listed = Assert.Single((await JsonAsync(mine)).GetProperty("items").EnumerateArray(), n => n.GetProperty("artifactId").GetGuid() == listing);
        Assert.Equal(searcher.Sub, listed.GetProperty("partyAParticipantId").GetString());
    }

    // ---- T12-17: the one door ----

    [Fact]
    public void T12_17_TheAssistantsAllowlist_IsExactlyTheDoorwaysTools_OneOfWhichStartsANegotiation()
    {
        var allowlist = new ToolAllowlist();

        // T22d: the five reads; T22e1: the moves but the accept (T22f); share_contact_email is gone.
        // T47: the two knowledge tools. T67: the list and the start, which runs the route's own code
        // (DoorwayStartTests compares the two).
        Assert.Equal(
            ["accept_offer", "close_negotiation", "counter_offer", "create_offer", "decline_offer", "get_listing", "get_negotiation", "get_profile",
             "get_strategy", "list_artifacts", "list_negotiations", "read_knowledge", "start_negotiation", "suggest_knowledge", "withdraw_offer"],
            allowlist.GetAllowedToolNames().Order(StringComparer.Ordinal));
        Assert.False(allowlist.IsAllowed("create_negotiation"));

        // The host's allowlist is the same.
        using var scope = _factory.Services.CreateScope();
        Assert.Equal(
            allowlist.GetAllowedToolNames().Order(StringComparer.Ordinal),
            scope.ServiceProvider.GetRequiredService<IToolAllowlist>().GetAllowedToolNames().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void T12_17_TheRoutesUnderNegotiationsAndAssistant_ArePinned_AndOnlyCreateNegotiationMakesOne()
    {
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e =>
            {
                var raw = e.RoutePattern.RawText ?? string.Empty;
                return raw.StartsWith("/negotiations", StringComparison.OrdinalIgnoreCase)
                       || raw.StartsWith("/assistant", StringComparison.OrdinalIgnoreCase);
            })
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["(any)"])
                .Select(m => m + " " + e.RoutePattern.RawText + " " + e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                // T21b: the four routes of the caller's copy of a strategy (.../strategy); none makes a negotiation.
                "DELETE /negotiations/{id:guid}/strategy DetachNegotiationStrategy",
                "GET /assistant/capabilities GetAssistantCapabilities",
                "GET /negotiations/ ListNegotiations",
                "GET /negotiations/{id:guid} GetNegotiation",
                // T49: the caller's own feedback after a deal (.../feedback, read and given); neither makes a negotiation.
                "GET /negotiations/{id:guid}/feedback GetDealFeedback",
                "GET /negotiations/{id:guid}/history GetNegotiationHistory",
                // T47: the public knowledge files a party may read; a read.
                "GET /negotiations/{id:guid}/knowledge GetNegotiationKnowledge",
                "GET /negotiations/{id:guid}/strategy GetNegotiationStrategy",
                "PATCH /negotiations/{id:guid}/strategy EditNegotiationStrategy",
                "POST /assistant/invoke InvokeAssistant",
                "POST /negotiations/ CreateNegotiation",
                "POST /negotiations/{id:guid}/close CloseNegotiation",
                "POST /negotiations/{id:guid}/feedback GiveDealFeedback",
                "POST /negotiations/{id:guid}/offers PlaceOffer",
                // T62c: saving the caller's copy as a new template; it makes an original, not a negotiation.
                "POST /negotiations/{id:guid}/strategy/template SaveNegotiationStrategyAsTemplate",
                "PUT /negotiations/{id:guid}/strategy AttachNegotiationStrategy",
            },
            routes);
    }

    // ---- Support ----

    /// <summary>A participant with the marker in its display name and both its emails.</summary>
    private async Task<ListingParty> MarkedAsync(string role, string marker)
    {
        var client = _factory.CreateClient();
        using var response = await PostJsonAsync(
            client, "/auth/register", JsonSerializer.Serialize(new { displayName = $"{role} {marker}" }));
        Assert.True(response.IsSuccessStatusCode, $"register: {(int)response.StatusCode}");
        var registered = await JsonAsync(response);
        var sub = registered.GetProperty("sub").GetString()!;
        var key = registered.GetProperty("apiKey").GetString()!;
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");
        await ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.LoginEmail, $"login-{role}-{marker}@example.test")
                .SetProperty(p => p.ContactEmail, $"contact-{role}-{marker}@example.test")));
        return new ListingParty(client, sub, key);
    }

    private Task SetActiveAsync(string sub, bool active)
        => ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, active)));
}
