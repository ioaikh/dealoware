using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22e1 (task document 2.2, 3.2 to 3.4): the doorway's place, counter, decline and close through
/// <c>DealMoves</c>, as the public routes make them. T22-02 (the moves' part), T22-08, T22-09 and
/// T22-10 (T16 on doorway moves, the keyed refusal answering its committed twin). On the
/// Platform's test host; runs on SQLite, and in the PostgreSQL CI job, which runs this class by
/// its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayMoveTests : IClassFixture<DoorwayMoveHost>
{
    private const string BoundedOriginal =
        """{"name":"TEST bounded","strategyBody":"Stay between the two.","guardrails":{"lowestValue":100,"highestValue":500,"currency":"USD"}}""";

    private readonly DoorwayMoveHost _host;

    public DoorwayMoveTests(DoorwayMoveHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private async Task<string> TokenAsync(string apiKey)
    {
        using var client = _host.CreateClient();
        using var response = await client.PostAsJsonAsync("/auth/token", new { apiKey });
        return (await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK)).GetProperty("accessToken").GetString()!;
    }

    private HttpClient Bearer(string token)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        return client;
    }

    // ---- T22-02: who may move -----------------------------------------------------------------

    [Fact]
    public async Task T22_02_AnAssistantKeyAndItsToken_AreBoundByTheCopy_ThePersonsKeysAreRefused_NothingWritten()
    {
        var deal = await DealAsync(_host, buyersOriginal: BoundedOriginal);
        using var bearer = Bearer(await TokenAsync(deal.Buyer.AssistantKey));

        foreach (var client in new[] { deal.Buyer.Assistant, bearer })
        {
            var before = await RowsAsync(_host, deal.Negotiation);
            await AssertRefusedAsync(InvokeAsync(client, "create_offer", Place(deal.Negotiation, 600m)),
                "guardrails", Dealoware.Api.Doorway.DoorwayRefusals.OutsideText);
            Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
        }

        // Inside the copy, by the token: it takes effect.
        await MoveOkAsync(bearer, "create_offer", Place(deal.Negotiation, 300m));

        // The person's full bot and its token, and a participant key and its token: 403, nothing written.
        var person = await PlatformTestSupport.UnmarkedPartyAsync(_host);
        var refused = new List<HttpClient> { deal.Owner.Client, person.Client };
        foreach (var key in new[] { deal.Owner.Person.ApiKey, person.ApiKey })
            refused.Add(Bearer(await TokenAsync(key)));

        var rows = await RowsAsync(_host, deal.Negotiation);
        foreach (var client in refused)
        {
            using var move = await InvokeAsync(client, "create_offer", Place(deal.Negotiation, 300m));
            await AssertErrorAsync(move, HttpStatusCode.Forbidden, OnlyAnAssistantKey);
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
    }

    // ---- T22-08: place and counter ------------------------------------------------------------

    [Fact]
    public async Task T22_08_APlaceAndACounter_TakeEffectAsTheRoutesDo_TheOfferSlotHistoryEventAndReceipt()
    {
        var deal = await DealAsync(_host);

        using var placed = await KeyedAsync(deal.Buyer.Assistant, "place-1", "create_offer", Place(deal.Negotiation, 450m, terms: "TEST pick-up on a weekday"));
        var answer = await MovedAsync(placed, "create_offer");
        Assert.Equal(
            [
                ("offerId", "DoorwayFacts"), ("negotiationId", "OfferNegotiationId"), ("amount", "OfferAmount"),
                ("currency", "OfferCurrency"), ("terms", "OfferTerms"), ("status", "OfferStatus")
            ],
            FieldsOf(answer).Select(f => (f.Name, f.Class)).ToArray());
        var fields = ByName(answer);
        var offer = fields["offerId"].Value.GetGuid();
        Assert.Equal(deal.Negotiation, fields["negotiationId"].Value.GetGuid());
        Assert.Equal(450m, fields["amount"].Value.GetDecimal());
        Assert.Equal("USD", fields["currency"].Value.GetString());
        Assert.Equal("TEST pick-up on a weekday", fields["terms"].Value.GetString());
        Assert.Equal("Open", fields["status"].Value.GetString());

        var row = await ListingTestHarness.OfferAsync(_host, offer);
        Assert.Equal((OfferStatus.Open, deal.Buyer.Sub, deal.Owner.Sub, 450m), (row.Status, row.FromParticipantId, row.ToParticipantId, row.Amount));
        var placedEntry = Assert.Single(await HistoryAsync(_host, offer));
        Assert.Equal((OfferHistoryEntry.Placed, deal.Buyer.Sub, (Guid?)deal.Buyer.BotId), (placedEntry.Action, placedEntry.Actor, placedEntry.DoorwayBotId));
        var placedEvent = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferPlaced));
        Assert.Equal((offer, deal.Buyer.Sub), (placedEvent.OfferId, placedEvent.ActorSub));
        var rows = await RowsAsync(_host, deal.Negotiation);
        Assert.Contains($"slot ", rows, StringComparison.Ordinal);
        Assert.Contains(" 200", rows.Split('\n').Single(l => l.StartsWith("receipt ", StringComparison.Ordinal)), StringComparison.Ordinal);

        // A second open offer of the side: the route's 400 and text.
        await AssertMoveRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 460m)),
            HttpStatusCode.BadRequest, "You already have an open offer in this negotiation");
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));

        // The owner's assistant counters.
        var counter = await CounterOkAsync(deal.Owner, offer, 480m);
        Assert.Equal(OfferStatus.Superseded, (await ListingTestHarness.OfferAsync(_host, offer)).Status);
        var counterRow = await ListingTestHarness.OfferAsync(_host, counter);
        Assert.Equal((OfferStatus.Open, deal.Owner.Sub, 480m), (counterRow.Status, counterRow.FromParticipantId, counterRow.Amount));
        var countered = Assert.Single(await HistoryAsync(_host, counter));
        Assert.Equal((OfferHistoryEntry.Countered, (Guid?)deal.Owner.BotId), (countered.Action, countered.DoorwayBotId));
        Assert.Contains(await HistoryAsync(_host, offer), h => h.Action == OfferHistoryEntry.Superseded && h.DoorwayBotId == deal.Owner.BotId);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferCountered));
    }

    [Fact]
    public async Task T22_08_ThePausedRule_TheTermsCheck_AMemberTwice_AndWhatIsNotTheCallers()
    {
        var deal = await DealAsync(_host);
        var before = await RowsAsync(_host, deal.Negotiation);

        // The terms check: the route's 400 and its texts.
        foreach (var (terms, text) in new[]
                 {
                     ("TEST write to someone@example.com", OfferTerms.ContactDetails),
                     ("TEST see https://example.org/item", OfferTerms.ContactDetails),
                     ("TEST call 555 123 4567 8", OfferTerms.ContactDetails),
                     (new string('a', 2001), OfferTerms.TooLong)
                 })
        {
            await AssertMoveRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 300m, terms: terms)),
                HttpStatusCode.BadRequest, text);
        }

        // A member sent twice, or in two spellings: 400 in the validation shape.
        using (var twice = await RawAsync(deal.Buyer.Assistant,
                   $$$"""{"toolName":"create_offer","toolParameters":{"negotiationId":"{{{deal.Negotiation}}}","amount":300,"Amount":310}}"""))
            await AssertFaultsAsync(twice, ("toolParameters.amount", Dealoware.Api.Doorway.DoorwayParameterReader.HoldEachOnce));

        // Not a party: 404, no body.
        var stranger = await PartyAsync(_host, "stranger");
        await AssertNotFoundAsync(InvokeAsync(stranger.Assistant, "create_offer", Place(deal.Negotiation, 300m)));

        // A counter of the caller's own offer, or of another negotiation's offer: 404.
        var own = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 300m);
        await AssertNotFoundAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(own, 310m)));
        var other = await DealAsync(_host);
        var elsewhere = await PlaceOkAsync(other.Owner, other.Negotiation, 900m);
        await AssertNotFoundAsync(InvokeAsync(deal.Owner.Assistant, "counter_offer", Counter(elsewhere, 800m)));

        // The paused rule: a place in a Paused negotiation refused with the route's text.
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, deal.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        var paused = await RowsAsync(_host, deal.Negotiation);
        await AssertMoveRefusedAsync(InvokeAsync(deal.Owner.Assistant, "create_offer", Place(deal.Negotiation, 300m)),
            HttpStatusCode.Conflict, OfferEndpoints.PausedRefusal);
        Assert.Equal(paused, await RowsAsync(_host, deal.Negotiation));
        Assert.NotEqual(before, paused);
    }

    // ---- T22-09: decline and close ------------------------------------------------------------

    [Fact]
    public async Task T22_09_ADeclineAndAClose_TakeEffectAsTheRoutesDo_WithTheirRefusals()
    {
        var deal = await DealAsync(_host);
        var byHand = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));

        // A decline of the caller's own offer, or by a stranger: 404.
        await AssertNotFoundAsync(InvokeAsync(deal.Buyer.Assistant, "decline_offer", Offer(byHand)));
        var stranger = await PartyAsync(_host, "stranger");
        await AssertNotFoundAsync(InvokeAsync(stranger.Assistant, "decline_offer", Offer(byHand)));

        var declined = ByName(await MoveOkAsync(deal.Owner.Assistant, "decline_offer", Offer(byHand)));
        Assert.Equal((byHand, "Declined"), (declined["offerId"].Value.GetGuid(), declined["status"].Value.GetString()));
        Assert.Equal(OfferStatus.Declined, (await ListingTestHarness.OfferAsync(_host, byHand)).Status);
        Assert.Contains(await HistoryAsync(_host, byHand), h => h.Action == OfferHistoryEntry.Declined && h.DoorwayBotId == deal.Owner.BotId);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferDeclined));

        // Declined already: the route's 409 and text.
        await AssertMoveRefusedAsync(InvokeAsync(deal.Owner.Assistant, "decline_offer", Offer(byHand)),
            HttpStatusCode.Conflict, "Offer is Declined, cannot decline");

        // The close: a stranger 404; the party's assistant closes, cancelling the open offer.
        var open = await PlaceOkAsync(deal.Owner, deal.Negotiation, 470m);
        await AssertNotFoundAsync(InvokeAsync(stranger.Assistant, "close_negotiation", Target(deal.Negotiation)));
        var closed = await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Equal(
            [("negotiationId", "OfferNegotiationId"), ("status", "NegotiationStatus")],
            FieldsOf(closed).Select(f => (f.Name, f.Class)).ToArray());
        Assert.Equal("Closed", ByName(closed)["status"].Value.GetString());
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await ListingTestHarness.OfferAsync(_host, open)).Status);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.NegotiationClosed));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferCancelled));

        // Closed already: the route's refusal.
        using var again = await InvokeAsync(deal.Owner.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("MOVE_REFUSED", JsonDocument.Parse(await again.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        // A close of a Paused negotiation is allowed.
        var pausedDeal = await DealAsync(_host);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, pausedDeal.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        await MoveOkAsync(pausedDeal.Owner.Assistant, "close_negotiation", Target(pausedDeal.Negotiation));
        Assert.Equal(NegotiationStatus.Closed, (await ListingTestHarness.NegotiationAsync(_host, pausedDeal.Negotiation)).Status);
    }

    // ---- T22-10: T16 on doorway moves ---------------------------------------------------------

    [Fact]
    public async Task T22_10_TheSameKey_AnswersTheFirst_AddsNothing_AnotherCall409_ALongKey400_ARefusalStoresNothing()
    {
        var deal = await DealAsync(_host, buyersOriginal: BoundedOriginal);

        // A refusal stores no answer: the same key then takes effect with another body.
        var receipts = await ReceiptCountAsync(_host, deal.Buyer.Sub);
        await AssertRefusedAsync(KeyedAsync(deal.Buyer.Assistant, "k-1", "create_offer", Place(deal.Negotiation, 600m)),
            "guardrails", Dealoware.Api.Doorway.DoorwayRefusals.OutsideText);
        Assert.Equal(receipts, await ReceiptCountAsync(_host, deal.Buyer.Sub));

        string first;
        using (var placed = await KeyedAsync(deal.Buyer.Assistant, "k-1", "create_offer", Place(deal.Negotiation, 300m), input: "TEST first words"))
        {
            await MovedAsync(placed, "create_offer");
            first = await placed.Content.ReadAsStringAsync();
        }

        var rows = await RowsAsync(_host, deal.Negotiation);

        // The same key and call, and the same with only input changed: the first answer, nothing added.
        foreach (var input in new[] { "TEST first words", "TEST other words", null })
        {
            using var repeat = await KeyedAsync(deal.Buyer.Assistant, "k-1", "create_offer", Place(deal.Negotiation, 300m), input);
            await MovedAsync(repeat, "create_offer");
            Assert.Equal(first, await repeat.Content.ReadAsStringAsync());
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        var offer = OfferIdOf(JsonDocument.Parse(first).RootElement);

        // The same key on another tool, or another body: 409 KeyReused.
        var owners = await PlaceOkAsync(deal.Owner, deal.Negotiation, 350m);
        await AssertMoveRefusedAsync(KeyedAsync(deal.Buyer.Assistant, "k-1", "decline_offer", Offer(owners)), HttpStatusCode.Conflict, DealIdempotency.KeyReused);
        await AssertMoveRefusedAsync(KeyedAsync(deal.Buyer.Assistant, "k-1", "create_offer", Place(deal.Negotiation, 301m)), HttpStatusCode.Conflict, DealIdempotency.KeyReused);
        Assert.Equal(OfferStatus.Open, (await ListingTestHarness.OfferAsync(_host, owners)).Status);
        Assert.Equal(OfferStatus.Open, (await ListingTestHarness.OfferAsync(_host, offer)).Status);

        // A key over 200 characters: 400 with T16's text.
        using var tooLong = await KeyedAsync(deal.Buyer.Assistant, new string('k', 201), "decline_offer", Offer(owners));
        await AssertErrorAsync(tooLong, HttpStatusCode.BadRequest, DealIdempotency.KeyTooLong);
        Assert.Equal(OfferStatus.Open, (await ListingTestHarness.OfferAsync(_host, owners)).Status);
    }

    [Fact]
    public async Task T22_10_AKeyedCounter_RefusedByItsRoute_AfterItsTwinCountered_AnswersTheTwin()
    {
        var deal = await DealAsync(_host);
        var offer = await PlaceOkAsync(deal.Owner, deal.Negotiation, 500m);

        // The first is held between its replay and its route's checks.
        _host.Barrier.Arm(KeyBarrier.HoldAtNextStatement);
        var held = KeyedAsync(deal.Buyer.Assistant, "twin-1", "counter_offer", Counter(offer, 420m));
        try
        {
            await _host.Barrier.Reached.WaitAsync(TimeSpan.FromSeconds(30));
            string twinText;
            using (var twin = await KeyedAsync(deal.Buyer.Assistant, "twin-1", "counter_offer", Counter(offer, 420m)))
            {
                await MovedAsync(twin, "counter_offer");
                twinText = await twin.Content.ReadAsStringAsync();
            }

            _host.Barrier.Release();
            using var first = await held;
            await MovedAsync(first, "counter_offer");
            Assert.Equal(twinText, await first.Content.ReadAsStringAsync());
        }
        finally
        {
            _host.Barrier.Release();
        }

        var counters = (await NegotiationDealHelper.OffersOfNegotiationAsync(_host, deal.Negotiation)).Where(o => o.FromParticipantId == deal.Buyer.Sub).ToList();
        Assert.Single(counters);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferCountered));
    }

    // ---- 3.4: the fault answers of a keyed move with no committed twin ------------------------

    /// <summary>A keyed place through an engine whose move transaction fails with <paramref name="fault"/>; nothing written.</summary>
    private async Task<HttpResponseMessage> FaultedPlaceAsync(Exception fault)
    {
        var deal = await DealAsync(_host);
        var before = await RowsAsync(_host, deal.Negotiation);
        await using var faulting = _host.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<IEngineUnitOfWork>(_ => new FaultingUnitOfWork(fault))));
        using var client = faulting.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {deal.Buyer.AssistantKey}");
        var response = await KeyedAsync(client, "fault-1", "create_offer", Place(deal.Negotiation, 300m));
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
        return response;
    }

    private sealed class FaultingUnitOfWork(Exception fault) : IEngineUnitOfWork
    {
        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
            => Task.FromException<bool>(fault);
    }

    [Theory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public async Task T22_10_ACollision_WithNoCommittedTwin_Is503_TryAgainShortly_RetryAfterOneSecond(string sqlState)
    {
        using var response = await FaultedPlaceAsync(
            new DbUpdateException("save failed", new PostgresException("the transaction was stopped", "ERROR", "ERROR", sqlState)));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{(int)response.StatusCode} {text}");
        Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(DoorwayMoveRunner.TryAgainShortly, body.GetProperty("error").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task T22_10_ALostClaimOfTheKey_WithNoCommittedTwin_Is409InProgress()
    {
        using var response = await FaultedPlaceAsync(new DbUpdateException("save failed", new SqliteException(
            $"SQLite Error 19: 'UNIQUE constraint failed: {RequestReceipt.SqliteColumns}'.", 19, 2067)));
        await AssertMoveRefusedAsync(response, HttpStatusCode.Conflict, DealIdempotency.InProgress);
    }

    // ---- The final moves' and the stops' keys on SQLite --------------------------------------

    [Fact]
    public async Task AClashOnTheDoorwayTablesCompositePrimaryKeys_IsMatchedOnSqlite_ByItsOwnCode()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        foreach (var table in new[] { "DoorwayStops", "DoorwayFinalMoves" })
        {
            using var create = connection.CreateCommand();
            create.CommandText = $"CREATE TABLE \"{table}\" (\"NegotiationId\" TEXT NOT NULL, \"Side\" TEXT NOT NULL, CONSTRAINT \"PK_{table}\" PRIMARY KEY (\"NegotiationId\", \"Side\"))";
            await create.ExecuteNonQueryAsync();
        }

        async Task<SqliteException> ClashAsync(string table)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO \"{table}\" VALUES ('n', 'a')";
            await insert.ExecuteNonQueryAsync();
            return await Assert.ThrowsAsync<SqliteException>(() => insert.ExecuteNonQueryAsync());
        }

        var stops = await ClashAsync("DoorwayStops");
        var finals = await ClashAsync("DoorwayFinalMoves");

        // SQLite's primary-key code, which T13's unique-index match does not take.
        Assert.Equal((19, 1555), (stops.SqliteErrorCode, stops.SqliteExtendedErrorCode));
        Assert.False(DatabaseErrors.IsUniqueViolationOfIndex(stops, DoorwayMoveRunner.PrimaryKeyOfStops, DoorwayMoveRunner.StopsKeyColumns));

        Assert.True(DoorwayMoveRunner.IsKeyClash(stops, DoorwayMoveRunner.PrimaryKeyOfStops, DoorwayMoveRunner.StopsKeyColumns));
        Assert.True(DoorwayMoveRunner.IsKeyClash(new DbUpdateException("save failed", stops), DoorwayMoveRunner.PrimaryKeyOfStops, DoorwayMoveRunner.StopsKeyColumns));
        Assert.True(DoorwayMoveRunner.IsKeyClash(finals, DoorwayMoveRunner.PrimaryKeyOfFinalMoves, DoorwayMoveRunner.FinalMovesKeyColumns));
        Assert.False(DoorwayMoveRunner.IsKeyClash(stops, DoorwayMoveRunner.PrimaryKeyOfFinalMoves, DoorwayMoveRunner.FinalMovesKeyColumns));
        Assert.False(DoorwayMoveRunner.IsKeyClash(finals, DoorwayMoveRunner.PrimaryKeyOfStops, DoorwayMoveRunner.StopsKeyColumns));
        Assert.False(DoorwayMoveRunner.IsKeyClash(new InvalidOperationException("UNIQUE constraint failed: DoorwayStops.NegotiationId, DoorwayStops.Side"),
            DoorwayMoveRunner.PrimaryKeyOfStops, DoorwayMoveRunner.StopsKeyColumns));
    }
}
