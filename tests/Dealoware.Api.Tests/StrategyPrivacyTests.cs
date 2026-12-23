using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21c (HLS S7, task document 4.4): nothing about a strategy or a copy reaches the other side.
/// Both sides of one negotiation keep marked originals and copies (the seller on the listing and
/// on the negotiation, the buyer on the negotiation). No answer of a negotiation, offer, history,
/// list, search, listing or connector, and no event or deal record, before or after an accept,
/// holds the other side's original or copy ID, guardrails, terms, body or name, nor tells whether
/// it has one; <c>GET /negotiations/{id}/strategy</c> by each party shows only its own side. T21-22.
/// </summary>
[Collection("WebAppTests")]
public class StrategyPrivacyTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyPrivacyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Member names an answer about a strategy or a copy carries, none of which another answer may hold.</summary>
    private static readonly Regex StrategyMember = new(
        "\"(\\w*(strateg|guardrail|copiedfrom|copyid|acceptedterms|stricterafterdeal|acceptneedsowner|maxrounds|lowestvalue|highestvalue|latestendat|applies)\\w*)\"\\s*:",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>A marker unique to the run, in letters only: a run of digits would read as a phone number to the terms' contact check.</summary>
    private static string Marker(string prefix)
        => prefix + new string(Guid.NewGuid().ToString("N").Select(c => char.IsDigit(c) ? (char)('g' + (c - '0')) : c).ToArray());

    /// <summary>The time a connector answers it was called at, which changes with every call.</summary>
    private static readonly Regex CallTime = new("\"(\\w+At)\":\"[^\"]*\"", RegexOptions.Compiled);

    private sealed record Side(ListingParty Party, string Marker)
    {
        public List<string> Secrets { get; } = [];
    }

    /// <summary>An original of the side's with every guardrail set and the marker in its name, body and terms.</summary>
    private static string MarkedOriginal(string marker, string where) => JsonSerializer.Serialize(new
    {
        name = $"{marker} name {where}",
        strategyBody = $"{marker} body {where}",
        guardrails = new
        {
            lowestValue = 123.45m,
            highestValue = 678.9m,
            currency = "USD",
            maxRounds = 7,
            latestEndAt = "2031-03-01T00:00:00Z",
            acceptNeedsOwner = false,
            acceptedTerms = new[] { $"{marker} term {where}" },
            stricterAfterDeal = true
        }
    });

    /// <summary>Makes a marked original, attaches it at <paramref name="target"/>; both IDs kept as the side's secrets.</summary>
    private static async Task AttachMarkedAsync(Side side, string target, string where)
    {
        var id = await CreateIdAsync(side.Party.Client, MarkedOriginal(side.Marker, where));
        var copy = await AttachOkAsync(side.Party.Client, target, id);
        side.Secrets.Add(id.ToString());
        side.Secrets.Add(copy.GetProperty("copyId").GetGuid().ToString());
    }

    /// <summary>
    /// Every answer the party gets about the deal: the negotiation, its history, the lists, the
    /// offer, the listing, a search that finds it, and the three connectors. Status and body each.
    /// </summary>
    private static async Task<SortedDictionary<string, string>> ReadsAsync(ListingParty party, Guid listing, Guid negotiation, Guid offer, string word)
    {
        var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
        async Task Add(string row, Task<HttpResponseMessage> sending, bool connector = false)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            reads[row] = $"{(int)response.StatusCode} {(connector ? CallTime.Replace(text, "\"$1\":\"(the call's time)\"") : text)}";
        }

        await Add("negotiation", party.Client.GetAsync($"/negotiations/{negotiation}"));
        await Add("negotiations", party.Client.GetAsync("/negotiations"));
        await Add("history", party.Client.GetAsync($"/negotiations/{negotiation}/history"));
        await Add("offers", party.Client.GetAsync("/offers"));
        await Add("offer", party.Client.GetAsync($"/offers/{offer}"));
        await Add("listing", party.Client.GetAsync($"/artifacts/{listing}"));
        await Add("listings", party.Client.GetAsync("/artifacts"));
        await Add("search", party.Client.GetAsync($"/search/artifacts?q={word}"));
        await Add("grok", ListingTestHarness.PostJsonAsync(party.Client, "/connectors/grok/initiate", JsonSerializer.Serialize(new { negotiationId = negotiation })), connector: true);
        await Add("muse", ListingTestHarness.PostJsonAsync(party.Client, "/connectors/muse/call", JsonSerializer.Serialize(new { negotiationId = negotiation, operation = "get_status" })), connector: true);
        await Add("dot", ListingTestHarness.PostJsonAsync(party.Client, "/connectors/dot/plugin", JsonSerializer.Serialize(new { negotiationId = negotiation, pluginAction = "view" })), connector: true);
        return reads;
    }

    /// <summary>No text holds a strategy member, or any secret or marker of <paramref name="sides"/>.</summary>
    private static void AssertHoldsNone(string what, string text, params Side[] sides)
    {
        var member = StrategyMember.Match(text);
        Assert.False(member.Success, $"{what} holds the member {member.Value}: {text}");
        foreach (var side in sides)
        {
            Assert.False(text.Contains(side.Marker, StringComparison.OrdinalIgnoreCase), $"{what} holds a marker: {text}");
            foreach (var secret in side.Secrets)
                Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what} holds the ID {secret}: {text}");
        }
    }

    private static void AssertSameReads(string party, SortedDictionary<string, string> before, SortedDictionary<string, string> after)
    {
        Assert.Equal(before.Keys, after.Keys);
        foreach (var (row, text) in before)
            Assert.True(text == after[row], $"the {party}'s {row} changed:\n{text}\n{after[row]}");
    }

    /// <summary><c>GET /negotiations/{id}/strategy</c> by a party: its own copy and the copy that applies to it, nothing of the other side.</summary>
    private static async Task AssertOnlyItsOwnSideAsync(Side side, Side other, Guid negotiation)
    {
        var answer = await ReadTargetAsync(side.Party.Client, OnNegotiation(negotiation));
        var attached = answer.GetProperty("attached");
        var applies = answer.GetProperty("applies");
        Assert.Contains(side.Marker, attached.GetProperty("name").GetString(), StringComparison.Ordinal);
        Assert.Equal(attached.GetProperty("copyId").GetGuid(), applies.GetProperty("copyId").GetGuid());
        Assert.Equal("negotiation", applies.GetProperty("from").GetString());
        var text = answer.GetRawText();
        Assert.False(text.Contains(other.Marker, StringComparison.OrdinalIgnoreCase), $"{side.Marker}'s answer holds the other side's marker: {text}");
        foreach (var secret in other.Secrets)
            Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{side.Marker}'s answer holds the other side's ID {secret}: {text}");
        Assert.DoesNotContain(other.Party.Sub, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The events of the listing and its negotiations, and the deal records of the negotiation, each as stored.</summary>
    private async Task<List<string>> StoredMessagesAsync(Guid listing, Guid negotiation, long mark = 0)
    {
        var events = await EventTestSupport.EventsOfListingAsync(_factory, listing, mark);
        var deals = await ReadAsync(_factory, db => db.DealRecords.AsNoTracking().Where(d => d.NegotiationId == negotiation).ToListAsync());
        return events.Select(e => JsonSerializer.Serialize(e))
            .Concat(deals.Select(d => JsonSerializer.Serialize(d)))
            .ToList();
    }

    [Fact]
    public async Task T21_22_BeforeAndAfterTheAccept_NoAnswerEventOrDealRecord_HoldsTheOtherSidesStrategy_OrTellsWhetherItHasOne()
    {
        var word = $"Sealed{Guid.NewGuid():N}";
        var seller = new Side(await ListingTestHarness.RegisterAsync(_factory, "strategy-seller"), Marker("SellerMark"));
        var buyer = new Side(await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer"), Marker("BuyerMark"));
        var listing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{word} bike"));
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Party.Client, listing);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, negotiation, 500m));

        // Before any copy: what each party reads, and the events so far.
        var sellerBefore = await ReadsAsync(seller.Party, listing, negotiation, offer, word);
        var buyerBefore = await ReadsAsync(buyer.Party, listing, negotiation, offer, word);
        Assert.Contains(word, sellerBefore["search"], StringComparison.Ordinal);
        var mark = await EventTestSupport.MarkAsync(_factory);

        // Each side keeps copies: the seller on the listing and on the negotiation (one edited,
        // one replaced), the buyer on the negotiation.
        await AttachMarkedAsync(seller, OnListing(listing), "listing");
        await AttachMarkedAsync(seller, OnNegotiation(negotiation), "first");
        await AttachMarkedAsync(seller, OnNegotiation(negotiation), "negotiation");
        await EditCopyOkAsync(seller.Party.Client, OnNegotiation(negotiation), JsonSerializer.Serialize(new { name = $"{seller.Marker} edited" }));
        await AttachMarkedAsync(buyer, OnNegotiation(negotiation), "negotiation");

        // Whether a side has a copy changes no answer either party gets: each read is the same,
        // word for word; and no event is written for a copy.
        AssertSameReads("seller", sellerBefore, await ReadsAsync(seller.Party, listing, negotiation, offer, word));
        AssertSameReads("buyer", buyerBefore, await ReadsAsync(buyer.Party, listing, negotiation, offer, word));
        Assert.Empty(await EventTestSupport.EventsOfListingAsync(_factory, listing, mark));
        foreach (var (row, text) in buyerBefore)
            AssertHoldsNone($"the buyer's {row}", text, seller, buyer);
        foreach (var (row, text) in sellerBefore)
            AssertHoldsNone($"the seller's {row}", text, seller, buyer);
        await AssertOnlyItsOwnSideAsync(seller, buyer, negotiation);
        await AssertOnlyItsOwnSideAsync(buyer, seller, negotiation);

        // The accept, and every answer, event and deal record after it.
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Party.Client, offer));

        foreach (var (row, text) in await ReadsAsync(buyer.Party, listing, negotiation, offer, word))
            AssertHoldsNone($"the buyer's {row} after the accept", text, seller, buyer);
        foreach (var (row, text) in await ReadsAsync(seller.Party, listing, negotiation, offer, word))
            AssertHoldsNone($"the seller's {row} after the accept", text, seller, buyer);
        var stored = await StoredMessagesAsync(listing, negotiation);
        Assert.NotEmpty(stored);
        foreach (var message in stored)
            AssertHoldsNone("an event or deal record", message, seller, buyer);
        await AssertOnlyItsOwnSideAsync(seller, buyer, negotiation);
        await AssertOnlyItsOwnSideAsync(buyer, seller, negotiation);
    }

    // Each party's own read never names the other side's copy, also where only the other side has
    // one: the buyer reads no copy and none applying while the seller has two that apply to the
    // seller; and the reverse.
    [Fact]
    public async Task T21_22_WhereOnlyTheOtherSideHasACopy_ThePartyReadsNone()
    {
        var seller = new Side(await ListingTestHarness.RegisterAsync(_factory, "strategy-seller"), Marker("SellerMark"));
        var buyer = new Side(await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer"), Marker("BuyerMark"));
        var listing = await ListingTestHarness.CreateIdAsync(seller.Party.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Party.Client, listing);
        var empty = """{"negotiationId":"$","attached":null,"applies":null}""".Replace("$", negotiation.ToString());

        var buyersEmpty = (await ReadTargetAsync(buyer.Party.Client, OnNegotiation(negotiation))).GetRawText();
        await AttachMarkedAsync(seller, OnListing(listing), "listing");
        await AttachMarkedAsync(seller, OnNegotiation(negotiation), "negotiation");
        Assert.Equal(empty, buyersEmpty);
        Assert.Equal(empty, (await ReadTargetAsync(buyer.Party.Client, OnNegotiation(negotiation))).GetRawText());

        foreach (var target in new[] { OnNegotiation(negotiation), OnListing(listing) })
        {
            using var detach = await DetachAsync(seller.Party.Client, target);
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        }

        await AttachMarkedAsync(buyer, OnNegotiation(negotiation), "negotiation");
        Assert.Equal(empty, (await ReadTargetAsync(seller.Party.Client, OnNegotiation(negotiation))).GetRawText());
    }
}
