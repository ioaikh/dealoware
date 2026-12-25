using System.Net;
using System.Text.Json;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22d (task document 2.3, 2.15, 3.2): what the doorway's reads never answer and never log. T22-07
/// (the reads' part: no name, contact, login email, bot name, Platform reference or sub of any
/// participant of the test in any answer, before and after an accept; text users wrote answered as
/// written, point M), and T22-35 (the reads' log lines, the gate's refusal writing none, and the
/// gateway's fixed fault text). On the Platform's test host; runs on SQLite, and in the PostgreSQL
/// CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayPrivacyTests : IClassFixture<DoorwayPrivacyHost>
{
    private const string FaultDetail = "TEST fault detail 4417 that never leaves the engine";

    private readonly DoorwayPrivacyHost _host;

    public DoorwayPrivacyTests(DoorwayPrivacyHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>Every value that names a party of the test: none may be in a doorway answer.</summary>
    private async Task<List<string>> IdentityValuesAsync(params DoorwayParty[] parties)
    {
        var values = new List<string>();
        foreach (var party in parties)
        {
            var login = $"login.{TestIds.Letters(10).ToLowerInvariant()}@example.net";
            await ListingTestHarness.ReadAsync(_host, db => db.Participants.Where(p => p.Sub == party.Sub)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LoginEmail, login)));
            var stored = await ListingTestHarness.ReadAsync(_host, db => db.Participants.AsNoTracking()
                .Where(p => p.Sub == party.Sub)
                .Select(p => new { p.Id, p.PlatformRef, p.DisplayName, p.ContactEmail, p.LoginEmail })
                .SingleAsync());
            var bots = await ListingTestHarness.ReadAsync(_host, db => db.Bots.AsNoTracking()
                .Where(b => b.ParticipantId == stored.Id)
                .Select(b => new { b.Name, b.PlatformRef })
                .ToListAsync());
            Assert.Equal(2, bots.Count);
            Assert.Equal(party.DisplayName, stored.DisplayName);
            Assert.Equal(party.ContactEmail, stored.ContactEmail);

            values.AddRange([party.Sub, stored.PlatformRef!, party.DisplayName, party.ContactEmail, login, party.AssistantKey, party.Person.ApiKey]);
            values.Add(party.ContactEmail.Split('@')[0]);
            values.Add(login.Split('@')[0]);
            foreach (var bot in bots)
                values.AddRange([bot.Name, bot.PlatformRef]);
        }

        Assert.DoesNotContain(values, string.IsNullOrWhiteSpace);
        return values;
    }

    /// <summary>Each of the five reads with the caller's assistant key, every answer 200; the answers' text.</summary>
    private static async Task<List<(string Tool, string Text)>> EveryReadAsync(DoorwayParty caller, Guid negotiation, Guid listing, string word, bool listingOutOfSearch = false)
    {
        var calls = new (string Tool, object? Parameters)[]
        {
            ("get_profile", null),
            ("get_negotiation", new { negotiationId = negotiation }),
            ("get_strategy", new { negotiationId = negotiation }),
            ("get_listing", new { artifactId = listing }),
            ("list_artifacts", new { q = word })
        };
        var answers = new List<(string, string)>();
        foreach (var (tool, parameters) in calls)
        {
            using var response = await InvokeAsync(caller.Assistant, tool, parameters);
            if (listingOutOfSearch && tool == "get_listing")
            {
                // Another's listing out of the search after its deal: 404 with no body (3.2).
                await AssertNotFoundAsync(response);
                continue;
            }

            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{tool}: {(int)response.StatusCode} {text}");
            answers.Add((tool, text));
        }

        return answers;
    }

    private static void AssertNoIdentity(IEnumerable<(string Tool, string Text)> answers, IReadOnlyList<string> values, string when)
    {
        foreach (var (tool, text) in answers)
        {
            foreach (var value in values)
                Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"{when}, {tool}: the answer holds a party's identifying value.");

            // No member that carries contact, at any depth of the answer's field list.
            var names = JsonDocument.Parse(text).RootElement.GetProperty("toolResult").GetProperty("allowedFields")
                .EnumerateArray().Select(f => f.GetProperty("name").GetString()!);
            Assert.DoesNotContain(names, n => n.Contains("contact", StringComparison.OrdinalIgnoreCase)
                                              || n.Contains("email", StringComparison.OrdinalIgnoreCase)
                                              || n.Contains("displayName", StringComparison.OrdinalIgnoreCase)
                                              || n.Contains("participant", StringComparison.OrdinalIgnoreCase)
                                              || n.Split('.').Any(part => part.Equals("owner", StringComparison.OrdinalIgnoreCase)));
        }
    }

    // ---- T22-07 -------------------------------------------------------------------------------

    [Fact]
    public async Task T22_07_NoNameContactLoginEmailBotNameReferenceOrSub_InAnyRead_BeforeAndAfterAnAccept_ForBothSides()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var values = await IdentityValuesAsync(owner, buyer);

        // Text the owner wrote, holding an email and a phone run of its own (not the run's): answered as written (point M).
        var word = ListingSearchCalls.Word();
        var description = $"Write to desk.{word.ToLowerInvariant()}@example.org or call 555 0100 2233 for the {word} frame";
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, FullListingBody(word, description));
        var original = await StrategyTestSupport.CreateIdAsync(owner.Client,
            """{"name":"TEST hold","strategyBody":"Hold at the asking price.","guardrails":{"lowestValue":400,"currency":"USD"}}""");
        await StrategyTestSupport.AttachOkAsync(owner.Client, StrategyTestSupport.OnListing(listing), original);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner.Client, negotiation, 500m));

        foreach (var party in new[] { owner, buyer })
        {
            var before = await EveryReadAsync(party, negotiation, listing, word);
            AssertNoIdentity(before, values, "before the accept");

            var asWritten = ByName(JsonDocument.Parse(before.Single(a => a.Tool == "get_listing").Text).RootElement);
            Assert.Equal(description, asWritten["entities.0.description"].Value.GetString());
            if (party == buyer)
            {
                // The search shows others' listings, as GET /search/artifacts does.
                var searched = ByName(JsonDocument.Parse(before.Single(a => a.Tool == "list_artifacts").Text).RootElement);
                Assert.Equal(description, searched["items.0.entities.0.description"].Value.GetString());
            }
        }

        using (var accept = await ListingTestHarness.AcceptAsync(buyer.Client, offer))
            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        foreach (var party in new[] { owner, buyer })
        {
            var after = await EveryReadAsync(party, negotiation, listing, word, listingOutOfSearch: party == buyer);
            AssertNoIdentity(after, values, "after the accept");
            Assert.Equal("Agreed", ByName(JsonDocument.Parse(after.Single(a => a.Tool == "get_negotiation").Text).RootElement)["status"].Value.GetString());
        }

        // The person's own read shows the contact as built (T12), the doorway's never.
        using var read = await buyer.Client.GetAsync($"/negotiations/{negotiation}");
        var negotiationRead = await PlatformTestSupport.JsonOf(read, HttpStatusCode.OK);
        Assert.Equal(owner.ContactEmail, negotiationRead.GetProperty("counterpartyContactEmail").GetString());
    }

    // ---- T22-35 -------------------------------------------------------------------------------

    private List<string> DoorwayLines() => _host.LogCollector.Lines.Where(l => l.StartsWith(LogCategory, StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task T22_35_EachRead_LogsOneLine_ToolBotTargetAndOutcome_NoSubKeyOrValue()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        const string Terms = "TEST pick-up on a weekday morning";
        using (var placed = await owner.Client.PostAsync($"/negotiations/{negotiation}/offers",
                   new StringContent($$"""{"amount":731.5,"currency":"USD","terms":"{{Terms}}"}""", System.Text.Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.Created, placed.StatusCode);

        const string Input = "TEST words the caller sent along";
        using (var read = await RawAsync(buyer.Assistant,
                   $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{negotiation}}}"},"input":"{{{Input}}}"}"""))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var missing = await InvokeAsync(buyer.Assistant, "get_negotiation", new { negotiationId = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using (var unknown = await InvokeAsync(buyer.Assistant, "share_contact_email"))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using (var fault = await InvokeAsync(buyer.Assistant, "get_listing", new { artifactId = "not-an-id" }))
            Assert.Equal(HttpStatusCode.BadRequest, fault.StatusCode);

        // The values in the doorway's own body (T22-35): a sub, the amount and the terms in input, a
        // strategyId; the same as unknown members of toolParameters (a 400 that is still logged); and
        // a search whose text and lowest value are the terms and the amount.
        var strategyId = Guid.NewGuid();
        var carried = $"{Input} {owner.Sub} 731.5 {Terms}";
        using (var withValues = await RawAsync(buyer.Assistant,
                   $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{negotiation}}}"},"strategyId":"{{{strategyId}}}","input":"{{{carried}}}"}"""))
            Assert.Equal(HttpStatusCode.OK, withValues.StatusCode);
        using (var asMembers = await InvokeAsync(buyer.Assistant, "get_negotiation",
                   new { negotiationId = negotiation, amount = 731.5m, terms = Terms, sub = owner.Sub }))
            Assert.Equal(HttpStatusCode.BadRequest, asMembers.StatusCode);
        using (var search = await InvokeAsync(buyer.Assistant, "list_artifacts", new { q = Terms, valueUnit = "USD", valueMin = 731.5m }))
            Assert.Equal(HttpStatusCode.OK, search.StatusCode);

        var lines = DoorwayLines().Where(l => l.Contains(buyer.BotId.ToString(), StringComparison.Ordinal)).ToList();
        Assert.Equal(7, lines.Count);
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool get_negotiation, assistant bot {buyer.BotId}, target {negotiation}, outcome 200, ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool get_negotiation, assistant bot {buyer.BotId}, target ", StringComparison.Ordinal) && l.Contains(", outcome 404, ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool unknown, assistant bot {buyer.BotId}, target none, outcome 400, ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool get_listing, assistant bot {buyer.BotId}, target none, outcome 400, ", StringComparison.Ordinal));

        foreach (var line in lines)
        {
            // category|level|message|exception type|exception message: no exception on a read's line.
            Assert.EndsWith(" ms||", line, StringComparison.Ordinal);
            foreach (var value in new[] { buyer.Sub, owner.Sub, buyer.AssistantKey, buyer.Person.ApiKey, buyer.DisplayName, buyer.ContactEmail,
                         "731.5", Terms, Input, "share_contact_email", "not-an-id", strategyId.ToString() })
                Assert.False(line.Contains(value, StringComparison.OrdinalIgnoreCase), "A doorway log line holds a value it must not.");
        }

        // No line of any category holds the assistant's key.
        Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains(buyer.AssistantKey, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T22_35_AKeyRefusedAtTheGate_WritesNoDoorwayLine_AndNoLineHoldsItsKeyOrSub()
    {
        var person = await PlatformTestSupport.UnmarkedPartyAsync(_host);
        var party = await PartyAsync(_host, "owner");
        var before = DoorwayLines().Count;

        foreach (var client in new[] { person.Client, party.Client })
        {
            using var refused = await InvokeAsync(client, "get_profile");
            await AssertErrorAsync(refused, HttpStatusCode.Forbidden, OnlyAnAssistantKey);
            using var capabilities = await client.GetAsync("/assistant/capabilities");
            await AssertErrorAsync(capabilities, HttpStatusCode.Forbidden, OnlyAnAssistantKey);
        }

        Assert.Equal(before, DoorwayLines().Count);
        foreach (var value in new[] { person.ApiKey, person.Sub, party.Person.ApiKey, party.Sub })
            Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains(value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T22_35_AFaultInATool_IsAnsweredWithTheFixedText_NeverTheExceptionsMessage()
    {
        // In the gateway itself.
        var gateway = new AgentGateway(new ToolAllowlist(), new AgentContextScrubber(new FieldPolicy()), new ThrowingExecutor());
        var result = await gateway.InvokeToolAsync(ToolInvocationRequest.Create(
            "get_negotiation", FieldPrincipal.Agent("owner-sub"), FieldResourceContext.ForSelfProfile("owner-sub")));
        Assert.False(result.Success);
        Assert.Equal("ERROR", result.ErrorCode);
        Assert.Equal(GatewayResult.FaultText, result.ErrorMessage);
        Assert.Equal("The action could not be completed.", GatewayResult.FaultText);
        Assert.Null(result.Response);

        // Through the doorway: the same text, and nothing of the fault in the answer or the log.
        using var throwing = _host.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<IToolExecutor, ThrowingExecutor>()));
        var party = await PartyAsync(_host, "caller");
        using var client = throwing.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.AssistantKey}");
        using var response = await InvokeAsync(client, "get_profile");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("ERROR", body.GetProperty("errorCode").GetString());
        Assert.Equal(GatewayResult.FaultText, body.GetProperty("errorMessage").GetString());
        Assert.DoesNotContain(FaultDetail, text, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(InvalidOperationException), text, StringComparison.Ordinal);
    }

    private sealed class ThrowingExecutor : IToolExecutor
    {
        public Task<ToolResponse> ExecuteAsync(AgentTool tool, ToolInvocationRequest request)
            => throw new InvalidOperationException(FaultDetail);
    }
}
