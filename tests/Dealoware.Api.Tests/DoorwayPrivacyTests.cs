using System.Net;
using System.Text.Json;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Settings;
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
/// gateway's fixed fault text); T22f adds the accept's part of T22-07. On the Platform's test host; runs on SQLite, and in the PostgreSQL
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
        // T23-82: what the doorway says of the account does not change with it.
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

    /// <summary>
    /// T23-82: what a person writes about themselves is theirs to show, and it opens nothing else. The
    /// listing and the terms hold an email address, a link and a phone number, read by the other side as
    /// written; the account's own name, login email and contact email are in no read of the person, in
    /// no doorway answer and in no event before an accept.
    /// </summary>
    [Fact]
    public async Task T23_82_WithContactDetailsInAListingAndInTerms_TheAccountsOwnFieldsStillShowToNobodyBeforeAnAccept()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var values = await IdentityValuesAsync(owner, buyer);
        var word = ListingSearchCalls.Word();
        const string contact = "Write to desk@example.org, see www.example.net or call 202-555-0143";
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, FullListingBody(word, contact));
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        Guid offer;
        using (var placed = await ListingTestHarness.PostJsonAsync(owner.Client, $"/negotiations/{negotiation}/offers",
                   JsonSerializer.Serialize(new { amount = 500m, currency = "USD", terms = contact })))
            offer = (await PlatformTestSupport.JsonOf(placed, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // The buyer's own reads. They name the parties' subs, as built, and nothing else of the owner's account.
        var ownersAccount = values.Take(values.Count / 2).Where(v => v != owner.Sub).ToList();
        Assert.Contains(owner.ContactEmail, ownersAccount);
        Assert.Contains(owner.DisplayName, ownersAccount);
        foreach (var path in new[] { $"/search/artifacts?q={word}", $"/negotiations/{negotiation}", "/negotiations", $"/negotiations/{negotiation}/history", $"/offers/{offer}", "/offers" })
        {
            using var read = await buyer.Client.GetAsync(path);
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.StatusCode == HttpStatusCode.OK, $"{path}: {(int)read.StatusCode} {text}");
            foreach (var value in ownersAccount)
                Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"{path} holds a value of the owner's account.");
            if (path.StartsWith("/search", StringComparison.Ordinal) || path == $"/offers/{offer}")
                Assert.Contains(contact, text, StringComparison.Ordinal);
        }

        foreach (var party in new[] { owner, buyer })
        {
            var answers = await EveryReadAsync(party, negotiation, listing, word);
            AssertNoIdentity(answers, values, "before the accept");
            Assert.Contains(contact, answers.Single(a => a.Tool == "get_negotiation").Text, StringComparison.Ordinal);
        }

        var events = JsonSerializer.Serialize(await EventTestSupport.EventsOfNegotiationAsync(_host, negotiation));
        Assert.Contains("offer-placed", events, StringComparison.Ordinal);
        foreach (var hidden in ownersAccount.Append("desk@example.org"))
            Assert.DoesNotContain(hidden, events, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T22_07_NoIdentity_InAnyMovesAnswer_NorInItsStoredAnswerReplayedAfterAnAccept_ForBothSides()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var values = await IdentityValuesAsync(owner, buyer);

        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var closing = await ListingTestHarness.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(owner.Client));
        foreach (var target in new[] { negotiation, closing })
        {
            await DoorwayMoveSupport.CopyAsync(owner, target, DoorwayMoveSupport.NeutralOriginal);
            await DoorwayMoveSupport.CopyAsync(buyer, target, DoorwayMoveSupport.NeutralOriginal);
        }

        // Every move of T22e1 by each side's assistant, each with a key.
        var calls = new List<(DoorwayParty Party, string Key, string Tool, object Parameters)>();
        async Task<string> MoveAsync(DoorwayParty party, string key, string tool, object parameters)
        {
            using var response = await DoorwayMoveSupport.KeyedAsync(party.Assistant, key, tool, parameters);
            await DoorwayMoveSupport.MovedAsync(response, tool);
            calls.Add((party, key, tool, parameters));
            return await response.Content.ReadAsStringAsync();
        }

        var answers = new List<(string Tool, string Text)>();
        var placed = await MoveAsync(buyer, "p-1", "create_offer", DoorwayMoveSupport.Place(negotiation, 450m));
        answers.Add(("create_offer", placed));
        var buyers = DoorwayMoveSupport.OfferIdOf(JsonDocument.Parse(placed).RootElement);
        var countered = await MoveAsync(owner, "p-2", "counter_offer", DoorwayMoveSupport.Counter(buyers, 500m));
        answers.Add(("counter_offer", countered));
        answers.Add(("decline_offer", await MoveAsync(buyer, "p-3", "decline_offer",
            DoorwayMoveSupport.Offer(DoorwayMoveSupport.OfferIdOf(JsonDocument.Parse(countered).RootElement)))));
        var again = await MoveAsync(buyer, "p-4", "create_offer", DoorwayMoveSupport.Place(negotiation, 460m));
        answers.Add(("create_offer", again));
        answers.Add(("withdraw_offer", await MoveAsync(buyer, "p-5", "withdraw_offer",
            DoorwayMoveSupport.Offer(DoorwayMoveSupport.OfferIdOf(JsonDocument.Parse(again).RootElement)))));
        var owners = await MoveAsync(owner, "p-6", "create_offer", DoorwayMoveSupport.Place(negotiation, 480m));
        answers.Add(("create_offer", owners));
        answers.Add(("close_negotiation", await MoveAsync(owner, "p-7", "close_negotiation", DoorwayMoveSupport.Target(closing))));
        AssertNoIdentity(answers, values, "before the accept");

        using (var accept = await ListingTestHarness.AcceptAsync(buyer.Client, DoorwayMoveSupport.OfferIdOf(JsonDocument.Parse(owners).RootElement)))
            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        // Each stored answer replayed after the accept: the first answer, and nothing of a party.
        var replayed = new List<(string Tool, string Text)>();
        foreach (var (party, key, tool, parameters) in calls)
        {
            using var response = await DoorwayMoveSupport.KeyedAsync(party.Assistant, key, tool, parameters);
            await DoorwayMoveSupport.MovedAsync(response, tool);
            replayed.Add((tool, await response.Content.ReadAsStringAsync()));
        }

        Assert.Equal(answers, replayed);
        AssertNoIdentity(replayed, values, "replayed after the accept");
    }

    [Fact]
    public async Task T22_07_TheDoorwayAccept_ThatWaits_OrTakesEffect_AnswersNoIdentityAndNoContact_NorDoesItsStoredAnswer_ThePersonsReadShowsTheContact()
    {
        // T22f: the accept's part of T22-07, for both sides' assistants.
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var values = await IdentityValuesAsync(owner, buyer);

        var waitsOn = await ListingTestHarness.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(owner.Client));
        var takesEffectOn = await ListingTestHarness.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(owner.Client));
        await DoorwayMoveSupport.CopyAsync(owner, waitsOn, DoorwayMoveSupport.NeutralOriginal);
        await DoorwayMoveSupport.CopyAsync(buyer, waitsOn, DoorwayMoveSupport.NeutralOriginal);
        await DoorwayMoveSupport.CopyAsync(owner, takesEffectOn, DoorwayMoveSupport.NeutralOriginal);
        await DoorwayMoveSupport.CopyAsync(buyer, takesEffectOn, WaitingAcceptSupport.FreeOriginal);

        // The owner's accept waits (its copy asks it); the buyer's takes effect, with "every accept waits" off.
        var buyers = await WaitingAcceptSupport.OfferByHandAsync(buyer, waitsOn, 450m);
        var owners = await WaitingAcceptSupport.OfferByHandAsync(owner, takesEffectOn, 480m);
        var calls = new List<(DoorwayParty Party, string Key, Guid Offer)> { (owner, "a-1", buyers), (buyer, "a-2", owners) };
        var answers = new List<(string Tool, string Text)>();
        await WaitingAcceptSupport.SetEveryAcceptWaitsAsync(_host, false);
        try
        {
            using (var waits = await DoorwayMoveSupport.KeyedAsync(owner.Assistant, "a-1", "accept_offer", DoorwayMoveSupport.Offer(buyers)))
            {
                answers.Add(("accept_offer", await waits.Content.ReadAsStringAsync()));
                await DoorwayMoveSupport.WaitsAsync(waits, buyers);
            }

            using (var accepted = await DoorwayMoveSupport.KeyedAsync(buyer.Assistant, "a-2", "accept_offer", DoorwayMoveSupport.Offer(owners)))
            {
                answers.Add(("accept_offer", await accepted.Content.ReadAsStringAsync()));
                await WaitingAcceptSupport.AcceptedAsync(accepted);
            }
        }
        finally
        {
            await WaitingAcceptSupport.SetEveryAcceptWaitsAsync(_host, true);
        }

        AssertNoIdentity(answers, values, "the accept's answer");

        // Each stored answer replayed after the deal: the first answer, and nothing of a party.
        var replayed = new List<(string Tool, string Text)>();
        foreach (var (party, key, offer) in calls)
        {
            using var response = await DoorwayMoveSupport.KeyedAsync(party.Assistant, key, "accept_offer", DoorwayMoveSupport.Offer(offer));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            replayed.Add(("accept_offer", await response.Content.ReadAsStringAsync()));
        }

        Assert.Equal(answers, replayed);
        AssertNoIdentity(replayed, values, "replayed after the deal");

        // The person's own read shows the contact as built (T12), the doorway's never.
        using var read = await buyer.Client.GetAsync($"/negotiations/{takesEffectOn}");
        var negotiationRead = await PlatformTestSupport.JsonOf(read, HttpStatusCode.OK);
        Assert.Equal(owner.ContactEmail, negotiationRead.GetProperty("counterpartyContactEmail").GetString());
    }

    /// <summary>
    /// T67-04: the two tools of T67 beside the thirteen: no identifying value of either party, and no
    /// member that could carry one, in the start's answer, its replay, its refusal and the list, before
    /// and after an accept, for both sides.
    /// </summary>
    [Fact]
    public async Task T67_04_NoIdentity_InTheStartsAnswer_ItsReplayAndItsRefusal_NorInTheList_BeforeAndAfterAnAccept_ForBothSides()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var values = await IdentityValuesAsync(owner, buyer);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        async Task<(string Tool, string Text)> StartAsync(HttpStatusCode expected)
        {
            using var response = await DoorwayMoveSupport.KeyedAsync(buyer.Assistant, "s-1", "start_negotiation", DoorwayStartSupport.Start(listing));
            Assert.Equal(expected, response.StatusCode);
            return ("start_negotiation", await response.Content.ReadAsStringAsync());
        }

        async Task AssertListsAsync(string when)
        {
            foreach (var party in new[] { owner, buyer })
                AssertNoIdentity([("list_negotiations", (await ReadOkAsync(party.Assistant, "list_negotiations")).GetRawText())], values, when);
        }

        var started = await StartAsync(HttpStatusCode.OK);
        AssertNoIdentity([started], values, "before the accept");
        var negotiation = ByName(JsonDocument.Parse(started.Text).RootElement)["negotiationId"].Value.GetGuid();
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner.Client, negotiation, 500m));
        await AssertListsAsync("before the accept");

        using (var again = await DoorwayStartSupport.StartAtDoorwayAsync(buyer.Assistant, listing))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            var refusal = await again.Content.ReadAsStringAsync();
            Assert.All(values, v => Assert.DoesNotContain(v, refusal, StringComparison.OrdinalIgnoreCase));
        }

        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Client, offer));
        await AssertListsAsync("after the accept");
        Assert.Equal(started, await StartAsync(HttpStatusCode.OK));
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
    public async Task T22_35_EachMove_LogsOneLine_ToolBotTargetAndOutcome_NoValueSubOrKey()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host,
            buyersOriginal: """{"name":"TEST capped","strategyBody":"Not above the cap.","guardrails":{"highestValue":800,"currency":"USD"}}""");
        const string Terms = "TEST pick-up on a weekday morning";
        const string RequestKey = "TEST-request-key-5521";

        using (var refused = await DoorwayMoveSupport.KeyedAsync(deal.Buyer.Assistant, RequestKey, "create_offer",
                   DoorwayMoveSupport.Place(deal.Negotiation, 913.25m, terms: Terms)))
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using (var placed = await DoorwayMoveSupport.KeyedAsync(deal.Buyer.Assistant, RequestKey, "create_offer",
                   DoorwayMoveSupport.Place(deal.Negotiation, 731.5m, terms: Terms)))
            await DoorwayMoveSupport.MovedAsync(placed, "create_offer");
        using (var notFound = await InvokeAsync(deal.Buyer.Assistant, "decline_offer", DoorwayMoveSupport.Offer(Guid.NewGuid())))
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        var lines = DoorwayLines().Where(l => l.Contains(deal.Buyer.BotId.ToString(), StringComparison.Ordinal)).ToList();
        Assert.Equal(3, lines.Count);
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool create_offer, assistant bot {deal.Buyer.BotId}, target {deal.Negotiation}, outcome refused guardrails, ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool create_offer, assistant bot {deal.Buyer.BotId}, target {deal.Negotiation}, outcome done, ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains($"Doorway call: tool decline_offer, assistant bot {deal.Buyer.BotId}, target ", StringComparison.Ordinal) && l.Contains(", outcome 404, ", StringComparison.Ordinal));
        foreach (var line in lines)
        {
            Assert.EndsWith(" ms||", line, StringComparison.Ordinal);
            foreach (var value in new[] { deal.Buyer.Sub, deal.Owner.Sub, deal.Buyer.AssistantKey, "913.25", "731.5", Terms, RequestKey })
                Assert.False(line.Contains(value, StringComparison.OrdinalIgnoreCase), "A doorway log line holds a value it must not.");
        }

        foreach (var value in new[] { deal.Buyer.AssistantKey, Terms, RequestKey })
            Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains(value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T22_35_AFaultInAMove_Is500WithTheFixedText_NothingCommitted_AndLogsTheExceptionsTypeOnly()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        var before = await DoorwayMoveSupport.RowsAsync(_host, deal.Negotiation);
        using var throwing = _host.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<Dealoware.Infrastructure.Persistence.IEngineUnitOfWork, ThrowingUnitOfWork>()));
        using var client = throwing.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {deal.Buyer.AssistantKey}");

        using var response = await InvokeAsync(client, "create_offer", DoorwayMoveSupport.Place(deal.Negotiation, 300m));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{(int)response.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("ERROR", body.GetProperty("errorCode").GetString());
        Assert.Equal(GatewayResult.FaultText, body.GetProperty("errorMessage").GetString());
        Assert.DoesNotContain(FaultDetail, text, StringComparison.Ordinal);
        Assert.Equal(before, await DoorwayMoveSupport.RowsAsync(_host, deal.Negotiation));

        Assert.Contains(_host.LogCollector.Lines, l => l.Contains("Doorway fault: System.InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain(_host.LogCollector.Lines, l => l.Contains(FaultDetail, StringComparison.Ordinal));
    }

    private sealed class ThrowingUnitOfWork : Dealoware.Infrastructure.Persistence.IEngineUnitOfWork
    {
        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException(FaultDetail);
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
        // T22e1 (3.4): a server fault is 500, not 400.
        Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{(int)response.StatusCode} {text}");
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
