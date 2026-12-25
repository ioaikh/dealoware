using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Strategies;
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
/// <para>
/// T62 (task document 4.3, T62-11): the same for the seller's start copy, made from the listing's
/// copy at the start: the start's answer and every read after it are as for a twin listing with no
/// copy, and the buyer reads nothing of it. T62b: the same for the buyer's copy chosen at the start
/// (<c>strategyId</c>), as against a twin start that names none.
/// </para>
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

    /// <summary>
    /// A party, its marker, and the guardrail values its originals carry, different for each side
    /// so a leak names its side. The values are secrets from the start (spec review S2).
    /// </summary>
    private sealed record Side(ListingParty Party, string Marker, string Lowest, string Highest, string EndDate)
    {
        public List<string> Secrets { get; } = [Lowest, Highest, EndDate];
    }

    private static async Task<Side> SellerAsync(IsolatedWebApplicationFactory factory)
        => new(await ListingTestHarness.RegisterAsync(factory, "strategy-seller"), Marker("SellerMark"), "123.45", "678.9", "2031-03-01");

    private static async Task<Side> BuyerAsync(IsolatedWebApplicationFactory factory)
        => new(await ListingTestHarness.RegisterAsync(factory, "strategy-buyer"), Marker("BuyerMark"), "234.56", "789.1", "2032-04-02");

    /// <summary>An original of the side's with every guardrail set and the marker in its name, body and terms.</summary>
    private static string MarkedOriginal(Side side, string where) => JsonSerializer.Serialize(new
    {
        name = $"{side.Marker} name {where}",
        strategyBody = $"{side.Marker} body {where}",
        guardrails = new
        {
            lowestValue = decimal.Parse(side.Lowest, System.Globalization.CultureInfo.InvariantCulture),
            highestValue = decimal.Parse(side.Highest, System.Globalization.CultureInfo.InvariantCulture),
            currency = "USD",
            maxRounds = 7,
            acceptNeedsOwner = false,
            acceptedTerms = new[] { $"{side.Marker} term {where}" },
            stricterAfterDeal = true
        }
    });

    /// <summary>Makes a marked original, attaches it at <paramref name="target"/>; both IDs kept as the side's secrets.</summary>
    private static async Task AttachMarkedAsync(Side side, string target, string where)
    {
        var id = await CreateIdAsync(side.Party.Client, MarkedOriginal(side, where));
        // T62 (T62-24): the end time, a secret too, is the attach's parameter.
        var copy = await AttachOkAsync(side.Party.Client, target, id, new { latestEndAt = $"{side.EndDate}T00:00:00Z" });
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

    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private static readonly Regex AnyTime = new("\\d{4}-\\d{2}-\\d{2}T[0-9:.]+(Z|[+-]\\d{2}:\\d{2})?", RegexOptions.Compiled);

    /// <summary>An answer with every ID, time and the listing's word put in a fixed form, to compare two deals.</summary>
    private static string Normalised(string text, string word)
        => AnyTime.Replace(AnyId.Replace(text.Replace(word, "(word)", StringComparison.Ordinal), "(id)"), "(time)");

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
        var seller = await SellerAsync(_factory);
        var buyer = await BuyerAsync(_factory);
        var listing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{word} bike"));
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Party.Client, listing);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, negotiation, 500m));

        // A twin of the deal, the same parties on a second listing, which never has a copy: after
        // the accept, each party's reads of the two deals must be the same but for IDs, times and
        // the listing's word (spec review S2: whether a side has a strategy is not told).
        var twinWord = $"Sealed{Guid.NewGuid():N}";
        var twinListing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{twinWord} bike"));
        var twinNegotiation = await NegotiationStartHelper.StartIdAsync(buyer.Party.Client, twinListing);
        var twinOffer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, twinNegotiation, 500m));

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
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Party.Client, twinOffer));

        foreach (var side in new[] { buyer, seller })
        {
            var reads = await ReadsAsync(side.Party, listing, negotiation, offer, word);
            foreach (var (row, text) in reads)
                AssertHoldsNone($"{side.Marker}'s {row} after the accept", text, seller, buyer);

            // The deal with copies reads as its twin with none. The lists hold both deals, so
            // they are read the same either way and are left to the scan above.
            var twin = await ReadsAsync(side.Party, twinListing, twinNegotiation, twinOffer, twinWord);
            foreach (var row in reads.Keys.Except(["negotiations", "offers", "listings"]))
            {
                var (withCopies, without) = (Normalised(reads[row], word), Normalised(twin[row], twinWord));
                Assert.True(withCopies == without, $"{side.Marker}'s {row} after the accept differs from its twin's:\n{withCopies}\n{without}");
            }
        }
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
        var seller = await SellerAsync(_factory);
        var buyer = await BuyerAsync(_factory);
        var listing = await ListingTestHarness.CreateIdAsync(seller.Party.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Party.Client, listing);
        // T63f (T63-28): each side with no copy, written to the store (the start gives each its
        // default; the defaults' own privacy is T63-21's).
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        var empty = """{"negotiationId":"$","attached":null,"applies":null,"everyAcceptWaits":true,"goal":{"goal":"fair-value","picked":false}}""".Replace("$", negotiation.ToString());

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

        // The negotiation's detach gave the seller its default (T63 2.12): removed in the store again.
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        await AttachMarkedAsync(buyer, OnNegotiation(negotiation), "negotiation");
        Assert.Equal(empty, (await ReadTargetAsync(seller.Party.Client, OnNegotiation(negotiation))).GetRawText());
    }

    // ---- T62-11: the start copy -----------------------------------------------------------------

    /// <summary>The seller's start copy on the negotiation, its ID kept as the seller's secret.</summary>
    private async Task<Guid> KeepStartCopyAsync(Side seller, Guid negotiation)
    {
        var row = Assert.Single(await SideRowsAsync(_factory, seller.Party.Sub, negotiation), r => r.DetachedAt is null);
        Assert.NotNull(row.SourceCopyId);
        seller.Secrets.Add(row.Id.ToString());
        return row.Id;
    }

    [Fact]
    public async Task T62_11_TheSellersStartCopy_ChangesNoAnswerOfTheStartOrAfterIt_AndTheBuyerReadsNoneOfIt_BeforeAndAfterTheAccept()
    {
        var seller = await SellerAsync(_factory);
        var buyer = await BuyerAsync(_factory);
        var word = $"Sealed{Guid.NewGuid():N}";
        var twinWord = $"Sealed{Guid.NewGuid():N}";
        var listing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{word} bike"));
        var twinListing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{twinWord} bike"));
        // The listing's copy before the start, so the start copies it; the twin has none.
        await AttachMarkedAsync(seller, OnListing(listing), "listing");
        var mark = await EventTestSupport.MarkAsync(_factory);

        string started, twinStarted;
        using (var start = await NegotiationStartHelper.StartAsync(buyer.Party.Client, listing))
            started = $"{(int)start.StatusCode} {Normalised(start.Headers.Location?.ToString() ?? "", word)} {Normalised(await start.Content.ReadAsStringAsync(), word)}";
        using (var start = await NegotiationStartHelper.StartAsync(buyer.Party.Client, twinListing))
            twinStarted = $"{(int)start.StatusCode} {Normalised(start.Headers.Location?.ToString() ?? "", twinWord)} {Normalised(await start.Content.ReadAsStringAsync(), twinWord)}";
        Assert.StartsWith("201", started, StringComparison.Ordinal);
        Assert.Equal(twinStarted, started);
        AssertHoldsNone("the start's answer", started, seller, buyer);

        var negotiation = (await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().Where(n => n.ArtifactId == listing).Select(n => n.Id).ToListAsync())).Single();
        var twinNegotiation = (await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().Where(n => n.ArtifactId == twinListing).Select(n => n.Id).ToListAsync())).Single();
        var startCopy = await KeepStartCopyAsync(seller, negotiation);
        // T63f (T63-28): the twin had no listing copy, so the seller got its default copy there,
        // and the buyer its default on each. The defaults' own privacy is T63-21's: here they are
        // removed in the store, so the seller's start copy is the only copy on either.
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await SideRowsAsync(_factory, seller.Party.Sub, twinNegotiation)).DefaultKind);
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        await WithoutDefaultCopiesAsync(_factory, twinNegotiation);

        // Where only the seller has a copy, the buyer reads none.
        var empty = """{"negotiationId":"$","attached":null,"applies":null,"everyAcceptWaits":true,"goal":{"goal":"fair-value","picked":false}}""".Replace("$", negotiation.ToString());
        Assert.Equal(empty, (await ReadTargetAsync(buyer.Party.Client, OnNegotiation(negotiation))).GetRawText());

        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, negotiation, 500m));
        var twinOffer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, twinNegotiation, 500m));
        await AttachMarkedAsync(buyer, OnNegotiation(negotiation), "negotiation");
        await AttachMarkedAsync(buyer, OnNegotiation(twinNegotiation), "twin");

        // The seller's own read: the start copy, applying from the negotiation.
        Assert.Equal(startCopy, (await ReadTargetAsync(seller.Party.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("copyId").GetGuid());

        async Task AssertSealedAsync(string when)
        {
            foreach (var side in new[] { buyer, seller })
            {
                var reads = await ReadsAsync(side.Party, listing, negotiation, offer, word);
                var twin = await ReadsAsync(side.Party, twinListing, twinNegotiation, twinOffer, twinWord);
                foreach (var (row, text) in reads)
                    AssertHoldsNone($"{side.Marker}'s {row} {when}", text, seller, buyer);
                foreach (var row in reads.Keys.Except(["negotiations", "offers", "listings"]))
                {
                    var (withCopy, without) = (Normalised(reads[row], word), Normalised(twin[row], twinWord));
                    Assert.True(withCopy == without, $"{side.Marker}'s {row} {when} differs from its twin's:\n{withCopy}\n{without}");
                }
            }

            await AssertOnlyItsOwnSideAsync(seller, buyer, negotiation);
            await AssertOnlyItsOwnSideAsync(buyer, seller, negotiation);
        }

        await AssertSealedAsync("before the accept");
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Party.Client, offer));
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Party.Client, twinOffer));
        await AssertSealedAsync("after the accept");

        var stored = await StoredMessagesAsync(listing, negotiation, mark);
        Assert.NotEmpty(stored);
        foreach (var message in stored)
            AssertHoldsNone("an event or deal record", message, seller, buyer);
    }

    // ---- T62-11: the buyer's chosen copy (T62b) -------------------------------------------------

    // The buyer names a marked original at the start: the start's answer, and every answer after
    // it, are as for a twin start that names none; the seller reads nothing of the buyer's copy,
    // and no event or deal record holds it, before and after the accept.
    [Fact]
    public async Task T62_11_TheBuyersChosenCopy_ChangesNoAnswerOfTheStartOrAfterIt_AndTheSellerReadsNoneOfIt_BeforeAndAfterTheAccept()
    {
        var seller = await SellerAsync(_factory);
        var buyer = await BuyerAsync(_factory);
        var word = $"Sealed{Guid.NewGuid():N}";
        var twinWord = $"Sealed{Guid.NewGuid():N}";
        var listing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{word} bike"));
        var twinListing = await ListingTestHarness.CreateIdAsync(seller.Party.Client, ListingTestHarness.Body($"{twinWord} bike"));
        var original = await CreateIdAsync(buyer.Party.Client, MarkedOriginal(buyer, "chosen"));
        buyer.Secrets.Add(original.ToString());
        var mark = await EventTestSupport.MarkAsync(_factory);

        string started, twinStarted;
        using (var start = await NegotiationStartHelper.StartWithStrategyAsync(buyer.Party.Client, listing, original, new { latestEndAt = $"{buyer.EndDate}T00:00:00Z" }))
            started = $"{(int)start.StatusCode} {Normalised(start.Headers.Location?.ToString() ?? "", word)} {Normalised(await start.Content.ReadAsStringAsync(), word)}";
        using (var start = await NegotiationStartHelper.StartAsync(buyer.Party.Client, twinListing))
            twinStarted = $"{(int)start.StatusCode} {Normalised(start.Headers.Location?.ToString() ?? "", twinWord)} {Normalised(await start.Content.ReadAsStringAsync(), twinWord)}";
        Assert.StartsWith("201", started, StringComparison.Ordinal);
        Assert.Equal(twinStarted, started);
        AssertHoldsNone("the start's answer", started, seller, buyer);

        var negotiation = (await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().Where(n => n.ArtifactId == listing).Select(n => n.Id).ToListAsync())).Single();
        var twinNegotiation = (await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().Where(n => n.ArtifactId == twinListing).Select(n => n.Id).ToListAsync())).Single();
        var chosen = Assert.Single(await SideRowsAsync(_factory, buyer.Party.Sub, negotiation));
        Assert.Equal(original, chosen.SourceStrategyId);
        buyer.Secrets.Add(chosen.Id.ToString());
        // T63f (T63-28): the twin named no strategy, so the buyer got its default copy there, and
        // the seller its default on each. The defaults' own privacy is T63-21's: here they are
        // removed in the store, so the buyer's chosen copy is the only copy on either.
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await SideRowsAsync(_factory, buyer.Party.Sub, twinNegotiation)).DefaultKind);
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        await WithoutDefaultCopiesAsync(_factory, twinNegotiation);

        // The seller has no copy on either: they read none, and nothing of the buyer's.
        foreach (var n in new[] { negotiation, twinNegotiation })
        {
            var empty = """{"negotiationId":"$","attached":null,"applies":null,"everyAcceptWaits":true,"goal":{"goal":"fair-value","picked":false}}""".Replace("$", n.ToString());
            Assert.Equal(empty, (await ReadTargetAsync(seller.Party.Client, OnNegotiation(n))).GetRawText());
        }

        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, negotiation, 500m));
        var twinOffer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Party.Client, twinNegotiation, 500m));

        async Task AssertSealedAsync(string when)
        {
            foreach (var side in new[] { buyer, seller })
            {
                var reads = await ReadsAsync(side.Party, listing, negotiation, offer, word);
                var twin = await ReadsAsync(side.Party, twinListing, twinNegotiation, twinOffer, twinWord);
                foreach (var (row, text) in reads)
                    AssertHoldsNone($"{side.Marker}'s {row} {when}", text, seller, buyer);
                foreach (var row in reads.Keys.Except(["negotiations", "offers", "listings"]))
                {
                    var (withCopy, without) = (Normalised(reads[row], word), Normalised(twin[row], twinWord));
                    Assert.True(withCopy == without, $"{side.Marker}'s {row} {when} differs from its twin's:\n{withCopy}\n{without}");
                }
            }

            // The seller's strategy read is still empty; the buyer's names its own copy.
            Assert.Equal("""{"negotiationId":"$","attached":null,"applies":null,"everyAcceptWaits":true,"goal":{"goal":"fair-value","picked":false}}""".Replace("$", negotiation.ToString()),
                (await ReadTargetAsync(seller.Party.Client, OnNegotiation(negotiation))).GetRawText());
            var buyers = await ReadTargetAsync(buyer.Party.Client, OnNegotiation(negotiation));
            Assert.Equal(chosen.Id, buyers.GetProperty("attached").GetProperty("copyId").GetGuid());
        }

        await AssertSealedAsync("before the accept");
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Party.Client, offer));
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Party.Client, twinOffer));
        await AssertSealedAsync("after the accept");

        var stored = await StoredMessagesAsync(listing, negotiation, mark);
        Assert.NotEmpty(stored);
        foreach (var message in stored)
            AssertHoldsNone("an event or deal record", message, seller, buyer);
    }
}
