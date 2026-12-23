using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.AfterDealRules;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §3.3, §4 and §10: the accept ends the negotiation in Agreed; on a single item it
/// reserves the listing, pauses the other live negotiations and expires the lapsed ones; on a
/// repeatable one it changes nothing else; the refusals of rows 3 to 6; the strategy hook.
/// T13-03 to T13-08, T13-29; T21-21 (the registered rule is the strategy's, inside the accept's
/// transaction). Run on both databases (the PostgreSQL job's filter names the class).
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealAcceptTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealAcceptTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T13-03: a repeatable listing --------------------------------------------------------

    [Fact]
    public async Task T13_03_Repeatable_TheAccept200_Agreed_TheOtherOfferCancelled_TwoGrants_NothingElseChanges()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        var other = await AnotherSideAsync(_factory, deal);
        var listingBefore = await ListingAsync(_factory, deal.Listing);
        var otherBefore = NegotiationRowOf(await NegotiationAsync(_factory, other.Negotiation));
        var otherOfferBefore = RowOf(await OfferAsync(_factory, other.Offer));
        var negotiationBefore = await NegotiationAsync(_factory, deal.Negotiation);
        var offerBefore = await OfferAsync(_factory, deal.Offer);
        var ownBefore = await OfferAsync(_factory, buyersOwn);

        using var accept = await AcceptAsync(deal.Buyer.Client, deal.Offer);

        var text = await accept.Content.ReadAsStringAsync();
        Assert.True(accept.StatusCode == HttpStatusCode.OK, $"{(int)accept.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(deal.Offer, body.GetProperty("id").GetGuid());
        Assert.Equal(deal.Negotiation, body.GetProperty("negotiationId").GetGuid());
        Assert.Equal("Accepted", body.GetProperty("status").GetString());
        Assert.Equal(deal.Owner.Sub, body.GetProperty("fromParticipantId").GetString());
        Assert.Equal(deal.Buyer.Sub, body.GetProperty("toParticipantId").GetString());
        Assert.True(body.GetProperty("includesContactEmail").GetBoolean());

        var negotiation = await NegotiationAsync(_factory, deal.Negotiation);
        Assert.Equal(NegotiationStatus.Agreed, negotiation.Status);
        Assert.Equal(negotiationBefore.Version + 1, negotiation.Version);
        Assert.NotNull(negotiation.UpdatedAt);
        Assert.NotEqual(negotiationBefore.UpdatedAt, negotiation.UpdatedAt);
        Assert.Null(negotiation.PausedAt);

        var offer = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Accepted, offer.Status);
        Assert.Equal(offerBefore.Version + 1, offer.Version);
        Assert.NotNull(offer.UpdatedAt);
        Assert.Equal(RowOf(offerBefore).AsSent, RowOf(offer).AsSent);

        var own = await OfferAsync(_factory, buyersOwn);
        Assert.Equal(OfferStatus.Cancelled, own.Status);
        Assert.Equal(ownBefore.Version + 1, own.Version);

        Assert.Equal(2, await AcceptGrantCountAsync(_factory, deal.Offer));

        var listing = await ListingAsync(_factory, deal.Listing);
        Assert.Equal(ListingStatus.Active, listing.StoredStatus);
        Assert.Equal(listingBefore.Version, listing.Version);
        Assert.Equal(listingBefore.SearchTextVersion, listing.SearchTextVersion);
        Assert.Equal(listingBefore.UpdatedAt, listing.UpdatedAt);
        Assert.Equal(otherBefore, NegotiationRowOf(await NegotiationAsync(_factory, other.Negotiation)));
        Assert.Equal(otherOfferBefore, RowOf(await OfferAsync(_factory, other.Offer)));
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
    }

    // ---- T13-04: nothing more in an Agreed negotiation ---------------------------------------

    [Fact]
    public async Task T13_04_InAnAgreedNegotiation_PlaceCounterAcceptDeclineAndClose_ByEitherParty_409Row4_NothingChanges()
    {
        var deal = await DealAsync(_factory);
        var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var before = await SnapshotAsync(_factory, deal.Listing);

        foreach (var party in new[] { deal.Buyer.Client, deal.Owner.Client })
        {
            using (var place = await PlaceAsync(party, deal.Negotiation, 600m))
                await AssertRefusedAsync(place, AgreedRefusal);
            using (var close = await CloseAsync(party, deal.Negotiation))
                await AssertRefusedAsync(close, AgreedRefusal);
        }

        // The buyer received the accepted offer; the owner the buyer's own, now cancelled.
        foreach (var (party, offer) in new[] { (deal.Buyer.Client, deal.Offer), (deal.Owner.Client, buyersOwn) })
        {
            using (var accept = await AcceptAsync(party, offer))
                await AssertRefusedAsync(accept, AgreedRefusal);
            using (var decline = await DeclineAsync(party, offer))
                await AssertRefusedAsync(decline, AgreedRefusal);
            using (var counter = await CounterAsync(party, offer, 470m))
                await AssertRefusedAsync(counter, AgreedRefusal);
        }

        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
    }

    [Fact]
    public async Task T13_04_AnAgreedNegotiationPastItsEndTime_ReadsAsAgreed_ThroughGetTheListAndTheInboundConnector()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartEndingAsync(buyer.Client, listing, DateTimeOffset.UtcNow.AddDays(1));
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        await OkAsync(AcceptAsync(buyer.Client, offer));
        await SetEndsAtAsync(_factory, negotiation, DateTimeOffset.UtcNow.AddMinutes(-5));
        var before = await SnapshotAsync(_factory, listing);

        foreach (var party in new[] { buyer.Client, owner.Client })
        {
            Assert.Equal("Agreed", await StatusReadAsync(party, negotiation));

            using var list = await party.GetAsync("/negotiations");
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var row = (await JsonAsync(list)).GetProperty("items").EnumerateArray().Single(n => n.GetProperty("id").GetGuid() == negotiation);
            Assert.Equal("Agreed", row.GetProperty("status").GetString());

            using var view = await party.PostAsJsonAsync("/connectors/dot/plugin", new { negotiationId = negotiation, pluginAction = "view" });
            Assert.Equal(HttpStatusCode.OK, view.StatusCode);
            Assert.Equal("Agreed", (await JsonAsync(view)).GetProperty("actionResult").GetProperty("negotiationStatus").GetString());
        }

        Assert.Equal(before, await SnapshotAsync(_factory, listing));
    }

    // ---- T13-05: a single item, Active -------------------------------------------------------

    [Fact]
    public async Task T13_05_Single_Reserves_PausesTheLiveOnes_ExpiresTheLapsed_LeavesTheEndedAndTheDeleted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var word = ListingSearchCalls.Word();
        var listing = await CreateIdAsync(owner.Client, Body(name: word));
        var deal = new Deal(owner, listing, await SideAsync(owner, await RegisterAsync(_factory, "buyer"), listing));
        var searcher = await RegisterAsync(_factory, "searcher");
        Assert.Contains(listing, ListingSearchCalls.Ids(await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(word))));

        // Two live Open negotiations, each with the owner's offer and the buyer's own.
        var live1 = await AnotherSideAsync(_factory, deal);
        var live1Own = await CreatedIdAsync(PlaceAsync(live1.Buyer.Client, live1.Negotiation, 300m));
        var live2 = await AnotherSideAsync(_factory, deal);

        // One past its end time, still Open in its row, with an open offer.
        var lapsedBuyer = await RegisterAsync(_factory, "lapsed");
        var lapsed = await StartEndingAsync(lapsedBuyer.Client, listing, DateTimeOffset.UtcNow.AddDays(1));
        var lapsedOffer = await CreatedIdAsync(PlaceAsync(owner.Client, lapsed, 200m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));

        // One Closed, one Expired and one soft-deleted Open, which nothing of T13 writes.
        var closed = await AnotherSideAsync(_factory, deal);
        await OkAsync(CloseAsync(closed.Buyer.Client, closed.Negotiation));
        var expiredBuyer = await RegisterAsync(_factory, "expired");
        var expired = await StartEndingAsync(expiredBuyer.Client, listing, DateTimeOffset.UtcNow.AddDays(1));
        await SetEndsAtAsync(_factory, expired, DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal("Expired", await StatusReadAsync(expiredBuyer.Client, expired));
        var deleted = await AnotherSideAsync(_factory, deal);
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == deleted.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));

        var listingBefore = await ListingAsync(_factory, listing);
        var live = new[] { live1.Negotiation, live2.Negotiation };
        var liveBefore = new Dictionary<Guid, Negotiation>();
        foreach (var id in live)
            liveBefore[id] = await NegotiationAsync(_factory, id);
        var frozenOffers = new[] { live1.Offer, live1Own, live2.Offer };
        var frozenBefore = new Dictionary<Guid, (string, OfferStatus, uint, DateTimeOffset?)>();
        foreach (var id in frozenOffers)
            frozenBefore[id] = RowOf(await OfferAsync(_factory, id));
        var untouched = new[] { closed.Negotiation, expired, deleted.Negotiation };
        var untouchedBefore = new Dictionary<Guid, (string, NegotiationStatus, uint, DateTimeOffset?)>();
        foreach (var id in untouched)
            untouchedBefore[id] = NegotiationRowOf(await NegotiationAsync(_factory, id));
        var deletedOfferBefore = RowOf(await OfferAsync(_factory, deleted.Offer));
        var lapsedVersion = (await NegotiationAsync(_factory, lapsed)).Version;
        var lapsedOfferVersion = (await OfferAsync(_factory, lapsedOffer)).Version;

        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        var reserved = await ListingAsync(_factory, listing);
        Assert.Equal(ListingStatus.Reserved, reserved.StoredStatus);
        Assert.Equal(listingBefore.Version + 1, reserved.Version);
        Assert.Equal(reserved.Version, reserved.SearchTextVersion);
        Assert.Equal(listingBefore.ContentVersion, reserved.ContentVersion);
        Assert.DoesNotContain(listing, ListingSearchCalls.Ids(await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(word))));

        var reservation = Assert.Single(await ReservationsAsync(_factory, listing));
        Assert.Equal(deal.Negotiation, reservation.NegotiationId);
        Assert.Equal(deal.Offer, reservation.OfferId);
        Assert.Equal(ReservationReason.ListingKind, reservation.Reason);
        Assert.Equal(0, (int)reservation.Reason);
        Assert.Null(reservation.ReleasedAt);

        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        foreach (var id in live)
        {
            var paused = await NegotiationAsync(_factory, id);
            Assert.Equal(NegotiationStatus.Paused, paused.Status);
            Assert.NotNull(paused.PausedAt);
            Assert.Equal(paused.UpdatedAt, paused.PausedAt);
            Assert.Equal(liveBefore[id].Version + 1, paused.Version);
            Assert.Equal(NegotiationRowOf(liveBefore[id]).AsStarted, NegotiationRowOf(paused).AsStarted);
        }

        foreach (var id in frozenOffers)
            Assert.Equal(frozenBefore[id], RowOf(await OfferAsync(_factory, id)));

        var lapsedNow = await NegotiationAsync(_factory, lapsed);
        Assert.Equal(NegotiationStatus.Expired, lapsedNow.Status);
        Assert.Equal(lapsedVersion + 1, lapsedNow.Version);
        Assert.Null(lapsedNow.PausedAt);
        var lapsedOfferNow = await OfferAsync(_factory, lapsedOffer);
        Assert.Equal(OfferStatus.Cancelled, lapsedOfferNow.Status);
        Assert.Equal(lapsedOfferVersion + 1, lapsedOfferNow.Version);

        foreach (var id in untouched)
            Assert.Equal(untouchedBefore[id], NegotiationRowOf(await NegotiationAsync(_factory, id)));
        Assert.Equal(deletedOfferBefore, RowOf(await OfferAsync(_factory, deleted.Offer)));
    }

    // ---- T13-06: a single item the owner paused ----------------------------------------------

    [Fact]
    public async Task T13_06_SinglePausedByTheOwner_TheAcceptReservesIt()
    {
        var deal = await DealAsync(_factory);
        await PauseOkAsync(deal.Owner.Client, deal.Listing);
        var paused = await ListingAsync(_factory, deal.Listing);
        Assert.Equal(ListingStatus.Paused, paused.StoredStatus);

        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        var reserved = await ListingAsync(_factory, deal.Listing);
        Assert.Equal(ListingStatus.Reserved, reserved.StoredStatus);
        Assert.Equal(paused.Version + 1, reserved.Version);
        Assert.Single(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);

        // Decision 92: a reopen goes to Active, whatever the status before the accept. The
        // route is T13b's; the move is the domain's (T13-02).
        using (var resume = await ResumeAsync(deal.Owner.Client, deal.Listing))
            Assert.Equal(HttpStatusCode.Conflict, resume.StatusCode);
    }

    // ---- T13-07: a single deal refused --------------------------------------------------------

    [Theory]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Completed)]
    public async Task T13_07_SingleHeldOrCompleted_409Row6_NothingStoredOrChanged(ListingStatus status)
    {
        var deal = await DealAsync(_factory);
        await SetStatusAsync(_factory, deal.Listing, status);
        var before = await SnapshotAsync(_factory, deal.Listing);

        using var accept = await AcceptAsync(deal.Buyer.Client, deal.Offer);

        await AssertRefusedAsync(accept, CannotReserve);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
    }

    [Fact]
    public async Task T13_07_AnOldNegotiation_TheOwnerNotAParty_Single409Row6_RepeatableAgreedAndTheListingUntouched()
    {
        foreach (var repeatable in new[] { false, true })
        {
            var owner = await RegisterAsync(_factory, "owner");
            var a = await RegisterAsync(_factory, "old-a");
            var b = await RegisterAsync(_factory, "old-b");
            var listing = await CreateIdAsync(owner.Client, repeatable ? RepeatableBody() : Body());
            var id = Guid.NewGuid();
            await InsertAsThePreviousReleaseAsync(id, listing, a.Sub, b.Sub);
            var offer = await CreatedIdAsync(PlaceAsync(a.Client, id, 500m));
            var before = await SnapshotAsync(_factory, listing);
            var listingBefore = await ListingAsync(_factory, listing);

            using var accept = await AcceptAsync(b.Client, offer);

            if (!repeatable)
            {
                await AssertRefusedAsync(accept, CannotReserve);
                Assert.Equal(before, await SnapshotAsync(_factory, listing));
                continue;
            }

            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
            Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, id)).Status);
            var after = await ListingAsync(_factory, listing);
            Assert.Equal(ListingStatus.Active, after.StoredStatus);
            Assert.Equal(listingBefore.Version, after.Version);
            Assert.Empty(await ReservationsAsync(_factory, listing));
        }
    }

    [Fact]
    public async Task T13_07_AnOldNegotiation_TheOwnerPartyA_Single_200_TheListingReserved()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "old-buyer");
        var listing = await CreateIdAsync(owner.Client);
        var id = Guid.NewGuid();
        await InsertAsThePreviousReleaseAsync(id, listing, owner.Sub, buyer.Sub);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, id, 500m));

        await OkAsync(AcceptAsync(buyer.Client, offer));

        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, listing)).StoredStatus);
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, id)).Status);
        var reservation = Assert.Single(await ReservationsAsync(_factory, listing));
        Assert.Equal(id, reservation.NegotiationId);
    }

    [Fact]
    public async Task T13_07_AListingReservedByAHoldingReservation_AnAcceptInAnOpenNegotiationLeftOnIt_409Row5()
    {
        var deal = await DealAsync(_factory);
        var holder = await AnotherSideAsync(_factory, deal);
        await SetStatusAsync(_factory, deal.Listing, ListingStatus.Reserved);
        await ReadAsync(_factory, async db =>
        {
            db.ListingReservations.Add(ListingReservation.Hold(
                deal.Listing, holder.Negotiation, holder.Offer, ReservationReason.ListingKind, DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        });
        var before = await SnapshotAsync(_factory, deal.Listing);

        using var accept = await AcceptAsync(deal.Buyer.Client, deal.Offer);

        await AssertRefusedAsync(accept, AgreedElsewhere);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
    }

    // ---- T13-08: a Paused negotiation --------------------------------------------------------

    [Fact]
    public async Task T13_08_InAPausedNegotiation_PlaceCounterAcceptDecline_409Row3_ByEitherParty_TheReadShowsPaused()
    {
        var deal = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, deal);
        var pausedOwn = await CreatedIdAsync(PlaceAsync(paused.Buyer.Client, paused.Negotiation, 300m));
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var before = await SnapshotAsync(_factory, deal.Listing);

        foreach (var party in new[] { paused.Buyer.Client, deal.Owner.Client })
        {
            using (var place = await PlaceAsync(party, paused.Negotiation, 600m))
                await AssertRefusedAsync(place, PausedRefusal);
            Assert.Equal("Paused", await StatusReadAsync(party, paused.Negotiation));
        }

        // The buyer received the owner's offer; the owner the buyer's own.
        foreach (var (party, offer) in new[] { (paused.Buyer.Client, paused.Offer), (deal.Owner.Client, pausedOwn) })
        {
            using (var accept = await AcceptAsync(party, offer))
                await AssertRefusedAsync(accept, PausedRefusal);
            using (var decline = await DeclineAsync(party, offer))
                await AssertRefusedAsync(decline, PausedRefusal);
            using (var counter = await CounterAsync(party, offer, 470m))
                await AssertRefusedAsync(counter, PausedRefusal);
        }

        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));

        // The inbound connector shows the status, and that no offer can be placed.
        using var view = await paused.Buyer.Client.PostAsJsonAsync("/connectors/dot/plugin", new { negotiationId = paused.Negotiation, pluginAction = "view" });
        Assert.Equal("Paused", (await JsonAsync(view)).GetProperty("actionResult").GetProperty("negotiationStatus").GetString());
        using var interact = await paused.Buyer.Client.PostAsJsonAsync("/connectors/dot/plugin", new { negotiationId = paused.Negotiation, pluginAction = "interact" });
        Assert.False((await JsonAsync(interact)).GetProperty("actionResult").GetProperty("canPlaceOffer").GetBoolean());
    }

    [Fact]
    public async Task T13_08_APausedNegotiation_ClosedByEitherParty_200Closed_ItsFrozenOffersCancelled()
    {
        var deal = await DealAsync(_factory);
        var byBuyer = await AnotherSideAsync(_factory, deal);
        var byBuyerOwn = await CreatedIdAsync(PlaceAsync(byBuyer.Buyer.Client, byBuyer.Negotiation, 300m));
        var byOwner = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        foreach (var (party, side, offers) in new[]
                 {
                     (byBuyer.Buyer.Client, byBuyer, new[] { byBuyer.Offer, byBuyerOwn }),
                     (deal.Owner.Client, byOwner, new[] { byOwner.Offer }),
                 })
        {
            var before = await NegotiationAsync(_factory, side.Negotiation);
            Assert.Equal(NegotiationStatus.Paused, before.Status);
            var offerVersions = new Dictionary<Guid, uint>();
            foreach (var id in offers)
                offerVersions[id] = (await OfferAsync(_factory, id)).Version;

            using var close = await CloseAsync(party, side.Negotiation);

            var text = await close.Content.ReadAsStringAsync();
            Assert.True(close.StatusCode == HttpStatusCode.OK, $"{(int)close.StatusCode} {text}");
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal("Closed", body.GetProperty("status").GetString());
            Assert.All(body.GetProperty("offers").EnumerateArray(), o => Assert.Equal("Cancelled", o.GetProperty("status").GetString()));

            var after = await NegotiationAsync(_factory, side.Negotiation);
            Assert.Equal(NegotiationStatus.Closed, after.Status);
            Assert.Equal(before.Version + 1, after.Version);
            Assert.Equal(before.PausedAt, after.PausedAt);
            foreach (var id in offers)
            {
                var offer = await OfferAsync(_factory, id);
                Assert.Equal(OfferStatus.Cancelled, offer.Status);
                Assert.Equal(offerVersions[id] + 1, offer.Version);
            }
        }

        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
    }

    [Fact]
    public async Task T13_08_APausedNegotiationPastItsEndTime_NegotiationHasExpired_AndItIsExpired_PausedAtKept()
    {
        var deal = await DealAsync(_factory);
        var buyer = await RegisterAsync(_factory, "ending");
        var ending = await StartEndingAsync(buyer.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(1));
        var frozen = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, ending, 300m));
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var paused = await NegotiationAsync(_factory, ending);
        Assert.Equal(NegotiationStatus.Paused, paused.Status);
        await SetEndsAtAsync(_factory, ending, DateTimeOffset.UtcNow.AddMinutes(-1));

        using (var accept = await AcceptAsync(buyer.Client, frozen))
            await AssertRefusedAsync(accept, "Negotiation has expired");

        var expired = await NegotiationAsync(_factory, ending);
        Assert.Equal(NegotiationStatus.Expired, expired.Status);
        Assert.Equal(paused.PausedAt, expired.PausedAt);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, frozen)).Status);
    }

    // ---- T13-29: the strategy hook ------------------------------------------------------------

    // T21-21 (T21 task document 2.6, 2.9): T13's own rule stays in the code and still answers no
    // with no statement, but is no longer registered: the strategy's rule is.
    [Fact]
    public async Task T13_29_T13sOwnHook_AnswersNo_WithNoStatement_ButIsNoLongerRegistered()
    {
        using var scope = _factory.Services.CreateScope();
        Assert.IsNotType<NoStricterRule>(scope.ServiceProvider.GetRequiredService<IAfterDealRule>());
        var rule = new NoStricterRule();

        _factory.CommandCounter.Reset();
        Assert.False(await rule.TreatAsSingleAsync(
            new AfterDealQuestion(Guid.NewGuid(), "participant:owner", Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None));
        Assert.Equal(0, _factory.CommandCounter.Count);
    }

    // ---- T21-21: the strategy's rule is the registered one, inside the accept's transaction -----

    [Fact]
    public void T21_21_TheRegisteredAfterDealRule_IsTheStrategys()
    {
        using var scope = _factory.Services.CreateScope();
        Assert.IsType<StrategyAfterDealRule>(scope.ServiceProvider.GetRequiredService<IAfterDealRule>());
    }

    // The owner's copy on the negotiation says stricterAfterDeal (T62, task document 2.6, T62-24:
    // the rule reads the negotiation's own copy; a listing copy attached after the start never
    // applies there); a fault forced at the accept's commit,
    // after the rule's read and the reservation it led to (the interceptor sees the reservation
    // with reason AfterDealRule tracked when it throws, so the rule said yes), rolls the whole
    // back: no reservation,
    // the listing and the other negotiation as they were, and no copy row changed. The same
    // accept sent again, with no fault, reserves the listing for the rule.
    [Fact]
    public async Task T21_21_TheRuleRunsInsideTheAcceptsTransaction_AFaultAtTheCommit_LeavesNoReservationAndNoCopyChange()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        var other = await AnotherSideAsync(_factory, deal);
        var original = await StrategyTestSupport.CreateIdAsync(
            deal.Owner.Client, """{"name":"TEST stricter","guardrails":{"stricterAfterDeal":true}}""");
        await StrategyTestSupport.AttachOkAsync(deal.Owner.Client, StrategyTestSupport.OnNegotiation(deal.Negotiation), original);
        var copiesBefore = (await StrategyTestSupport.CopyRowsAsync(_factory, deal.Owner.Sub)).Select(StrategyTestSupport.RowOf).ToList();
        var before = await SnapshotAsync(_factory, deal.Listing);
        var fault = new FaultAtTheAcceptsCommit();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(fault))));

        using (var buyer = ClientOf(host, deal.Buyer))
        using (var accept = await AcceptAsync(buyer, deal.Offer))
            Assert.Equal(HttpStatusCode.InternalServerError, accept.StatusCode);

        Assert.Equal(1, fault.Ran);
        Assert.Equal([ReservationReason.AfterDealRule], fault.ReservationsAtTheFault);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(copiesBefore, (await StrategyTestSupport.CopyRowsAsync(_factory, deal.Owner.Sub)).Select(StrategyTestSupport.RowOf).ToList());

        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var reservation = Assert.Single(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(ReservationReason.AfterDealRule, reservation.Reason);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
        Assert.Equal(copiesBefore, (await StrategyTestSupport.CopyRowsAsync(_factory, deal.Owner.Sub)).Select(StrategyTestSupport.RowOf).ToList());
    }

    [Fact]
    public async Task T13_29_TheHook_IsNotAskedForASingleListing_AndIsAskedOnceForARepeatableOne()
    {
        var asked = new List<AfterDealQuestion>();
        await using var host = WithRule(new RecordingRule(asked, answer: false));

        var single = await DealAsync(_factory);
        using (var buyer = ClientOf(host, single.Buyer))
            await OkAsync(AcceptAsync(buyer, single.Offer));
        Assert.Empty(asked);

        var repeatable = await DealAsync(_factory, repeatable: true);
        using (var buyer = ClientOf(host, repeatable.Buyer))
            await OkAsync(AcceptAsync(buyer, repeatable.Offer));
        var question = Assert.Single(asked);
        Assert.Equal(new AfterDealQuestion(repeatable.Listing, repeatable.Owner.Sub, repeatable.Negotiation, repeatable.Offer), question);
        Assert.Empty(await ReservationsAsync(_factory, repeatable.Listing));
    }

    [Fact]
    public async Task T13_29_AHookAnsweringYes_OnARepeatableListing_Reserves_WithReason1_AndPausesTheOthers()
    {
        var asked = new List<AfterDealQuestion>();
        await using var host = WithRule(new RecordingRule(asked, answer: true));
        var deal = await DealAsync(_factory, repeatable: true);
        var other = await AnotherSideAsync(_factory, deal);

        using (var buyer = ClientOf(host, deal.Buyer))
            await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.Single(asked);
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        var reservation = Assert.Single(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(ReservationReason.AfterDealRule, reservation.Reason);
        Assert.Equal(1, (int)reservation.Reason);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
    }

    // ---- Support ----

    private WebApplicationFactory<Program> WithRule(IAfterDealRule rule)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAfterDealRule>();
            services.AddSingleton(rule);
        }));

    /// <summary>
    /// Throws at the commit of the accept's transaction (the one that inserted contact grants),
    /// after the unit of work's final save: every statement has run, the rule's read among them.
    /// It keeps the reasons of the reservations the context was tracking when it threw.
    /// </summary>
    private sealed class FaultAtTheAcceptsCommit : DbTransactionInterceptor
    {
        private int _ran;

        public int Ran => Volatile.Read(ref _ran);

        public IReadOnlyList<ReservationReason> ReservationsAtTheFault { get; private set; } = [];

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } db && db.ChangeTracker.Entries<AcceptGrant>().Any())
            {
                ReservationsAtTheFault = db.ChangeTracker.Entries<ListingReservation>().Select(e => e.Entity.Reason).ToList();
                Interlocked.Increment(ref _ran);
                throw new InvalidOperationException("A fault forced at the accept's commit.");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class RecordingRule(List<AfterDealQuestion> asked, bool answer) : IAfterDealRule
    {
        public Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken cancellationToken)
        {
            lock (asked)
                asked.Add(question);
            return Task.FromResult(answer);
        }
    }

    /// <summary>
    /// A negotiation with the previous release's columns named (no <c>PausedAt</c>), as
    /// <c>NegotiationStartMigrationTests</c> writes one: party A sells, party B buys.
    /// </summary>
    private Task InsertAsThePreviousReleaseAsync(Guid id, Guid listing, string partyA, string partyB)
        => ReadAsync(_factory, db =>
        {
            string G(Guid g) => g.ToString("D").ToUpperInvariant();
            const string At = "'2026-11-20T08:00:00.0000000Z'";
#pragma warning disable EF1003 // test constants and IDs the test made, as literals so each database coerces them
            return db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", "
                + "\"PartyBIntent\", \"Status\", \"StartsAt\", \"EndsAt\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Version\") "
                + $"VALUES ('{G(id)}', '{G(listing)}', '{partyA}', '{partyB}', 'sell', 'buy', 0, NULL, NULL, {At}, NULL, NULL, 0)");
#pragma warning restore EF1003
        });
}
