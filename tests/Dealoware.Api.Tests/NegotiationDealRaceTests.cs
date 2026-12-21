using System.Net;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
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
/// T13 spec §6 and §13 (C18, item 5): accept, decline, counter, place and a party's close are
/// all-or-nothing against each other, and the accept against the owner's edit, pause and
/// removal and the operator's owner move and close. T13-13 to T13-21, T13-39, T13-40.
/// <para>
/// Each pair runs in both orders by hooks, on both databases: one request is stopped at a
/// point of its write (before its transaction, or inside it after its statements) and the
/// other runs there to its end. The overlaps, one request holding its rows while the other
/// waits on them, and the pairs sent together, need row locks: they run on PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>), with the wait detection of
/// <see cref="ListingTestHarness"/>.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealRaceTests
{
    private const int Rounds = 10;

    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealRaceTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T13-13: counter and accept on one offer --------------------------------------------

    [Fact]
    public async Task T13_13_TheAcceptFirst_TheCounter409Row4_NoCounterRow_TheOriginalAccepted()
    {
        var deal = await DealAsync(_factory);
        await using var host = WithEngineHooks(beforeTransaction: () => OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)));
        using var buyer = ClientOf(host, deal.Buyer);

        using var counter = await CounterAsync(buyer, deal.Offer, 450m);

        await AssertRefusedAsync(counter, AgreedRefusal);
        Assert.Single(await OffersOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(2, await AcceptGrantCountAsync(_factory, deal.Offer));
    }

    [Fact]
    public async Task T13_13_TheCounterFirst_TheAcceptTheEngines409_TheOriginalSuperseded_TheCounterOpen_NoGrants()
    {
        var deal = await DealAsync(_factory);
        Guid? counter = null;
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
            counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m)));
        using var buyer = ClientOf(host, deal.Buyer);
        var listingBefore = await ListingAsync(_factory, deal.Listing);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        await AssertEngineWriteConflictAsync(accept);
        Assert.NotNull(counter);
        Assert.Equal(OfferStatus.Superseded, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, counter.Value)).Status);
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        await AssertNothingOfTheAcceptAsync(deal, listingBefore);
    }

    [PostgresOnlyFact]
    public async Task T13_13_PostgresLive_TheAcceptHolds_TheCounterWaitsThen409Row4()
    {
        var deal = await DealAsync(_factory);
        Task<HttpResponseMessage>? countering = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            countering = CounterAsync(deal.Buyer.Client, deal.Offer, 450m);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(countering.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        using (var counter = await countering!)
            await AssertRefusedAsync(counter, AgreedRefusal);
        Assert.Single(await OffersOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
    }

    [PostgresOnlyFact]
    public async Task T13_13_PostgresLive_TheCounterHolds_TheAcceptWaitsThenTheEngines409()
    {
        var deal = await DealAsync(_factory);
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithEngineHooks(afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitUntilARequestWaitsAtAsync(_factory, ListingRowClaim);
            Assert.False(accepting.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        var counter = await CreatedIdAsync(CounterAsync(buyer, deal.Offer, 450m));

        using (var accept = await accepting!)
            await AssertEngineWriteConflictAsync(accept);
        Assert.Equal(OfferStatus.Superseded, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, counter)).Status);
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
    }

    [PostgresOnlyFact]
    public async Task T13_13_PostgresParallel_ACounterAndAnAcceptSentTogether_NeverAcceptedBesideSuperseded()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var countering = CounterAsync(deal.Buyer.Client, deal.Offer, 450m);
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            using var counter = await countering;
            using var accept = await accepting;

            var offers = await OffersOfNegotiationAsync(_factory, deal.Negotiation);
            var original = offers.Single(o => o.Id == deal.Offer);
            if (accept.StatusCode == HttpStatusCode.OK)
            {
                Assert.Equal(HttpStatusCode.Conflict, counter.StatusCode);
                Assert.Equal(OfferStatus.Accepted, original.Status);
                Assert.Single(offers);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Created, counter.StatusCode);
                Assert.Equal(OfferStatus.Superseded, original.Status);
                Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
            }

            await AssertNoMixedMoveAsync(deal);
        }
    }

    // ---- T13-14: decline and accept on one offer --------------------------------------------

    [Fact]
    public async Task T13_14_TheAcceptFirst_TheDecline409Row4()
    {
        var deal = await DealAsync(_factory);
        await using var host = WithEngineHooks(beforeTransaction: () => OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)));
        using var buyer = ClientOf(host, deal.Buyer);

        using var decline = await DeclineAsync(buyer, deal.Offer);

        await AssertRefusedAsync(decline, AgreedRefusal);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
    }

    [Fact]
    public async Task T13_14_TheDeclineFirst_TheAcceptTheEngines409_DeclinedWithNoGrants()
    {
        var deal = await DealAsync(_factory);
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: () => OkAsync(DeclineAsync(deal.Buyer.Client, deal.Offer)));
        using var buyer = ClientOf(host, deal.Buyer);
        var listingBefore = await ListingAsync(_factory, deal.Listing);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        await AssertEngineWriteConflictAsync(accept);
        var offer = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Declined, offer.Status);
        Assert.Equal(1u, offer.Version);
        await AssertNothingOfTheAcceptAsync(deal, listingBefore);
    }

    [PostgresOnlyFact]
    public async Task T13_14_PostgresParallel_ADeclineAndAnAcceptSentTogether_NeverDeclinedWithGrants()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var declining = DeclineAsync(deal.Buyer.Client, deal.Offer);
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            using var decline = await declining;
            using var accept = await accepting;

            Assert.True(decline.StatusCode == HttpStatusCode.OK ^ accept.StatusCode == HttpStatusCode.OK, $"round {round}: decline {decline.StatusCode}, accept {accept.StatusCode}");
            var offer = await OfferAsync(_factory, deal.Offer);
            Assert.Equal(accept.StatusCode == HttpStatusCode.OK ? OfferStatus.Accepted : OfferStatus.Declined, offer.Status);
            if (offer.Status == OfferStatus.Declined)
                Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
            await AssertNoMixedMoveAsync(deal);
        }
    }

    // ---- T13-15: a party's close and an accept ----------------------------------------------

    [Fact]
    public async Task T13_15_TheAcceptFirst_TheClose409Row4_ByEitherParty()
    {
        foreach (var byOwner in new[] { false, true })
        {
            var deal = await DealAsync(_factory);
            await using var host = WithEngineHooks(beforeTransaction: () => OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)));
            using var party = ClientOf(host, byOwner ? deal.Owner : deal.Buyer);

            using var close = await CloseAsync(party, deal.Negotiation);

            await AssertRefusedAsync(close, AgreedRefusal);
            Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
            Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
        }
    }

    [Fact]
    public async Task T13_15_TheCloseFirst_TheAcceptTheEngines409_ClosedWithTheOfferCancelled()
    {
        var deal = await DealAsync(_factory);
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: () => OkAsync(CloseAsync(deal.Owner.Client, deal.Negotiation)));
        using var buyer = ClientOf(host, deal.Buyer);
        var listingBefore = await ListingAsync(_factory, deal.Listing);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        await AssertEngineWriteConflictAsync(accept);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        Assert.Equal(listingBefore.Version, (await ListingAsync(_factory, deal.Listing)).Version);
    }

    [PostgresOnlyFact]
    public async Task T13_15_PostgresParallel_ACloseAndAnAcceptSentTogether_NeverClosedWithAnAcceptedOffer()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var closing = CloseAsync(deal.Owner.Client, deal.Negotiation);
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            using var close = await closing;
            using var accept = await accepting;

            Assert.True(close.StatusCode == HttpStatusCode.OK ^ accept.StatusCode == HttpStatusCode.OK, $"round {round}: close {close.StatusCode}, accept {accept.StatusCode}");
            var negotiation = await NegotiationAsync(_factory, deal.Negotiation);
            var offer = await OfferAsync(_factory, deal.Offer);
            if (accept.StatusCode == HttpStatusCode.OK)
            {
                Assert.Equal(NegotiationStatus.Agreed, negotiation.Status);
                Assert.Equal(OfferStatus.Accepted, offer.Status);
            }
            else
            {
                Assert.Equal(NegotiationStatus.Closed, negotiation.Status);
                Assert.Equal(OfferStatus.Cancelled, offer.Status);
            }

            await AssertNoMixedMoveAsync(deal);
        }
    }

    // ---- T13-16: place and accept in one negotiation ----------------------------------------

    [Fact]
    public async Task T13_16_ThePlaceFirst_TheAcceptCancelsTheNewOffer_NoOpenOfferInAnAgreedNegotiation()
    {
        var deal = await DealAsync(_factory);
        Guid? placed = null;
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
            placed = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m)));
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.NotNull(placed);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, placed.Value)).Status);
        await AssertNoMixedMoveAsync(deal);
    }

    [Fact]
    public async Task T13_16_TheAcceptFirst_ThePlace409Row4_NoOfferStored()
    {
        var deal = await DealAsync(_factory);
        await using var host = WithEngineHooks(beforeTransaction: () => OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)));
        using var buyer = ClientOf(host, deal.Buyer);

        using var place = await PlaceAsync(buyer, deal.Negotiation, 450m);

        await AssertRefusedAsync(place, AgreedRefusal);
        Assert.Single(await OffersOfNegotiationAsync(_factory, deal.Negotiation));
        await AssertNoMixedMoveAsync(deal);
    }

    // ---- T13-17: a read that expires the negotiation, and an accept --------------------------

    // The accept has passed its pre-checks; then the end time passes and a read expires the
    // negotiation. The accept's write to Agreed matches nothing: the engine's 409.
    [Fact]
    public async Task T13_17_AReadExpiresItInsideTheAccept_TheAcceptTheEngines409_Expired()
    {
        var deal = await DealEndingAsync();
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
        {
            await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-1));
            Assert.Equal("Expired", await StatusReadAsync(deal.Owner.Client, deal.Negotiation));
        });
        using var buyer = ClientOf(host, deal.Buyer);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        await AssertEngineWriteConflictAsync(accept);
        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
    }

    // A read loaded the negotiation as lapsed; before it saves Expired, the accept commits (the
    // end time is moved in the database to put the two on either side of it). The read's save
    // checks the version the accept moved and matches nothing, so Agreed stands. T16: a plain read
    // is not refused for it: it reads the negotiation again and answers Agreed, as stored.
    [Fact]
    public async Task T13_17_AnAcceptInsideTheReadBeforeItsSave_TheReadAnswersAgreed_NeverExpiredOverAgreed()
    {
        var deal = await DealEndingAsync();
        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var host = WithInterceptor(new BeforeSaveOf<Negotiation>(async () =>
        {
            await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddDays(1));
            await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        }));
        using var owner = ClientOf(host, deal.Owner);

        using var read = await owner.GetAsync($"/negotiations/{deal.Negotiation}");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("Agreed", (await JsonAsync(read)).GetProperty("status").GetString());
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
    }

    // ---- T13-18: the accept and the owner's edit --------------------------------------------

    [Fact]
    public async Task T13_18_Single_TheAcceptFirst_TheEditRefusedNotEditable_OrLosesItsClaim()
    {
        var deal = await DealAsync(_factory);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var version = (await ListingAsync(_factory, deal.Listing)).Version;
        using (var edit = await EditAsync(deal.Owner.Client, deal.Listing, Body(name: "Renamed"), Tag(version)))
            await NegotiationStartHelper.AssertErrorAsync(edit, HttpStatusCode.Conflict, "This listing is Reserved and cannot be edited.");

        var second = await DealAsync(_factory);
        await using var host = WithEngineHooks(beforeTransaction: () => OkAsync(AcceptAsync(second.Buyer.Client, second.Offer)));
        using var owner = ClientOf(host, second.Owner);
        using (var edit = await EditAsync(owner, second.Listing, Body(name: "Renamed"), Tag(0)))
            await AssertEngineWriteConflictAsync(edit);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, second.Offer)).Status);
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, second.Listing)).StoredStatus);
    }

    [Fact]
    public async Task T13_18_Repeatable_TheAcceptFirst_TheEditCancelsOnlyTheOpenOffers()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        await EditOkAsync(deal.Owner.Client, deal.Listing, RepeatableBody(name: "Renamed"), 0);

        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, other.Offer)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T13_18_TheEditFirst_TheOfferCancelled_TheAcceptTheEngines409_NothingOfItSaved(bool repeatable)
    {
        var deal = await DealAsync(_factory, repeatable);
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: () =>
            EditOkAsync(deal.Owner.Client, deal.Listing, repeatable ? RepeatableBody(name: "Renamed") : Body(name: "Renamed"), 0));
        using var buyer = ClientOf(host, deal.Buyer);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        await AssertEngineWriteConflictAsync(accept);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
    }

    [PostgresOnlyFact]
    public async Task T13_18_PostgresLive_TheAcceptHolds_TheEditWaits_SingleLosesItsClaim_RepeatableCancelsOnlyOpenOffers()
    {
        foreach (var repeatable in new[] { false, true })
        {
            var deal = await DealAsync(_factory, repeatable);
            var other = await AnotherSideAsync(_factory, deal);
            Task<HttpResponseMessage>? editing = null;
            await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
            {
                editing = EditAsync(deal.Owner.Client, deal.Listing, repeatable ? RepeatableBody(name: "Renamed") : Body(name: "Renamed"), Tag(0));
                await WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(editing.IsCompleted);
            });
            using var buyer = ClientOf(host, deal.Buyer);

            await OkAsync(AcceptAsync(buyer, deal.Offer));

            using var edit = await editing!;
            if (repeatable)
            {
                Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
                Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, other.Offer)).Status);
            }
            else
            {
                await AssertEngineWriteConflictAsync(edit);
                Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
                Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
            }

            Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
        }
    }

    [PostgresOnlyFact]
    public async Task T13_18_PostgresLive_TheEditHolds_TheAcceptWaitsAtTheListingThenTheEngines409()
    {
        var deal = await DealAsync(_factory);
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithEngineHooks(afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitUntilARequestWaitsAtAsync(_factory, ListingRowClaim);
            Assert.False(accepting.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);
        var listingBefore = await ListingAsync(_factory, deal.Listing);

        await EditOkAsync(owner, deal.Listing, Body(name: "Renamed"), 0);

        using (var accept = await accepting!)
            await AssertEngineWriteConflictAsync(accept);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(listingBefore.Version + 1, (await ListingAsync(_factory, deal.Listing)).Version);
    }

    // ---- T13-19: the accept and the owner's pause -------------------------------------------

    [Fact]
    public async Task T13_19_ThePauseFirst_ReservedFromPaused_TheAcceptFirst_ThePauseRefused()
    {
        var paused = await DealAsync(_factory);
        await PauseOkAsync(paused.Owner.Client, paused.Listing);
        await OkAsync(AcceptAsync(paused.Buyer.Client, paused.Offer));
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, paused.Listing)).StoredStatus);

        var accepted = await DealAsync(_factory);
        await OkAsync(AcceptAsync(accepted.Buyer.Client, accepted.Offer));
        using (var pause = await PauseAsync(accepted.Owner.Client, accepted.Listing))
            await NegotiationStartHelper.AssertErrorAsync(pause, HttpStatusCode.Conflict, "Only an Active listing can be paused. This listing is Reserved.");

        // The accept lands inside the pause, after it read the listing: its save finds the
        // version moved, the engine's 409.
        var inside = await DealAsync(_factory);
        await using var host = WithEngineHooks(beforeTransaction: () => OkAsync(AcceptAsync(inside.Buyer.Client, inside.Offer)));
        using var owner = ClientOf(host, inside.Owner);
        using (var pause = await PauseAsync(owner, inside.Listing))
            await AssertEngineWriteConflictAsync(pause);
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, inside.Listing)).StoredStatus);
    }

    [Fact]
    public async Task T13_19_APauseAndAResume_StillChangeNoNegotiation()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var before = new[] { deal.Negotiation, other.Negotiation }.ToDictionary(id => id, id => NegotiationAsync(_factory, id));
        var rows = new Dictionary<Guid, (string, NegotiationStatus, uint, DateTimeOffset?)>();
        foreach (var (id, read) in before)
            rows[id] = NegotiationRowOf(await read);

        await PauseOkAsync(deal.Owner.Client, deal.Listing);
        foreach (var id in rows.Keys)
            Assert.Equal(rows[id], NegotiationRowOf(await NegotiationAsync(_factory, id)));
        await ResumeOkAsync(deal.Owner.Client, deal.Listing);
        foreach (var id in rows.Keys)
            Assert.Equal(rows[id], NegotiationRowOf(await NegotiationAsync(_factory, id)));
    }

    [PostgresOnlyFact]
    public async Task T13_19_PostgresLive_ThePauseHolds_TheAcceptWaitsThenReservesFromPaused()
    {
        var deal = await DealAsync(_factory);
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithEngineHooks(afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitUntilARequestWaitsAtAsync(_factory, ListingRowClaim);
            Assert.False(accepting.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await PauseOkAsync(owner, deal.Listing);

        await OkAsync(accepting!);
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        Assert.Single(await ReservationsAsync(_factory, deal.Listing));
    }

    [PostgresOnlyFact]
    public async Task T13_19_PostgresLive_TheAcceptHolds_ThePauseWaitsThenTheEngines409()
    {
        var deal = await DealAsync(_factory);
        Task<HttpResponseMessage>? pausing = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            pausing = PauseAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(pausing.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        using (var pause = await pausing!)
            await AssertEngineWriteConflictAsync(pause);
        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
    }

    // ---- T13-20: the accept and the owner's removal -----------------------------------------

    [Fact]
    public async Task T13_20_TheRemovalFirst_TheAcceptRefused_NothingOfItSaved()
    {
        var after = await DealAsync(_factory);
        await RemoveOkAsync(after.Owner.Client, after.Listing);
        using (var accept = await AcceptAsync(after.Buyer.Client, after.Offer))
            await NegotiationStartHelper.AssertErrorAsync(accept, HttpStatusCode.Conflict, "Negotiation is Closed, cannot accept offer");

        var inside = await DealAsync(_factory);
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: () => RemoveOkAsync(inside.Owner.Client, inside.Listing));
        using var buyer = ClientOf(host, inside.Buyer);
        using (var accept = await AcceptAsync(buyer, inside.Offer))
            await AssertEngineWriteConflictAsync(accept);

        foreach (var deal in new[] { after, inside })
        {
            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
            Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, deal.Offer)).Status);
            Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
            Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        }
    }

    [Fact]
    public async Task T13_20_TheAcceptFirst_TheRemovalLeavesTheAgreedNegotiation_AndEndsThePausedOnes()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var agreed = NegotiationRowOf(await NegotiationAsync(_factory, deal.Negotiation));

        await RemoveOkAsync(deal.Owner.Client, deal.Listing);

        Assert.Equal(agreed, NegotiationRowOf(await NegotiationAsync(_factory, deal.Negotiation)));
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, other.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, other.Offer)).Status);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
    }

    // The accept holds the listing row. The removal read the listing before the accept moved
    // its version (the reservation); its claim waits, then matches nothing: the engine's 409,
    // as for every write of the listing row (T10, R1). On a repeatable listing the accept does
    // not move the version: the removal waits, then leaves the Agreed negotiation and closes the
    // open one. A retry on the single item removes it the same way.
    [PostgresOnlyFact]
    public async Task T13_20_PostgresLive_TheAcceptHolds_TheRemovalWaits_ThenLeavesTheAgreedNegotiation()
    {
        foreach (var repeatable in new[] { false, true })
        {
            var deal = await DealAsync(_factory, repeatable);
            var other = await AnotherSideAsync(_factory, deal);
            Task<HttpResponseMessage>? removing = null;
            await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
            {
                removing = RemoveAsync(deal.Owner.Client, deal.Listing);
                await WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(removing.IsCompleted);
            });
            using var buyer = ClientOf(host, deal.Buyer);

            await OkAsync(AcceptAsync(buyer, deal.Offer));

            using (var removal = await removing!)
            {
                if (repeatable)
                    Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
                else
                    await AssertEngineWriteConflictAsync(removal);
            }

            if (!repeatable)
                await RemoveOkAsync(deal.Owner.Client, deal.Listing);

            Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, other.Negotiation)).Status);
            Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);
            Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, other.Offer)).Status);
        }
    }

    [PostgresOnlyFact]
    public async Task T13_20_PostgresLive_TheRemovalHolds_TheAcceptWaitsThenTheEngines409()
    {
        var deal = await DealAsync(_factory);
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithEngineHooks(afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitUntilARequestWaitsAtAsync(_factory, ListingRowClaim);
            Assert.False(accepting.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await RemoveOkAsync(owner, deal.Listing);

        using (var accept = await accepting!)
            await AssertEngineWriteConflictAsync(accept);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
    }

    // ---- T13-21: the accept and the operator's owner move and close --------------------------

    [Fact]
    public async Task T13_21_TheOwnerMove_RefusedBeforeTheAccept_AndAfterItOnASingleItem_AllowedOnARepeatableOne()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");

        var single = await DealAsync(_factory);
        using (var before = await MoveAsync(single.Listing, newOwner.Sub, session))
            await AssertOwnerMoveRefusedAsync(before, OwnerMoveOneLive);
        await OkAsync(AcceptAsync(single.Buyer.Client, single.Offer));
        using (var after = await MoveAsync(single.Listing, newOwner.Sub, session))
            await AssertOwnerMoveRefusedAsync(after, OwnerMoveReserved);
        Assert.Equal(single.Owner.Sub, (await ListingAsync(_factory, single.Listing)).OwnerParticipantId);

        var repeatable = await DealAsync(_factory, repeatable: true);
        await OkAsync(AcceptAsync(repeatable.Buyer.Client, repeatable.Offer));
        using (var moved = await MoveAsync(repeatable.Listing, newOwner.Sub, session))
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(newOwner.Sub, (await ListingAsync(_factory, repeatable.Listing)).OwnerParticipantId);
        var agreed = await NegotiationAsync(_factory, repeatable.Negotiation);
        Assert.Equal(NegotiationStatus.Agreed, agreed.Status);
        Assert.Equal(repeatable.Owner.Sub, agreed.PartyBParticipantId);
    }

    [Fact]
    public async Task T13_21_TheOperatorsCloseFirst_TheAcceptRefused_TheAcceptFirst_TheOperatorsCloseRefused()
    {
        var session = await AdminSessionAsync(_factory);

        var closedFirst = await DealAsync(_factory);
        using (var close = await AdminCloseAsync(closedFirst.Negotiation, session))
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        using (var accept = await AcceptAsync(closedFirst.Buyer.Client, closedFirst.Offer))
            await NegotiationStartHelper.AssertErrorAsync(accept, HttpStatusCode.Conflict, "Negotiation is Closed, cannot accept offer");

        var acceptedFirst = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, acceptedFirst);
        await OkAsync(AcceptAsync(acceptedFirst.Buyer.Client, acceptedFirst.Offer));
        // Agreed: every change refused with the console's generic refusal (spec §11.2, row 11).
        // The operator's close of the Paused one comes in T13b (plan §2).
        using (var close = await AdminCloseAsync(acceptedFirst.Negotiation, session))
            Assert.Equal(HttpStatusCode.BadRequest, close.StatusCode);

        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, acceptedFirst.Negotiation)).Status);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, paused.Negotiation)).Status);
    }

    [Fact]
    public async Task T13_21_TheOperatorClosesANegotiationTheAcceptWouldPause_ThePauseSkipsIt()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
        {
            using var close = await AdminCloseAsync(other.Negotiation, session);
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        var closed = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal(NegotiationStatus.Closed, closed.Status);
        Assert.Null(closed.PausedAt);
    }

    [PostgresOnlyFact]
    public async Task T13_21_PostgresLive_TheAcceptHolds_TheOwnerMoveWaitsThenIsRefused_AndTheOperatorsCloseLoses()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var etag = await AdminETagAsync(_factory, session, deal.Listing);
        var otherTag = await NegotiationETagAsync(other.Negotiation, session);
        Task<HttpResponseMessage>? moving = null;
        Task<HttpResponseMessage>? closing = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            moving = AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{deal.Listing}", session,
                JsonSerializer.Serialize(new { ownerParticipantId = newOwner.Sub }), etag);
            closing = AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/negotiations/{other.Negotiation}", session,
                JsonSerializer.Serialize(new { status = "Closed" }), otherTag);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(moving.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        using (var move = await moving!)
            Assert.True(move.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"{(int)move.StatusCode}");
        using (var close = await closing!)
            Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        Assert.Equal(deal.Owner.Sub, (await ListingAsync(_factory, deal.Listing)).OwnerParticipantId);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
    }

    // ---- T13-39: two accepts of two offers in one negotiation, one by each side --------------

    [Fact]
    public async Task T13_39_TheOwnersAcceptInsideTheBuyers_TheBuyers409Row4_OneAcceptedOffer_GrantsForItOnly()
    {
        foreach (var buyerFirst in new[] { false, true })
        {
            var deal = await DealAsync(_factory);
            var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
            var (first, firstOffer, second, secondOffer) = buyerFirst
                ? (deal.Buyer, deal.Offer, deal.Owner, buyersOwn)
                : (deal.Owner, buyersOwn, deal.Buyer, deal.Offer);
            await using var host = WithAcceptHooks(_factory, beforeFirstWrite: () => OkAsync(AcceptAsync(first.Client, firstOffer)));
            using var hooked = ClientOf(host, second);

            using var refused = await AcceptAsync(hooked, secondOffer);

            await AssertRefusedAsync(refused, AgreedRefusal);
            Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, firstOffer)).Status);
            Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, secondOffer)).Status);
            Assert.Equal(2, await AcceptGrantCountAsync(_factory, firstOffer));
            Assert.Equal(0, await AcceptGrantCountAsync(_factory, secondOffer));
        }
    }

    [PostgresOnlyFact]
    public async Task T13_39_PostgresParallel_TwoAcceptsOfTwoOffersSentTogether_One200_TheOther409Row4()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
            var byBuyer = AcceptAsync(deal.Buyer.Client, deal.Offer);
            var byOwner = AcceptAsync(deal.Owner.Client, buyersOwn);
            using var a = await byBuyer;
            using var b = await byOwner;

            Assert.True(a.StatusCode == HttpStatusCode.OK ^ b.StatusCode == HttpStatusCode.OK, $"round {round}: {a.StatusCode}, {b.StatusCode}");
            await AssertRefusedAsync(a.StatusCode == HttpStatusCode.OK ? b : a, AgreedRefusal);
            var offers = await OffersOfNegotiationAsync(_factory, deal.Negotiation);
            var accepted = Assert.Single(offers, o => o.Status == OfferStatus.Accepted);
            Assert.Equal(2, await AcceptGrantCountAsync(_factory, accepted.Id));
            Assert.Equal(2, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        }
    }

    // ---- T13-40: place, counter and decline in B against an accept in A that pauses B --------

    [Fact]
    public async Task T13_40_TheMoveInBFirst_ThenTheAcceptInA_PausesBWithItFrozen()
    {
        var deal = await DealAsync(_factory);
        var place = await AnotherSideAsync(_factory, deal);
        var counter = await AnotherSideAsync(_factory, deal);
        var decline = await AnotherSideAsync(_factory, deal);
        var steps = new Func<Task>[]
        {
            () => CreatedIdAsync(PlaceAsync(place.Buyer.Client, place.Negotiation, 300m)),
            () => CreatedIdAsync(CounterAsync(counter.Buyer.Client, counter.Offer, 300m)),
            () => OkAsync(DeclineAsync(decline.Buyer.Client, decline.Offer)),
        };
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
        {
            foreach (var step in steps)
                await step();
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        foreach (var side in new[] { place, counter, decline })
        {
            Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, side.Negotiation)).Status);
            await AssertNothingAfterThePauseAsync(side.Negotiation);
        }

        var offers = await OffersOfNegotiationAsync(_factory, place.Negotiation);
        Assert.Equal(2, offers.Count(o => o.Status == OfferStatus.Open));
        Assert.Equal(OfferStatus.Superseded, (await OfferAsync(_factory, counter.Offer)).Status);
        Assert.Single(await OffersOfNegotiationAsync(_factory, counter.Negotiation), o => o.Status == OfferStatus.Open);
        Assert.Equal(OfferStatus.Declined, (await OfferAsync(_factory, decline.Offer)).Status);
    }

    [Fact]
    public async Task T13_40_TheAcceptInAFirst_ThePlaceTheCounterAndTheDeclineInB409Row3()
    {
        var deal = await DealAsync(_factory);
        var b = await AnotherSideAsync(_factory, deal);
        var landed = 0;
        foreach (var move in new Func<HttpClient, Task<HttpResponseMessage>>[]
                 {
                     c => PlaceAsync(c, b.Negotiation, 300m),
                     c => CounterAsync(c, b.Offer, 300m),
                     c => DeclineAsync(c, b.Offer),
                 })
        {
            await using var host = WithEngineHooks(beforeTransaction: async () =>
            {
                if (Interlocked.Increment(ref landed) == 1)
                    await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
            });
            using var buyer = ClientOf(host, b.Buyer);

            using var refused = await move(buyer);

            await AssertRefusedAsync(refused, PausedRefusal);
        }

        var offer = Assert.Single(await OffersOfNegotiationAsync(_factory, b.Negotiation));
        Assert.Equal(OfferStatus.Open, offer.Status);
        Assert.Equal(0u, offer.Version);
        await AssertNothingAfterThePauseAsync(b.Negotiation);
    }

    // The place, the counter and the decline in B all read B as Open before the accept in A
    // commits, so each passes its checks and reaches its transaction: all three are seen waiting
    // on a row the accept holds (the place and the counter on the listing row, the decline on
    // B's row, which the accept paused) before the accept commits. Each then finds B Paused.
    [PostgresOnlyFact]
    public async Task T13_40_PostgresLive_TheAcceptInAHolds_ThePlaceTheCounterAndTheDeclineInBWaitThen409Row3()
    {
        var deal = await DealAsync(_factory);
        var b = await AnotherSideAsync(_factory, deal);
        var offerBefore = await OfferAsync(_factory, b.Offer);
        Task<HttpResponseMessage>[]? moves = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            moves =
            [
                PlaceAsync(b.Buyer.Client, b.Negotiation, 300m),
                CounterAsync(b.Buyer.Client, b.Offer, 300m),
                DeclineAsync(b.Buyer.Client, b.Offer),
            ];
            await WaitUntilARequestWaitsOnARowLockAsync(_factory, atLeast: 3);
            Assert.All(moves, m => Assert.False(m.IsCompleted));
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.NotNull(moves);
        foreach (var move in moves)
        {
            using var refused = await move;
            await AssertRefusedAsync(refused, PausedRefusal);
        }

        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, b.Negotiation)).Status);
        var offer = Assert.Single(await OffersOfNegotiationAsync(_factory, b.Negotiation));
        Assert.Equal(OfferStatus.Open, offer.Status);
        Assert.Equal(offerBefore.Version, offer.Version);
        await AssertNothingAfterThePauseAsync(b.Negotiation);
    }

    [PostgresOnlyFact]
    public async Task T13_40_PostgresLive_ThePlaceInBHolds_TheAcceptInAWaitsThenPausesBWithTheOfferFrozen()
    {
        var deal = await DealAsync(_factory);
        var b = await AnotherSideAsync(_factory, deal);
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithEngineHooks(afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitUntilARequestWaitsAtAsync(_factory, ListingRowClaim);
            Assert.False(accepting.IsCompleted);
        });
        using var bBuyer = ClientOf(host, b.Buyer);

        var placed = await CreatedIdAsync(PlaceAsync(bBuyer, b.Negotiation, 300m));

        await OkAsync(accepting!);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, b.Negotiation)).Status);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, placed)).Status);
        await AssertNothingAfterThePauseAsync(b.Negotiation);
    }

    // ---- Support ----

    /// <summary>A deal whose negotiation has an end time a day ahead.</summary>
    private async Task<Deal> DealEndingAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartEndingAsync(buyer.Client, listing, DateTimeOffset.UtcNow.AddDays(1));
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        return new Deal(owner, listing, new Side(buyer, negotiation, offer));
    }

    /// <summary>The accept that lost stored nothing: the negotiation not Agreed, no reservation, the listing as before.</summary>
    private async Task AssertNothingOfTheAcceptAsync(Deal deal, Artifact listingBefore)
    {
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
        var listing = await ListingAsync(_factory, deal.Listing);
        Assert.Equal(listingBefore.StoredStatus, listing.StoredStatus);
        Assert.Equal(listingBefore.Version, listing.Version);
    }

    /// <summary>
    /// C18, item 5: no Accepted offer beside a Superseded or Cancelled one of the same move, no
    /// Open offer in an Agreed or Paused-by-it negotiation, no Closed negotiation with an
    /// Accepted offer, and grants only beside an Accepted offer.
    /// </summary>
    private async Task AssertNoMixedMoveAsync(Deal deal)
    {
        var negotiation = await NegotiationAsync(_factory, deal.Negotiation);
        var offers = await OffersOfNegotiationAsync(_factory, deal.Negotiation);
        var accepted = offers.Where(o => o.Status == OfferStatus.Accepted).ToList();
        Assert.True(accepted.Count <= 1, "More than one Accepted offer.");
        if (negotiation.Status == NegotiationStatus.Agreed)
        {
            Assert.Single(accepted);
            Assert.DoesNotContain(offers, o => o.Status == OfferStatus.Open);
        }
        else
        {
            Assert.Empty(accepted);
            Assert.Equal(0, await GrantCountOfNegotiationAsync(_factory, deal.Negotiation));
        }

        if (accepted.Count == 1)
        {
            Assert.Equal(NegotiationStatus.Agreed, negotiation.Status);
            Assert.Equal(2, await AcceptGrantCountAsync(_factory, accepted[0].Id));
        }
    }

    /// <summary>No offer of the negotiation was made or changed after it paused.</summary>
    private async Task AssertNothingAfterThePauseAsync(Guid negotiation)
    {
        var paused = await NegotiationAsync(_factory, negotiation);
        Assert.NotNull(paused.PausedAt);
        foreach (var offer in await OffersOfNegotiationAsync(_factory, negotiation))
        {
            Assert.True(offer.CreatedAt <= paused.PausedAt, $"offer {offer.Id} made after the pause");
            Assert.True(offer.UpdatedAt is null || offer.UpdatedAt <= paused.PausedAt, $"offer {offer.Id} changed after the pause");
        }
    }

    private Task<HttpResponseMessage> MoveAsync(Guid listing, string newOwner, Guid session)
        => OwnerMoveAsync(_factory, listing, newOwner, session);

    private async Task<string> NegotiationETagAsync(Guid negotiation, Guid session)
    {
        using var read = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/negotiations/{negotiation}", session);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.True(read.Headers.TryGetValues("ETag", out var values), "The admin read has no ETag.");
        return Assert.Single(values!);
    }

    private async Task<HttpResponseMessage> AdminCloseAsync(Guid negotiation, Guid session)
        => await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/negotiations/{negotiation}", session,
            JsonSerializer.Serialize(new { status = "Closed" }), await NegotiationETagAsync(negotiation, session));

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped:
    /// <paramref name="beforeTransaction"/> runs once the write has read what it needs and passed
    /// its checks, just before its transaction begins; <paramref name="afterWrite"/> runs inside
    /// the transaction, after the write's statements, before the final save and the commit.
    /// </summary>
    private WebApplicationFactory<Program> WithEngineHooks(Func<Task>? beforeTransaction = null, Func<Task>? afterWrite = null)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedEngineUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()),
                beforeTransaction,
                afterWrite));
        }));

    private WebApplicationFactory<Program> WithInterceptor(IInterceptor interceptor)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(o => o.AddInterceptors(interceptor))));

    private sealed class HookedEngineUnitOfWork(
        IEngineUnitOfWork inner,
        Func<Task>? beforeTransaction,
        Func<Task>? afterWrite) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(
            Func<CancellationToken, Task<bool>> writeAsync,
            CancellationToken cancellationToken = default)
        {
            if (beforeTransaction is not null)
                await beforeTransaction();

            return await inner.ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    if (write && afterWrite is not null)
                        await afterWrite();
                    return write;
                },
                cancellationToken);
        }
    }

    /// <summary>
    /// Runs once, just before the first save that changes a row of <typeparamref name="T"/>:
    /// the request has read its rows and changed them in memory, and has written nothing yet.
    /// </summary>
    private sealed class BeforeSaveOf<T>(Func<Task> act) : SaveChangesInterceptor
        where T : class
    {
        private Func<Task>? _act = act;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } db
                && db.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Modified)
                && Interlocked.Exchange(ref _act, null) is { } run)
            {
                await run();
            }

            return result;
        }
    }
}
