using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22d (task document 2.2, 3.2 to 3.4): the doorway's reads with an assistant key, on the
/// Platform's test host (participants and their bots made through <c>/platform</c>). T22-01 (the list), T22-02 (callers),
/// T22-03 (<c>get_negotiation</c>, without the stop and the waiting accept), T22-04
/// (<c>get_strategy</c>), T22-05 (<c>get_listing</c> and <c>list_artifacts</c>; the search limit
/// at the doorway from T22e2), T22-06 (<c>get_profile</c>'s safety allowance, T22e2), and the
/// body's one read (3.3). T63d: T63-16 (<c>get_strategy</c> on a default copy). Runs on SQLite, and in the PostgreSQL CI job,
/// which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayReadTests : IClassFixture<DoorwayReadHost>, IDisposable
{
    private readonly DoorwayReadHost _host;

    public DoorwayReadTests(DoorwayReadHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    public void Dispose() => ResetSearch(_host);

    private static object Target(Guid negotiation) => new { negotiationId = negotiation };

    private static object Listing(Guid listing) => new { artifactId = listing };

    /// <summary>An owner's listing, a buyer's negotiation on it, the owner's offer and then the buyer's.</summary>
    private async Task<(DoorwayParty Owner, DoorwayParty Buyer, Guid Listing, Guid Negotiation, Guid OwnersOffer, Guid BuyersOffer)> NegotiationAsync()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var ownersOffer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        var buyersOffer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 450m));
        return (owner, buyer, listing, negotiation, ownersOffer, buyersOffer);
    }

    // ---- T22-01: the list ---------------------------------------------------------------------

    [Fact]
    public async Task T22_01_TheList_IsTheFiveReads_ShareContactEmailIsGone_AndNamesMatchWithoutCase()
    {
        var (_, buyer, _, negotiation, _, _) = await NegotiationAsync();

        using (var capabilities = await buyer.Assistant.GetAsync("/assistant/capabilities"))
        {
            var body = await PlatformTestSupport.JsonOf(capabilities, HttpStatusCode.OK);
            // T22e1: the five moves but the accept join the reads; T22f: the accept, the eleventh;
            // T47: the two knowledge tools, thirteen; T67: the start and the list, fifteen.
            Assert.Equal(
                AllTools,
                body.GetProperty("availableTools").EnumerateArray().Select(t => t.GetString()).Order(StringComparer.Ordinal));
        }

        foreach (var gone in new[] { "share_contact_email" })
        {
            using var refused = await InvokeAsync(buyer.Assistant, gone, new { offerId = Guid.NewGuid() });
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{gone}: {(int)refused.StatusCode} {text}");
            Assert.Equal("TOOL_NOT_ALLOWED", JsonDocument.Parse(text).RootElement.GetProperty("errorCode").GetString());
        }

        // The list's own name is used from then on (3.3).
        using var upper = await InvokeAsync(buyer.Assistant, "GET_Negotiation", Target(negotiation));
        var upperBody = await PlatformTestSupport.JsonOf(upper, HttpStatusCode.OK);
        Assert.Equal("get_negotiation", upperBody.GetProperty("toolResult").GetProperty("toolName").GetString());
    }

    // ---- T22-02: who may call -----------------------------------------------------------------

    [Fact]
    public async Task T22_02_AnAssistantKeyAndItsToken_ReachTheDoorway_ThePersonsKeysAndAFullBotsAreRefused()
    {
        var party = await PartyAsync(_host, "caller");
        var token = await SpeedTokenAsync(party.AssistantKey);
        using var bearer = _host.CreateClient();
        bearer.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");

        foreach (var client in new[] { party.Assistant, bearer })
        {
            using var capabilities = await client.GetAsync("/assistant/capabilities");
            Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
            var profile = await ReadOkAsync(client, "get_profile");
            // T22e2 (2.7): get_profile answers the safety allowance, and nothing else.
            Assert.Equal(["safetyLimit", "safetyUsed", "safetyResetsAt"], FieldsOf(profile).Select(f => f.Name).ToArray());
        }

        // The person's own full bot, and a participant key (written to the store, as open sign-up
        // made them before the Platform), each with its token.
        var person = await PlatformTestSupport.UnmarkedPartyAsync(_host);
        var refused = new List<(HttpClient Client, string Sub)> { (party.Client, party.Sub), (person.Client, person.Sub) };
        foreach (var (key, sub) in new[] { (party.Person.ApiKey, party.Sub), (person.ApiKey, person.Sub) })
        {
            var byToken = _host.CreateClient();
            byToken.DefaultRequestHeaders.Add("Authorization", $"Bearer {await SpeedTokenAsync(key)}");
            refused.Add((byToken, sub));
        }

        // A negotiation on the caller's listing: the caller's offer, then the other party's counter,
        // which the caller's participant could otherwise accept. Every refused caller sends
        // accept_offer for that counter: for the caller's full bot key, its participant key and
        // their tokens it is an accept that, if it got through, would wait for the owner (T22f: a
        // waiting row and approval-needed; "every accept waits" is on with its row missing, and
        // the caller has no copy) or take effect (a history row); the other person is no party,
        // and the call is refused before any party check.
        var other = await PartyAsync(_host, "other");
        var listing = await ListingTestHarness.CreateIdAsync(party.Client);
        var negotiation = await StartIdAsync(other.Client, listing);
        await CreatedIdAsync(PlaceAsync(party.Client, negotiation, 500m));
        var counter = await CreatedIdAsync(PlaceAsync(other.Client, negotiation, 450m));
        var subs = new[] { party.Sub, person.Sub, other.Sub };
        var participants = await ListingTestHarness.ReadAsync(_host, db => db.Participants.AsNoTracking()
            .Where(p => p.Sub == party.Sub || p.Sub == person.Sub)
            .ToDictionaryAsync(p => p.Sub, p => p.Id.ToString("D")));

        // T22-02: a refused call takes no doorway-safety row of either participant and no
        // doorway-day row of the negotiation.
        var doorwaySubjects = participants.Values
            .Select(id => Dealoware.Domain.Speed.SpeedWindow.DoorwaySafetySubject(Guid.Parse(id)))
            .Concat(new[] { "a", "b" }.Select(side => Dealoware.Domain.Speed.SpeedWindow.DoorwayDaySubject(negotiation, side)))
            .ToArray();
        Task<List<string>> DoorwayRowsAsync() => ListingTestHarness.ReadAsync(_host, async db =>
            (await db.SpeedWindows.AsNoTracking()
                .Where(w => Dealoware.Domain.Speed.SpeedWindow.DoorwayKinds.Contains(w.Kind) && doorwaySubjects.Contains(w.Subject))
                .ToListAsync())
            .Select(w => $"{w.Kind} {w.Subject} {w.WindowStartedAt:O} {w.Count}")
            .Order(StringComparer.Ordinal)
            .ToList());

        Task<int> HistoryAsync() => ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.CountAsync(h => h.NegotiationId == negotiation));
        Task<int> ReceiptsAsync() => ListingTestHarness.ReadAsync(_host, db => db.RequestReceipts.CountAsync(r => subs.Contains(r.CallerSub)));
        Task<int> WaitingRowsAsync() => ListingTestHarness.ReadAsync(_host, db => db.WaitingAccepts.CountAsync(w => w.NegotiationId == negotiation));
        Task<int> NegotiationEventsAsync() => ListingTestHarness.ReadAsync(_host, db => db.EngineEvents.CountAsync(e => e.NegotiationId == negotiation));
        var historyBefore = await HistoryAsync();
        var receiptsBefore = await ReceiptsAsync();
        var doorwayRowsBefore = await DoorwayRowsAsync();
        var waitingBefore = await WaitingRowsAsync();
        var eventsBefore = await NegotiationEventsAsync();

        foreach (var (client, sub) in refused)
        {
            // T18 counts the refused call as built: the invoke is a changing call of its participant.
            // The row is compared by its window, so a window's edge between the reads cannot fail it:
            // in the same window the count went up by one; in a new one the call started it at one.
            var participant = participants[sub];
            var before = await ChangesOfAsync(participant);

            using var capabilities = await client.GetAsync("/assistant/capabilities");
            await AssertErrorAsync(capabilities, HttpStatusCode.Forbidden, OnlyAnAssistantKey);
            using var invoke = await InvokeAsync(client, "accept_offer", new { offerId = counter });
            await AssertErrorAsync(invoke, HttpStatusCode.Forbidden, OnlyAnAssistantKey);

            var after = await ChangesOfAsync(participant);
            Assert.NotNull(after.WindowStartedAt);
            Assert.Equal(after.WindowStartedAt == before.WindowStartedAt ? before.Count + 1 : 1, after.Count);
        }

        // No body read and nothing written: the history, the receipts, the doorway's rows, the
        // waiting accepts and the negotiation's events as they were, and the counter still open.
        Assert.Equal(historyBefore, await HistoryAsync());
        Assert.Equal(receiptsBefore, await ReceiptsAsync());
        Assert.Equal(doorwayRowsBefore, await DoorwayRowsAsync());
        Assert.Equal(0, waitingBefore);
        Assert.Equal(waitingBefore, await WaitingRowsAsync());
        Assert.Equal(eventsBefore, await NegotiationEventsAsync());
        Assert.Equal(OfferStatus.Open, await ListingTestHarness.ReadAsync(_host, db => db.Offers.AsNoTracking()
            .Where(o => o.Id == counter).Select(o => o.Status).SingleAsync()));

        // The Platform alone (signed, no pass) and no credential: 401 on both routes.
        using (var signedCapabilities = await PlatformTestSupport.SignedAsync(_host, HttpMethod.Get, "/assistant/capabilities"))
            Assert.Equal(HttpStatusCode.Unauthorized, signedCapabilities.StatusCode);
        using (var signedInvoke = await PlatformTestSupport.SignedAsync(_host, HttpMethod.Post, "/assistant/invoke", new { toolName = "get_profile" }))
            Assert.Equal(HttpStatusCode.Unauthorized, signedInvoke.StatusCode);

        using var none = _host.CreateClient();
        using (var noCredential = await InvokeAsync(none, "get_profile"))
            Assert.Equal(HttpStatusCode.Unauthorized, noCredential.StatusCode);
        using (var noCredentialCapabilities = await none.GetAsync("/assistant/capabilities"))
            Assert.Equal(HttpStatusCode.Unauthorized, noCredentialCapabilities.StatusCode);
    }

    /// <summary>The participant's T18 <c>changes</c> row as stored: its count and its window's start (none: 0 and null).</summary>
    private async Task<(int Count, DateTimeOffset? WindowStartedAt)> ChangesOfAsync(string participant)
    {
        var row = await ListingTestHarness.ReadAsync(_host, db => db.SpeedWindows.AsNoTracking()
            .Where(w => w.Kind == Dealoware.Domain.Speed.SpeedWindow.ChangesKind && w.Subject == participant)
            .Select(w => new { w.Count, w.WindowStartedAt })
            .SingleOrDefaultAsync());
        return row is null ? (0, null) : (row.Count, row.WindowStartedAt);
    }

    private async Task<string> SpeedTokenAsync(string apiKey)
    {
        using var client = _host.CreateClient();
        using var response = await client.PostAsJsonAsync("/auth/token", new { apiKey });
        return (await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK)).GetProperty("accessToken").GetString()!;
    }

    // ---- T22-03: get_negotiation --------------------------------------------------------------

    [Fact]
    public async Task T22_03_AParty_ReadsItsNegotiation_ItsSide_AndTheOffersNewestFirst_NoPartyNamed()
    {
        var (owner, buyer, listing, negotiation, ownersOffer, buyersOffer) = await NegotiationAsync();

        var read = await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(negotiation));
        var fields = FieldsOf(read);
        Assert.Equal(
            [
                ("negotiationId", "OfferNegotiationId"), ("status", "NegotiationStatus"), ("startsAt", "EntityCreatedAt"),
                ("endsAt", "NegotiationEndsAt"), ("listingId", "NegotiationArtifactId"), ("yourSide", "DoorwayFacts"),
                ("yourIntent", "ArtifactDescription"),
                ("offers.0.offerId", "DoorwayFacts"), ("offers.0.from", "DoorwayFacts"), ("offers.0.amount", "OfferAmount"),
                ("offers.0.currency", "OfferCurrency"), ("offers.0.terms", "OfferTerms"), ("offers.0.status", "OfferStatus"),
                ("offers.0.createdAt", "EntityCreatedAt"),
                ("offers.1.offerId", "DoorwayFacts"), ("offers.1.from", "DoorwayFacts"), ("offers.1.amount", "OfferAmount"),
                ("offers.1.currency", "OfferCurrency"), ("offers.1.terms", "OfferTerms"), ("offers.1.status", "OfferStatus"),
                ("offers.1.createdAt", "EntityCreatedAt"),
                ("offersMore", "DoorwayFacts"), ("assistantStopped", "DoorwayFacts"), ("finalMoveLeft", "DoorwayFacts")
            ],
            fields.Select(f => (f.Name, f.Class)).ToArray());

        var byName = ByName(read);
        Assert.Equal(negotiation, byName["negotiationId"].Value.GetGuid());
        Assert.Equal("Open", byName["status"].Value.GetString());
        Assert.Equal(listing, byName["listingId"].Value.GetGuid());
        Assert.Equal("buyer", byName["yourSide"].Value.GetString());
        Assert.Equal(buyersOffer, byName["offers.0.offerId"].Value.GetGuid());
        Assert.Equal("you", byName["offers.0.from"].Value.GetString());
        Assert.Equal(450m, byName["offers.0.amount"].Value.GetDecimal());
        Assert.Equal("USD", byName["offers.0.currency"].Value.GetString());
        Assert.Equal(TermsAsSent, byName["offers.0.terms"].Value.GetString());
        Assert.Equal("Open", byName["offers.0.status"].Value.GetString());
        Assert.Equal(ownersOffer, byName["offers.1.offerId"].Value.GetGuid());
        Assert.Equal("other-party", byName["offers.1.from"].Value.GetString());
        Assert.False(byName["offersMore"].Value.GetBoolean());
        Assert.False(byName["assistantStopped"].Value.GetBoolean());
        Assert.False(byName["finalMoveLeft"].Value.GetBoolean());

        var sellers = ByName(await ReadOkAsync(owner.Assistant, "get_negotiation", Target(negotiation)));
        Assert.Equal("seller", sellers["yourSide"].Value.GetString());
        Assert.Equal("other-party", sellers["offers.0.from"].Value.GetString());
        Assert.Equal("you", sellers["offers.1.from"].Value.GetString());

        // No sub of either party, the caller's own included (2.3, wall 1).
        var raw = read.GetRawText() + JsonSerializer.Serialize(sellers.Select(s => s.Value.Value.GetRawText()));
        Assert.DoesNotContain(owner.Sub, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(buyer.Sub, raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T22_03_AParty_ReadsItsNegotiation_InEachStatus_AndAReadEndsALapsedOne()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");

        async Task<(Guid Negotiation, Guid Offer)> OneAsync()
        {
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            var negotiation = await StartIdAsync(buyer.Client, listing);
            var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 300m));
            return (negotiation, offer);
        }

        async Task<string> StatusAsync(Guid negotiation)
            => ByName(await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(negotiation)))["status"].Value.GetString()!;

        var open = await OneAsync();
        Assert.Equal("Open", await StatusAsync(open.Negotiation));

        var paused = await OneAsync();
        await SetNegotiationStatusAsync(_host, paused.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        Assert.Equal("Paused", await StatusAsync(paused.Negotiation));

        var agreed = await OneAsync();
        await OkAsync(AcceptAsync(buyer.Client, agreed.Offer));
        var agreedRead = ByName(await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(agreed.Negotiation)));
        Assert.Equal("Agreed", agreedRead["status"].Value.GetString());
        Assert.Equal("Accepted", agreedRead["offers.0.status"].Value.GetString());

        var closed = await OneAsync();
        await OkAsync(buyer.Client.PostAsync($"/negotiations/{closed.Negotiation}/close", null));
        Assert.Equal("Closed", await StatusAsync(closed.Negotiation));

        // ExpiryOnRead: a negotiation past its end time is ended by the read, as GET /negotiations/{id}.
        var lapsed = await OneAsync();
        await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == lapsed.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
        var expired = ByName(await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(lapsed.Negotiation)));
        Assert.Equal("Expired", expired["status"].Value.GetString());
        Assert.Equal("Cancelled", expired["offers.0.status"].Value.GetString());
        Assert.Equal(NegotiationStatus.Expired, await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.AsNoTracking()
            .Where(n => n.Id == lapsed.Negotiation).Select(n => n.Status).SingleAsync()));
    }

    [Fact]
    public async Task T22_03_AtMostFiftyOffers_NewestFirst_AndOffersMore()
    {
        var (owner, buyer, _, negotiation, _, _) = await NegotiationAsync();

        // 49 more rows written straight to the store, older than the two made by the calls.
        var hourAgo = DateTimeOffset.UtcNow.AddHours(-1);
        await ListingTestHarness.ReadAsync(_host, async db =>
        {
            for (var i = 0; i < 49; i++)
            {
                var (offer, errors) = Offer.Create(negotiation, owner.Sub, buyer.Sub, 100m + i, "USD", null);
                Assert.Empty(errors);
                db.Offers.Add(offer!);
                db.Entry(offer!).Property(o => o.CreatedAt).CurrentValue = hourAgo.AddSeconds(i);
            }

            return await db.SaveChangesAsync();
        });

        var at51 = ByName(await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(negotiation)));
        Assert.True(at51.ContainsKey("offers.49.offerId"));
        Assert.False(at51.ContainsKey("offers.50.offerId"));
        Assert.True(at51["offersMore"].Value.GetBoolean());
        Assert.Equal(450m, at51["offers.0.amount"].Value.GetDecimal());
        Assert.Equal(500m, at51["offers.1.amount"].Value.GetDecimal());
        var times = Enumerable.Range(0, 50).Select(i => at51[$"offers.{i}.createdAt"].Value.GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times);

        Assert.DoesNotContain(at51.Values, v => v.Value.ValueKind == JsonValueKind.Number && v.Value.GetDecimal() == 100m);

        // Exactly 50 (one row removed, as an admin's soft delete leaves it): offersMore false.
        var removedAt = DateTimeOffset.UtcNow;
        await ListingTestHarness.ReadAsync(_host, db => db.Offers.Where(o => o.NegotiationId == negotiation && o.Amount == 101m)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.DeletedAt, removedAt)));
        var at50 = ByName(await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(negotiation)));
        Assert.True(at50.ContainsKey("offers.49.offerId"));
        Assert.False(at50["offersMore"].Value.GetBoolean());
    }

    [Fact]
    public async Task T22_03_ANonParty_AnUnknownId_AndARemovedNegotiation_Are404_WithNoBody()
    {
        // T22e2: each 404 is counted by the safety limit only, and takes no daily count (the
        // counts read in one UTC day).
        await DoorwayLimitSupport.AwayFromMidnightAsync(_host);
        var (_, buyer, _, negotiation, _, _) = await NegotiationAsync();
        var stranger = await PartyAsync(_host, "stranger");
        var buyerId = await DoorwayLimitSupport.ParticipantIdAsync(_host, buyer.Sub);
        var strangerId = await DoorwayLimitSupport.ParticipantIdAsync(_host, stranger.Sub);
        var buyerBefore = await DoorwayLimitSupport.SafetyCountAsync(_host, buyerId);
        var strangerBefore = await DoorwayLimitSupport.SafetyCountAsync(_host, strangerId);

        using (var notParty = await InvokeAsync(stranger.Assistant, "get_negotiation", Target(negotiation)))
            await AssertNotFoundAsync(notParty);
        using (var unknown = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(Guid.NewGuid())))
            await AssertNotFoundAsync(unknown);

        await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        using (var removed = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(negotiation)))
            await AssertNotFoundAsync(removed);

        Assert.Equal(strangerBefore + 1, await DoorwayLimitSupport.SafetyCountAsync(_host, strangerId));
        Assert.Equal(buyerBefore + 2, await DoorwayLimitSupport.SafetyCountAsync(_host, buyerId));
        Assert.False(await DoorwayLimitSupport.AnyDailyRowAsync(_host, negotiation));
    }

    // ---- 3.3: the body, read once -------------------------------------------------------------

    [Fact]
    public async Task T22_03_TheBody_IsReadOnce_ItsFaultsInTheValidationShape_StrategyIdAndInputIgnored()
    {
        var (_, buyer, _, negotiation, _, _) = await NegotiationAsync();
        const string Id = "toolParameters.negotiationId";
        const string MustBeId = "negotiationId must be the ID of a negotiation.";

        using (var missing = await InvokeAsync(buyer.Assistant, "get_negotiation", new { }))
            await AssertFaultsAsync(missing, (Id, MustBeId));
        using (var none = await InvokeAsync(buyer.Assistant, "get_negotiation"))
            await AssertFaultsAsync(none, (Id, MustBeId));
        using (var notGuid = await InvokeAsync(buyer.Assistant, "get_negotiation", new { negotiationId = "not-an-id" }))
            await AssertFaultsAsync(notGuid, (Id, MustBeId));
        using (var number = await InvokeAsync(buyer.Assistant, "get_negotiation", new { negotiationId = 7 }))
            await AssertFaultsAsync(number, (Id, MustBeId));
        using (var other = await InvokeAsync(buyer.Assistant, "get_negotiation", new { negotiationId = negotiation, amount = 90 }))
            await AssertFaultsAsync(other, ("toolParameters.amount", "toolParameters may hold only negotiationId, includeContact."));
        using (var twice = await RawAsync(buyer.Assistant,
                   $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{negotiation}}}","negotiationId":"{{{negotiation}}}"}}"""))
            await AssertFaultsAsync(twice, (Id, "toolParameters may hold each member once."));
        using (var twoSpellings = await RawAsync(buyer.Assistant,
                   $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{negotiation}}}","NegotiationId":"{{{negotiation}}}"}}"""))
            await AssertFaultsAsync(twoSpellings, (Id, "toolParameters may hold each member once."));
        using (var notObject = await RawAsync(buyer.Assistant, """{"toolName":"get_negotiation","toolParameters":[1]}"""))
            await AssertFaultsAsync(notObject, ("toolParameters", "toolParameters must be an object."));
        using (var profile = await InvokeAsync(buyer.Assistant, "get_profile", new { anything = 1 }))
            await AssertFaultsAsync(profile, ("toolParameters.anything", "toolParameters may hold no member."));

        // One spelling in another case is the member (matched without regard to case).
        using (var otherCase = await RawAsync(buyer.Assistant,
                   $$$"""{"toolName":"get_negotiation","toolParameters":{"NEGOTIATIONID":"{{{negotiation}}}"}}"""))
            Assert.Equal(HttpStatusCode.OK, otherCase.StatusCode);

        // strategyId and input are read and ignored (3.3; point C).
        using var ignored = await RawAsync(buyer.Assistant,
            $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{negotiation}}}"},"strategyId":"{{{Guid.NewGuid()}}}","input":"TEST anything"}""");
        var body = await PlatformTestSupport.JsonOf(ignored, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("strategyUsed").ValueKind);
    }

    // ---- T22-04: get_strategy -----------------------------------------------------------------

    private const string LooseOriginal = """{"name":"TEST loose","strategyBody":"Take anything.","guardrails":{"lowestValue":1,"currency":"USD"}}""";

    [Fact]
    public async Task T22_04_TheCopyThatAppliesToTheCallersSide_AndNothingWhenNone_AStrategyIdIgnored()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var original = await StrategyTestSupport.CreateIdAsync(owner.Client,
            """{"name":"TEST on the listing","strategyBody":"Hold at the asking price.","guardrails":{"lowestValue":90,"highestValue":120.5,"currency":"USD","maxRounds":4,"acceptedTerms":["Pick-up only","Cash"],"stricterAfterDeal":true}}""");
        await AttachOkAsync(owner.Client, OnListing(listing), original);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        // T63f (T63-13): the buyer's side with no copy, written to the store (the start gives it its default).
        await StrategyTestSupport.WithoutDefaultCopiesAsync(_host, negotiation);

        // The seller's start copy (T62): from the negotiation.
        var sellers = await ReadOkAsync(owner.Assistant, "get_strategy", Target(negotiation));
        Assert.Equal(
            [
                ("applies", "DoorwayFacts"), ("from", "StrategyAttachment"), ("name", "StrategyBody"), ("strategyBody", "StrategyBody"),
                ("guardrails.lowestValue", "StrategyGuardrails"), ("guardrails.highestValue", "StrategyGuardrails"),
                ("guardrails.currency", "StrategyGuardrails"), ("guardrails.maxRounds", "StrategyGuardrails"),
                ("guardrails.latestEndAt", "StrategyGuardrails"), ("guardrails.acceptNeedsOwner", "StrategyGuardrails"),
                ("guardrails.acceptedTerms.0", "StrategyGuardrails"), ("guardrails.acceptedTerms.1", "StrategyGuardrails"),
                ("guardrails.stricterAfterDeal", "StrategyGuardrails"), ("version", "StrategyAttachment")
            ],
            FieldsOf(sellers).Select(f => (f.Name, f.Class)).ToArray());
        var s = ByName(sellers);
        Assert.True(s["applies"].Value.GetBoolean());
        Assert.Equal("negotiation", s["from"].Value.GetString());
        Assert.Equal("TEST on the listing", s["name"].Value.GetString());
        Assert.Equal("Hold at the asking price.", s["strategyBody"].Value.GetString());
        Assert.Equal(90m, s["guardrails.lowestValue"].Value.GetDecimal());
        Assert.Equal(120.5m, s["guardrails.highestValue"].Value.GetDecimal());
        Assert.Equal("USD", s["guardrails.currency"].Value.GetString());
        Assert.Equal(4, s["guardrails.maxRounds"].Value.GetInt32());
        Assert.True(s["guardrails.acceptNeedsOwner"].Value.GetBoolean());
        Assert.True(s["guardrails.stricterAfterDeal"].Value.GetBoolean());

        // The buyer's side has no copy: applies false and nothing else, never the seller's.
        var none = await ReadOkAsync(buyer.Assistant, "get_strategy", Target(negotiation));
        var only = Assert.Single(FieldsOf(none));
        Assert.Equal(("applies", "DoorwayFacts", false), (only.Name, only.Class, only.Value.GetBoolean()));
        Assert.DoesNotContain("Hold at the asking price.", none.GetRawText(), StringComparison.Ordinal);

        // The buyer attaches its own: the buyer's assistant reads it, the seller's still its own.
        var buyersOriginal = await StrategyTestSupport.CreateIdAsync(buyer.Client,
            """{"name":"TEST the buyer's","strategyBody":"Come down a little.","guardrails":{"highestValue":95,"currency":"USD"}}""");
        await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), buyersOriginal);
        var buyers = ByName(await ReadOkAsync(buyer.Assistant, "get_strategy", Target(negotiation)));
        Assert.Equal("negotiation", buyers["from"].Value.GetString());
        Assert.Equal("Come down a little.", buyers["strategyBody"].Value.GetString());
        Assert.Equal("Hold at the asking price.", ByName(await ReadOkAsync(owner.Assistant, "get_strategy", Target(negotiation)))["strategyBody"].Value.GetString());

        // A strategyId naming a looser original (S10), the seller's original, or the seller's own
        // copy on this negotiation (S23) is ignored.
        var loose = await StrategyTestSupport.CreateIdAsync(buyer.Client, LooseOriginal);
        var sellersCopy = Assert.Single((await CopyRowsAsync(_host, owner.Sub)).Where(c => c.TargetId == negotiation)).Id;
        foreach (var named in new[] { loose, original, sellersCopy })
        {
            using var withId = await RawAsync(buyer.Assistant,
                $$$"""{"toolName":"get_strategy","toolParameters":{"negotiationId":"{{{negotiation}}}"},"strategyId":"{{{named}}}"}""");
            var answer = await PlatformTestSupport.JsonOf(withId, HttpStatusCode.OK);
            Assert.Equal("Come down a little.", ByName(answer)["strategyBody"].Value.GetString());
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("strategyUsed").ValueKind);
        }
    }

    [Fact]
    public async Task T22_04_AMarkedNegotiation_NeverTheListings_AnUnmarkedOne_TheListingsForItsOwner_ANonParty404()
    {
        var owner = await PartyAsync(_host, "owner");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        // Started before the listing has a copy: no start copy on either. T63f (T63-13): and no
        // default copy, written to the store, so the seller's side has no copy on the marked one.
        var marked = await StartIdAsync((await PartyAsync(_host, "buyer")).Client, listing);
        await StrategyTestSupport.WithoutDefaultCopiesAsync(_host, marked);
        var unmarked = await StartIdAsync((await PartyAsync(_host, "other")).Client, listing);
        await UnmarkAsync(_host, unmarked);
        var original = await StrategyTestSupport.CreateIdAsync(owner.Client,
            """{"name":"TEST later","strategyBody":"Hold firm.","guardrails":{"lowestValue":80,"currency":"USD"}}""");
        await AttachOkAsync(owner.Client, OnListing(listing), original,
            new { endsAfterMinutes = 120, lowestValue = 80, currency = "USD", noLimit = new[] { "highestValue" } });

        var onMarked = await ReadOkAsync(owner.Assistant, "get_strategy", Target(marked));
        Assert.Equal(("applies", false), (FieldsOf(onMarked).Single().Name, FieldsOf(onMarked).Single().Value.GetBoolean()));

        var onUnmarked = ByName(await ReadOkAsync(owner.Assistant, "get_strategy", Target(unmarked)));
        Assert.Equal("listing", onUnmarked["from"].Value.GetString());
        Assert.Equal("Hold firm.", onUnmarked["strategyBody"].Value.GetString());
        // A duration copy's end: the negotiation's start plus it (2.4).
        var started = await ListingTestHarness.ReadAsync(_host, db => db.Negotiations.AsNoTracking().Where(n => n.Id == unmarked).Select(n => n.CreatedAt).SingleAsync());
        Assert.Equal(
            Dealoware.Domain.Strategies.StrategyRules.EndOf(started, 120),
            onUnmarked["guardrails.latestEndAt"].Value.GetDateTimeOffset());

        var stranger = await PartyAsync(_host, "stranger");
        using var notParty = await InvokeAsync(stranger.Assistant, "get_strategy", Target(unmarked));
        await AssertNotFoundAsync(notParty);
    }

    // ---- T63-16: get_strategy on a default copy -------------------------------------------------

    /// <summary>
    /// T63-16 (T63 task document 2.11, 2.14, 3.2; T63d): on a default copy, <c>get_strategy</c>
    /// answers <c>default</c> and <c>defaultType</c> (StrategyAttachment) and
    /// <c>guardrails.notSet.N</c> (StrategyGuardrails), classes the tool declares; never the goal,
    /// never the other side's copy. Nothing makes default copies or goal rows before T63f: they
    /// are written to the store as its start will write them.
    /// </summary>
    [Fact]
    public async Task T63_16_GetStrategy_OnADefaultCopy_TheDefaultItsTypeAndWhatIsNotSet_NeverTheGoal_NeverTheOtherSides()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var original = await StrategyTestSupport.CreateIdAsync(owner.Client,
            """{"name":"TEST the owner's default","strategyBody":"Hold at the asking price.","guardrails":{"lowestValue":40,"highestValue":90,"currency":"USD","maxRounds":4}}""");
        var buyersCopy = await DefaultStrategyStore.DefaultCopyAsync(_host,
            Dealoware.Domain.Strategies.DefaultStrategySource.OfPlatform(Dealoware.Domain.Strategies.PlatformDefaultSource.From(
                Dealoware.Domain.Strategies.PlatformDefaultBuiltIns.For(NegotiationTypes.Sale))),
            buyer.Sub, negotiation);
        var ownersCopy = await DefaultStrategyStore.DefaultCopyAsync(_host,
            Dealoware.Domain.Strategies.DefaultStrategySource.Own((await StoredAsync(_host, original))!), owner.Sub, negotiation);
        await DefaultStrategyStore.SideGoalAsync(_host, negotiation, Dealoware.Domain.Strategies.NegotiationSideGoal.SideA, Dealoware.Domain.Strategies.NegotiationGoals.MaxValue, picked: true);
        await DefaultStrategyStore.SideGoalAsync(_host, negotiation, Dealoware.Domain.Strategies.NegotiationSideGoal.SideB, Dealoware.Domain.Strategies.NegotiationGoals.FewOffers, picked: true);

        // The buyer's platform default copy: its kind and type, its two prices not set.
        var buyers = await ReadOkAsync(buyer.Assistant, "get_strategy", Target(negotiation));
        Assert.Equal(
            [
                ("applies", "DoorwayFacts"), ("from", "StrategyAttachment"), ("default", "StrategyAttachment"), ("defaultType", "StrategyAttachment"),
                ("name", "StrategyBody"), ("strategyBody", "StrategyBody"),
                ("guardrails.lowestValue", "StrategyGuardrails"), ("guardrails.highestValue", "StrategyGuardrails"),
                ("guardrails.currency", "StrategyGuardrails"), ("guardrails.maxRounds", "StrategyGuardrails"),
                ("guardrails.latestEndAt", "StrategyGuardrails"), ("guardrails.acceptNeedsOwner", "StrategyGuardrails"),
                ("guardrails.stricterAfterDeal", "StrategyGuardrails"),
                ("guardrails.notSet.0", "StrategyGuardrails"), ("guardrails.notSet.1", "StrategyGuardrails"),
                ("version", "StrategyAttachment")
            ],
            FieldsOf(buyers).Select(f => (f.Name, f.Class)).ToArray());
        var b = ByName(buyers);
        Assert.Equal(("platform", "sale"), (b["default"].Value.GetString(), b["defaultType"].Value.GetString()));
        Assert.Equal(("lowestValue", "highestValue"), (b["guardrails.notSet.0"].Value.GetString(), b["guardrails.notSet.1"].Value.GetString()));
        Assert.Equal(JsonValueKind.Null, b["guardrails.lowestValue"].Value.ValueKind);
        Assert.Equal(Dealoware.Domain.Strategies.PlatformDefaultBuiltIns.SaleName, b["name"].Value.GetString());
        Assert.Equal(buyersCopy.LatestEndAt, b["guardrails.latestEndAt"].Value.GetDateTimeOffset());

        // The owner's own default copy: kind own, no type; its end time not set.
        var owners = await ReadOkAsync(owner.Assistant, "get_strategy", Target(negotiation));
        var o = ByName(owners);
        Assert.Equal("own", o["default"].Value.GetString());
        Assert.Equal(JsonValueKind.Null, o["defaultType"].Value.ValueKind);
        Assert.Equal("endTime", Assert.Single(FieldsOf(owners), f => f.Name.StartsWith("guardrails.notSet.", StringComparison.Ordinal)).Value.GetString());
        Assert.Equal(40m, o["guardrails.lowestValue"].Value.GetDecimal());

        // Never the goal of either side, never the other side's copy, its kind or what it lacks.
        foreach (var (answer, theirs) in new[] { (buyers, ownersCopy), (owners, buyersCopy) })
        {
            var text = answer.GetRawText();
            Assert.DoesNotContain("goal", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Dealoware.Domain.Strategies.NegotiationGoals.MaxValue, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Dealoware.Domain.Strategies.NegotiationGoals.FewOffers, text, StringComparison.Ordinal);
            Assert.DoesNotContain(theirs.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(theirs.Name!, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("platform", owners.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // A value written over a not-set bit counts as set: the bit is no longer named.
        await ListingTestHarness.ReadAsync(_host, db => db.AttachedStrategies.Where(a => a.Id == buyersCopy.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.HighestValue, 120m).SetProperty(a => a.Currency, "USD")));
        var filled = await ReadOkAsync(buyer.Assistant, "get_strategy", Target(negotiation));
        Assert.Equal(
            ["lowestValue"],
            FieldsOf(filled).Where(f => f.Name.StartsWith("guardrails.notSet.", StringComparison.Ordinal)).Select(f => f.Value.GetString()).ToArray());
    }

    // ---- T22-05: get_listing ------------------------------------------------------------------

    [Fact]
    public async Task T22_05_GetListing_TheCallersOwn_InAnyStatus_AndOneSearchShows_EachPathWithItsClass_NoOwner()
    {
        var owner = await PartyAsync(_host, "owner");
        var other = await PartyAsync(_host, "other");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, FullListingBody(ListingSearchCalls.Word()));

        var own = await ReadOkAsync(owner.Assistant, "get_listing", Listing(listing));
        Assert.Equal([.. FullListingPaths, "status"], FieldsOf(own).Select(f => f.Name).ToArray());
        Assert.All(FieldsOf(own), f => Assert.Equal(ClassOfListingPath(f.Name), f.Class));
        var ownByName = ByName(own);
        Assert.Equal(listing, ownByName["id"].Value.GetGuid());
        Assert.Equal("sell", ownByName["intent"].Value.GetString());
        Assert.Equal("Active", ownByName["status"].Value.GetString());
        Assert.Equal(450.25m, ownByName["values.0.amount"].Value.GetDecimal());

        var shown = await ReadOkAsync(other.Assistant, "get_listing", Listing(listing));
        Assert.Equal(FullListingPaths, FieldsOf(shown).Select(f => f.Name).ToArray());
        Assert.All(FieldsOf(shown), f => Assert.Equal(ClassOfListingPath(f.Name), f.Class));
        Assert.DoesNotContain(owner.Sub, shown.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Sub, own.GetRawText(), StringComparison.Ordinal);

        // The owner's own, in any status, with it.
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Held, ListingStatus.Reserved })
        {
            await SetStatusAsync(_host, listing, status);
            Assert.Equal(status.ToString(), ByName(await ReadOkAsync(owner.Assistant, "get_listing", Listing(listing)))["status"].Value.GetString());
        }

        using var unknown = await InvokeAsync(owner.Assistant, "get_listing", Listing(Guid.NewGuid()));
        await AssertNotFoundAsync(unknown);
    }

    [Fact]
    public async Task T22_05_GetListing_AnotherParticipantsListingOutOfSearch_Is404_APartyToItsNegotiationIncluded()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");

        foreach (var outOfSearch in new Func<Guid, Task>[]
                 {
                     id => SetStatusAsync(_host, id, ListingStatus.Paused),
                     id => SetStatusAsync(_host, id, ListingStatus.Held),
                     id => SetStatusAsync(_host, id, ListingStatus.Reserved),
                     id => SetRemovedAsync(_host, id)
                 })
        {
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            await StartIdAsync(buyer.Client, listing);
            Assert.Single(FieldsOf(await ReadOkAsync(buyer.Assistant, "get_listing", Listing(listing))), f => f.Name == "id");

            await outOfSearch(listing);
            using var refused = await InvokeAsync(buyer.Assistant, "get_listing", Listing(listing));
            await AssertNotFoundAsync(refused);
        }

        using (var missing = await InvokeAsync(buyer.Assistant, "get_listing", new { }))
            await AssertFaultsAsync(missing, ("toolParameters.artifactId", "artifactId must be the ID of a listing."));
    }

    // ---- T22-05: list_artifacts ---------------------------------------------------------------

    [Fact]
    public async Task T22_05_ListArtifacts_AnswersAsTheSearch_ItemsOrderAndCursor_EachPathWithItsClass()
    {
        var owner = await PartyAsync(_host, "owner");
        var searcher = await PartyAsync(_host, "searcher");
        var word = ListingSearchCalls.Word();
        for (var i = 0; i < 3; i++)
            await ListingTestHarness.CreateIdAsync(owner.Client, FullListingBody(word));

        var publicFirst = await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(word, "&limit=2"));
        var first = await ReadOkAsync(searcher.Assistant, "list_artifacts", new { q = word, limit = 2 });
        Assert.Equal(ListingSearchCalls.Ids(publicFirst), ItemIds(first));
        var cursor = ByName(first)["nextCursor"];
        Assert.Equal("DoorwayFacts", cursor.Class);
        Assert.Equal(ListingSearchCalls.Next(publicFirst), cursor.Value.GetString());
        Assert.NotNull(cursor.Value.GetString());

        var publicSecond = await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(word, "&limit=2&cursor=" + Uri.EscapeDataString(cursor.Value.GetString()!)));
        var second = await ReadOkAsync(searcher.Assistant, "list_artifacts", new { q = word, limit = 2, cursor = cursor.Value.GetString() });
        Assert.Equal(ListingSearchCalls.Ids(publicSecond), ItemIds(second));
        Assert.Equal(JsonValueKind.Null, ByName(second)["nextCursor"].Value.ValueKind);

        // Each item's paths under items.N., with the table's classes; never the owner.
        foreach (var (name, cls, _) in FieldsOf(first).Where(f => f.Name.StartsWith("items.", StringComparison.Ordinal)))
        {
            var path = string.Join('.', name.Split('.').Skip(2));
            Assert.Equal(ClassOfListingPath(path), cls);
        }

        Assert.Equal(FullListingPaths, FieldsOf(first).Where(f => f.Name.StartsWith("items.0.", StringComparison.Ordinal)).Select(f => f.Name["items.0.".Length..]).ToArray());
        Assert.DoesNotContain(owner.Sub, first.GetRawText(), StringComparison.Ordinal);

        // The caller's own listings are not shown, as the search does not show them.
        var own = await ReadOkAsync(owner.Assistant, "list_artifacts", new { q = word });
        Assert.Empty(ItemIds(own));
    }

    private static List<Guid> ItemIds(JsonElement answer)
        => FieldsOf(answer)
            .Where(f => f.Name.StartsWith("items.", StringComparison.Ordinal) && f.Name.EndsWith(".id", StringComparison.Ordinal) && f.Name.Count(c => c == '.') == 2)
            .Select(f => f.Value.GetGuid())
            .ToList();

    [Fact]
    public async Task T22_05_ListArtifacts_RefusesWhatTheSearchRefuses_ALoneSurrogate400_ItsTimeLimit422()
    {
        var owner = await PartyAsync(_host, "owner");
        var searcher = await PartyAsync(_host, "searcher");
        var word = ListingSearchCalls.Word();
        await ListingTestHarness.CreateIdAsync(owner.Client, FullListingBody(word));

        // As GET /search/artifacts refuses them, with its texts.
        using (var noQ = await InvokeAsync(searcher.Assistant, "list_artifacts", new { }))
            await AssertErrorAsync(noQ, HttpStatusCode.BadRequest, ListingSearch.QRequiredMessage);
        await ListingSearchCalls.AssertRefusedAsync(searcher.Client, "/search/artifacts", ListingSearch.QRequiredMessage);
        using (var sort = await InvokeAsync(searcher.Assistant, "list_artifacts", new { q = word, sort = "oldest" }))
            await AssertErrorAsync(sort, HttpStatusCode.BadRequest, ListingSearch.SortMessage);
        await ListingSearchCalls.AssertRefusedAsync(searcher.Client, ListingSearchCalls.Url(word, "&sort=oldest"), ListingSearch.SortMessage);

        // The doorway's own read of the body: a lone half of a two-unit character, and a wrong kind.
        using (var lone = await RawAsync(searcher.Assistant, """{"toolName":"list_artifacts","toolParameters":{"q":"lamp \ud800"}}"""))
            await AssertFaultsAsync(lone, ("toolParameters.q", "q must be text."));
        using (var city = await RawAsync(searcher.Assistant, """{"toolName":"list_artifacts","toolParameters":{"q":"lamp","city":"\udc00x"}}"""))
            await AssertFaultsAsync(city, ("toolParameters.city", "city must be text."));
        using (var limit = await InvokeAsync(searcher.Assistant, "list_artifacts", new { q = word, limit = "2" }))
            await AssertFaultsAsync(limit, ("toolParameters.limit", "limit must be a whole number."));
        using (var unknown = await InvokeAsync(searcher.Assistant, "list_artifacts", new { q = word, page = 2 }))
            await AssertFaultsAsync(unknown, ("toolParameters.page",
                "toolParameters may hold only q, sort, cursor, intent, category, state, city, zip, valueUnit, valueMin, valueMax, timeFrom, timeTo, limit."));

        // A value bound as a number or as text, as the search's query string carries it.
        Assert.Single(ItemIds(await ReadOkAsync(searcher.Assistant, "list_artifacts", new { q = word, valueUnit = "USD", valueMin = 400 })));
        Assert.Empty(ItemIds(await ReadOkAsync(searcher.Assistant, "list_artifacts", new { q = word, valueUnit = "USD", valueMin = "500" })));

        // Its time limit: 422 with the search's text, as GET /search/artifacts (T11).
        _host.TimeLimit = TimeSpan.FromMilliseconds(500);
        _host.Slow.Find = ListingSearchDatabase.OnPostgres ? TimeSpan.FromSeconds(6) : TimeSpan.FromMilliseconds(1500);
        using (var slow = await InvokeAsync(searcher.Assistant, "list_artifacts", new { q = word }))
            await AssertErrorAsync(slow, HttpStatusCode.UnprocessableEntity, ListingSearch.TimeLimitMessage);
    }

    // ---- T22-05: the search limit at the doorway (T22e2) ----------------------------------------

    /// <summary>
    /// T22e2 (2.7, point J): <c>list_artifacts</c> counts as a search, on T18's one search counter
    /// of the participant, which <c>GET /search/artifacts</c> takes too: the 31st search in a
    /// minute is T18's 429, through the doorway or the public route, while the participant's other
    /// doorway tools go on. All within one minute on the database's clock.
    /// </summary>
    [Fact]
    public async Task T22_05_ListArtifacts_CountsAsASearch_The31stInAMinuteIs429AsT18()
    {
        var owner = await PartyAsync(_host, "owner");
        var searcher = await PartyAsync(_host, "searcher");
        var word = ListingSearchCalls.Word();
        await ListingTestHarness.CreateIdAsync(owner.Client, FullListingBody(word));
        // The test host lifts T18's search limit; here it is the default, 30, set through the console.
        await DoorwayLimitSupport.SetSearchLimitAsync(_host, SpeedLimit.ParticipantSearchesPerMinuteDefault);
        try
        {
            await SpeedTestSupport.AwayFromWindowEdgeAsync(_host, secondsLeft: 40);

            for (var i = 0; i < 15; i++)
            {
                await ReadOkAsync(searcher.Assistant, "list_artifacts", new { q = word });
                using var route = await searcher.Client.GetAsync(ListingSearchCalls.Url(word));
                Assert.Equal(HttpStatusCode.OK, route.StatusCode);
            }

            using (var doorway = await InvokeAsync(searcher.Assistant, "list_artifacts", new { q = word }))
                await SpeedTestSupport.AssertRateLimitedAsync(doorway);
            using (var route = await searcher.Client.GetAsync(ListingSearchCalls.Url(word)))
                await SpeedTestSupport.AssertRateLimitedAsync(route);

            // Only the search is limited: the other tools go on, and the refused search was counted
            // by the safety limit too (16 doorway searches, then this read).
            var profile = ByName(await ReadOkAsync(searcher.Assistant, "get_profile"));
            Assert.Equal(17, profile["safetyUsed"].Value.GetInt32());
            // Another participant's searches are its own.
            await ReadOkAsync(owner.Assistant, "list_artifacts", new { q = word });
        }
        finally
        {
            await DoorwayLimitSupport.SetSearchLimitAsync(_host, SpeedLimit.Max);
        }
    }

    // ---- T22-06: get_profile ----------------------------------------------------------------------

    /// <summary>
    /// T22e2 (2.2, 2.7; 3.2): <c>get_profile</c> answers the safety allowance only, each field of
    /// <c>DoorwayFacts</c>: the limit (the setting, 1,000 by default), the day's count with this
    /// call in it once (the read adds nothing more), and the next UTC midnight.
    /// </summary>
    [Fact]
    public async Task T22_06_GetProfile_AnswersTheSafetyAllowanceOnly_EachCallCountedOnce_TheReadAddingNothing()
    {
        await DoorwayLimitSupport.AwayFromMidnightAsync(_host);
        var party = await PartyAsync(_host, "profile");
        var participantId = await DoorwayLimitSupport.ParticipantIdAsync(_host, party.Sub);

        for (var call = 1; call <= 3; call++)
        {
            var answer = await ReadOkAsync(party.Assistant, "get_profile");
            Assert.Equal("get_profile", answer.GetProperty("toolResult").GetProperty("toolName").GetString());
            Assert.Equal(0, answer.GetProperty("toolResult").GetProperty("strippedFieldCount").GetInt32());
            var fields = FieldsOf(answer);
            Assert.Equal(["safetyLimit", "safetyUsed", "safetyResetsAt"], fields.Select(f => f.Name).ToArray());
            Assert.All(fields, f => Assert.Equal("DoorwayFacts", f.Class));
            var byName = ByName(answer);
            Assert.Equal(1_000, byName["safetyLimit"].Value.GetInt32());
            Assert.Equal(call, byName["safetyUsed"].Value.GetInt32());
            Assert.Equal(call, await DoorwayLimitSupport.SafetyCountAsync(_host, participantId));

            var resetsAt = byName["safetyResetsAt"].Value.GetDateTimeOffset();
            var now = await DoorwayLimitSupport.DatabaseNowAsync(_host);
            Assert.Equal(new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1), resetsAt.ToUniversalTime());
        }

        // Every other doorway call counts too: a read of nothing it can see (404) is the fourth, this read the fifth.
        using (var hidden = await InvokeAsync(party.Assistant, "get_negotiation", Target(Guid.NewGuid())))
            await AssertNotFoundAsync(hidden);
        Assert.Equal(5, ByName(await ReadOkAsync(party.Assistant, "get_profile"))["safetyUsed"].Value.GetInt32());
    }
}
