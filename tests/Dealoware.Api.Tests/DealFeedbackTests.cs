using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>One host for the class: the Platform's test host.</summary>
public sealed class DealFeedbackHost : PlatformTestHost;

/// <summary>An agreed negotiation, made through the engine's calls: the buyer is party A, the seller party B.</summary>
internal sealed record AgreedDeal(ListingParty Seller, ListingParty Buyer, Guid Listing, Guid Negotiation, Guid Offer);

/// <summary>T49 (E10.2): the shared steps of the feedback tests.</summary>
internal static class DealFeedbackSupport
{
    /// <summary>The whole answer of a side that has given none.</summary>
    public const string NotGiven = """{"given":false}""";

    public static string PathOf(Guid negotiation) => $"/negotiations/{negotiation}/feedback";

    public static Task<HttpResponseMessage> GiveAsync(HttpClient party, Guid negotiation, bool wentThrough, string thumb)
        => PostJsonAsync(party, PathOf(negotiation), JsonSerializer.Serialize(new { wentThrough, thumb }));

    /// <summary>A side's first feedback, answered 201; the answer's text.</summary>
    public static async Task<string> GivenAsync(HttpClient party, Guid negotiation, bool wentThrough, string thumb)
    {
        using var response = await GiveAsync(party, negotiation, wentThrough, thumb);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
        return text;
    }

    /// <summary>The caller's own read, answered 200; its text.</summary>
    public static async Task<string> OwnAsync(HttpClient party, Guid negotiation)
    {
        using var response = await party.GetAsync(PathOf(negotiation));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        return text;
    }

    public static Task<List<DealFeedback>> RowsAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.DealFeedbacks.AsNoTracking().Where(f => f.NegotiationId == negotiation).OrderBy(f => f.Side).ToListAsync());

    public static async Task<List<EngineEvent>> EventsAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => (await EventTestSupport.EventsOfNegotiationAsync(host, negotiation)).Where(e => e.Type == EngineEvent.DealFeedback).ToList();

    /// <summary>The stored answers of <paramref name="sub"/>'s side, as a message carries them.</summary>
    public static async Task<EventMessages.FeedbackAnswers> AnswersAsync(WebApplicationFactory<Program> host, Guid negotiation, string sub)
    {
        var parties = await NegotiationAsync(host, negotiation);
        var side = sub == parties.PartyAParticipantId ? "a" : "b";
        var row = Assert.Single(await RowsAsync(host, negotiation), f => f.Side == side);
        return new EventMessages.FeedbackAnswers(row.WentThrough, row.Thumb);
    }

    /// <summary>A listing of the seller's, the buyer's start on it, the seller's offer and the buyer's accept.</summary>
    public static async Task<AgreedDeal> AgreeAsync(ListingParty seller, ListingParty buyer)
    {
        var listing = await CreateIdAsync(seller.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(seller.Client, negotiation, 500m));
        await OkAsync(AcceptAsync(buyer.Client, offer));
        return new AgreedDeal(seller, buyer, listing, negotiation, offer);
    }

    public static async Task<AgreedDeal> AgreedAsync(PlatformTestHost host)
        => await AgreeAsync(await PlatformPartyAsync(host), await PlatformPartyAsync(host));
}

/// <summary>
/// T49-20 to T49-25, T49-27 and T49-31 (E10.2, T49 task document 2.5, 2.6, 2.8): feedback after a
/// deal. Each side of an agreed negotiation gives it once and reads only its own; the same again is
/// 200, a different one 409; before an accept 409; 404 with no body for anyone who is not a party.
/// It changes nothing the other party or its assistant can read. Its event goes to the giver's
/// callback and to the Platform for the giver, with that giver's own answers, and no log line holds
/// an answer. The races are in <see cref="DealFeedbackPostgresTests"/>. Runs on both databases (the
/// PostgreSQL CI job runs it by name).
/// </summary>
[Collection("WebAppTests")]
public class DealFeedbackTests : IClassFixture<DealFeedbackHost>
{
    private readonly IsolatedWebApplicationFactory _factory;
    private readonly DealFeedbackHost _host;

    public DealFeedbackTests(IsolatedWebApplicationFactory factory, DealFeedbackHost host)
    {
        _factory = factory;
        _host = host;
    }

    // ---- T49-20: once per side ----

    [Fact]
    public async Task T49_20_EachSideGivesOnce_ItsOwnReadAnswersIt_AndTheOtherSidesSaysNotGiven_BeforeAndAfter()
    {
        var deal = await DealFeedbackSupport.AgreedAsync(_host);
        Assert.Equal(DealFeedbackSupport.NotGiven, await DealFeedbackSupport.OwnAsync(deal.Buyer.Client, deal.Negotiation));
        Assert.Equal(DealFeedbackSupport.NotGiven, await DealFeedbackSupport.OwnAsync(deal.Seller.Client, deal.Negotiation));

        string buyers;
        using (var response = await DealFeedbackSupport.GiveAsync(deal.Buyer.Client, deal.Negotiation, wentThrough: true, "up"))
        {
            buyers = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {buyers}");
            Assert.Equal(DealFeedbackSupport.PathOf(deal.Negotiation), response.Headers.Location!.ToString());
        }

        AssertAnswer(buyers, wentThrough: true, "up");
        Assert.Equal(buyers, await DealFeedbackSupport.OwnAsync(deal.Buyer.Client, deal.Negotiation));
        Assert.Equal(DealFeedbackSupport.NotGiven, await DealFeedbackSupport.OwnAsync(deal.Seller.Client, deal.Negotiation));

        var sellers = await DealFeedbackSupport.GivenAsync(deal.Seller.Client, deal.Negotiation, wentThrough: false, "down");
        AssertAnswer(sellers, wentThrough: false, "down");
        Assert.Equal(sellers, await DealFeedbackSupport.OwnAsync(deal.Seller.Client, deal.Negotiation));
        Assert.Equal(buyers, await DealFeedbackSupport.OwnAsync(deal.Buyer.Client, deal.Negotiation));

        // One row for each side: the buyer started, so it is a, and the seller b.
        Assert.Equal(
            [("a", true, "up"), ("b", false, "down")],
            (await DealFeedbackSupport.RowsAsync(_host, deal.Negotiation)).Select(f => (f.Side, f.WentThrough, f.Thumb)));

        static void AssertAnswer(string text, bool wentThrough, string thumb)
        {
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal(["given", "wentThrough", "thumb", "givenAt"], body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.True(body.GetProperty("given").GetBoolean());
            Assert.Equal(wentThrough, body.GetProperty("wentThrough").GetBoolean());
            Assert.Equal(thumb, body.GetProperty("thumb").GetString());
            Assert.InRange(body.GetProperty("givenAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
        }
    }

    [Fact]
    public void T49_20_ASide_IsTheCallersOwn_AndNoSideForAnyoneElse()
    {
        Assert.Equal("a", DealFeedback.SideOf("sub-a", "sub-a", "sub-b"));
        Assert.Equal("b", DealFeedback.SideOf("sub-b", "sub-a", "sub-b"));
        foreach (var other in new[] { null, string.Empty, "sub-c", "SUB-A", "sub-a " })
            Assert.Null(DealFeedback.SideOf(other, "sub-a", "sub-b"));
    }

    // ---- T49-21: the same again, and a different one ----

    [Fact]
    public async Task T49_21_TheSameAgainIs200_WithOneRowAndOneEvent_ADifferentOneIs409_AndTheFirstStays()
    {
        var deal = await DealFeedbackSupport.AgreedAsync(_host);
        var first = await DealFeedbackSupport.GivenAsync(deal.Seller.Client, deal.Negotiation, wentThrough: true, "down");

        for (var i = 0; i < 2; i++)
        {
            using var again = await DealFeedbackSupport.GiveAsync(deal.Seller.Client, deal.Negotiation, wentThrough: true, "down");
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(first, await again.Content.ReadAsStringAsync());
        }

        foreach (var (wentThrough, thumb) in new[] { (false, "down"), (true, "up"), (false, "up") })
        {
            using var different = await DealFeedbackSupport.GiveAsync(deal.Seller.Client, deal.Negotiation, wentThrough, thumb);
            await DoorwayTestSupport.AssertErrorAsync(different, HttpStatusCode.Conflict, "Feedback was already given.");
        }

        Assert.Equal(first, await DealFeedbackSupport.OwnAsync(deal.Seller.Client, deal.Negotiation));
        var row = Assert.Single(await DealFeedbackSupport.RowsAsync(_host, deal.Negotiation));
        Assert.Equal(("b", true, "down"), (row.Side, row.WentThrough, row.Thumb));

        // The event, recorded in the feedback's own transaction: the giver's, naming the negotiation
        // and the listing, once by its key, with no answer on it.
        var e = Assert.Single(await DealFeedbackSupport.EventsAsync(_host, deal.Negotiation));
        Assert.Equal("deal-feedback", e.Type);
        Assert.Equal((EngineEvent.ActorParticipant, deal.Seller.Sub), (e.ActorKind, e.ActorSub));
        Assert.Equal(((Guid?)deal.Negotiation, (Guid?)deal.Listing), (e.NegotiationId, e.ArtifactId));
        Assert.Equal($"deal-feedback:{deal.Negotiation:N}:b", e.DedupeKey);
        Assert.Equal($"n:{deal.Negotiation:D}", e.OrderGroup);
        Assert.Equal(row.CreatedAt, e.CreatedAt);
        Assert.Equal(1, e.FormatVersion);
        Assert.Equal((null, null, null, null, null, null), (e.OfferId, e.ReplacesOfferId, e.Reason, e.EndsAt, e.Amount, e.Currency));
        Assert.True(e.IsToItsActorOnly);
        Assert.False(e.IsListingEvent);
    }

    /// <summary>
    /// 2.5: the key refused all the same. The call's own look finds no row (as if another call's
    /// were stored after it), so its insert meets the stored one at the table's key: it answers from
    /// that row, 200 or 409, never 500, and keeps nothing of its own.
    /// </summary>
    [Fact]
    public async Task T49_21_AKeyRefusedAllTheSame_IsAnsweredFromTheStoredRow_Never500()
    {
        var deal = await DealFeedbackSupport.AgreedAsync(_host);
        var first = await DealFeedbackSupport.GivenAsync(deal.Buyer.Client, deal.Negotiation, wentThrough: true, "up");
        await using var blind = _host.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            var real = services.Single(d => d.ServiceType == typeof(IDealFeedbackRepository));
            services.Remove(real);
            services.AddScoped<IDealFeedbackRepository>(provider =>
                new FirstLookFindsNone(new DealFeedbackRepository(provider.GetRequiredService<DealowareDbContext>())));
        }));
        using var buyer = ClientOf(blind, deal.Buyer);

        using (var same = await DealFeedbackSupport.GiveAsync(buyer, deal.Negotiation, wentThrough: true, "up"))
        {
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
            Assert.Equal(first, await same.Content.ReadAsStringAsync());
        }

        using (var different = await DealFeedbackSupport.GiveAsync(buyer, deal.Negotiation, wentThrough: true, "down"))
            await DoorwayTestSupport.AssertErrorAsync(different, HttpStatusCode.Conflict, "Feedback was already given.");

        Assert.Equal(("a", true, "up"), Assert.Single(
            (await DealFeedbackSupport.RowsAsync(_host, deal.Negotiation)).Select(f => (f.Side, f.WentThrough, f.Thumb))));
        Assert.Single(await DealFeedbackSupport.EventsAsync(_host, deal.Negotiation));
    }

    /// <summary>The real repository, but that a request's first look finds no row.</summary>
    private sealed class FirstLookFindsNone(IDealFeedbackRepository real) : IDealFeedbackRepository
    {
        private bool _looked;

        public Task<DealFeedback?> GetAsync(Guid negotiationId, string side, CancellationToken cancellationToken = default)
        {
            if (_looked)
                return real.GetAsync(negotiationId, side, cancellationToken);
            _looked = true;
            return Task.FromResult<DealFeedback?>(null);
        }

        public Task AddAsync(DealFeedback feedback, CancellationToken cancellationToken = default) => real.AddAsync(feedback, cancellationToken);
    }

    // ---- T49-22: before an accept, and a wrong body ----

    [Fact]
    public async Task T49_22_OpenPausedClosedAndExpired_Are409_ForBothSides_AndNothingIsStored()
    {
        var seller = await PlatformPartyAsync(_host);
        var buyers = new ListingParty[5];
        for (var i = 0; i < buyers.Length; i++)
            buyers[i] = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(seller.Client);

        // Closed and Expired first; then one agreed, which pauses the open one.
        var closed = await StartIdAsync(buyers[0].Client, listing);
        await OkAsync(CloseAsync(buyers[0].Client, closed));
        var expired = await StartIdAsync(buyers[1].Client, listing);
        await SetEndsAtAsync(_host, expired, DateTimeOffset.UtcNow.AddMinutes(-2));
        Assert.Equal("Expired", await NegotiationDealHelper.StatusReadAsync(buyers[1].Client, expired));
        var paused = await StartIdAsync(buyers[2].Client, listing);
        await CreatedIdAsync(PlaceAsync(seller.Client, paused, 510m));
        var agreed = await StartIdAsync(buyers[3].Client, listing);
        await OkAsync(AcceptAsync(buyers[3].Client, await CreatedIdAsync(PlaceAsync(seller.Client, agreed, 500m))));
        Assert.Equal("Paused", await NegotiationDealHelper.StatusReadAsync(buyers[2].Client, paused));
        var other = await CreateIdAsync(seller.Client);
        var open = await StartIdAsync(buyers[4].Client, other);
        await CreatedIdAsync(PlaceAsync(seller.Client, open, 500m));

        foreach (var (buyer, negotiation) in new[] { (buyers[4], open), (buyers[2], paused), (buyers[0], closed), (buyers[1], expired) })
        {
            foreach (var party in new[] { buyer, seller })
            {
                using var refused = await DealFeedbackSupport.GiveAsync(party.Client, negotiation, wentThrough: true, "up");
                await DoorwayTestSupport.AssertErrorAsync(refused, HttpStatusCode.Conflict, "Feedback can be given only after an accept.");
                // The read answers a party in any status.
                Assert.Equal(DealFeedbackSupport.NotGiven, await DealFeedbackSupport.OwnAsync(party.Client, negotiation));
            }

            Assert.Empty(await DealFeedbackSupport.RowsAsync(_host, negotiation));
            Assert.Empty(await DealFeedbackSupport.EventsAsync(_host, negotiation));
        }

        // An open negotiation past its end is refused the same way, and neither call expires it.
        await SetEndsAtAsync(_host, open, DateTimeOffset.UtcNow.AddMinutes(-2));
        using (var lapsed = await DealFeedbackSupport.GiveAsync(seller.Client, open, wentThrough: true, "up"))
            await DoorwayTestSupport.AssertErrorAsync(lapsed, HttpStatusCode.Conflict, "Feedback can be given only after an accept.");
        Assert.Equal(DealFeedbackSupport.NotGiven, await DealFeedbackSupport.OwnAsync(seller.Client, open));
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_host, open)).Status);
    }

    private const string WentThroughFault = "wentThrough must be true or false.";
    private const string ThumbFault = "thumb must be one of: up, down.";

    [Fact]
    public async Task T49_22_AWrongBody_Is400_WithOneEntryForEachMember_AndNothingIsStored()
    {
        var deal = await DealFeedbackSupport.AgreedAsync(_host);
        var path = DealFeedbackSupport.PathOf(deal.Negotiation);
        Assert.Equal((WentThroughFault, ThumbFault), (DealFeedbackEndpoints.WentThroughFault, DealFeedbackEndpoints.ThumbFault));

        foreach (var (body, faults) in new (string, (string, string)[])[]
                 {
                     ("{}", [("wentThrough", WentThroughFault), ("thumb", ThumbFault)]),
                     ("""{"wentThrough":null,"thumb":null}""", [("wentThrough", WentThroughFault), ("thumb", ThumbFault)]),
                     ("""{"thumb":"up"}""", [("wentThrough", WentThroughFault)]),
                     ("""{"wentThrough":true}""", [("thumb", ThumbFault)]),
                     ("""{"wentThrough":true,"thumb":""}""", [("thumb", ThumbFault)]),
                     ("""{"wentThrough":true,"thumb":"UP"}""", [("thumb", ThumbFault)]),
                     ("""{"wentThrough":true,"thumb":" up"}""", [("thumb", ThumbFault)]),
                     ("""{"wentThrough":true,"thumb":"sideways"}""", [("thumb", ThumbFault)]),
                     ("""{"wentThrough":true,"thumb":"up\u0000"}""", [("thumb", ThumbFault)]),
                 })
        {
            using var response = await PostJsonAsync(deal.Buyer.Client, path, body);
            await DoorwayTestSupport.AssertFaultsAsync(response, faults);
        }

        // A value of the wrong JSON type, or no JSON object: the framework's own 400, naming no member.
        foreach (var body in new[]
                 {
                     """{"wentThrough":"true","thumb":"up"}""", """{"wentThrough":1,"thumb":"up"}""", """{"wentThrough":true,"thumb":1}""",
                     """{"wentThrough":true,"thumb":["up"]}""", "[]", "null", "", "{",
                 })
        {
            using var response = await PostJsonAsync(deal.Buyer.Client, path, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{body}: {(int)response.StatusCode} {text}");
            Assert.DoesNotContain("\"errors\"", text, StringComparison.Ordinal);
        }

        Assert.Empty(await DealFeedbackSupport.RowsAsync(_host, deal.Negotiation));
        Assert.Empty(await DealFeedbackSupport.EventsAsync(_host, deal.Negotiation));
    }

    // ---- T49-23: who may ----

    [Fact]
    public async Task T49_23_AStranger_AnUnknownNegotiation_AndARemovedOne_Are404_WithNoBody_OnBothCalls()
    {
        var deal = await DealFeedbackSupport.AgreedAsync(_host);
        var stranger = await PlatformPartyAsync(_host);
        await DealFeedbackSupport.GivenAsync(deal.Buyer.Client, deal.Negotiation, wentThrough: true, "up");

        await AssertNoneAsync(stranger.Client, deal.Negotiation);
        await AssertNoneAsync(deal.Buyer.Client, Guid.NewGuid());
        // A wrong body tells a stranger nothing either.
        using (var wrong = await PostJsonAsync(stranger.Client, DealFeedbackSupport.PathOf(deal.Negotiation), "{}"))
            await DoorwayTestSupport.AssertNotFoundAsync(wrong);

        await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        await AssertNoneAsync(deal.Buyer.Client, deal.Negotiation);
        await AssertNoneAsync(deal.Seller.Client, deal.Negotiation);
        Assert.Equal("a", Assert.Single(await DealFeedbackSupport.RowsAsync(_host, deal.Negotiation)).Side);

        static async Task AssertNoneAsync(HttpClient caller, Guid negotiation)
        {
            using var read = await caller.GetAsync(DealFeedbackSupport.PathOf(negotiation));
            await DoorwayTestSupport.AssertNotFoundAsync(read);
            using var give = await DealFeedbackSupport.GiveAsync(caller, negotiation, wentThrough: true, "up");
            await DoorwayTestSupport.AssertNotFoundAsync(give);
        }
    }

    [Fact]
    public async Task T49_23_AParticipantsKeyAndToken_AFullBot_AndAPass_MayGiveIt_AnAssistantIs403_NoSignInIs401()
    {
        // The seller with a participant key of its own; the buyer made by the Platform.
        var seller = await UnmarkedPartyAsync(_host);
        await MarkVerifiedAsync(_host, seller.Sub);
        var (buyerSub, _) = await CreateParticipantAsync(_host);
        var full = await CreateBotAsync(_host, buyerSub);
        var assistant = await CreateBotAsync(_host, buyerSub, "assistant");
        using var bot = KeyClient(_host, full.ApiKey);
        var buyer = new ListingParty(bot, buyerSub, full.ApiKey);
        var body = new { wentThrough = true, thumb = "up" };

        // An assistant of the party, and no sign-in: refused on both calls, before anything is read.
        var deal = await DealFeedbackSupport.AgreeAsync(seller, buyer);
        var path = DealFeedbackSupport.PathOf(deal.Negotiation);
        using (var client = KeyClient(_host, assistant.ApiKey))
        using (var token = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, assistant.ApiKey)))
        using (var none = _host.ClientFrom())
        {
            foreach (var (caller, status) in new[] { (client, HttpStatusCode.Forbidden), (token, HttpStatusCode.Forbidden), (none, HttpStatusCode.Unauthorized) })
            {
                using var give = await DealFeedbackSupport.GiveAsync(caller, deal.Negotiation, wentThrough: true, "up");
                using var read = await caller.GetAsync(path);
                Assert.Equal((status, status), (give.StatusCode, read.StatusCode));
                Assert.DoesNotContain("given", await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }

        // Signed by the Platform with no pass, it is nobody's feedback.
        using (var signed = await SignedAsync(_host, HttpMethod.Post, path, body))
            Assert.Equal(HttpStatusCode.Unauthorized, signed.StatusCode);
        Assert.Empty(await DealFeedbackSupport.RowsAsync(_host, deal.Negotiation));

        // The buyer's pass gives it, and reads it; the full bot then reads the same.
        var pass = await IssuePassAsync(_host, buyerSub, NewSession());
        using (var given = await WithPassAsync(_host, pass, HttpMethod.Post, path, body))
            Assert.True((await JsonOf(given, HttpStatusCode.Created)).GetProperty("given").GetBoolean());
        using (var read = await WithPassAsync(_host, pass, HttpMethod.Get, path))
            Assert.Equal(await DealFeedbackSupport.OwnAsync(bot, deal.Negotiation), (await JsonOf(read, HttpStatusCode.OK)).GetRawText());

        // The seller's participant key, then its token.
        await DealFeedbackSupport.GivenAsync(seller.Client, deal.Negotiation, wentThrough: true, "up");
        var next = await DealFeedbackSupport.AgreeAsync(seller, buyer);
        using (var token = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, seller.ApiKey)))
            await DealFeedbackSupport.GivenAsync(token, next.Negotiation, wentThrough: false, "down");
        // The buyer's full bot.
        await DealFeedbackSupport.GivenAsync(bot, next.Negotiation, wentThrough: false, "up");

        // Whatever credential gave it, the event's actor is the person.
        Assert.Equal(
            new[] { buyerSub, seller.Sub },
            (await DealFeedbackSupport.EventsAsync(_host, deal.Negotiation)).Select(e => e.ActorSub));
        Assert.Equal(
            new[] { seller.Sub, buyerSub },
            (await DealFeedbackSupport.EventsAsync(_host, next.Negotiation)).Select(e => e.ActorSub));
    }

    // ---- T49-24: whatever became of the listing ----

    [Theory]
    [InlineData("completed")]
    [InlineData("reopened")]
    [InlineData("removed")]
    public async Task T49_24_AnAgreedNegotiation_StillTakesFeedback_WhenItsListingWasLater(string change)
    {
        var deal = await DealFeedbackSupport.AgreedAsync(_host);
        await OkAsync(change == "completed"
            ? NegotiationDealHelper.CompleteAsync(deal.Seller.Client, deal.Listing)
            : NegotiationDealHelper.ReopenAsync(deal.Seller.Client, deal.Listing));
        if (change == "removed")
            await RemoveOkAsync(deal.Seller.Client, deal.Listing);
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_host, deal.Negotiation)).Status);

        var buyers = await DealFeedbackSupport.GivenAsync(deal.Buyer.Client, deal.Negotiation, wentThrough: false, "down");
        var sellers = await DealFeedbackSupport.GivenAsync(deal.Seller.Client, deal.Negotiation, wentThrough: false, "up");

        Assert.Equal(buyers, await DealFeedbackSupport.OwnAsync(deal.Buyer.Client, deal.Negotiation));
        Assert.Equal(sellers, await DealFeedbackSupport.OwnAsync(deal.Seller.Client, deal.Negotiation));
        Assert.All(await DealFeedbackSupport.EventsAsync(_host, deal.Negotiation), e => Assert.Equal(deal.Listing, e.ArtifactId));
    }

    // ---- T49-25: the other party cannot notice it ----

    [Fact]
    public async Task T49_25_GivingFeedback_ChangesNothingElse_AndNothingTheOtherPartyOrItsAssistantReads()
    {
        var seller = await DoorwayTestSupport.PartyAsync(_host, "seller");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");
        var deal = await DealFeedbackSupport.AgreeAsync(seller.Person, buyer.Person);

        foreach (var (giver, other) in new[] { (buyer, seller), (seller, buyer) })
        {
            var stored = await NegotiationDealHelper.SnapshotAsync(_host, deal.Listing);
            var before = await ReadsAsync(other);

            await DealFeedbackSupport.GivenAsync(giver.Client, deal.Negotiation, wentThrough: giver == buyer, giver == buyer ? "up" : "down");

            // Every version and time of the negotiation, the listing and the offers, as they were.
            Assert.Equal(stored, await NegotiationDealHelper.SnapshotAsync(_host, deal.Listing));
            var after = await ReadsAsync(other);
            Assert.Equal(before.Keys, after.Keys);
            foreach (var (row, text) in after)
            {
                Assert.True(before[row] == text, $"{row} changed when the other side gave feedback:\n{before[row]}\n{text}");
                Assert.DoesNotContain("thumb", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("wentThrough", text, StringComparison.OrdinalIgnoreCase);
            }
        }

        // And it makes no rating.
        var ids = await ReadAsync(_host, db => db.Participants.Where(p => p.Sub == seller.Sub || p.Sub == buyer.Sub).Select(p => p.Id).ToListAsync());
        ids.Add(deal.Listing);
        Assert.Equal(0, await ReadAsync(_host, db => db.Ratings.CountAsync(r => ids.Contains(r.SubjectId))));

        // The party's reads of the deal and of itself, and its assistant's at the doorway.
        async Task<SortedDictionary<string, string>> ReadsAsync(DoorwayParty party)
        {
            var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in new[]
                     {
                         $"/negotiations/{deal.Negotiation}", "/negotiations", $"/negotiations/{deal.Negotiation}/history",
                         $"/negotiations/{deal.Negotiation}/strategy", $"/offers/{deal.Offer}", "/offers", $"/artifacts/{deal.Listing}", "/artifacts",
                         "/waiting-accepts", "/profile", "/profile/standing",
                     })
            {
                using var response = await party.Client.GetAsync(path);
                reads[path] = $"{(int)response.StatusCode} {response.Headers.ETag} {await response.Content.ReadAsStringAsync()}";
            }

            foreach (var (tool, parameters) in new (string, object)[]
                     {
                         ("get_negotiation", new { negotiationId = deal.Negotiation }),
                         ("get_strategy", new { negotiationId = deal.Negotiation }),
                         ("get_listing", new { artifactId = deal.Listing }),
                     })
            {
                using var response = await DoorwayTestSupport.InvokeAsync(party.Assistant, tool, parameters);
                reads["doorway " + tool] = $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
            }

            Assert.StartsWith("200 ", reads[$"/negotiations/{deal.Negotiation}"], StringComparison.Ordinal);
            Assert.StartsWith("200 ", reads["doorway get_negotiation"], StringComparison.Ordinal);
            return reads;
        }
    }

    // ---- T49-27: the event ----

    private static readonly string[] MessageMembers =
        ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "negotiationId", "listingId", "wentThrough", "thumb"];

    [Fact]
    public void T49_27_TheType_IsListed_ToItsActorOnly_KeyedByItsNegotiationAndSide()
    {
        Assert.Equal("deal-feedback", EngineEvent.DealFeedback);
        Assert.Contains(EngineEvent.DealFeedback, EngineEvent.Types);
        Assert.Equal(22, EngineEvent.Types.Count);
        var negotiation = Guid.NewGuid();
        Assert.Equal($"deal-feedback:{negotiation:N}:a", EngineEvent.DealFeedbackKey(negotiation, DealFeedback.SideA));
        Assert.NotEqual(EngineEvent.DealFeedbackKey(negotiation, DealFeedback.SideA), EngineEvent.DealFeedbackKey(negotiation, DealFeedback.SideB));
        var e = EngineEvent.Record(EngineEvent.DealFeedback, DateTimeOffset.UtcNow, "sub-a", negotiationId: negotiation, artifactId: Guid.NewGuid());
        Assert.True(e.IsToItsActorOnly);
        // Answers handed to the writer for another type are not written.
        var other = EngineEvent.Record(EngineEvent.NegotiationStarted, DateTimeOffset.UtcNow, "sub-a", negotiationId: negotiation);
        Assert.DoesNotContain("thumb", EventMessages.Build(Guid.NewGuid(), other, "sub-a", "sub-b", null, new EventMessages.FeedbackAnswers(true, "up")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T49_27_BothSidesGiveOppositeAnswers_BeforeOnePass_EachMessageCarriesItsOwnGiversOnly()
    {
        await using var env = CallbackEnvironment.Start(_factory, DeliveryTestSupport.PlatformUrl);
        var (owner, _) = await DeliveryTestSupport.WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await DeliveryTestSupport.WithAddressAsync(env, "buyer", "buyer");
        var deal = await DealFeedbackSupport.AgreeAsync(owner, buyer);
        await DeliveryTestSupport.QuietAsync(env.Host);
        await DealFeedbackSupport.GivenAsync(owner.Client, deal.Negotiation, wentThrough: true, "up");
        await DealFeedbackSupport.GivenAsync(buyer.Client, deal.Negotiation, wentThrough: false, "down");

        await DeliveryTestSupport.PassAsync(env.Host);
        await ReadAsync(_factory, DeliveryTestSupport.FreeLeaseAsync);

        var messages = DeliveryTestSupport.MessagesOf(env.Receiver).Where(m => m.Type == EngineEvent.DealFeedback).ToList();
        Assert.Equal(4, messages.Count);
        foreach (var (giver, other, path, wentThrough, thumb) in new[] { (owner, buyer, "/owner", true, "up"), (buyer, owner, "/buyer", false, "down") })
        {
            var own = messages.Where(m => m.Recipient == giver.Sub).ToList();
            Assert.Equal(2, own.Count);
            Assert.Single(own, m => m.ToPlatform);
            Assert.Single(own, m => !m.ToPlatform && m.Request.Path == path);
            Assert.Single(messages, m => !m.ToPlatform && m.Request.Path == path);
            // One message, to both of its places, byte for byte.
            Assert.Single(own.Select(m => m.Request.Body).Distinct());
            foreach (var message in own)
            {
                DeliveryTestSupport.AssertSigned(env.Host, message);
                Assert.Equal(MessageMembers, message.Body.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.Equal(EventMessages.ByYou, message.By);
                Assert.Equal(deal.Negotiation, message.Negotiation);
                Assert.Equal(deal.Listing, message.Body.GetProperty("listingId").GetGuid());
                Assert.Equal(wentThrough, message.Body.GetProperty("wentThrough").GetBoolean());
                Assert.Equal(thumb, message.Body.GetProperty("thumb").GetString());
                Assert.DoesNotContain(other.Sub, message.Request.Body, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task T49_27_ToNoOne_WhenItsActorIsNotAParty_AndNoAnswerIsRead()
    {
        await using var env = CallbackEnvironment.Start(_factory, DeliveryTestSupport.PlatformUrl);
        var logs = new CollectingLoggerProvider();
        await using var logged = env.Host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (owner, _) = await DeliveryTestSupport.WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await DeliveryTestSupport.WithAddressAsync(env, "buyer", "buyer");
        var (stranger, _) = await DeliveryTestSupport.WithAddressAsync(env, "stranger", "stranger");
        var deal = await DealFeedbackSupport.AgreeAsync(owner, buyer);
        await DealFeedbackSupport.GivenAsync(owner.Client, deal.Negotiation, wentThrough: true, "up");
        await DealFeedbackSupport.GivenAsync(buyer.Client, deal.Negotiation, wentThrough: true, "up");
        await DeliveryTestSupport.QuietAsync(env.Host);
        var theirs = EngineEvent.Record(EngineEvent.DealFeedback, DateTimeOffset.UtcNow, stranger.Sub, negotiationId: deal.Negotiation, artifactId: deal.Listing);
        var engines = EngineEvent.Record(EngineEvent.DealFeedback, DateTimeOffset.UtcNow, EngineEvent.ActorEngine, negotiationId: deal.Negotiation, artifactId: deal.Listing);
        await StageAsync(theirs, engines);

        await DeliveryTestSupport.PassAsync(logged);
        await ReadAsync(_factory, DeliveryTestSupport.FreeLeaseAsync);

        foreach (var e in new[] { theirs, engines })
        {
            Assert.Empty(await DeliveryTestSupport.DeliveriesOfEventAsync(_factory, e.Id));
            Assert.DoesNotContain(DeliveryTestSupport.MessagesOf(env.Receiver), m => m.EventId == e.Id);
            Assert.NotNull((await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking().SingleAsync(x => x.Id == e.Id))).ExpandedAt);
            Assert.Single(logs.Lines, l => l.Contains($"{EventDeliveryPass.NoOwnerMessageStart}{e.Id}", StringComparison.Ordinal));
        }

        Assert.DoesNotContain(logs.Lines, l => l.Contains(EventDeliveryPass.NoFeedbackMessageStart, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T49_27_WithNoStoredAnswersOfItsGiver_TheMessageGoesWithoutThem_NeverWithTheOtherSides_AndTheWarningNamesTheEventOnly()
    {
        await using var env = CallbackEnvironment.Start(_factory, DeliveryTestSupport.PlatformUrl);
        var logs = new CollectingLoggerProvider();
        await using var logged = env.Host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (owner, _) = await DeliveryTestSupport.WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await DeliveryTestSupport.WithAddressAsync(env, "buyer", "buyer");
        var deal = await DealFeedbackSupport.AgreeAsync(owner, buyer);
        await DealFeedbackSupport.GivenAsync(owner.Client, deal.Negotiation, wentThrough: false, "down");
        await DeliveryTestSupport.QuietAsync(env.Host);
        // The buyer's event with no row of the buyer's: only the owner's is stored.
        var e = EngineEvent.Record(EngineEvent.DealFeedback, DateTimeOffset.UtcNow, buyer.Sub, negotiationId: deal.Negotiation, artifactId: deal.Listing);
        await StageAsync(e);

        await DeliveryTestSupport.PassAsync(logged);
        await ReadAsync(_factory, DeliveryTestSupport.FreeLeaseAsync);

        var messages = DeliveryTestSupport.MessagesOf(env.Receiver).Where(m => m.EventId == e.Id).ToList();
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m =>
        {
            Assert.Equal(buyer.Sub, m.Recipient);
            Assert.Equal(MessageMembers[..^2], m.Body.EnumerateObject().Select(p => p.Name).ToArray());
        });
        var warning = Assert.Single(logs.Lines, l => l.Contains(EventDeliveryPass.NoFeedbackMessageStart, StringComparison.Ordinal));
        Assert.Contains($"|{LogLevel.Warning}|{EventDeliveryPass.NoFeedbackMessageStart}{e.Id}|", warning, StringComparison.Ordinal);
        foreach (var never in new[] { owner.Sub, buyer.Sub, deal.Negotiation.ToString() })
            Assert.DoesNotContain(never, warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T49_27_AGiverSuspendedBeforeTheEventIsExpanded_IsToldNothing_NorThePlatformForIt_AndTheFeedbackStays()
    {
        await using var env = CallbackEnvironment.Start(_factory, DeliveryTestSupport.PlatformUrl);
        var (owner, _) = await DeliveryTestSupport.WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await DeliveryTestSupport.WithAddressAsync(env, "buyer", "buyer");
        var deal = await DealFeedbackSupport.AgreeAsync(owner, buyer);
        await DeliveryTestSupport.QuietAsync(env.Host);
        await DealFeedbackSupport.GivenAsync(buyer.Client, deal.Negotiation, wentThrough: true, "up");
        await DeliveryTestSupport.SuspendParticipantAsync(_factory, buyer.Sub);

        await DeliveryTestSupport.PassAsync(env.Host);
        await ReadAsync(_factory, DeliveryTestSupport.FreeLeaseAsync);

        var e = Assert.Single(await DealFeedbackSupport.EventsAsync(_factory, deal.Negotiation));
        Assert.NotNull(e.ExpandedAt);
        Assert.Empty(await DeliveryTestSupport.DeliveriesOfEventAsync(_factory, e.Id));
        Assert.Single(await DealFeedbackSupport.RowsAsync(_factory, deal.Negotiation));
    }

    private Task StageAsync(params EngineEvent[] events) => ReadAsync(_factory, db =>
    {
        db.EngineEvents.AddRange(events);
        return db.SaveChangesAsync();
    });

    // ---- T49-31: the logs ----

    [Fact]
    public async Task T49_31_NoLogLine_HoldsAnAnswer()
    {
        var logs = new CollectingLoggerProvider();
        await using var env = CallbackEnvironment.Start(_factory, DeliveryTestSupport.PlatformUrl);
        await using var logged = env.Host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (owner, _) = await DeliveryTestSupport.WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await DeliveryTestSupport.WithAddressAsync(env, "buyer", "buyer");
        var deal = await DealFeedbackSupport.AgreeAsync(owner, buyer);
        await DeliveryTestSupport.QuietAsync(env.Host);
        logs.Clear();

        // The first of each side, the same again, a different one, a wrong body, a stranger's call,
        // the reads, and the pass that sends the messages.
        using var ownerClient = ClientOf(logged, owner);
        using var buyerClient = ClientOf(logged, buyer);
        await DealFeedbackSupport.GivenAsync(ownerClient, deal.Negotiation, wentThrough: true, "up");
        await DealFeedbackSupport.GivenAsync(buyerClient, deal.Negotiation, wentThrough: false, "down");
        using (var again = await DealFeedbackSupport.GiveAsync(buyerClient, deal.Negotiation, wentThrough: false, "down"))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using (var different = await DealFeedbackSupport.GiveAsync(buyerClient, deal.Negotiation, wentThrough: true, "up"))
            Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);
        using (var wrong = await PostJsonAsync(ownerClient, DealFeedbackSupport.PathOf(deal.Negotiation), """{"wentThrough":true,"thumb":"TEST-thumb"}"""))
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using (var unknown = await DealFeedbackSupport.GiveAsync(ownerClient, Guid.NewGuid(), wentThrough: true, "up"))
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("\"up\"", await DealFeedbackSupport.OwnAsync(ownerClient, deal.Negotiation), StringComparison.Ordinal);
        await DeliveryTestSupport.PassAsync(logged);
        await ReadAsync(_factory, DeliveryTestSupport.FreeLeaseAsync);
        Assert.Equal(4, DeliveryTestSupport.MessagesOf(env.Receiver).Count(m => m.Type == EngineEvent.DealFeedback));

        var lines = logs.Lines;
        Assert.Contains(lines, l => l.Contains("feedback", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.Contains("TEST-thumb", StringComparison.OrdinalIgnoreCase));
        // A thumb standing alone, and beside anything about the feedback a yes or a no.
        var thumb = new Regex("(?<![0-9A-Za-z.:_-])(up|down)(?![0-9A-Za-z.:_-])", RegexOptions.IgnoreCase);
        var yesNo = new Regex("(?<![0-9A-Za-z.:_-])(true|false)(?![0-9A-Za-z.:_-])", RegexOptions.IgnoreCase);
        Assert.DoesNotContain(lines, l => thumb.IsMatch(l));
        Assert.DoesNotContain(lines, l => l.Contains("feedback", StringComparison.OrdinalIgnoreCase) && yesNo.IsMatch(l));
        Assert.DoesNotContain(lines, l => l.Contains("\"wentThrough\"", StringComparison.Ordinal));
    }
}
