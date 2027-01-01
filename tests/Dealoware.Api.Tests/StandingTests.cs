using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dealoware.Domain.Ratings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T49-12 to T49-15 (E10.1, E10.3, T49 task document 2.2, 2.4, 2.7): a person's own standing,
/// <c>GET /profile/standing</c>. Nothing is written at sign-up, at a bot's create or at a listing's
/// create, and a person with no rating stands at <c>new</c> with no reasons; with one, its level and
/// its reasons in order, never the score or a time. A participant's key and its token, a <c>full</c>
/// bot's key and a pass read it; an assistant key is 403 and no sign-in 401. And with ratings set on
/// both parties of a deal, on a bot and on the listing, no other answer of the engine changes or
/// holds any of them: to the other party, a stranger, either side's assistant, the rated person or
/// the operator. Runs on both databases (the PostgreSQL CI job runs it by name).
/// </summary>
public class StandingTests
{
    private const string Path = "/profile/standing";

    private static Task<HttpResponseMessage> RateAsync(PlatformTestHost host, string subject, int score, string level, params string[] reasons)
        => SignedAsync(host, HttpMethod.Put, $"/platform/{subject}/rating", new { score, level, reasons });

    private static async Task RateOkAsync(PlatformTestHost host, string subject, int score, string level, params string[] reasons)
    {
        using var response = await RateAsync(host, subject, score, level, reasons);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{subject}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<string> TextAsync(HttpClient client, string path = Path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {text}");
        return text;
    }

    private const string Unrated = """{"level":"new","reasons":[]}""";

    // ---- T49-12: nothing written at the creates ----

    [Fact]
    public async Task T49_12_SignUp_ABotsCreate_AndAListingsCreate_WriteNoRating()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var full = await CreateBotAsync(host, sub);
        var assistant = await CreateBotAsync(host, sub, "assistant");
        using var client = KeyClient(host, full.ApiKey);
        var listing = await ListingTestHarness.CreateIdAsync(client);

        // The engine's own sign-up, open on a host with no Platform.
        await using var open = PlatformTestHost.WithoutIdentity();
        var party = await SpeedTestSupport.RegisterAsync(open);
        var ownListing = await ListingTestHarness.CreateIdAsync(party.Client);

        var subjects = new[] { id, full.BotId, assistant.BotId, listing, party.Id, ownListing };
        foreach (var each in new[] { host, open })
            Assert.Equal(0, await each.ReadAsync(db => db.Ratings.CountAsync(r => subjects.Contains(r.SubjectId))));
        Assert.Equal(Unrated, await TextAsync(client));
        Assert.Equal(Unrated, await TextAsync(party.Client));
        // Reading it writes none either.
        foreach (var each in new[] { host, open })
            Assert.Equal(0, await each.ReadAsync(db => db.Ratings.CountAsync(r => subjects.Contains(r.SubjectId))));
    }

    // ---- T49-13: the answer ----

    [Fact]
    public async Task T49_13_TheStanding_IsTheLevelAndTheReasonsInOrder_NeverTheScoreOrATime()
    {
        await using var host = new PlatformTestHost();
        var (sub, id) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        using var client = KeyClient(host, bot.ApiKey);
        var listing = await ListingTestHarness.CreateIdAsync(client);
        Assert.Equal(Unrated, await TextAsync(client));

        // Its bot's and its listing's ratings are stored and not answered here.
        await RateOkAsync(host, $"bots/{bot.BotId}", 100, RatingLevels.Low, "Of the bot.");
        await RateOkAsync(host, $"listings/{listing}", 100, RatingLevels.Trusted, "Of the listing.");
        Assert.Equal(Unrated, await TextAsync(client));

        await RateOkAsync(host, $"participants/{sub}", 720, RatingLevels.Known, "Zeta first.", "Alpha second.", "Most deals went through.");
        Assert.Equal("""{"level":"known","reasons":["Zeta first.","Alpha second.","Most deals went through."]}""", await TextAsync(client));

        host.Clock.Move(TimeSpan.FromMinutes(1));
        await RateOkAsync(host, $"participants/{sub}", 5, RatingLevels.Low, "Two deals did not go through.");
        Assert.Equal("""{"level":"low","reasons":["Two deals did not go through."]}""", await TextAsync(client));

        // A stored name that is no longer on the list reads as new with no reasons.
        await host.ReadAsync(db => db.Ratings.Where(r => r.SubjectId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Level, "gold")));
        Assert.Equal(Unrated, await TextAsync(client));
    }

    // ---- T49-14: who may read it ----

    [Fact]
    public async Task T49_14_AParticipantsKeyAndToken_AFullBot_AndAPass_ReadIt_AnAssistantIs403_NoSignInIs401()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        await RateOkAsync(host, $"participants/{sub}", 720, RatingLevels.Known, "Yours.");
        const string own = """{"level":"known","reasons":["Yours."]}""";
        var full = await CreateBotAsync(host, sub);
        using var bot = KeyClient(host, full.ApiKey);
        Assert.Equal(own, await TextAsync(bot));
        using (var token = SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, full.ApiKey)))
            Assert.Equal(own, await TextAsync(token));
        using (var pass = await WithPassAsync(host, await IssuePassAsync(host, sub, NewSession()), HttpMethod.Get, Path))
            Assert.Equal(own, (await JsonOf(pass, HttpStatusCode.OK)).GetRawText());

        // A participant's own key (made before the Platform's rule), and its token: its own standing.
        var other = await UnmarkedPartyAsync(host);
        Assert.Equal(Unrated, await TextAsync(other.Client));
        using (var token = SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, other.ApiKey)))
            Assert.Equal(Unrated, await TextAsync(token));
        // No parameter names another participant.
        Assert.Equal(Unrated, await TextAsync(other.Client, $"{Path}?participant={Uri.EscapeDataString(sub)}&sub={Uri.EscapeDataString(sub)}"));

        var assistant = await CreateBotAsync(host, sub, "assistant");
        using (var client = KeyClient(host, assistant.ApiKey))
        using (var refused = await client.GetAsync(Path))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.DoesNotContain("Yours.", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var none = host.ClientFrom())
        {
            using var refused = await none.GetAsync(Path);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal(string.Empty, await refused.Content.ReadAsStringAsync());
        }

        // Signed by the Platform with no pass, it is nobody's standing.
        using (var signed = await SignedAsync(host, HttpMethod.Get, Path))
            Assert.Equal(HttpStatusCode.Unauthorized, signed.StatusCode);
    }

    // ---- T49-15: no other answer holds a rating ----

    /// <summary>A member that would name a rating: its score, its level, a standing or its reasons.</summary>
    private static readonly Regex RatingMember = new("\"\\w*(rating|score|level|standing|reasons)\\w*\"\\s*:", RegexOptions.IgnoreCase);

    /// <summary>
    /// T28: a party's two reads of its negotiations say with <c>standing</c> where the offers stand,
    /// which is no rating. Such a read without it: it may stand only at the top of the negotiation, or
    /// of each item of the list, and holds exactly its three offers, each null or an amount and a
    /// currency. Anything else fails here, or stays in the text for <see cref="RatingMember"/>.
    /// </summary>
    private static string WithoutTheOffersStanding(string answer)
    {
        var start = answer.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
            return answer;

        var body = JsonNode.Parse(answer[start..])!.AsObject();
        foreach (var negotiation in body["items"] is JsonArray items ? items.Select(i => i!.AsObject()) : [body])
        {
            var standing = Assert.IsType<JsonObject>(negotiation["standing"]);
            Assert.Equal(["myOpenOffer", "theirOpenOffer", "agreed"], standing.Select(m => m.Key));
            foreach (var (_, offer) in standing)
            {
                if (offer is null)
                    continue;
                var members = Assert.IsType<JsonObject>(offer);
                Assert.Equal(["amount", "currency"], members.Select(m => m.Key));
                Assert.True(members["amount"] is null || members["amount"]!.GetValueKind() == JsonValueKind.Number, answer);
                Assert.True(members["currency"] is null || members["currency"]!.GetValueKind() == JsonValueKind.String, answer);
            }

            negotiation.Remove("standing");
        }

        return answer[..start] + body.ToJsonString();
    }

    /// <summary>The test of the exception above: a rating put into the offers' standing, or a standing anywhere else, is still found.</summary>
    [Theory]
    [InlineData("""{"standing":{"myOpenOffer":null,"theirOpenOffer":{"amount":500,"currency":"USD"},"agreed":null}}""", true)]
    [InlineData("""{"items":[{"standing":{"myOpenOffer":null,"theirOpenOffer":null,"agreed":{"amount":null,"currency":null}}}],"nextCursor":null}""", true)]
    [InlineData("""{"items":[],"nextCursor":null}""", true)]
    [InlineData("""{"standing":{"myOpenOffer":null,"theirOpenOffer":null,"agreed":null,"level":"low"}}""", false)]
    [InlineData("""{"standing":{"myOpenOffer":null,"theirOpenOffer":{"amount":500,"currency":"USD","score":13},"agreed":null}}""", false)]
    [InlineData("""{"standing":{"myOpenOffer":null,"theirOpenOffer":{"amount":500,"currency":["Late."]},"agreed":null}}""", false)]
    [InlineData("""{"standing":{"level":"low","reasons":["Late."]}}""", false)]
    [InlineData("""{"standing":"low"}""", false)]
    [InlineData("""{"items":[{"standing":{"myOpenOffer":null,"theirOpenOffer":null,"agreed":null,"reasons":[]}}],"nextCursor":null}""", false)]
    [InlineData("""{"standing":{"myOpenOffer":null,"theirOpenOffer":null,"agreed":null},"listing":{"standing":"low"}}""", false)]
    [InlineData("""{"standing":{"myOpenOffer":null,"theirOpenOffer":null,"agreed":null},"counterpartyLevel":"low"}""", false)]
    [InlineData("""{"items":[{"standing":{"myOpenOffer":null,"theirOpenOffer":null,"agreed":null}}],"standing":"low"}""", false)]
    public void T49_15_TheOffersStanding_IsAllowedAsItIs_AndARatingBesideOrInItIsNot(string body, bool allowed)
    {
        var refused = Record.Exception(() => Assert.DoesNotMatch(RatingMember, WithoutTheOffersStanding("200  " + body)));

        if (allowed)
            Assert.Null(refused);
        else
            Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(refused);
    }

    /// <summary>The time a connector answers it was called at, which changes with every call.</summary>
    private static readonly Regex CallTime = new("\"(\\w+At)\":\"[^\"]*\"", RegexOptions.Compiled);

    /// <summary>The count of the assistant's calls today, which this test's own doorway reads move.</summary>
    private static readonly Regex CallCount = new(
        "(\"(?:usedUnits|remainingUnits|usagePercentage)\":|\"safetyUsed\",\"fieldClass\":\"DoorwayFacts\",\"value\":)[0-9.]+", RegexOptions.Compiled);

    /// <summary>Every answer of the engine a caller can ask about the deal and about itself, status and body each.</summary>
    private static async Task<SortedDictionary<string, string>> ReadsAsync(
        ListingParty caller, HttpClient? assistant, Guid listing, Guid negotiation, Guid offer, string word)
    {
        var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
        async Task Add(string row, Task<HttpResponseMessage> sending, bool timed = false)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            reads[row] = $"{(int)response.StatusCode} {response.Headers.ETag} {CallCount.Replace(timed ? CallTime.Replace(text, "\"$1\":\"(the call's time)\"") : text, "$1(the calls so far)")}";
        }

        foreach (var path in new[]
                 {
                     $"/artifacts/{listing}", "/artifacts", $"/search/artifacts?q={word}", $"/negotiations/{negotiation}", "/negotiations",
                     $"/negotiations/{negotiation}/history", $"/negotiations/{negotiation}/strategy", $"/offers/{offer}", "/offers", "/profile",
                     "/profile/default-strategy", "/profile/strategy-defaults", "/budget/status", "/waiting-accepts", "/callbacks",
                 })
            await Add(path, caller.Client.GetAsync(path));
        await Add("grok", ListingTestHarness.PostJsonAsync(caller.Client, "/connectors/grok/initiate", JsonSerializer.Serialize(new { negotiationId = negotiation })), timed: true);
        await Add("muse", ListingTestHarness.PostJsonAsync(caller.Client, "/connectors/muse/call", JsonSerializer.Serialize(new { negotiationId = negotiation, operation = "get_status" })), timed: true);
        await Add("dot", ListingTestHarness.PostJsonAsync(caller.Client, "/connectors/dot/plugin", JsonSerializer.Serialize(new { negotiationId = negotiation, pluginAction = "view" })), timed: true);
        if (assistant is null)
            return reads;

        foreach (var tool in DoorwayTestSupport.Reads.Append("list_negotiations"))
        {
            object? parameters = tool switch
            {
                "get_listing" => new { artifactId = listing },
                "get_negotiation" or "get_strategy" => new { negotiationId = negotiation },
                "list_artifacts" => new { q = word },
                _ => null,
            };
            await Add($"doorway {tool}", DoorwayTestSupport.InvokeAsync(assistant, tool, parameters));
        }

        return reads;
    }

    [Fact]
    public async Task T49_15_WithBothParties_ABotAndTheListingRated_NoOtherAnswerChanges_OrHoldsARating()
    {
        await using var host = new PlatformTestHost();
        var seller = await DoorwayTestSupport.PartyAsync(host, "seller");
        var buyer = await DoorwayTestSupport.PartyAsync(host, "buyer");
        var stranger = await DoorwayTestSupport.PartyAsync(host, "stranger");
        var word = $"Rated{TestIds.Letters(12)}";
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client, ListingTestHarness.Body($"{word} bike"));
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(seller.Client, negotiation, 500m));
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        var (sellerId, buyerId) = await host.ReadAsync(async db => (
            await db.Participants.Where(p => p.Sub == seller.Sub).Select(p => p.Id).SingleAsync(),
            await db.Participants.Where(p => p.Sub == buyer.Sub).Select(p => p.Id).SingleAsync()));

        async Task<Dictionary<string, SortedDictionary<string, string>>> AllAsync()
        {
            var all = new Dictionary<string, SortedDictionary<string, string>>();
            foreach (var (name, party) in new[] { ("seller", seller), ("buyer", buyer), ("stranger", stranger) })
                all[name] = await ReadsAsync(party.Person, party.Assistant, listing, negotiation, offer, word);
            var operators = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in new[]
                     {
                         $"/admin/api/participants/{sellerId}", $"/admin/api/participants/{buyerId}", "/admin/api/participants",
                         $"/admin/api/artifacts/{listing}", "/admin/api/artifacts", $"/admin/api/negotiations/{negotiation}", "/admin/api/negotiations",
                         $"/admin/api/negotiations/{negotiation}/history", $"/admin/api/offers/{offer}", "/admin/api/offers",
                     })
            {
                using var response = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, path, session);
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {text}");
                operators[path] = text;
            }

            all["operator"] = operators;
            return all;
        }

        var before = await AllAsync();
        // Each party's reads are real answers, not refusals that would say nothing in any case
        // (but GET /artifacts/{id}, which is the owner's alone).
        foreach (var caller in new[] { "seller", "buyer" })
        {
            Assert.All(before[caller], r => Assert.True(
                r.Value.StartsWith(caller == "buyer" && r.Key == $"/artifacts/{listing}" ? "404 " : "200 ", StringComparison.Ordinal),
                $"{caller} {r.Key}: {r.Value}"));
        }

        var eventsBefore = await EventTestSupport.MarkAsync(host);

        // The marks: every rated subject has a reason of its own; the two people a level each.
        var marks = new List<string>();
        string Mark(string of)
        {
            marks.Add($"TESTmark{of}{TestIds.Letters(10)}");
            return marks[^1];
        }

        var sellersReason = Mark("Seller");
        var buyersReason = Mark("Buyer");
        await RateOkAsync(host, $"participants/{seller.Sub}", 987, RatingLevels.Trusted, sellersReason);
        await RateOkAsync(host, $"participants/{buyer.Sub}", 13, RatingLevels.Low, buyersReason);
        await RateOkAsync(host, $"bots/{seller.BotId}", 986, RatingLevels.Trusted, Mark("Bot"));
        await RateOkAsync(host, $"listings/{listing}", 985, RatingLevels.Trusted, Mark("Listing"));
        // Setting a rating tells nobody: no event.
        Assert.Equal(eventsBefore, await EventTestSupport.MarkAsync(host));

        // Every answer, byte for byte as before the ratings, to every caller.
        var after = await AllAsync();
        foreach (var (caller, reads) in after)
        {
            Assert.Equal(before[caller].Keys, reads.Keys);
            foreach (var (row, text) in reads)
            {
                Assert.True(before[caller][row] == text, $"{caller} {row} changed with the ratings:\n{before[caller][row]}\n{text}");
                AssertHoldsNoRating($"{caller} {row}", text, SaysWhereItsOffersStand(row));
            }
        }

        // The operator's list of uses grew by the four sets, and says none of what was set.
        using (var uses = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, "/admin/api/platform-uses", session))
        {
            var text = await uses.Content.ReadAsStringAsync();
            Assert.Contains("\"rating-set\"", text, StringComparison.Ordinal);
            AssertHoldsNoRating("operator platform-uses", text);
        }

        // The accept and the deal made after the ratings, each party's reads of it, and every event.
        string accepted;
        using (var accept = await ListingTestHarness.AcceptAsync(buyer.Client, offer))
        {
            accepted = await accept.Content.ReadAsStringAsync();
            Assert.True(accept.StatusCode == HttpStatusCode.OK, accepted);
        }

        AssertHoldsNoRating("the accept", accepted);
        foreach (var (caller, reads) in await AllAsync())
        {
            foreach (var (row, text) in reads)
                AssertHoldsNoRating($"{caller} {row} after the accept", text, SaysWhereItsOffersStand(row));
        }

        var events = await EventTestSupport.EventsOfListingAsync(host, listing);
        Assert.Contains(events, e => e.Type == Dealoware.Domain.Events.EngineEvent.Deal);
        Assert.All(events, e => AssertHoldsNoRating($"event {e.Type}", JsonSerializer.Serialize(e)));
        var deal = await host.ReadAsync(db => db.DealRecords.AsNoTracking().SingleAsync(d => d.NegotiationId == negotiation));
        AssertHoldsNoRating("the signed deal", deal.Body);

        // Only the person's own standing holds its level and reason, and nobody else's.
        Assert.Equal($$"""{"level":"trusted","reasons":["{{sellersReason}}"]}""", await TextAsync(seller.Client));
        Assert.Equal($$"""{"level":"low","reasons":["{{buyersReason}}"]}""", await TextAsync(buyer.Client));
        Assert.Equal(Unrated, await TextAsync(stranger.Client));

        // T28: GET /negotiations and GET /negotiations/{id}, and no other answer.
        bool SaysWhereItsOffersStand(string row) => row == "/negotiations" || row == $"/negotiations/{negotiation}";

        void AssertHoldsNoRating(string what, string text, bool offersStanding = false)
        {
            foreach (var mark in marks)
                Assert.False(text.Contains(mark, StringComparison.OrdinalIgnoreCase), $"{what} holds {mark}: {text}");
            Assert.False(text.Contains("\"trusted\"", StringComparison.OrdinalIgnoreCase), $"{what} holds a level: {text}");
            var member = RatingMember.Match(offersStanding ? WithoutTheOffersStanding(text) : text);
            Assert.False(member.Success, $"{what} holds the member {member.Value} {text}");
        }
    }
}
