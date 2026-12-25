using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Profile.Dtos;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T16 (E3.4), the retry-safe deal actions: an optional <c>Idempotency-Key</c> on start, place,
/// counter, accept, decline, withdraw and close. For each: the keyed first call succeeds and its
/// repeat gets the same answer, nothing done twice; the same key on another request is refused;
/// a refused first call is not stored, so its repeat is judged again. The accept's receipt holds
/// no contact email and its repeat reads the contact again. Access is checked before a replay.
/// Run on both databases (the PostgreSQL job's filter names the class); the twin requests at
/// the same moment are PostgreSQL only.
/// </summary>
[Collection("WebAppTests")]
public class DealRetryKeyTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DealRetryKeyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- start ----------------------------------------------------------------------------------

    [Fact]
    public async Task Start_Keyed_RepeatGetsTheSameAnswer_OneNegotiation_AnotherBodyRefused()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var key = NewKey();
        var body = StartBody(listing);

        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", body, key);
        var again = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", body, key);

        AssertSameAnswer(HttpStatusCode.Created, first, again);
        Assert.NotNull(first.Location);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));

        // Same key, another request: the other intent.
        var other = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StartBody(listing, "sell"), key);
        AssertKeyReused(other);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task Start_Keyed_ARepeatAfterTheNegotiationWasRemoved_Is404()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var key = NewKey();

        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StartBody(listing), key);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        await SoftDeleteNegotiationAsync(_factory, IdOf(first));

        // Access first (review S4): the stored answer names a negotiation the caller no longer sees.
        var again = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StartBody(listing), key);
        Assert.Equal(HttpStatusCode.NotFound, again.Status);
    }

    // ---- start with a strategy (T62b; T62-08, T62-31) --------------------------------------------

    /// <summary>"No limit" for each parameter, in one order and in another.</summary>
    private static readonly object NoLimits = new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } };

    private static readonly object NoLimitsReordered = new { noLimit = new[] { "highestValue", "endTime", "lowestValue", "endTime" } };

    private static string StrategyStartBody(Guid listing, object? strategyId, object? strategyParameters = null, bool? saveAsMyDefaults = null)
        => JsonSerializer.Serialize(new { artifactId = listing, callerIntent = "buy", strategyId, strategyParameters, saveAsMyDefaults });

    // A keyed start naming an original, sent again, answers the first and makes nothing more; the
    // same key with another strategyId is another request.
    [Fact]
    public async Task T62_08_AKeyedStartWithStrategyId_SentAgain_AnswersTheFirst_NothingMore_AnotherStrategyIdIsKeyReused()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var original = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST first"}""");
        var other = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST other"}""");
        var key = NewKey();

        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original, NoLimits), key);
        var again = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original, NoLimits), key);

        AssertSameAnswer(HttpStatusCode.Created, first, again);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
        var copy = Assert.Single(await StrategyTestSupport.CopyRowsAsync(_factory, buyer.Sub));
        Assert.Equal((original, IdOf(first)), (copy.SourceStrategyId, copy.TargetId));

        var reused = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, other, NoLimits), key);
        AssertKeyReused(reused);
        Assert.Single(await StrategyTestSupport.CopyRowsAsync(_factory, buyer.Sub));
    }

    // T62d (T62b's review): strategyId is bound in the GUID's one lower-case form, so the same
    // GUID spelt in upper case or in braces under the same key is the same request, and the
    // start's hash is the one the lower-case spelling gives. Text that is no GUID is kept as sent.
    [Fact]
    public async Task T62_08_TheSameStrategyIdSpeltOtherwise_UnderTheSameKey_ReplaysTheFirst()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var original = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST first"}""");
        var key = NewKey();

        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original.ToString("D").ToUpperInvariant(), NoLimits), key);
        var braces = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original.ToString("B"), NoLimits), key);
        var lower = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original.ToString("D"), NoLimits), key);

        AssertSameAnswer(HttpStatusCode.Created, first, braces);
        AssertSameAnswer(HttpStatusCode.Created, first, lower);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
        Assert.Single(await StrategyTestSupport.CopyRowsAsync(_factory, buyer.Sub));

        Assert.Equal(original.ToString("D"), new CreateNegotiationRequest { StrategyId = original.ToString("N").ToUpperInvariant() }.StrategyId);
        Assert.Equal("not-a-guid", new CreateNegotiationRequest { StrategyId = "not-a-guid" }.StrategyId);
        Assert.Null(new CreateNegotiationRequest { StrategyId = null }.StrategyId);
    }

    /// <summary>
    /// A fixed start as the release before T62 bound it and wrote it again (T16's body hash: the
    /// API's JSON options, which write members whose value is null), and the SHA-256 of that text.
    /// </summary>
    private const string PreT62Body = """{"artifactId":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","counterpartyParticipantId":null,"callerIntent":"buy","counterpartyIntent":null,"startsAt":null,"endsAt":null}""";

    private const string PreT62Hash = "3a5633116e80ad3832f3da4085d1030e93e0edb3bf7ad72415a42c262fad9a01";

    private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // T16 hashes the request as bound: a start without strategyId, or with it and the two other
    // members as JSON null, hashes as the same start before T62, so a retry that spans the release
    // is the same request.
    [Fact]
    public async Task T62_08_AStartWithoutStrategyId_HashesAsBeforeT62_TheNewMembersAsNull_HashAsLeftOut()
    {
        Assert.Equal(PreT62Hash, HashOf(PreT62Body));
        var json = _factory.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var bound = new CreateNegotiationRequest { ArtifactId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), CallerIntent = "buy" };
        Assert.Equal(PreT62Body, JsonSerializer.Serialize(bound, typeof(CreateNegotiationRequest), json));
        Assert.Equal(PreT62Hash, HashOf(JsonSerializer.Serialize(bound, typeof(CreateNegotiationRequest), json)));

        // A real start: its receipt holds the hash of the body before T62.
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var key = NewKey();
        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StartBody(listing), key);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var stored = await ReadAsync(_factory, db => db.RequestReceipts.AsNoTracking().SingleAsync(r => r.CallerSub == buyer.Sub && r.Key == key));
        Assert.Equal(HashOf(PreT62Body.Replace("3f2504e0-4f89-11d3-9a0c-0305e82c3301", listing.ToString("D"), StringComparison.Ordinal)), stored.BodyHash);

        // The same start with the three members as JSON null: the same request, the first answer.
        var nulls = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations",
            $$"""{"artifactId":"{{listing}}","callerIntent":"buy","strategyId":null,"strategyParameters":null,"saveAsMyDefaults":null}""", key);
        AssertSameAnswer(HttpStatusCode.Created, first, nulls);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    // T63f (T63-06, T63 task document 2.7, 3.1): goal is part of the hash only when given. A start
    // without goal hashes as before T63 (the pinned hash of the start before T62, which the T62
    // members left as it was), "goal": null as without it; the same key with a goal is another
    // request (409 KeyReused), and with the same goal again the first answer.
    [Fact]
    public async Task T63_06_AStartWithoutGoal_HashesAsBeforeT63_GoalNullAsLeftOut_AnotherGoalUnderTheKey_KeyReused()
    {
        var json = _factory.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var bound = new CreateNegotiationRequest { ArtifactId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), CallerIntent = "buy" };
        Assert.Equal(PreT62Hash, HashOf(JsonSerializer.Serialize(bound, typeof(CreateNegotiationRequest), json)));
        bound.Goal = "express";
        Assert.Equal(PreT62Body[..^1] + ",\"goal\":\"express\"}", JsonSerializer.Serialize(bound, typeof(CreateNegotiationRequest), json));

        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var key = NewKey();
        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StartBody(listing), key);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var stored = await ReadAsync(_factory, db => db.RequestReceipts.AsNoTracking().SingleAsync(r => r.CallerSub == buyer.Sub && r.Key == key));
        Assert.Equal(HashOf(PreT62Body.Replace("3f2504e0-4f89-11d3-9a0c-0305e82c3301", listing.ToString("D"), StringComparison.Ordinal)), stored.BodyHash);

        var withNull = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", $$"""{"artifactId":"{{listing}}","callerIntent":"buy","goal":null}""", key);
        AssertSameAnswer(HttpStatusCode.Created, first, withNull);
        AssertKeyReused(await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", $$"""{"artifactId":"{{listing}}","callerIntent":"buy","goal":"express"}""", key));
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));

        // With a goal under a key of its own: its repeat the first answer, another goal refused.
        var second = await CreateIdAsync(owner.Client);
        var goalKey = NewKey();
        var withGoal = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", $$"""{"artifactId":"{{second}}","callerIntent":"buy","goal":"express"}""", goalKey);
        AssertSameAnswer(HttpStatusCode.Created, withGoal,
            await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", $$"""{"artifactId":"{{second}}","callerIntent":"buy","goal":"express"}""", goalKey));
        AssertKeyReused(await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", $$"""{"artifactId":"{{second}}","callerIntent":"buy","goal":"few-offers"}""", goalKey));
        AssertKeyReused(await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", $$"""{"artifactId":"{{second}}","callerIntent":"buy"}""", goalKey));
        Assert.Equal(1, await NegotiationCountAsync(_factory, second));
    }

    // A strategyId that is not a JSON string is refused by the framework, before sign-in, with a
    // bare 400 (not the listed fault); nothing stored.
    [Fact]
    public async Task T62_08_AStrategyIdThatIsNotAString_TheFrameworks400_BeforeSignIn()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var body = $$"""{"artifactId":"{{listing}}","callerIntent":"buy","strategyId":5}""";

        foreach (var client in new[] { buyer.Client, _factory.CreateClient() })
        {
            using var response = await PostJsonAsync(client, "/negotiations", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain(StrategyCopyEndpoints.StrategyIdFault, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // strategyParameters and saveAsMyDefaults are part of the hash: other parameters under the
    // same key are another request; the same noLimit set in another order, or with a repeat, is
    // the same request (bound sorted, each once); JSON null hashes as left out. Without strategyId
    // they are a 400, which is not stored.
    [Fact]
    public async Task T62_31_TheStartsParameters_InTheHash_TheSameNoLimitSetInAnotherOrderReplays_OthersAreKeyReused()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var original = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        var key = NewKey();

        var first = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original, NoLimits), key);
        var reordered = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original, NoLimitsReordered), key);
        var withNull = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations",
            $$"""{"artifactId":"{{listing}}","callerIntent":"buy","strategyId":"{{original}}","strategyParameters":{"noLimit":["endTime","lowestValue","highestValue"]},"saveAsMyDefaults":null}""", key);
        AssertSameAnswer(HttpStatusCode.Created, first, reordered);
        AssertSameAnswer(HttpStatusCode.Created, first, withNull);

        AssertKeyReused(await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations",
            StrategyStartBody(listing, original, new { endsAfterMinutes = 60, noLimit = new[] { "lowestValue", "highestValue" } }), key));
        AssertKeyReused(await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(listing, original, NoLimits, saveAsMyDefaults: false), key));
        Assert.Single(await StrategyTestSupport.CopyRowsAsync(_factory, buyer.Sub));

        // Without strategyId: 400, not stored.
        var second = await CreateIdAsync(owner.Client);
        var otherKey = NewKey();
        var refused = await SendAsync(buyer.Client, HttpMethod.Post, "/negotiations", StrategyStartBody(second, null, NoLimits), otherKey);
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Contains(NegotiationEndpoints.StrategyMembersNeedId, refused.Body, StringComparison.Ordinal);
        Assert.Equal(0, await ReceiptCountAsync(buyer.Sub, otherKey));
    }

    // ---- place ----------------------------------------------------------------------------------

    [Fact]
    public async Task Place_Keyed_RepeatGetsTheSameAnswer_OneOffer_OneEntry_AnotherAmountRefused()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var key = NewKey();
        var path = $"/negotiations/{negotiation}/offers";

        var first = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(500m), key);
        var again = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(500m), key);

        AssertSameAnswer(HttpStatusCode.Created, first, again);
        Assert.Equal($"/offers/{IdOf(first)}", first.Location);
        Assert.Single(await OffersOfNegotiationAsync(_factory, negotiation));
        Assert.Single(await EntriesAsync(negotiation), e => e.Action == OfferHistoryEntry.Placed);

        // The same key and route, another amount: refused, and the first offer is as it was.
        var other = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(510m), key);
        AssertKeyReused(other);
        var offer = Assert.Single(await OffersOfNegotiationAsync(_factory, negotiation));
        Assert.Equal(500m, offer.Amount);

        // Keys are the caller's own: the other party's same key is a request of its own.
        var buyers = await SendAsync(buyer.Client, HttpMethod.Post, path, OfferBody(500m), key);
        Assert.Equal(HttpStatusCode.Created, buyers.Status);
        Assert.NotEqual(IdOf(first), IdOf(buyers));
    }

    [Fact]
    public async Task Place_Keyed_ARefusedFirstCall_IsNotStored_ItsRepeatIsJudgedAgain()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var open = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 400m));
        var key = NewKey();
        var path = $"/negotiations/{negotiation}/offers";

        // Refused (400): the owner already has an open offer here.
        var refused = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(450m), key);
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Equal(0, await ReceiptCountAsync(owner.Sub, key));

        // The open offer withdrawn, the same request with the same key now succeeds.
        await OkAsync(owner.Client.PostAsync($"/offers/{open}/withdraw", null));
        var again = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(450m), key);
        Assert.Equal(HttpStatusCode.Created, again.Status);
        Assert.Equal(1, await ReceiptCountAsync(owner.Sub, key));
    }

    [Fact]
    public async Task Place_Keyed_TheKeyIsRead_TrimmedBlankAndTooLong()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var path = $"/negotiations/{negotiation}/offers";

        var tooLong = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(500m), new string('k', 201));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.Status);
        Assert.Equal(DealIdempotency.KeyTooLong, JsonDocument.Parse(tooLong.Body).RootElement.GetProperty("error").GetString());
        Assert.Empty(await OffersOfNegotiationAsync(_factory, negotiation));

        // A blank key counts as none: nothing is stored.
        var blank = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(500m), "   ");
        Assert.Equal(HttpStatusCode.Created, blank.Status);
        Assert.Equal(0, await ReadAsync(_factory, db => db.RequestReceipts.CountAsync(r => r.CallerSub == owner.Sub)));

        // Spaces around a key do not make it another key.
        await OkAsync(owner.Client.PostAsync($"/offers/{IdOf(blank)}/withdraw", null));
        var key = NewKey();
        var first = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(520m), key);
        var spaced = await SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(520m), "  " + key + " ");
        AssertSameAnswer(HttpStatusCode.Created, first, spaced);
    }

    // ---- counter --------------------------------------------------------------------------------

    [Fact]
    public async Task Counter_Keyed_RepeatGetsTheSameAnswer_OneCounter_AnotherBodyRefused()
    {
        var deal = await DealAsync(_factory);
        var key = NewKey();
        var path = $"/offers/{deal.Offer}/counter";

        var first = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, OfferBody(450m), key);
        var again = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, OfferBody(450m), key);

        AssertSameAnswer(HttpStatusCode.Created, first, again);
        Assert.Equal(2, (await OffersOfNegotiationAsync(_factory, deal.Negotiation)).Count);
        var entries = await EntriesAsync(deal.Negotiation);
        Assert.Single(entries, e => e.Action == OfferHistoryEntry.Superseded);
        Assert.Single(entries, e => e.Action == OfferHistoryEntry.Countered);

        AssertKeyReused(await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, OfferBody(460m), key));
        // Another route under the same key: refused too.
        AssertKeyReused(await SendAsync(deal.Buyer.Client, HttpMethod.Post, $"/offers/{deal.Offer}/decline", null, key));
    }

    // ---- accept ---------------------------------------------------------------------------------

    [Fact]
    public async Task Accept_Keyed_RepeatGetsTheSameAnswer_TheContactReadAgain_TheReceiptHoldsNone()
    {
        var deal = await DealAsync(_factory);
        await SetContactAsync(deal.Owner.Client, "owner@contact.example");
        var key = NewKey();
        var path = $"/offers/{deal.Offer}/accept";

        var first = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);
        var again = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);

        AssertSameAnswer(HttpStatusCode.OK, first, again);
        var answer = JsonDocument.Parse(again.Body).RootElement;
        Assert.Equal("Accepted", answer.GetProperty("status").GetString());
        Assert.Equal("owner@contact.example", answer.GetProperty("counterpartyContactEmail").GetString());
        Assert.False(answer.GetProperty("identitySealed").GetBoolean());
        Assert.Equal(2, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Single(await EntriesAsync(deal.Negotiation), e => e.Action == OfferHistoryEntry.Accepted);

        // Decision 4, and the review of pull request #127: the stored answer holds neither the
        // other party's contact email nor its display name; the repeat has both, read again.
        var displayName = answer.GetProperty("counterpartyDisplayName").GetString();
        Assert.False(string.IsNullOrEmpty(displayName));
        var stored = await ReadAsync(_factory, db => db.RequestReceipts.AsNoTracking()
            .SingleAsync(r => r.CallerSub == deal.Buyer.Sub && r.Key == key));
        Assert.DoesNotContain("@contact.example", stored.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(displayName!, stored.Body, StringComparison.Ordinal);
        var storedBody = JsonDocument.Parse(stored.Body).RootElement;
        Assert.Equal(JsonValueKind.Null, storedBody.GetProperty("counterpartyContactEmail").ValueKind);
        Assert.Equal(JsonValueKind.Null, storedBody.GetProperty("counterpartyDisplayName").ValueKind);
        Assert.Equal(deal.Negotiation, stored.NegotiationId);
        Assert.Equal(deal.Offer, stored.OfferId);

        // The contact read again: a changed contact shows in the next repeat.
        await SetContactAsync(deal.Owner.Client, "owner2@contact.example");
        var later = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);
        Assert.Equal(HttpStatusCode.OK, later.Status);
        Assert.Equal("owner2@contact.example",
            JsonDocument.Parse(later.Body).RootElement.GetProperty("counterpartyContactEmail").GetString());

        // The other party deleted: the repeat is sealed, as T14's read is.
        await ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == deal.Owner.Sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));
        var sealedRepeat = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);
        Assert.Equal(HttpStatusCode.OK, sealedRepeat.Status);
        var sealedAnswer = JsonDocument.Parse(sealedRepeat.Body).RootElement;
        Assert.True(sealedAnswer.GetProperty("identitySealed").GetBoolean());
        Assert.False(sealedAnswer.GetProperty("includesContactEmail").GetBoolean());
        Assert.Equal(JsonValueKind.Null, sealedAnswer.GetProperty("counterpartyContactEmail").ValueKind);
        Assert.Equal(JsonValueKind.Null, sealedAnswer.GetProperty("counterpartyDisplayName").ValueKind);
    }

    [Fact]
    public async Task Accept_Keyed_ARefusedFirstCall_IsNotStored_ItsRepeatIsJudgedAgain()
    {
        var deal = await DealAsync(_factory);
        var key = NewKey();
        var path = $"/offers/{deal.Offer}/accept";
        await ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Status, NegotiationStatus.Paused)));

        var refused = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal(0, await ReceiptCountAsync(deal.Buyer.Sub, key));

        await ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Status, NegotiationStatus.Open)));
        var again = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
    }

    // ---- decline --------------------------------------------------------------------------------

    [Fact]
    public async Task Decline_Keyed_RepeatGetsTheSameAnswer_TheIdInAnyCase_OneEntry()
    {
        var deal = await DealAsync(_factory);
        var key = NewKey();

        var first = await SendAsync(deal.Buyer.Client, HttpMethod.Post, $"/offers/{deal.Offer}/decline", null, key);
        // The route value is matched as a GUID, not as text (review N1).
        var again = await SendAsync(deal.Buyer.Client, HttpMethod.Post, $"/offers/{deal.Offer.ToString().ToUpperInvariant()}/decline", null, key);

        AssertSameAnswer(HttpStatusCode.OK, first, again);
        Assert.Equal("Declined", JsonDocument.Parse(first.Body).RootElement.GetProperty("status").GetString());
        Assert.Equal(OfferStatus.Declined, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Single(await EntriesAsync(deal.Negotiation), e => e.Action == OfferHistoryEntry.Declined);
    }

    [Fact]
    public async Task Decline_Keyed_ARepeatByOneWhoNoLongerSeesTheOffer_Is404()
    {
        var deal = await DealAsync(_factory);
        var key = NewKey();
        var path = $"/offers/{deal.Offer}/decline";
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key)).Status);

        await ReadAsync(_factory, db => db.Offers
            .Where(o => o.Id == deal.Offer)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.DeletedAt, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key)).Status);
    }

    // ---- withdraw -------------------------------------------------------------------------------

    [Fact]
    public async Task Withdraw_Keyed_RepeatGetsTheSameAnswer_OneEntry_ARefusalJudgedAgain()
    {
        var deal = await DealAsync(_factory);
        var key = NewKey();
        var path = $"/offers/{deal.Offer}/withdraw";

        // The buyer is not the maker: 404, and nothing stored under the buyer's key.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key)).Status);
        Assert.Equal(0, await ReceiptCountAsync(deal.Buyer.Sub, key));

        var first = await SendAsync(deal.Owner.Client, HttpMethod.Post, path, null, key);
        var again = await SendAsync(deal.Owner.Client, HttpMethod.Post, path, null, key);

        AssertSameAnswer(HttpStatusCode.OK, first, again);
        Assert.Equal("Withdrawn", JsonDocument.Parse(first.Body).RootElement.GetProperty("status").GetString());
        Assert.Single(await EntriesAsync(deal.Negotiation), e => e.Action == OfferHistoryEntry.Withdrawn);
    }

    // ---- close ----------------------------------------------------------------------------------

    [Fact]
    public async Task Close_Keyed_RepeatGetsTheSameAnswer_ClosedOnce_AnotherNegotiationRefused()
    {
        var deal = await DealAsync(_factory);
        var key = NewKey();
        var path = $"/negotiations/{deal.Negotiation}/close";

        var first = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);
        var version = (await NegotiationAsync(_factory, deal.Negotiation)).Version;
        var again = await SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key);

        AssertSameAnswer(HttpStatusCode.OK, first, again);
        Assert.Equal("Closed", JsonDocument.Parse(first.Body).RootElement.GetProperty("status").GetString());
        Assert.Equal(version, (await NegotiationAsync(_factory, deal.Negotiation)).Version);
        var cancelled = Assert.Single(await EntriesAsync(deal.Negotiation), e => e.Action == OfferHistoryEntry.Cancelled);
        Assert.Equal(deal.Buyer.Sub, cancelled.Actor);

        // The same key on another negotiation's close: another request, refused.
        var other = await AnotherSideAsync(_factory, deal);
        var ownersKey = NewKey();
        var closedByOwner = await SendAsync(deal.Owner.Client, HttpMethod.Post, $"/negotiations/{other.Negotiation}/close", null, ownersKey);
        Assert.Equal(HttpStatusCode.OK, closedByOwner.Status);
        var third = await AnotherSideAsync(_factory, deal);
        AssertKeyReused(await SendAsync(deal.Owner.Client, HttpMethod.Post, $"/negotiations/{third.Negotiation}/close", null, ownersKey));
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, third.Negotiation)).Status);
    }

    // ---- twins at the same moment (PostgreSQL) --------------------------------------------------

    [PostgresOnlyFact]
    public async Task Place_TwoKeyedTwinsAtOnce_OneOffer_TheSameAnswerTwice()
    {
        for (var round = 0; round < 5; round++)
        {
            var owner = await RegisterAsync(_factory, "owner");
            var buyer = await RegisterAsync(_factory, "buyer");
            var listing = await CreateIdAsync(owner.Client);
            var negotiation = await StartIdAsync(buyer.Client, listing);
            var key = NewKey();
            var path = $"/negotiations/{negotiation}/offers";
            var second = ClientOf(_factory, owner);

            var both = await Task.WhenAll(
                SendAsync(owner.Client, HttpMethod.Post, path, OfferBody(500m), key),
                SendAsync(second, HttpMethod.Post, path, OfferBody(500m), key));

            AssertSameAnswer(HttpStatusCode.Created, both[0], both[1]);
            Assert.Single(await OffersOfNegotiationAsync(_factory, negotiation));
            Assert.Single(await EntriesAsync(negotiation), e => e.Action == OfferHistoryEntry.Placed);
        }
    }

    [PostgresOnlyFact]
    public async Task Accept_TwoKeyedTwinsAtOnce_OneDeal_TheSameAnswerTwice()
    {
        for (var round = 0; round < 5; round++)
        {
            var deal = await DealAsync(_factory);
            var key = NewKey();
            var path = $"/offers/{deal.Offer}/accept";
            var second = ClientOf(_factory, deal.Buyer);

            var both = await Task.WhenAll(
                SendAsync(deal.Buyer.Client, HttpMethod.Post, path, null, key),
                SendAsync(second, HttpMethod.Post, path, null, key));

            AssertSameAnswer(HttpStatusCode.OK, both[0], both[1]);
            Assert.Equal(2, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
            Assert.Single(await EntriesAsync(deal.Negotiation), e => e.Action == OfferHistoryEntry.Accepted);
        }
    }

    // ---- support --------------------------------------------------------------------------------

    private sealed record Answer(HttpStatusCode Status, string Body, string? ContentType, string? Location);

    private static string NewKey() => "key-" + TestIds.Letters();

    private static string StartBody(Guid listing, string callerIntent = "buy")
        => JsonSerializer.Serialize(new { artifactId = listing, callerIntent });

    private static string OfferBody(decimal amount)
        => JsonSerializer.Serialize(new { amount, currency = "USD", terms = TermsAsSent });

    private static async Task<Answer> SendAsync(HttpClient client, HttpMethod method, string path, string? json, string key)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, key);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        return new Answer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(),
            response.Content.Headers.ContentType?.ToString(),
            response.Headers.Location?.OriginalString);
    }

    /// <summary>The same status, body, content type (review N4) and location, byte for byte.</summary>
    private static void AssertSameAnswer(HttpStatusCode status, Answer first, Answer again)
    {
        Assert.True(first.Status == status, $"{(int)first.Status} {first.Body}");
        Assert.True(again.Status == status, $"{(int)again.Status} {again.Body}");
        Assert.Equal(first.Body, again.Body);
        Assert.Equal(first.ContentType, again.ContentType);
        Assert.Equal(first.Location, again.Location);
    }

    private static void AssertKeyReused(Answer answer)
    {
        Assert.True(answer.Status == HttpStatusCode.Conflict, $"{(int)answer.Status} {answer.Body}");
        Assert.Equal(DealIdempotency.KeyReused, JsonDocument.Parse(answer.Body).RootElement.GetProperty("error").GetString());
    }

    private static Guid IdOf(Answer answer) => JsonDocument.Parse(answer.Body).RootElement.GetProperty("id").GetGuid();

    private Task<int> ReceiptCountAsync(string sub, string key)
        => ReadAsync(_factory, db => db.RequestReceipts.CountAsync(r => r.CallerSub == sub && r.Key == key));

    private Task<List<OfferHistoryEntry>> EntriesAsync(Guid negotiation)
        => ReadAsync(_factory, db => db.OfferHistory.AsNoTracking().Where(e => e.NegotiationId == negotiation).ToListAsync());

    private static async Task SetContactAsync(HttpClient client, string contactEmail)
    {
        using var response = await client.PatchAsJsonAsync("/profile", new UpdateProfileRequest { ContactEmail = contactEmail });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
