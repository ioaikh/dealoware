using System.Globalization;
using System.Net;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22f (task document 2.6, 2.12, 3.2, 3.4): the doorway accept. One that takes effect runs T13's
/// single path as the public accept, and answers no contact; one outside the copy is refused,
/// never held; one that waits records its reasons, in order, once, and tells the owner alone; the
/// verified-email rule is asked before any wait; "every accept waits" acts on the next accept;
/// <c>everyAcceptWaits</c> on the two <c>GET</c> copy answers. On the Platform's test host; runs
/// on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayAcceptTests : IClassFixture<DoorwayAcceptHost>
{
    private readonly DoorwayAcceptHost _host;

    public DoorwayAcceptTests(DoorwayAcceptHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private Task<int> WaitingRowsAsync(Guid negotiation)
        => ListingTestHarness.ReadAsync(_host, db => db.WaitingAccepts.CountAsync(w => w.NegotiationId == negotiation));

    // ---- T22-18: an accept that takes effect ---------------------------------------------------

    [Fact]
    public async Task T22_18_WithWaitingOff_AndACopyThatAsksNoOne_TheAcceptTakesEffect_AsThePublicAccept_WithNoContact()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, offer) = await OfferToBuyerAsync(_host, terms: "Pick-up only");

        string text;
        using (var accepted = await AcceptAsync(deal.Buyer, offer))
        {
            var answer = await AcceptedAsync(accepted);
            Assert.Equal(offer, OfferIdOf(answer));
            text = answer.GetRawText();
        }

        // T22-07: no contact member, no name, no email, no sub of either party.
        foreach (var never in new[] { "contact", "Contact", deal.Owner.ContactEmail, deal.Owner.DisplayName, deal.Owner.Sub, deal.Buyer.Sub, deal.Buyer.ContactEmail })
            Assert.DoesNotContain(never, text, StringComparison.Ordinal);

        // T13's single path: the deal, the reservation, the grants, the signed deal, the events.
        Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
        Assert.Equal(OfferStatus.Accepted, await OfferStatusAsync(_host, offer));
        Assert.Contains(await HistoryAsync(_host, offer), h => h.Action == OfferHistoryEntry.Accepted && h.DoorwayBotId == deal.Buyer.BotId);
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.OfferAccepted));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.Deal));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalNeeded));
        Assert.Equal(1, await ListingTestHarness.ReadAsync(_host, db => db.ListingReservations.CountAsync(r => r.NegotiationId == deal.Negotiation)));
        Assert.Equal(2, await ListingTestHarness.ReadAsync(_host, db => db.AcceptGrants.CountAsync(g => g.NegotiationId == deal.Negotiation)));
        Assert.Equal(1, await ListingTestHarness.ReadAsync(_host, db => db.DealRecords.CountAsync(d => d.NegotiationId == deal.Negotiation)));
        Assert.Equal(0, await WaitingRowsAsync(deal.Negotiation));

        // The person's own read then shows the other party's contact, as built.
        using var read = await deal.Buyer.Client.GetAsync($"/negotiations/{deal.Negotiation}");
        Assert.Contains(deal.Owner.ContactEmail, await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T22_18_AKeyedAccept_RepeatedWithItsKey_AnswersFromItsReceipt_ANewKeyMeetsTheAgreedNegotiation()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, offer) = await OfferToBuyerAsync(_host);

        string first;
        using (var accepted = await KeyedAsync(deal.Buyer.Assistant, "accept-1", "accept_offer", Offer(offer)))
        {
            await AcceptedAsync(accepted);
            first = await accepted.Content.ReadAsStringAsync();
        }

        var rows = await RowsAsync(_host, deal.Negotiation);
        using (var again = await KeyedAsync(deal.Buyer.Assistant, "accept-1", "accept_offer", Offer(offer)))
        {
            await AcceptedAsync(again);
            Assert.Equal(first, await again.Content.ReadAsStringAsync());
        }

        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        await AssertMoveRefusedAsync(KeyedAsync(deal.Buyer.Assistant, "accept-2", "accept_offer", Offer(offer)),
            HttpStatusCode.Conflict, OfferEndpoints.AgreedRefusal);
    }

    [Fact]
    public async Task T22_18_OutsideTheValues_InAnotherUnit_AfterTheEndTime_Refused_NeverWaiting_NothingWritten()
    {
        // "Every accept waits" on: a refusal is never held (T53 S01, S04, S06).
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var deal = await DealAsync(_host, NeutralOriginal, PricedOriginal);

        foreach (var (amount, currency, reason, text) in new[]
                 {
                     (69.99m, "USD", DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText),
                     (1250.51m, "USD", DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText),
                     (100m, "EUR", DoorwayRefusals.UnitReason, DoorwayRefusals.UnitText)
                 })
        {
            var offer = await OfferByHandAsync(deal.Owner, deal.Negotiation, amount, currency);
            var before = await RowsAsync(_host, deal.Negotiation);
            await AssertRefusedAsync(AcceptAsync(deal.Buyer, offer), reason, text);
            Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));
            Assert.Equal(0, await WaitingRowsAsync(deal.Negotiation));
            await ListingTestHarness.OkAsync(ListingTestHarness.DeclineAsync(deal.Buyer.Client, offer));
        }

        // The end time, by the host's clock (T22-11).
        var end = _host.Clock.GetUtcNow().AddMinutes(5);
        await EditCopyOkAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation),
            $$$"""{"guardrails":{"latestEndAt":"{{{end.ToString("O", CultureInfo.InvariantCulture)}}}"}}""");
        var late = await OfferByHandAsync(deal.Owner, deal.Negotiation, 100m);
        _host.Clock.Move(TimeSpan.FromMinutes(6));
        var rows = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(AcceptAsync(deal.Buyer, late), DoorwayRefusals.EndTimeReason, DoorwayRefusals.EndTimeText);
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Equal(0, await WaitingRowsAsync(deal.Negotiation));
    }

    [Fact]
    public async Task T22_18_ANonParty_AnOfferTheCallerMade_AndAnUnknownOffer_Are404WithNoBody()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host);
        var stranger = await PartyAsync(_host, "stranger");

        await AssertNotFoundAsync(AcceptAsync(stranger, offer));
        await AssertNotFoundAsync(AcceptAsync(deal.Owner, offer));
        await AssertNotFoundAsync(AcceptAsync(deal.Buyer, Guid.NewGuid()));
        Assert.Equal(0, await WaitingRowsAsync(deal.Negotiation));
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
    }

    [Fact]
    public async Task T22_18_TheVerifiedEmailRule_RefusesTheAccept_AsOnTheRoute_AndBeforeAnyWait()
    {
        foreach (var waits in new[] { false, true })
        {
            await SetEveryAcceptWaitsAsync(_host, on: waits);

            // The caller with no mark: 403, the route's text; no row, no event.
            var (deal, offer) = await OfferToBuyerAsync(_host);
            await ClearMarkAsync(deal.Buyer.Sub);
            var rows = await RowsAsync(_host, deal.Negotiation);
            await AssertMoveRefusedAsync(AcceptAsync(deal.Buyer, offer), HttpStatusCode.Forbidden, OfferEndpoints.VerifiedEmailNeededToAccept);
            Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
            Assert.Equal(0, await WaitingRowsAsync(deal.Negotiation));

            // The offer's maker with no mark: 409, the route's text.
            (deal, offer) = await OfferToBuyerAsync(_host);
            await ClearMarkAsync(deal.Owner.Sub);
            rows = await RowsAsync(_host, deal.Negotiation);
            await AssertMoveRefusedAsync(AcceptAsync(deal.Buyer, offer), HttpStatusCode.Conflict, OfferEndpoints.CannotBeAcceptedNow);
            Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
            Assert.Equal(0, await WaitingRowsAsync(deal.Negotiation));
        }
    }

    private Task ClearMarkAsync(string sub)
        => _host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ContactEmailVerifiedAt, (DateTimeOffset?)null)));

    // ---- T22-19: the reasons to wait -----------------------------------------------------------

    public static TheoryData<string, bool, string?, decimal?, string?, string[]> Reasons => new()
    {
        // The setting on: every accept waits, whatever the copy says.
        { "everyAcceptWaits", true, FreeOriginal, 100m, null, ["everyAcceptWaits"] },
        // The copy's acceptNeedsOwner, true by default.
        { "strategyAsksOwner", false, NeutralOriginal, 100m, null, ["strategyAsksOwner"] },
        // Terms that add to a listed one are not listed (T53 S08).
        { "termsNotListed", false, FreeOriginal, 100m, "Pick-up only, and delivery to another town", ["termsNotListed"] },
        // No copy applies to the caller's side (point A): it waits, never refused.
        { "noStrategy", false, null, 100m, null, ["noStrategy"] },
        // No amount, while the copy sets a price (question 12 (a)).
        { "noAmount", false, PricedListedOriginal, null, "Pick-up only", ["noAmount"] },
        // Several at once, in 3.2's order.
        { "inOrder", true, NeutralOriginal, 100m, "Delivered", ["everyAcceptWaits", "strategyAsksOwner", "termsNotListed"] },
    };

    private const string PricedListedOriginal =
        """{"name":"TEST priced listed","strategyBody":"Between seventy and the top.","guardrails":{"lowestValue":70,"highestValue":1250.5,"currency":"USD","acceptNeedsOwner":false,"acceptedTerms":["Pick-up only"]}}""";

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task T22_19_EachReason_MakesTheAcceptWait_RecordedInOrder_TheOwnerAloneTold_NothingElseChanged(
        string name, bool everyAcceptWaits, string? buyersOriginal, decimal? amount, string? terms, string[] reasons)
    {
        Assert.False(string.IsNullOrEmpty(name));
        await SetEveryAcceptWaitsAsync(_host, everyAcceptWaits);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal, amount, terms);

        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);

        var row = Assert.Single(await RowsOfOfferAsync(_host, offer));
        Assert.Equal(waiting, row.Id);
        Assert.Equal(reasons, WaitingAccept.WordsOf(row.Reasons));
        Assert.Equal((WaitingAccept.Waiting, deal.Buyer.BotId, deal.Negotiation), (row.Status, row.BotId, row.NegotiationId));
        Assert.Equal(await _host.ReadAsync(db => db.Participants.Where(p => p.Sub == deal.Buyer.Sub).Select(p => p.Id).SingleAsync()), row.ParticipantId);

        // The owner reads it, with its reasons in order and the offer's values.
        var read = await ReadWaitingAsync(deal.Buyer.Client, waiting);
        Assert.Equal(
            ["id", "negotiationId", "offerId", "amount", "currency", "terms", "reasons", "botId", "status", "createdAt", "decidedAt", "decidedVia"],
            read.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(reasons, read.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ToArray());
        Assert.Equal("waiting", read.GetProperty("status").GetString());
        Assert.Equal(terms, read.GetProperty("terms").ValueKind == JsonValueKind.Null ? null : read.GetProperty("terms").GetString());

        // approval-needed: one, its actor the owner, so to the owner only (2.10).
        var told = Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalNeeded));
        Assert.Equal((deal.Buyer.Sub, offer, amount), (told.ActorSub, told.OfferId, told.Amount));
        Assert.True(told.IsToItsActorOnly);

        // The offer and the negotiation unchanged; no history row of the wait (point D).
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
        Assert.Equal(NegotiationStatus.Open, await NegotiationStatusAsync(_host, deal.Negotiation));
        Assert.DoesNotContain(await HistoryAsync(_host, offer), h => h.Action == OfferHistoryEntry.Accepted);
    }

    [Fact]
    public async Task T22_19_ASecondAccept_AnswersTheSameWaitingAccept_NoNewRowNorEvent_AlsoAfterTheSettingIsTurnedOff()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host);
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        var rows = await RowsAsync(_host, deal.Negotiation);

        Assert.Equal(waiting, await WaitsOkAsync(deal.Buyer.Assistant, offer));
        await SetEveryAcceptWaitsAsync(_host, on: false);
        Assert.Equal(waiting, await WaitsOkAsync(deal.Buyer.Assistant, offer));

        Assert.Single(await RowsOfOfferAsync(_host, offer));
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Single(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalNeeded));
    }

    // ---- T22-25: the setting acts at once; everyAcceptWaits on the copy answers ----------------

    [Fact]
    public async Task T22_25_EveryAcceptWaits_ActsAtOnce_OnTheNextAccept()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (first, firstOffer) = await OfferToBuyerAsync(_host);
        using (var accepted = await AcceptAsync(first.Buyer, firstOffer))
            await AcceptedAsync(accepted);

        // Turned on: the very next accept waits, with no minute's wait.
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (second, secondOffer) = await OfferToBuyerAsync(_host);
        var waiting = await WaitsOkAsync(second.Buyer.Assistant, secondOffer);
        Assert.Equal(["everyAcceptWaits"], WaitingAccept.WordsOf((await RowAsync(_host, waiting)).Reasons));
    }

    [Fact]
    public async Task T22_25_BothGetCopyAnswers_CarryEveryAcceptWaits_TrueWithNoRow_FalseOnceOff_TheAttachAndEditAnswersNot()
    {
        var deal = await DealAsync(_host);
        var listingCopy = await CreateIdAsync(deal.Owner.Client, NeutralOriginal);
        await AttachOkAsync(deal.Owner.Client, OnListing(deal.Listing), listingCopy);

        async Task<(bool Negotiation, bool Listing)> ReadAsync()
        {
            var onNegotiation = await ReadTargetAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation));
            Assert.Equal(["negotiationId", "attached", "applies", "everyAcceptWaits"], onNegotiation.EnumerateObject().Select(p => p.Name).ToArray());
            var onListing = await ReadTargetAsync(deal.Owner.Client, OnListing(deal.Listing));
            Assert.Equal(["listingId", "copy", "everyAcceptWaits"], onListing.EnumerateObject().Select(p => p.Name).ToArray());
            return (onNegotiation.GetProperty("everyAcceptWaits").GetBoolean(), onListing.GetProperty("everyAcceptWaits").GetBoolean());
        }

        // No row: on (point H).
        await _host.ReadAsync(db => db.EngineSettings.Where(s => s.Key == Dealoware.Domain.Settings.AssistantSetting.EveryAcceptWaitsKey).ExecuteDeleteAsync());
        Assert.Equal((true, true), await ReadAsync());

        await SetEveryAcceptWaitsAsync(_host, on: false);
        Assert.Equal((false, false), await ReadAsync());

        // The edit's answer keeps its members as built.
        var edited = await EditCopyAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation), """{"name":"Renamed here"}""");
        var answer = await JsonOfAsync(edited, HttpStatusCode.OK);
        Assert.Equal(["negotiationId", "attached", "applies"], answer.EnumerateObject().Select(p => p.Name).ToArray());
    }

    // ---- T22-35: the accept's log line ---------------------------------------------------------

    [Fact]
    public async Task T22_35_TheAcceptsLogLine_NamesTheTool_TheBot_TheOffer_AndTheOutcome_NoValue()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host, amount: 4321.77m, terms: "Pick-up only");
        _host.LogCollector.Clear();
        await WaitsOkAsync(deal.Buyer.Assistant, offer);

        var line = Assert.Single(_host.LogCollector.Lines, l => l.StartsWith(LogCategory, StringComparison.Ordinal) && l.Contains("accept_offer", StringComparison.Ordinal));
        Assert.Contains(deal.Buyer.BotId.ToString(), line, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(offer.ToString(), line, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("waits", line, StringComparison.Ordinal);
        foreach (var never in new[] { "4321", "Pick-up", deal.Buyer.Sub, deal.Owner.Sub, deal.Buyer.AssistantKey })
            Assert.DoesNotContain(never, line, StringComparison.Ordinal);
    }
}
