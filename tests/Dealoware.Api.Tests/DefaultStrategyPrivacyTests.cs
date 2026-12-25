using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Api.Doorway;
using Dealoware.Api.Strategies;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
/// side. No answer of a negotiation, offer, history, list, search, listing or connector, no
/// event and no doorway answer to the other side's assistant holds a side's default kind, type, goal or not-set
/// names, or tells whether it has a default: each party's reads of a deal where the seller has its
/// own default and the buyer named a goal are the same, but for IDs, times and the listing's
/// word, as of a twin deal with the platform's defaults and no goal. Each party's
/// <c>GET /negotiations/{id}/strategy</c> shows its own side only. T63-21. And no log line of a
/// start, a mark, a goal, a detach, a copy's <c>PATCH</c>, a doorway refusal or waiting accept, a
/// console change, a fill or the seed holds a guidance, a guardrail value, a goal or a copy ID; the
/// fill's and the seed's lines give counts only (4.5): T63-29. On both databases (the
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

    /// <summary>The time a connector answers it was called at, which changes with every call (as <c>StrategyPrivacyTests</c>).</summary>
    private static readonly Regex CallTime = new("\"(\\w+At)\":\"[^\"]*\"", RegexOptions.Compiled);

    /// <summary>
    /// Every answer the party gets about the deal, status and body each, with IDs, times and the
    /// listing's word in a fixed form: the negotiation, its history, the offer, the listing, a
    /// search that finds it, and the three connectors (their call time in a fixed form).
    /// </summary>
    private static async Task<SortedDictionary<string, string>> ReadsAsync(ListingParty party, Guid listing, Guid negotiation, Guid offer, string word)
    {
        var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
        async Task Add(string row, Task<HttpResponseMessage> sending, bool connector = false)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            if (connector)
                text = CallTime.Replace(text, "\"$1\":\"(the call's time)\"");
            reads[row] = $"{(int)response.StatusCode} {AnyTime.Replace(AnyId.Replace(text.Replace(word, "(word)", StringComparison.Ordinal), "(id)"), "(time)")}";
        }

        await Add("negotiation", party.Client.GetAsync($"/negotiations/{negotiation}"));
        await Add("history", party.Client.GetAsync($"/negotiations/{negotiation}/history"));
        await Add("offer", party.Client.GetAsync($"/offers/{offer}"));
        await Add("listing", party.Client.GetAsync($"/artifacts/{listing}"));
        await Add("search", party.Client.GetAsync($"/search/artifacts?q={word}"));
        await Add("grok", ListingTestHarness.PostJsonAsync(party.Client, "/connectors/grok/initiate", JsonSerializer.Serialize(new { negotiationId = negotiation })), connector: true);
        await Add("muse", ListingTestHarness.PostJsonAsync(party.Client, "/connectors/muse/call", JsonSerializer.Serialize(new { negotiationId = negotiation, operation = "get_status" })), connector: true);
        await Add("dot", ListingTestHarness.PostJsonAsync(party.Client, "/connectors/dot/plugin", JsonSerializer.Serialize(new { negotiationId = negotiation, pluginAction = "view" })), connector: true);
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

    // ---- T63-29: the logs -------------------------------------------------------------------

    /// <summary>The counts-only form of a fill's or the seed's line: a fixed text, then names with whole numbers.</summary>
    private static readonly Regex CountsOnly = new("^[A-Z][a-z ]+: [A-Za-z]+=\\d+(, [A-Za-z]+=\\d+)*$", RegexOptions.Compiled);

    /// <summary>The message part of a collected line (category|level|message|exception type|exception message).</summary>
    private static string MessageOf(string line) => line.Split('|')[2];

    [Fact]
    public async Task T63_29_NoLogLine_HoldsAGuidanceAGuardrailValueAGoalOrACopyId_TheFillAndSeedLinesCountsOnly()
    {
        var from = _host.LogCollector.Lines.Count;
        var guidance = Marker("OwnGuidance");
        var consoleGuidance = Marker("ConsoleGuidance");
        const string ProfileGoal = NegotiationGoals.MaxBenefits;
        const string StartGoal = NegotiationGoals.UnlimitedTime;
        var seller = await DoorwayTestSupport.PartyAsync(_host, "seller");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");

        // A mark: the seller's own default, its guidance and its prices.
        var own = await CreateIdAsync(seller.Client, JsonSerializer.Serialize(new
        {
            name = $"{guidance} name",
            strategyBody = $"{guidance} body",
            guardrails = new { lowestValue = 5817.29m, highestValue = 8903.61m, currency = "USD", noLimit = new[] { "endTime" } },
        }));
        using (var mark = await SendAsync(seller.Client, HttpMethod.Put, $"/strategies/{own}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        // A goal on the profile; each party's read of its default.
        using (var goal = await SendAsync(seller.Client, HttpMethod.Put, "/profile/negotiation-goal", $$"""{"goal":"{{ProfileGoal}}"}"""))
            Assert.Equal(HttpStatusCode.OK, goal.StatusCode);
        foreach (var party in new[] { seller, buyer })
        {
            using var read = await party.Client.GetAsync("/profile/default-strategy");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        // A start naming a goal: the buyer's side gets the platform's default, its prices not set.
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        Guid negotiation;
        using (var start = await ListingTestHarness.PostJsonAsync(buyer.Client, "/negotiations", $$"""{"artifactId":"{{listing}}","callerIntent":"buy","goal":"{{StartGoal}}"}"""))
            negotiation = (await JsonOfAsync(start, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(StrategyDefaultKind.Platform, Assert.Single(await SideRowsAsync(_host, buyer.Sub, negotiation)).DefaultKind);

        // The doorway's place, refused notSet; the person's PATCH fills the prices in.
        await DoorwayMoveSupport.AssertRefusedAsync(
            DoorwayTestSupport.InvokeAsync(buyer.Assistant, "create_offer", DoorwayMoveSupport.Place(negotiation, 6500m)),
            DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);
        await EditCopyOkAsync(buyer.Client, OnNegotiation(negotiation), """{"guardrails":{"lowestValue":6125.47,"highestValue":7391.83,"currency":"USD"}}""");

        // An accept that waits, platformDefault among its reasons.
        var offer = await WaitingAcceptSupport.OfferByHandAsync(seller, negotiation, 6500m);
        var waiting = await DoorwayMoveSupport.WaitsOkAsync(buyer.Assistant, offer);
        Assert.Contains("platformDefault", (await WaitingAcceptSupport.ReadWaitingAsync(buyer.Client, waiting)).GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));

        // A detach: the seller's side gets its own default again.
        await AttachOkAsync(seller.Client, OnNegotiation(negotiation), await CreateIdAsync(seller.Client, """{"name":"TEST attached"}"""));
        using (var detach = await DetachAsync(seller.Client, OnNegotiation(negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal(StrategyDefaultKind.Own, Assert.Single(await SideRowsAsync(_host, seller.Sub, negotiation), r => r.DetachedAt is null).DefaultKind);

        // A console change: a draft with its guidance made, then changed.
        var session = await SpeedTestSupport.AdminSessionAsync(_host);
        string tag;
        Guid draft;
        using (var created = await SpeedTestSupport.AdminSendAsync(_host, HttpMethod.Post, AdminPlatformDefaultsEndpoints.BasePath, session,
                   JsonSerializer.Serialize(new { type = "rental", name = "TEST draft", strategyBody = $"{consoleGuidance} first", guardrails = new { maxRounds = 6, endsAfterMinutes = 1_440 } })))
        {
            var text = await created.Content.ReadAsStringAsync();
            Assert.True(created.StatusCode == HttpStatusCode.Created, text);
            draft = JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
            tag = created.Headers.ETag!.ToString();
        }

        using (var changed = await SpeedTestSupport.AdminSendAsync(_host, HttpMethod.Patch, $"{AdminPlatformDefaultsEndpoints.BasePath}/{draft:D}", session,
                   JsonSerializer.Serialize(new { strategyBody = $"{consoleGuidance} second" }), new Dictionary<string, string> { ["If-Match"] = tag }))
            Assert.True(changed.StatusCode == HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());

        // A fill: a negotiation as the previous release left it, given its defaults by the engine's run.
        var older = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        await WithoutDefaultCopiesAsync(_host, older);
        await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == older).ExecuteUpdateAsync(s => s.SetProperty(n => n.StrategyDefaultsGiven, false)));
        var service = _host.Services.GetServices<IHostedService>().OfType<StrategyFillService>().Single();
        Assert.NotNull(await service.RunOnceAsync(CancellationToken.None));
        Assert.Equal(2, (await SideRowsAsync(_host, seller.Sub, older)).Count + (await SideRowsAsync(_host, buyer.Sub, older)).Count);

        // The migrate step's seed and full pass: counts only.
        var output = new StringWriter(CultureInfo.InvariantCulture);
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            Assert.Equal(0, await DatabaseMigrateCommand.SeedPlatformDefaultsAsync(db, output));
            Assert.Equal(0, await DatabaseMigrateCommand.GiveStrategyDefaultsAsync(db, output));
        }

        var written = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, written.Length);
        Assert.All(written, line => Assert.Matches(CountsOnly, line));

        // No line of any category holds a guidance, a guardrail value, a goal or a copy ID.
        var lines = _host.LogCollector.Lines.Skip(from).ToList();
        var copies = await ReadAsync(_host, db => db.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == seller.Sub || a.OwnerParticipantId == buyer.Sub)
            .Select(a => a.Id).ToListAsync());
        Assert.True(copies.Count >= 6, $"{copies.Count} copies");
        var secrets = new List<string> { guidance, consoleGuidance, "5817.29", "8903.61", "6125.47", "7391.83", ProfileGoal, StartGoal };
        secrets.AddRange(copies.SelectMany(id => new[] { id.ToString("D"), id.ToString("N") }));
        foreach (var secret in secrets)
            Assert.DoesNotContain(lines, l => l.Contains(secret, StringComparison.OrdinalIgnoreCase));

        // The fill's lines in the log, as the seed's: counts only, and the run gave this one.
        var fills = lines.Where(l => l.StartsWith(typeof(StrategyFillService).FullName + "|", StringComparison.Ordinal)).Select(MessageOf).ToList();
        Assert.Contains(fills, m => m.StartsWith("Strategy defaults given: ", StringComparison.Ordinal));
        Assert.All(fills, m => Assert.Matches(CountsOnly, m));
    }
}
