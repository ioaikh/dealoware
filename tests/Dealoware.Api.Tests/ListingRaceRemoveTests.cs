using System.Net;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §11 (R1 to R6) and table 11.5, for the owner's pause and
/// removal: the removal against placing an offer, countering and accepting
/// (T10-32), the pause against starting a negotiation (T10-33), the removal
/// against starting a negotiation (T10-34), and from T10-35 the owner's edit
/// against the owner's pause and the owner's removal against an admin
/// delete. After each race in which an offer is placed, countered or
/// accepted, T10-37: every Open offer on the listing carries its content
/// version; and on a removed listing, no Open offer and no Open negotiation
/// is left.
/// <para>
/// The placements are those of the admin race tests
/// (<c>AdminEditApiTests.Races.cs</c>):
/// </para>
/// <list type="bullet">
/// <item>between one request's read and the other's write, through the client;</item>
/// <item>inside a write at a wrapped point (spec §2): its unit of work, or its
/// save, is wrapped, so the other request runs at exactly that moment;</item>
/// <item>both live, one holding the row and the other seen to wait on it,
/// and both sent together several times over. These need row locks, so they
/// run on PostgreSQL only (<see cref="PostgresOnlyFactAttribute"/>); the
/// PostgreSQL CI job runs this class by its name
/// (<c>FullyQualifiedName~ListingRace</c>), so its other tests run on
/// PostgreSQL there too.</item>
/// </list>
/// </summary>
[Collection("WebAppTests")]
public class ListingRaceRemoveTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public ListingRaceRemoveTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- The removal's end of a negotiation, on this database ---------------------------------

    // R3 and spec §6.3: the removal's conditional updates give each negotiation and offer the
    // status that closing it through the domain gives (Negotiation.Close, which expires one past
    // its end time first), and move the version and the time of last change of each row they
    // change, which the domain's close does not. Run on both databases, as this class is.
    [Fact]
    public async Task TheRemovalsEnd_GivesTheStatusesOfTheDomainsClose_AndMovesEachChangedRowsVersion()
    {
        var deal = await DealAsync();
        // T12 (spec §12, rule 5): the deal's negotiation between the owner and the buyer stays
        // live, so one other participant starts lapsed, closed and future in turn: lapsed has
        // lapsed before closed starts, and closed is closed before future starts.
        var other = await RegisterAsync(_factory, "other");
        var lapsed = await StartEndingAsync(other.Client, deal.Listing, DateTimeOffset.UtcNow.AddHours(1));
        var inLapsed = await CreatedIdAsync(PlaceAsync(other.Client, lapsed, 410m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var closed = await StartIdAsync(other.Client, deal.Listing);
        await CreatedIdAsync(PlaceAsync(other.Client, closed, 420m));
        await OkAsync(CloseAsync(other.Client, closed));
        var future = await StartEndingAsync(other.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(7));
        var inFuture = await CreatedIdAsync(PlaceAsync(other.Client, future, 430m));

        // What the domain's close would make of each, worked out on copies that are not saved.
        var expected = await ReadAsync(_factory, async db =>
        {
            var negotiations = await db.Negotiations
                .Include(n => n.Offers)
                .Where(n => n.ArtifactId == deal.Listing)
                .ToListAsync();
            foreach (var n in negotiations)
                n.Close();
            return (
                Negotiations: negotiations.ToDictionary(n => n.Id, n => n.Status),
                Offers: negotiations.SelectMany(n => n.Offers).ToDictionary(o => o.Id, o => o.Status));
        });
        var before = (await NegotiationsOfListingAsync(_factory, deal.Listing)).ToDictionary(n => n.Id, NegotiationRowOf);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).ToDictionary(o => o.Id, RowOf);

        await RemoveOkAsync(deal.Owner.Client, deal.Listing);

        Assert.Equal(NegotiationStatus.Expired, expected.Negotiations[lapsed]);
        Assert.Equal(NegotiationStatus.Closed, expected.Negotiations[future]);
        foreach (var n in await NegotiationsOfListingAsync(_factory, deal.Listing))
        {
            Assert.Equal(expected.Negotiations[n.Id], n.Status);
            var changed = before[n.Id].Status != n.Status;
            Assert.Equal(before[n.Id].Version + (changed ? 1u : 0u), n.Version);
            Assert.Equal(changed, n.Id != closed);
        }

        foreach (var o in await OffersOfListingAsync(_factory, deal.Listing))
        {
            Assert.Equal(expected.Offers[o.Id], o.Status);
            var changed = offersBefore[o.Id].Status != o.Status;
            Assert.Equal(offersBefore[o.Id].Version + (changed ? 1u : 0u), o.Version);
        }

        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, inLapsed)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, inFuture)).Status);
        await AssertNothingOpenOnTheListingAsync(_factory, deal.Listing);
    }

    // ---- T10-32: the removal and placing an offer --------------------------------------------

    [Fact]
    public async Task T10_32_AnOfferPlacedAfterTheOwnersRead_IsCancelledByTheRemoval()
    {
        var deal = await DealAsync();
        using (var read = await deal.Owner.Client.GetAsync($"/artifacts/{deal.Listing}"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var placed = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m));

        await RemoveOkAsync(deal.Owner.Client, deal.Listing);

        await AssertCancelledByTheRemovalAsync(placed);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The offer is placed inside the removal, after it read the listing and before its
    // transaction: the cancel runs after the claim, so it sees it.
    [Fact]
    public async Task T10_32_AnOfferPlacedInsideTheRemovalBeforeItsTransaction_IsCancelled()
    {
        var deal = await DealAsync();
        Guid? placed = null;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
            placed = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m)));
        using var owner = ClientOf(host, deal.Owner);

        await RemoveOkAsync(owner, deal.Listing);

        Assert.NotNull(placed);
        await AssertCancelledByTheRemovalAsync(placed.Value);
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The removal lands inside the place, after it read the content version and before its
    // transaction: its claim finds the listing removed. 409, nothing stored.
    [Fact]
    public async Task T10_32_ARemovalInsideThePlaceBeforeItsTransaction_ThePlace409_NothingStored()
    {
        var deal = await DealAsync();
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            await RemoveOkAsync(deal.Owner.Client, deal.Listing);
        });
        using var buyer = ClientOf(host, deal.Buyer);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        using var placed = await PlaceAsync(buyer, deal.Negotiation, 520m);

        Assert.Equal(1, landed);
        await AssertEngineWriteConflictAsync(placed);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The place holds the listing row: its claim matched and its offer is added, nothing is
    // committed. The removal's claim waits; when the place commits, the removal cancels the offer.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresLive_ThePlaceHoldsTheRow_TheRemovalWaitsThenCancelsTheNewOffer()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        var placed = await CreatedIdAsync(PlaceAsync(buyer, deal.Negotiation, 520m));

        Assert.NotNull(removing);
        using (var removal = await removing)
            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        await AssertCancelledByTheRemovalAsync(placed);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The removal holds the listing row: claimed, negotiations ended, offers cancelled, nothing
    // committed. The place's claim waits; when the removal commits, it matches nothing: 409.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresLive_TheRemovalHoldsTheRow_ThePlaceWaitsThen409_NothingStored()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? placing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            placing = PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(placing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        await RemoveOkAsync(owner, deal.Listing);

        Assert.NotNull(placing);
        using (var placed = await placing)
            await AssertEngineWriteConflictAsync(placed);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // No order arranged: a removal and a place sent together, several times over.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresParallel_ARemovalAndAPlaceSentTogether_NothingIsLeftOpen()
    {
        for (var round = 0; round < 10; round++)
        {
            var deal = await DealAsync();
            var removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            var placing = PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m);

            using var removal = await removing;
            using var placed = await placing;

            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
            if (placed.StatusCode == HttpStatusCode.Created)
            {
                // Placed first, then cancelled by the removal.
                await AssertCancelledByTheRemovalAsync((await JsonAsync(placed)).GetProperty("id").GetGuid());
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, placed.StatusCode);
            }

            await AssertRemovedWithNothingOpenAsync(deal);
        }
    }

    // ---- T10-32: the removal and countering -------------------------------------------------

    // The counter lands inside the removal, before its transaction: the original is Superseded,
    // the counter Open, and the removal then cancels the counter.
    [Fact]
    public async Task T10_32_ACounterInsideTheRemovalBeforeItsTransaction_IsCancelled_TheOriginalStaysSuperseded()
    {
        var deal = await DealAsync();
        Guid? counter = null;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
            counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 480m)));
        using var owner = ClientOf(host, deal.Owner);

        await RemoveOkAsync(owner, deal.Listing);

        Assert.NotNull(counter);
        await AssertCancelledByTheRemovalAsync(counter.Value);
        var original = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Superseded, original.Status);
        // T13 (spec §6.1): the counter supersedes the original by a conditional write, which
        // moves its version once.
        Assert.Equal(1u, original.Version);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The removal lands inside the counter, before its transaction: 409, no counter row, and the
    // original offer is Cancelled by the removal, not Superseded.
    [Fact]
    public async Task T10_32_ARemovalInsideTheCounterBeforeItsTransaction_TheCounter409_TheOriginalCancelled_NoCounterRow()
    {
        var deal = await DealAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => RemoveOkAsync(deal.Owner.Client, deal.Listing));
        using var buyer = ClientOf(host, deal.Buyer);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        using var counter = await CounterAsync(buyer, deal.Offer, 480m);

        await AssertEngineWriteConflictAsync(counter);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    [PostgresOnlyFact]
    public async Task T10_32_PostgresLive_TheCounterHoldsTheRow_TheRemovalWaitsThenCancelsTheCounter()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        var counter = await CreatedIdAsync(CounterAsync(buyer, deal.Offer, 480m));

        Assert.NotNull(removing);
        using (var removal = await removing)
            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        await AssertCancelledByTheRemovalAsync(counter);
        Assert.Equal(OfferStatus.Superseded, (await OfferAsync(_factory, deal.Offer)).Status);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    [PostgresOnlyFact]
    public async Task T10_32_PostgresLive_TheRemovalHoldsTheRow_TheCounterWaitsThen409_TheOriginalCancelled()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? countering = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            countering = CounterAsync(deal.Buyer.Client, deal.Offer, 480m);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(countering.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        await RemoveOkAsync(owner, deal.Listing);

        Assert.NotNull(countering);
        using (var counter = await countering)
            await AssertEngineWriteConflictAsync(counter);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // ---- T10-32: the removal and accepting --------------------------------------------------

    // An accept that committed before the removal stands. T13 (spec §17.2, rule 4): its
    // negotiation is Agreed, which the removal leaves as it is; the removal cancels the other
    // open offers. Rule 2: the listing is repeatable, so the accept reserves nothing.
    [Fact]
    public async Task T10_32_AnAcceptAfterTheOwnersRead_Stands_TheRemovalLeavesItAgreed()
    {
        var deal = await DealAsync(repeatable: true);
        var other = await SecondNegotiationWithAnOpenOfferAsync(deal);
        using (var read = await deal.Owner.Client.GetAsync($"/artifacts/{deal.Listing}"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        await RemoveOkAsync(deal.Owner.Client, deal.Listing);

        await AssertAcceptStandsAsync(deal.Offer);
        await AssertCancelledByTheRemovalAsync(other);
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        await AssertRemovedWithNothingOpenAsync(deal, NegotiationStatus.Agreed);
    }

    // The accept lands inside the removal, before its transaction: the cancel skips it. T13 (spec
    // §17.2, rules 2 and 4): the listing is repeatable, so the accept reserves nothing and the
    // removal's read stays current; the negotiation is Agreed, and the removal leaves it so.
    [Fact]
    public async Task T10_32_AnAcceptInsideTheRemovalBeforeItsTransaction_Stands()
    {
        var deal = await DealAsync(repeatable: true);
        var other = await SecondNegotiationWithAnOpenOfferAsync(deal);
        await using var host = WithUnitOfWork(beforeTransaction: () => OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)));
        using var owner = ClientOf(host, deal.Owner);

        await RemoveOkAsync(owner, deal.Listing);

        await AssertAcceptStandsAsync(deal.Offer);
        await AssertCancelledByTheRemovalAsync(other);
        await AssertRemovedWithNothingOpenAsync(deal, NegotiationStatus.Agreed);
    }

    // The removal lands inside the accept: the accept has read the offer as Open, and has written
    // nothing yet. Its claim of the listing then finds it removed: 409, the offer stays
    // Cancelled, and no contact grant is stored. T13 (spec §17.2, rule 5): the hook was
    // BeforeSave<Offer>; it is now the accept's moment before its first write.
    [Fact]
    public async Task T10_32_ARemovalInsideTheAcceptBeforeItsSave_TheAccept409_TheOfferCancelled_NoContactGrant()
    {
        var deal = await DealAsync();
        var landed = 0;
        await using var host = WithAcceptHooks(_factory, beforeFirstWrite: async () =>
        {
            landed++;
            await RemoveOkAsync(deal.Owner.Client, deal.Listing);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        Assert.Equal(1, landed);
        await AssertEngineWriteConflictAsync(accept);
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The accept holds the offer rows, written and not committed. T13: the accept claims the
    // listing row first, so the removal now waits at its own claim of that row; when the accept
    // commits, the removal leaves the Agreed negotiation and its accepted offer: Accepted stands.
    // T13 (spec §17.2, rules 2, 4 and 5): the listing is repeatable, so the accept reserves
    // nothing and the removal's read stays current; the hook was BeforeCommit<Offer>, now the
    // accept's moment before its commit.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresLive_TheAcceptHoldsTheOffer_TheRemovalWaitsThenSkipsIt_AcceptStands()
    {
        var deal = await DealAsync(repeatable: true);
        var other = await SecondNegotiationWithAnOpenOfferAsync(deal);
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.NotNull(removing);
        using (var removal = await removing)
            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        await AssertAcceptStandsAsync(deal.Offer);
        await AssertCancelledByTheRemovalAsync(other);
        await AssertRemovedWithNothingOpenAsync(deal, NegotiationStatus.Agreed);
    }

    // The removal holds the offer row: it has cancelled it and not committed. The accept's save
    // waits on that row; when the removal commits, it finds the version moved: 409, no grant.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresLive_TheRemovalHoldsTheOffer_TheAcceptWaitsThen409_NoContactGrant()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(accepting.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await RemoveOkAsync(owner, deal.Listing);

        Assert.NotNull(accepting);
        using (var accept = await accepting)
            await AssertEngineWriteConflictAsync(accept);
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // No order arranged: an accept and a removal sent together, several times over. An Accepted
    // offer is never Cancelled, a Cancelled one has no contact grant, and nothing is left open.
    // T13 (spec §17.2, rules 2 and 4): the listing is repeatable, so an accept that goes first
    // reserves nothing and the removal's read stays current; an accepted deal stays Agreed.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresParallel_ARemovalAndAnAcceptSentTogether_AnAcceptedOfferIsNeverCancelled()
    {
        for (var round = 0; round < 10; round++)
        {
            var deal = await DealAsync(repeatable: true);
            var removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);

            using var removal = await removing;
            using var accept = await accepting;

            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
            var accepted = accept.StatusCode == HttpStatusCode.OK;
            if (accepted)
            {
                await AssertAcceptStandsAsync(deal.Offer);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
                await AssertCancelledByTheRemovalAsync(deal.Offer);
                Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
            }

            await AssertRemovedWithNothingOpenAsync(deal, accepted ? NegotiationStatus.Agreed : NegotiationStatus.Closed);
        }
    }

    // The same on a single item. T13 (spec §8, §17.2): an accept that goes first reserves the
    // item and moves the listing's version, so a removal that read the listing before it is
    // answered with the engine's 409, and a retry removes the listing, leaving the deal Agreed
    // with its reservation kept; a removal that goes first closes the negotiation, and the
    // accept is refused. An Accepted offer is never Cancelled.
    [PostgresOnlyFact]
    public async Task T10_32_PostgresParallel_ARemovalAndAnAcceptSentTogether_OnASingleItem_204OrTheEngines409()
    {
        for (var round = 0; round < 10; round++)
        {
            var deal = await DealAsync();
            var removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);

            using var removal = await removing;
            using var accept = await accepting;

            var accepted = accept.StatusCode == HttpStatusCode.OK;
            if (removal.StatusCode != HttpStatusCode.NoContent)
            {
                await AssertEngineWriteConflictAsync(removal);
                Assert.True(accepted, $"round {round}: the removal lost to no accept");
                Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
                await RemoveOkAsync(deal.Owner.Client, deal.Listing);
            }

            if (accepted)
            {
                await AssertAcceptStandsAsync(deal.Offer);
                Assert.Single(await NegotiationDealHelper.ReservationsAsync(_factory, deal.Listing), r => r.ReleasedAt is null);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
                await AssertCancelledByTheRemovalAsync(deal.Offer);
                Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
                Assert.Empty(await NegotiationDealHelper.ReservationsAsync(_factory, deal.Listing));
            }

            Assert.NotNull((await ListingAsync(_factory, deal.Listing)).DeletedAt);
            Assert.Equal(accepted ? NegotiationStatus.Agreed : NegotiationStatus.Closed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
            await AssertNothingOpenOnTheListingAsync(_factory, deal.Listing);
        }
    }

    // ---- T10-33: the pause and starting a negotiation -----------------------------------------

    // The pause lands inside the start, after it read the listing and before its transaction:
    // the claim, not the earlier read, decides. 409, nothing stored.
    [Fact]
    public async Task T10_33_APauseInsideTheStartBeforeItsTransaction_TheStart409_NothingStored()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => PauseOkAsync(owner.Client, id));
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, id);

        await AssertNotTakingNegotiationsAsync(response);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
        Assert.Equal(ListingStatus.Paused, (await ListingAsync(_factory, id)).StoredStatus);
    }

    // The start lands inside the pause, after it read the listing and before its transaction. The
    // start's claim moves no version, so the pause still goes through; the negotiation stands,
    // Open, on a Paused listing (spec §6.5).
    [Fact]
    public async Task T10_33_AStartInsideThePauseBeforeItsTransaction_ThePause200_TheNegotiationStands()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Guid? started = null;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
            started = await StartIdAsync(buyer.Client, id));
        using var client = ClientOf(host, owner);

        var paused = await PauseOkAsync(client, id);

        Assert.Equal("Paused", paused.GetProperty("status").GetString());
        Assert.NotNull(started);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, started.Value)).Status);
        Assert.Equal(1u, (await ListingAsync(_factory, id)).Version);
    }

    // The pause holds the row: its save has written it, nothing is committed. The start's claim
    // waits, and when the pause commits, matches nothing: 409, nothing stored.
    [PostgresOnlyFact]
    public async Task T10_33_PostgresLive_ThePauseHoldsTheRow_TheStartWaitsThen409()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? starting = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            starting = StartAsync(buyer.Client, id);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
        });
        using var client = ClientOf(host, owner);

        await PauseOkAsync(client, id);

        Assert.NotNull(starting);
        using (var response = await starting)
            await AssertNotTakingNegotiationsAsync(response);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(1u, row.Version);
    }

    // The start holds the row: its claim matched and its negotiation is added, nothing is
    // committed. The pause waits, then succeeds; the negotiation stays Open and goes on.
    [PostgresOnlyFact]
    public async Task T10_33_PostgresLive_TheStartHoldsTheRow_ThePauseWaitsThenSucceeds_TheNegotiationStands()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? pausing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            pausing = PauseAsync(owner.Client, id);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(pausing.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        var started = await StartIdAsync(client, id);

        Assert.NotNull(pausing);
        using (var pause = await pausing)
            Assert.Equal(HttpStatusCode.OK, pause.StatusCode);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, started)).Status);
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(1u, row.Version);

        // It goes on: an offer can still be placed in it.
        await CreatedIdAsync(PlaceAsync(buyer.Client, started, 300m));
    }

    [PostgresOnlyFact]
    public async Task T10_33_PostgresParallel_AStartAndAPauseSentTogether_ANegotiationIsStoredOnlyWhenTheStartWon()
    {
        for (var round = 0; round < 10; round++)
        {
            var (owner, buyer, id) = await ListingWithBuyerAsync();
            var starting = StartAsync(buyer.Client, id);
            var pausing = PauseAsync(owner.Client, id);

            using var response = await starting;
            using var pause = await pausing;

            Assert.Equal(HttpStatusCode.OK, pause.StatusCode);
            var stored = await NegotiationCountAsync(_factory, id);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                Assert.Equal(1, stored);
            }
            else
            {
                await AssertNotTakingNegotiationsAsync(response);
                Assert.Equal(0, stored);
            }

            Assert.Equal(ListingStatus.Paused, (await ListingAsync(_factory, id)).StoredStatus);
        }
    }

    // ---- T10-34: the removal and starting a negotiation ---------------------------------------

    // The start lands inside the removal, before its transaction: the removal's end of the open
    // negotiations runs after its claim, so it closes the new one.
    [Fact]
    public async Task T10_34_AStartInsideTheRemovalBeforeItsTransaction_TheRemovalClosesTheNewNegotiation()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Guid? started = null;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
            started = await StartIdAsync(buyer.Client, id));
        using var client = ClientOf(host, owner);

        await RemoveOkAsync(client, id);

        Assert.NotNull(started);
        var negotiation = await NegotiationAsync(_factory, started.Value);
        Assert.Equal(NegotiationStatus.Closed, negotiation.Status);
        Assert.Equal(1u, negotiation.Version);
        await AssertNothingOpenOnTheListingAsync(_factory, id);
    }

    // The removal lands inside the start, before its transaction: the start's claim finds the
    // listing removed. 404, as for any removed listing; nothing stored.
    [Fact]
    public async Task T10_34_ARemovalInsideTheStartBeforeItsTransaction_TheStart404_NothingStored()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => RemoveOkAsync(owner.Client, id));
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    [PostgresOnlyFact]
    public async Task T10_34_PostgresLive_TheStartHoldsTheRow_TheRemovalWaitsThenClosesTheNewNegotiation()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            removing = RemoveAsync(owner.Client, id);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        var started = await StartIdAsync(client, id);

        Assert.NotNull(removing);
        using (var removal = await removing)
            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, started)).Status);
        await AssertNothingOpenOnTheListingAsync(_factory, id);
    }

    [PostgresOnlyFact]
    public async Task T10_34_PostgresLive_TheRemovalHoldsTheRow_TheStartWaitsThen404()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? starting = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            starting = StartAsync(buyer.Client, id);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
        });
        using var client = ClientOf(host, owner);

        await RemoveOkAsync(client, id);

        Assert.NotNull(starting);
        using (var response = await starting)
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    [PostgresOnlyFact]
    public async Task T10_34_PostgresParallel_AStartAndARemovalSentTogether_NoOpenNegotiationIsLeft()
    {
        for (var round = 0; round < 10; round++)
        {
            var (owner, buyer, id) = await ListingWithBuyerAsync();
            var starting = StartAsync(buyer.Client, id);
            var removing = RemoveAsync(owner.Client, id);

            using var response = await starting;
            using var removal = await removing;

            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
            Assert.True(
                response.StatusCode is HttpStatusCode.Created or HttpStatusCode.NotFound,
                $"round {round}: {(int)response.StatusCode}");
            Assert.Equal(response.StatusCode == HttpStatusCode.Created ? 1 : 0, await NegotiationCountAsync(_factory, id));
            await AssertNothingOpenOnTheListingAsync(_factory, id);
        }
    }

    // ---- Table 11.5: the removal against a material edit, and against an expiring read -------

    // The edit holds the row: claimed, offers cancelled, content replaced, not committed. The
    // removal's claim at the version it read waits, and when the edit commits, matches nothing:
    // 409, nothing of the removal. The edit stands.
    [PostgresOnlyFact]
    public async Task PostgresLive_TheEditHoldsTheRow_TheRemovalWaitsThen409_TheEditStands()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            removing = RemoveAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(removing);
        using (var removal = await removing)
            await AssertEngineWriteConflictAsync(removal);
        await AssertEditedAndActiveAsync(deal);
        Assert.Null((await ListingAsync(_factory, deal.Listing)).DeletedAt);
        var negotiation = await NegotiationAsync(_factory, deal.Negotiation);
        Assert.Equal(NegotiationStatus.Open, negotiation.Status);
        Assert.Equal(0u, negotiation.Version);
    }

    // The removal holds the row: claimed, negotiations ended, offers cancelled, not committed. The
    // edit's claim waits, and when the removal commits, matches nothing; the listing is gone: 404,
    // nothing of the edit. The offer was cancelled once, by the removal.
    [PostgresOnlyFact]
    public async Task PostgresLive_TheRemovalHoldsTheRow_TheEditWaitsThen404_NothingOfTheEdit()
    {
        var deal = await DealAsync();
        var rows = await ContentRowIdsAsync(_factory, deal.Listing);
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await RemoveOkAsync(owner, deal.Listing);

        Assert.NotNull(editing);
        using (var edit = await editing)
            Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        var listing = await ListingWithContentAsync(_factory, deal.Listing);
        Assert.Equal("Listing item", listing.Entities.Single().Name);
        Assert.Equal(0u, listing.ContentVersion);
        Assert.Equal(rows, await ContentRowIdsAsync(_factory, deal.Listing));
        await AssertCancelledByTheRemovalAsync(deal.Offer);
        await AssertRemovedWithNothingOpenAsync(deal);
    }

    // The last rows of table 11.5: a party's read of a negotiation past its end time expires it as
    // it reads. The removal lands inside that read, after it changed the negotiation in memory and
    // before its save: the save finds the version moved (R4) and matches nothing. T16: a plain
    // read is not refused for it: it reads the negotiation again and answers with what the
    // removal made of it, as a second read does.
    [Fact]
    public async Task ARemovalInsideAnExpiringRead_TheReadAnswersTheRemovalsEnd()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        var lapsed = await StartEndingAsync(buyer.Client, id, DateTimeOffset.UtcNow.AddHours(1));
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, lapsed, 500m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var landed = 0;
        await using var host = WithDbInterceptor(new BeforeSave<Negotiation>(async () =>
        {
            landed++;
            await RemoveOkAsync(owner.Client, id);
        }));
        using var reader = ClientOf(host, buyer);

        using var read = await reader.GetAsync($"/negotiations/{lapsed}");

        Assert.Equal(1, landed);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("Expired", (await JsonAsync(read)).GetProperty("status").GetString());
        var negotiation = await NegotiationAsync(_factory, lapsed);
        Assert.Equal(NegotiationStatus.Expired, negotiation.Status);
        Assert.Equal(1u, negotiation.Version);
        Assert.NotNull(negotiation.UpdatedAt);
        await AssertCancelledByTheRemovalAsync(offer);
        await AssertNothingOpenOnTheListingAsync(_factory, id);

        using var again = await buyer.Client.GetAsync($"/negotiations/{lapsed}");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("Expired", (await JsonAsync(again)).GetProperty("status").GetString());
    }

    // ---- From T10-35: the owner's edit and the owner's pause ---------------------------------

    // The pause lands after the owner read the listing for the edit: the edit's If-Match is old.
    [Fact]
    public async Task T10_35_APauseAfterTheEditsRead_TheEdit409_ThePauseStands_NothingOfTheEdit()
    {
        var deal = await DealAsync();
        using (var read = await deal.Owner.Client.GetAsync($"/artifacts/{deal.Listing}"))
            Assert.Equal(Tag(0), read.Headers.ETag?.Tag);
        await PauseOkAsync(deal.Owner.Client, deal.Listing);

        using var edit = await EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));

        await AssertEngineWriteConflictAsync(edit);
        await AssertPausedWithNothingOfTheEditAsync(deal);
    }

    // The pause lands inside the edit, after its checks and before its transaction: the claim at
    // the If-Match version matches nothing. 409, nothing of the edit.
    [Fact]
    public async Task T10_35_APauseInsideTheEditBeforeItsTransaction_TheEdit409_ThePauseStands()
    {
        var deal = await DealAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => PauseOkAsync(deal.Owner.Client, deal.Listing));
        using var owner = ClientOf(host, deal.Owner);

        using var edit = await EditAsync(owner, deal.Listing, Material(), Tag(0));

        await AssertEngineWriteConflictAsync(edit);
        await AssertPausedWithNothingOfTheEditAsync(deal);
    }

    // The edit lands inside the pause, after it read the listing and before its transaction: the
    // pause's save finds the version moved. 409, the edit stands, the listing stays Active.
    [Fact]
    public async Task T10_35_AnEditInsideThePauseBeforeItsTransaction_ThePause409_TheEditStands()
    {
        var deal = await DealAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0));
        using var owner = ClientOf(host, deal.Owner);

        using var pause = await PauseAsync(owner, deal.Listing);

        await AssertEngineWriteConflictAsync(pause);
        await AssertEditedAndActiveAsync(deal);
    }

    // The edit holds the row, claimed and not committed; the pause's save waits on it, and when the
    // edit commits, finds the version moved: 409.
    [PostgresOnlyFact]
    public async Task T10_35_PostgresLive_TheEditHoldsTheRow_ThePauseWaitsThen409()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? pausing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            pausing = PauseAsync(deal.Owner.Client, deal.Listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(pausing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(pausing);
        using (var pause = await pausing)
            await AssertEngineWriteConflictAsync(pause);
        await AssertEditedAndActiveAsync(deal);
    }

    // The pause holds the row, written and not committed; the edit's claim waits on it, and when
    // the pause commits, matches nothing: 409.
    [PostgresOnlyFact]
    public async Task T10_35_PostgresLive_ThePauseHoldsTheRow_TheEditWaitsThen409()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await PauseOkAsync(owner, deal.Listing);

        Assert.NotNull(editing);
        using (var edit = await editing)
            await AssertEngineWriteConflictAsync(edit);
        await AssertPausedWithNothingOfTheEditAsync(deal);
    }

    // ---- From T10-35: the owner's removal and an admin delete --------------------------------

    // The admin console deletes the listing (it has no negotiation, which the admin delete would
    // refuse); the owner's removal after it finds the listing gone: 404.
    [Fact]
    public async Task T10_35_AnAdminDeleteFirst_TheOwnersRemovalIs404()
    {
        var (owner, _, id) = await ListingWithBuyerAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminDeleteIntentAsync(_factory, session, id);
        using (var deleted = await AdminDeleteAsync(_factory, session, id, token))
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var row = await ListingAsync(_factory, id);

        using var removal = await RemoveAsync(owner.Client, id);

        Assert.Equal(HttpStatusCode.NotFound, removal.StatusCode);
        AssertRowUnchanged(row, await ListingAsync(_factory, id));
        Assert.Equal(1, await AdminDeleteAuditCountAsync(_factory, id));
    }

    // The owner removes the listing between the admin's intent and its confirm: the admin delete
    // finds the listing gone: 404, and writes no audit row.
    [Fact]
    public async Task T10_35_TheOwnersRemovalBetweenTheAdminsIntentAndConfirm_TheAdminDeleteIs404_NoAuditRow()
    {
        var (owner, _, id) = await ListingWithBuyerAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminDeleteIntentAsync(_factory, session, id);
        await RemoveOkAsync(owner.Client, id);
        var row = await ListingAsync(_factory, id);

        using var deleted = await AdminDeleteAsync(_factory, session, id, token);

        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        AssertRowUnchanged(row, await ListingAsync(_factory, id));
        Assert.Equal(0, await AdminDeleteAuditCountAsync(_factory, id));
    }

    // The admin delete lands inside the owner's removal, after it read the listing and before its
    // transaction: the claim at that version matches nothing. 409; the owner's retry is 404.
    [Fact]
    public async Task T10_35_AnAdminDeleteInsideTheOwnersRemovalBeforeItsTransaction_TheRemoval409_ThenARetry404()
    {
        var (owner, _, id) = await ListingWithBuyerAsync();
        var session = await AdminSessionAsync(_factory);
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            var token = await AdminDeleteIntentAsync(_factory, session, id);
            using var deleted = await AdminDeleteAsync(_factory, session, id, token);
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        });
        using var client = ClientOf(host, owner);

        using var removal = await RemoveAsync(client, id);

        await AssertEngineWriteConflictAsync(removal);
        Assert.Equal(1, await AdminDeleteAuditCountAsync(_factory, id));
        var row = await ListingAsync(_factory, id);
        Assert.Equal(1u, row.Version);
        using var retry = await RemoveAsync(owner.Client, id);
        Assert.Equal(HttpStatusCode.NotFound, retry.StatusCode);
        AssertRowUnchanged(row, await ListingAsync(_factory, id));
    }

    // The owner's removal holds the row; the admin delete's claim waits on it, and when the removal
    // commits, matches nothing: the admin's 409, with no audit row.
    [PostgresOnlyFact]
    public async Task T10_35_PostgresLive_TheOwnersRemovalHoldsTheRow_TheAdminDeleteWaitsThen409()
    {
        var (owner, _, id) = await ListingWithBuyerAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminDeleteIntentAsync(_factory, session, id);
        Task<HttpResponseMessage>? deleting = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            deleting = AdminDeleteAsync(_factory, session, id, token);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(deleting.IsCompleted);
        });
        using var client = ClientOf(host, owner);

        await RemoveOkAsync(client, id);

        Assert.NotNull(deleting);
        using (var deleted = await deleting)
            Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        Assert.Equal(0, await AdminDeleteAuditCountAsync(_factory, id));
        Assert.Equal(1u, (await ListingAsync(_factory, id)).Version);
    }

    // The admin delete holds the row, its rows claimed and not committed; the owner's removal's
    // claim waits on it, and when the admin delete commits, matches nothing: 409.
    [PostgresOnlyFact]
    public async Task T10_35_PostgresLive_TheAdminDeleteHoldsTheRow_TheOwnersRemovalWaitsThen409()
    {
        var (owner, _, id) = await ListingWithBuyerAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminDeleteIntentAsync(_factory, session, id);
        Task<HttpResponseMessage>? removing = null;
        await using var host = WithAdminUnitOfWork(afterRowsClaimed: async () =>
        {
            removing = RemoveAsync(owner.Client, id);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(removing.IsCompleted);
        });

        using (var deleted = await AdminDeleteAsync(host, session, id, token))
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        Assert.NotNull(removing);
        using (var removal = await removing)
            await AssertEngineWriteConflictAsync(removal);
        Assert.Equal(1, await AdminDeleteAuditCountAsync(_factory, id));
        Assert.Equal(1u, (await ListingAsync(_factory, id)).Version);
    }

    // ---- harness --------------------------------------------------------------------------------

    /// <summary>The owner's material edit every race above makes: an entity's name.</summary>
    private static string Material() => Body(name: "Renamed by the owner");

    /// <summary>An owner's listing, a negotiation with a buyer, and the owner's open offer to the buyer.</summary>
    private sealed record Deal(ListingParty Owner, ListingParty Buyer, Guid Listing, Guid Negotiation, Guid Offer);

    private async Task<Deal> DealAsync(bool repeatable = false)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client, repeatable ? Body(extra: "\"kind\": \"repeatable\"") : Body());
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        return new Deal(owner, buyer, listing, negotiation, offer);
    }

    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Id)> ListingWithBuyerAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        return (owner, buyer, id);
    }

    /// <summary>A second negotiation on the deal's listing, with a third participant's open offer in it.</summary>
    private async Task<Guid> SecondNegotiationWithAnOpenOfferAsync(Deal deal)
    {
        var third = await RegisterAsync(_factory, "third");
        var negotiation = await StartIdAsync(third.Client, deal.Listing);
        return await CreatedIdAsync(PlaceAsync(third.Client, negotiation, 450m));
    }

    /// <summary>
    /// The offer was cancelled once, by a T10 cancel: its version moved, its time of last change
    /// set. It was made against the listing's content as it stands: T10-37 for an offer that is no
    /// longer Open, since after a removal none is.
    /// </summary>
    private async Task AssertCancelledByTheRemovalAsync(Guid offerId)
    {
        var offer = await OfferAsync(_factory, offerId);
        Assert.Equal(OfferStatus.Cancelled, offer.Status);
        Assert.Equal(1u, offer.Version);
        Assert.NotNull(offer.UpdatedAt);
        Assert.Equal(TermsAsSent, offer.Terms);
        await AssertMadeAgainstTheListingsContentAsync(offer);
    }

    /// <summary>The accept is whole: Accepted, its version moved once (T13), both contact grants stored.</summary>
    private async Task AssertAcceptStandsAsync(Guid offerId)
    {
        var offer = await OfferAsync(_factory, offerId);
        Assert.Equal(OfferStatus.Accepted, offer.Status);
        // T13 (spec §4.3, step 6): the accept is a conditional write, which moves the version and
        // sets the time of last change.
        Assert.Equal(1u, offer.Version);
        Assert.NotNull(offer.UpdatedAt);
        Assert.Equal(2, await AcceptGrantCountAsync(_factory, offerId));
        await AssertMadeAgainstTheListingsContentAsync(offer);
    }

    /// <summary>The offer records the content version its listing has now (spec §5.8, R5).</summary>
    private async Task AssertMadeAgainstTheListingsContentAsync(Offer offer)
    {
        var listingId = (await NegotiationAsync(_factory, offer.NegotiationId)).ArtifactId;
        var contentVersion = (await ListingAsync(_factory, listingId)).ContentVersion;
        Assert.True(
            offer.ArtifactVersion == contentVersion,
            $"Offer {offer.Id} records content version {offer.ArtifactVersion?.ToString() ?? "null"}; the listing is at {contentVersion}.");
    }

    /// <summary>The listing is removed and nothing on it is left open; T10-37 holds.</summary>
    private async Task AssertRemovedWithNothingOpenAsync(Deal deal, NegotiationStatus negotiation = NegotiationStatus.Closed)
    {
        var listing = await ListingAsync(_factory, deal.Listing);
        Assert.NotNull(listing.DeletedAt);
        Assert.Equal(1u, listing.Version);
        // T13 (spec §17.2, rule 4): after an accept that stands, the negotiation is Agreed, which
        // the removal leaves as it is; otherwise the removal closed it.
        Assert.Equal(negotiation, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        await AssertNothingOpenOnTheListingAsync(_factory, deal.Listing);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    /// <summary>The pause won: Paused at version 1, the content as created, the offer still Open.</summary>
    private async Task AssertPausedWithNothingOfTheEditAsync(Deal deal)
    {
        var listing = await ListingWithContentAsync(_factory, deal.Listing);
        Assert.Equal(ListingStatus.Paused, listing.StoredStatus);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(0u, listing.ContentVersion);
        Assert.Equal("Listing item", listing.Entities.Single().Name);
        var offer = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Open, offer.Status);
        Assert.Equal(0u, offer.Version);
    }

    /// <summary>The edit won: Active at version 1, the new content, the open offer cancelled by it.</summary>
    private async Task AssertEditedAndActiveAsync(Deal deal)
    {
        var listing = await ListingWithContentAsync(_factory, deal.Listing);
        Assert.Equal(ListingStatus.Active, listing.StoredStatus);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(1u, listing.ContentVersion);
        Assert.Equal("Renamed by the owner", listing.Entities.Single().Name);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, deal.Offer)).Status);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    private static void AssertRowUnchanged(Artifact before, Artifact after)
    {
        Assert.Equal(before.StoredStatus, after.StoredStatus);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(before.DeletedAt, after.DeletedAt);
    }

    private static async Task AssertNotTakingNegotiationsAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(
            "This listing is not taking new negotiations.",
            (await JsonAsync(response)).GetProperty("error").GetString());
    }

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped.
    /// <paramref name="beforeTransaction"/> runs once the write has read what
    /// it needs and passed its checks, just before its transaction begins.
    /// <paramref name="afterWrite"/> runs inside the transaction, after the
    /// write's statements (a claim and what follows it, or the pause's save),
    /// before the final save and the commit.
    /// </summary>
    private WebApplicationFactory<Program> WithUnitOfWork(
        Func<Task>? beforeTransaction = null,
        Func<Task>? afterWrite = null)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedEngineUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()),
                beforeTransaction,
                afterWrite));
        }));

    /// <summary>The same host and store, with one more interceptor on its database context.</summary>
    private WebApplicationFactory<Program> WithDbInterceptor(IInterceptor interceptor)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(interceptor))));

    /// <summary>
    /// The same host and store, with the admin write's unit of work wrapped:
    /// <paramref name="afterRowsClaimed"/> runs inside its transaction, after
    /// its rows are claimed and before anything is saved.
    /// </summary>
    private WebApplicationFactory<Program> WithAdminUnitOfWork(Func<Task> afterRowsClaimed)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp => new HookedAdminUnitOfWork(
                new AdminAuditUnitOfWork(
                    sp.GetRequiredService<DealowareDbContext>(),
                    sp.GetRequiredService<IAdminAuditRepository>()),
                afterRowsClaimed));
        }));
        host.Services.GetRequiredService<FakeAdminClock>().UtcNow = _factory.Services.GetRequiredService<FakeAdminClock>().UtcNow;
        return host;
    }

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

    private sealed class HookedAdminUnitOfWork(IAdminAuditUnitOfWork inner, Func<Task> afterRowsClaimed) : IAdminAuditUnitOfWork
    {
        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            AdminAuditEntry auditEntry,
            CancellationToken cancellationToken = default)
            => ExecutePairedAsync(mutateAsync, [auditEntry], cancellationToken);

        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            IReadOnlyList<AdminAuditEntry> auditEntries,
            CancellationToken cancellationToken = default)
            => inner.ExecutePairedAsync(
                async ct =>
                {
                    await mutateAsync(ct);
                    await afterRowsClaimed();
                },
                auditEntries,
                cancellationToken);
    }

    /// <summary>
    /// Runs once, just before the first save that changes a row of
    /// <typeparamref name="T"/>: the request has read its rows and changed
    /// them in memory, and has written nothing yet.
    /// </summary>
    private sealed class BeforeSave<T>(Func<Task> act) : SaveChangesInterceptor
        where T : class
    {
        private Func<Task>? _act = act;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (_act is { } run
                && eventData.Context is { } db
                && db.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Modified))
            {
                _act = null;
                await run();
            }

            return result;
        }
    }
}
