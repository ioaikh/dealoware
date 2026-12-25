using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Strategies;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63f's host for the privacy of the defaults: the Platform's test host (assistant keys for the
/// doorway's reads), with a PostgreSQL database of its own.
/// </summary>
public sealed class DefaultStrategyPrivacyHost : PlatformTestHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_default_strategy_privacy";
}

/// <summary>
/// T63f (HLS S7, X9; T63 task document 2.7, 4.4): nothing of a side's default reaches the other
/// side. No answer of a negotiation, offer, history, list, search or listing, no event and no
/// doorway answer to the other side's assistant holds a side's default kind, type, goal or not-set
/// names, or tells whether it has a default: each party's reads of a deal where the seller has its
/// own default and the buyer named a goal are the same, but for IDs, times and the listing's
/// word, as of a twin deal with the platform's defaults and no goal. Each party's
/// <c>GET /negotiations/{id}/strategy</c> shows its own side only. T63-21. On both databases (the
/// PostgreSQL CI job runs this class by name).
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyPrivacyTests : IClassFixture<DefaultStrategyPrivacyHost>
{
    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private static readonly Regex AnyTime = new("\\d{4}-\\d{2}-\\d{2}T[0-9:.]+(Z|[+-]\\d{2}:\\d{2})?", RegexOptions.Compiled);

    /// <summary>Member names of a default or a goal, none of which an answer outside the side's own strategy read may hold.</summary>
    private static readonly Regex DefaultMember = new(
        "\"(\\w*(default|notset|goal|picked|strateg|guardrail|copiedfrom)\\w*)\"\\s*:",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly DefaultStrategyPrivacyHost _host;

    public DefaultStrategyPrivacyTests(DefaultStrategyPrivacyHost host)
    {
        _host = host;
    }

    /// <summary>A marker unique to the run, in letters only.</summary>
    private static string Marker(string prefix)
        => prefix + new string(Guid.NewGuid().ToString("N").Select(c => char.IsDigit(c) ? (char)('g' + (c - '0')) : c).ToArray());

    /// <summary>Every answer the party gets about the deal, status and body each, with IDs, times and the listing's word in a fixed form.</summary>
    private static async Task<SortedDictionary<string, string>> ReadsAsync(ListingParty party, Guid listing, Guid negotiation, Guid offer, string word)
    {
        var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
        async Task Add(string row, Task<HttpResponseMessage> sending)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            reads[row] = $"{(int)response.StatusCode} {AnyTime.Replace(AnyId.Replace(text.Replace(word, "(word)", StringComparison.Ordinal), "(id)"), "(time)")}";
        }

        await Add("negotiation", party.Client.GetAsync($"/negotiations/{negotiation}"));
        await Add("history", party.Client.GetAsync($"/negotiations/{negotiation}/history"));
        await Add("offer", party.Client.GetAsync($"/offers/{offer}"));
        await Add("listing", party.Client.GetAsync($"/artifacts/{listing}"));
        await Add("search", party.Client.GetAsync($"/search/artifacts?q={word}"));
        return reads;
    }

    /// <summary>The lists, which hold both deals: read once, checked for what they may not hold.</summary>
    private static async Task<string> ListsAsync(ListingParty party)
    {
        var texts = new List<string>();
        foreach (var path in new[] { "/negotiations", "/offers", "/artifacts" })
        {
            using var response = await party.Client.GetAsync(path);
            texts.Add(await response.Content.ReadAsStringAsync());
        }

        return string.Join('\n', texts);
    }

    private static void AssertHoldsNone(string what, string text, params string[] secrets)
    {
        var member = DefaultMember.Match(text);
        Assert.False(member.Success, $"{what} holds the member {member.Value}: {text}");
        foreach (var secret in secrets)
            Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what} holds {secret}: {text}");
    }

    [Fact]
    public async Task T63_21_NoReadEventOrDoorwayAnswer_TellsTheOtherSidesDefaultOrGoal_EachPartyReadsItsOwnSideOnly()
    {
        var seller = await DoorwayTestSupport.PartyAsync(_host, "seller");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");
        var marker = Marker("SellerDefault");
        var own = await CreateIdAsync(seller.Client, JsonSerializer.Serialize(new
        {
            name = $"{marker} name",
            strategyBody = $"{marker} body",
            guardrails = new { lowestValue = 123.45m, highestValue = 678.9m, currency = "USD" },
        }));
        using (var mark = await SendAsync(seller.Client, HttpMethod.Put, $"/strategies/{own}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        using (var goal = await SendAsync(seller.Client, HttpMethod.Put, "/profile/negotiation-goal", """{"goal":"few-offers"}"""))
            Assert.Equal(HttpStatusCode.OK, goal.StatusCode);

        // The deal: the seller's own default and goal; the buyer names a goal at the start.
        var word = $"Sealed{Guid.NewGuid():N}";
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client, ListingTestHarness.Body($"{word} bike"));
        var mark0 = await EventTestSupport.MarkAsync(_host);
        Guid negotiation;
        using (var start = await ListingTestHarness.PostJsonAsync(buyer.Client, "/negotiations", $$"""{"artifactId":"{{listing}}","callerIntent":"buy","goal":"express"}"""))
            negotiation = (await JsonOfAsync(start, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Client, negotiation, 500m));
        var sellersCopy = Assert.Single(await SideRowsAsync(_host, seller.Sub, negotiation));
        Assert.Equal(StrategyDefaultKind.Own, sellersCopy.DefaultKind);

        // Its twin: the seller's mark taken off, so the platform's defaults, and no goal named.
        using (var unmark = await SendAsync(seller.Client, HttpMethod.Delete, $"/strategies/{own}/default"))
            Assert.Equal(HttpStatusCode.NoContent, unmark.StatusCode);
        using (var goal = await SendAsync(seller.Client, HttpMethod.Put, "/profile/negotiation-goal", """{"goal":"fair-value"}"""))
            Assert.Equal(HttpStatusCode.OK, goal.StatusCode);
        var twinWord = $"Sealed{Guid.NewGuid():N}";
        var twinListing = await ListingTestHarness.CreateIdAsync(seller.Client, ListingTestHarness.Body($"{twinWord} bike"));
        var twin = await NegotiationStartHelper.StartIdAsync(buyer.Client, twinListing);
        var twinOffer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Client, twin, 500m));
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await SideRowsAsync(_host, seller.Sub, twin)).DefaultKind);

        var sellersSecrets = new[] { marker, own.ToString(), sellersCopy.Id.ToString(), "123.45", "678.9", "few-offers", "\"own\"" };
        var buyersSecrets = new[] { "express" };
        foreach (var (party, others) in new[] { (seller.Person, buyersSecrets), (buyer.Person, sellersSecrets) })
        {
            var reads = await ReadsAsync(party, listing, negotiation, offer, word);
            var twinReads = await ReadsAsync(party, twinListing, twin, twinOffer, twinWord);
            Assert.Equal(twinReads.Keys, reads.Keys);
            foreach (var (row, text) in reads)
            {
                Assert.True(text == twinReads[row], $"{row} differs from the twin's:\n{text}\n{twinReads[row]}");
                AssertHoldsNone(row, text, others);
            }

            AssertHoldsNone("lists", await ListsAsync(party), others);
        }

        // The events of the deal: none holds a default or a goal of either side.
        foreach (var e in await EventTestSupport.EventsOfListingAsync(_host, listing, mark0))
            AssertHoldsNone($"event {e.Type}", JsonSerializer.Serialize(e), [.. sellersSecrets, .. buyersSecrets]);

        // Each party's strategy read: its own side only; its doorway read the same.
        var sellersRead = (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetRawText();
        Assert.Contains(marker, sellersRead, StringComparison.Ordinal);
        Assert.Contains("\"goal\":\"few-offers\"", sellersRead, StringComparison.Ordinal);
        foreach (var secret in buyersSecrets)
            Assert.DoesNotContain(secret, sellersRead, StringComparison.OrdinalIgnoreCase);
        var buyersRead = (await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation))).GetRawText();
        Assert.Contains("\"goal\":\"express\"", buyersRead, StringComparison.Ordinal);
        foreach (var secret in sellersSecrets)
            Assert.DoesNotContain(secret, buyersRead, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(seller.Sub, buyersRead, StringComparison.OrdinalIgnoreCase);

        using (var doorway = await DoorwayTestSupport.InvokeAsync(buyer.Assistant, "get_strategy", new { negotiationId = negotiation }))
        {
            var text = await doorway.Content.ReadAsStringAsync();
            Assert.True(doorway.StatusCode == HttpStatusCode.OK, text);
            foreach (var secret in sellersSecrets)
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        using (var doorway = await DoorwayTestSupport.InvokeAsync(seller.Assistant, "get_strategy", new { negotiationId = negotiation }))
        {
            var text = await doorway.Content.ReadAsStringAsync();
            Assert.True(doorway.StatusCode == HttpStatusCode.OK, text);
            foreach (var secret in buyersSecrets)
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
