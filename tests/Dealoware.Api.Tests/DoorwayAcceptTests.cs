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

        // Another buyer's negotiation on the same single listing, open.
        var other = await PartyAsync(_host, "other");
        var elsewhere = await ListingTestHarness.StartIdAsync(other.Client, deal.Listing);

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

        // The other negotiations: the other buyer's paused, and told so.
        Assert.Equal(NegotiationStatus.Paused, await NegotiationStatusAsync(_host, elsewhere));
        Assert.Single(await EventsAsync(_host, elsewhere, EngineEvent.NegotiationPaused));

        // The person's own read then shows the other party's contact, as built.
        using var read = await deal.Buyer.Client.GetAsync($"/negotiations/{deal.Negotiation}");
        Assert.Contains(deal.Owner.ContactEmail, await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T22_18_TheAfterDealRuleApplies_ARepeatableListing_IsReservedForTheRule_OnlyWhenTheOwnersCopySaysStricter(bool stricter)
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.RepeatableBody());
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        await CopyAsync(owner, negotiation, stricter
            ? """{"name":"TEST stricter","strategyBody":"One at a time.","guardrails":{"stricterAfterDeal":true}}"""
            : NeutralOriginal);
        await CopyAsync(buyer, negotiation, FreeOriginal);
        var offer = await OfferByHandAsync(owner, negotiation, 100m);

        using (var accepted = await AcceptAsync(buyer, offer))
            await AcceptedAsync(accepted);

        // T21's rule, read inside the doorway accept's transaction as the public accept's: the
        // owner's copy with stricterAfterDeal treats the repeatable listing as single.
        var reservations = await ListingTestHarness.ReadAsync(_host, db => db.ListingReservations.AsNoTracking()
            .Where(r => r.ArtifactId == listing).Select(r => r.Reason).ToListAsync());
        if (stricter)
            Assert.Equal([ReservationReason.AfterDealRule], reservations);
        else
            Assert.Empty(reservations);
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
        // No row: on (point H), on a host where nothing ever writes the setting.
        await using (var unset = new DoorwayAcceptUnsetHost())
        {
            Assert.Null(await unset.ReadAsync(db => db.EngineSettings.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Key == Dealoware.Domain.Settings.AssistantSetting.EveryAcceptWaitsKey)));
            Assert.Equal((true, true), await ReadAsync(await DealAsync(unset)));
        }

        // Turned off through the console: false on both.
        var deal = await DealAsync(_host);
        await SetEveryAcceptWaitsAsync(_host, on: false);
        Assert.Equal((false, false), await ReadAsync(deal));

        // The edit's answer keeps its members as built.
        var edited = await EditCopyAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation), """{"name":"Renamed here"}""");
        var answer = await JsonOfAsync(edited, HttpStatusCode.OK);
        Assert.Equal(["negotiationId", "attached", "applies"], answer.EnumerateObject().Select(p => p.Name).ToArray());

        static async Task<(bool Negotiation, bool Listing)> ReadAsync(Deal deal)
        {
            var listingCopy = await CreateIdAsync(deal.Owner.Client, NeutralOriginal);
            await AttachOkAsync(deal.Owner.Client, OnListing(deal.Listing), listingCopy);

            var onNegotiation = await ReadTargetAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation));
            // T63d (T63-28): the negotiation's GET also answers the caller's side's goal.
            Assert.Equal(["negotiationId", "attached", "applies", "everyAcceptWaits", "goal"], onNegotiation.EnumerateObject().Select(p => p.Name).ToArray());
            var onListing = await ReadTargetAsync(deal.Owner.Client, OnListing(deal.Listing));
            Assert.Equal(["listingId", "copy", "everyAcceptWaits"], onListing.EnumerateObject().Select(p => p.Name).ToArray());
            return (onNegotiation.GetProperty("everyAcceptWaits").GetBoolean(), onListing.GetProperty("everyAcceptWaits").GetBoolean());
        }
    }

    // ---- T22-35: the accept's log line ---------------------------------------------------------

    [Fact]
    public async Task T22_35_TheAcceptsLogLine_NamesTheTool_TheBot_TheOffer_AndTheOutcome_NoValue_DoneRefusedOrWaits()
    {
        // An accept that takes effect, one refused (outside the values), one that waits.
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (done, doneOffer) = await OfferToBuyerAsync(_host, amount: 4321.77m, terms: "Pick-up only");
        var refused = await DealAsync(_host, NeutralOriginal, PricedOriginal);
        var refusedOffer = await OfferByHandAsync(refused.Owner, refused.Negotiation, 4321.77m, terms: "Pick-up only");
        _host.LogCollector.Clear();
        using (var accepted = await AcceptAsync(done.Buyer, doneOffer))
            await AcceptedAsync(accepted);
        await AssertRefusedAsync(AcceptAsync(refused.Buyer, refusedOffer), DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);

        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (waits, waitsOffer) = await OfferToBuyerAsync(_host, amount: 4321.77m, terms: "Pick-up only");
        await WaitsOkAsync(waits.Buyer.Assistant, waitsOffer);

        foreach (var (deal, offer, outcome) in new[] { (done, doneOffer, "done"), (refused, refusedOffer, "refused guardrails"), (waits, waitsOffer, "waits") })
        {
            var line = Assert.Single(_host.LogCollector.Lines, l => l.StartsWith(LogCategory, StringComparison.Ordinal)
                && l.Contains("tool accept_offer", StringComparison.Ordinal) && l.Contains(deal.Buyer.BotId.ToString(), StringComparison.Ordinal));
            Assert.Contains($"Doorway call: tool accept_offer, assistant bot {deal.Buyer.BotId}, target {offer}, outcome {outcome}, ", line, StringComparison.Ordinal);

            // The amount with its decimals, in the line as written: "321.77" and "321,77" catch
            // 4321.77 and 4321,77, and the grouped forms 4,321.77 (the console's N2), 4.321,77 and
            // 4 321,77. No GUID and no whole number of milliseconds holds a point or a comma, and
            // each comma of the line is followed by a space.
            foreach (var never in new[] { "321.77", "321,77", "Pick-up", deal.Buyer.Sub, deal.Owner.Sub, deal.Buyer.AssistantKey, deal.Owner.ContactEmail, deal.Buyer.ContactEmail })
                Assert.DoesNotContain(never, line, StringComparison.Ordinal);

            // The amount as a whole number, in the line with its GUIDs taken out: the bot and offer
            // IDs held "4321" by chance about once in 350 runs (CI run 51824548427). What is left
            // holds no other digits but the milliseconds.
            Assert.DoesNotContain("4321", TestIds.WithoutGuids(line), StringComparison.Ordinal);
        }
    }
}
