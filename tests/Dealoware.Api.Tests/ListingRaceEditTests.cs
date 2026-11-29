using System.Data.Common;
using System.Net;
using Dealoware.Api.Endpoints;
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
/// T10 spec §11 (R1 to R6) and table 11.5: the owner's material edit against
/// placing an offer, countering and accepting (T10-29, T10-30, T10-31), the
/// owner's edit against an admin edit of the same listing (from T10-35), and
/// after each, T10-37: every Open offer on the listing carries the listing's
/// content version.
/// <para>
/// The placements are those of the admin race tests
/// (<c>AdminEditApiTests.Races.cs</c>):
/// </para>
/// <list type="bullet">
/// <item>between one request's read and the other's write, through the client;</item>
/// <item>inside a write at a wrapped point (spec §2): its unit of work, or its
/// save, is wrapped, so the other request runs at exactly that moment;</item>
/// <item>both live, one holding the row and the other seen to wait on it.
/// These need row locks, so they run on PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs this
/// class by its name (<c>FullyQualifiedName~ListingRace</c>).</item>
/// </list>
/// </summary>
[Collection("WebAppTests")]
public class ListingRaceEditTests
{
    /// <summary>The edit every race below makes: a material one (an entity's name).</summary>
    private static string Material(string name = "Renamed by the owner") => Body(name: name);

    private readonly IsolatedWebApplicationFactory _factory;

    public ListingRaceEditTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T10-29: a material edit and placing an offer -----------------------------------------

    // The offer is placed after the owner read the listing: the version does not move, so the
    // edit goes through, and its cancel sees the new offer.
    [Fact]
    public async Task T10_29_AnOfferPlacedAfterTheOwnersRead_IsCancelledByTheEdit()
    {
        var deal = await DealAsync();
        using (var read = await deal.Owner.Client.GetAsync($"/artifacts/{deal.Listing}"))
            Assert.Equal(Tag(0), read.Headers.ETag?.Tag);
        var placed = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m));

        await EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0);

        await AssertCancelledAsync(placed, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The offer is placed inside the edit, after it read the listing and before its transaction:
    // the cancel runs after the claim, so it sees it.
    [Fact]
    public async Task T10_29_AnOfferPlacedInsideTheEditBeforeItsTransaction_IsCancelled()
    {
        var deal = await DealAsync();
        Guid? placed = null;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
            placed = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m)));
        using var owner = ClientOf(host, deal.Owner);

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(placed);
        await AssertCancelledAsync(placed.Value, recorded: 0u);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The edit lands inside the place, after it read the content version and before its
    // transaction: the claim at that version matches nothing. 409, nothing stored; a retry
    // records the new content version.
    [Fact]
    public async Task T10_29_AnEditInsideThePlaceBeforeItsTransaction_ThePlace409_NothingStored_ARetryRecordsTheNewVersion()
    {
        var deal = await DealAsync();
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            await EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0);
        });
        using var buyer = ClientOf(host, deal.Buyer);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        using var placed = await PlaceAsync(buyer, deal.Negotiation, 520m);

        Assert.Equal(1, landed);
        await AssertEngineWriteConflictAsync(placed);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);

        var retried = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m));
        Assert.Equal(1u, (await OfferAsync(_factory, retried)).ArtifactVersion);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The place holds the listing row: its claim matched and its offer is added, nothing is
    // committed. The edit's claim waits; when the place commits, the edit's cancel sees the offer.
    [PostgresOnlyFact]
    public async Task T10_29_PostgresLive_ThePlaceHoldsTheRow_TheEditWaitsThenCancelsTheNewOffer()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        var placed = await CreatedIdAsync(PlaceAsync(buyer, deal.Negotiation, 520m));

        Assert.NotNull(editing);
        using (var edit = await editing)
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        await AssertCancelledAsync(placed, recorded: 0u);
        Assert.Equal(1u, (await ListingAsync(_factory, deal.Listing)).ContentVersion);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The edit holds the listing row: claimed, offers cancelled, content replaced, nothing
    // committed. The place's claim waits; when the edit commits, it matches nothing: 409.
    [PostgresOnlyFact]
    public async Task T10_29_PostgresLive_TheEditHoldsTheRow_ThePlaceWaitsThen409_NothingStored()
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

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(placing);
        using (var placed = await placing)
            await AssertEngineWriteConflictAsync(placed);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // No order arranged: a material edit and a place sent together, several times over.
    [PostgresOnlyFact]
    public async Task T10_29_PostgresParallel_AnEditAndAPlaceSentTogether_NoOpenOfferIsLeftOnOldContent()
    {
        for (var round = 0; round < 10; round++)
        {
            var deal = await DealAsync();
            var editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            var placing = PlaceAsync(deal.Buyer.Client, deal.Negotiation, 520m);

            using var edit = await editing;
            using var placed = await placing;

            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            if (placed.StatusCode == HttpStatusCode.Created)
            {
                var id = (await JsonAsync(placed)).GetProperty("id").GetGuid();
                var stored = await OfferAsync(_factory, id);
                // Placed first and cancelled by the edit, or placed after it on the new content.
                Assert.True(
                    (stored.Status == OfferStatus.Cancelled && stored.ArtifactVersion == 0u)
                    || (stored.Status == OfferStatus.Open && stored.ArtifactVersion == 1u),
                    $"round {round}: {stored.Status} at {stored.ArtifactVersion}");
            }
            else
            {
                await AssertEngineWriteConflictAsync(placed);
            }

            await AssertCancelledAsync(deal.Offer, recorded: 0u);
            await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
        }
    }

    // ---- T10-30: a material edit and countering -------------------------------------------------

    // The counter lands inside the edit, before its transaction: the original is Superseded, the
    // counter is Open, and the edit then cancels the counter.
    [Fact]
    public async Task T10_30_ACounterInsideTheEditBeforeItsTransaction_IsCancelled_TheOriginalStaysSuperseded()
    {
        var deal = await DealAsync();
        Guid? counter = null;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
            counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 480m)));
        using var owner = ClientOf(host, deal.Owner);

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(counter);
        await AssertCancelledAsync(counter.Value, recorded: 0u);
        var original = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Superseded, original.Status);
        Assert.Equal(0u, original.Version);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The edit lands inside the counter, before its transaction: 409, no counter row, and the
    // original offer is Cancelled by the edit, not Superseded.
    [Fact]
    public async Task T10_30_AnEditInsideTheCounterBeforeItsTransaction_TheCounter409_TheOriginalCancelled_NoCounterRow()
    {
        var deal = await DealAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () =>
            EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0));
        using var buyer = ClientOf(host, deal.Buyer);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        using var counter = await CounterAsync(buyer, deal.Offer, 480m);

        await AssertEngineWriteConflictAsync(counter);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The edit committed before the counter was sent: the original is Cancelled, so the counter
    // is refused by the engine's own rule.
    [Fact]
    public async Task T10_30_ACounterOfAnOfferTheEditCancelled_Is409_NoCounterRow()
    {
        var deal = await DealAsync();
        await EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0);
        var offersBefore = (await OffersOfListingAsync(_factory, deal.Listing)).Count;

        using var counter = await CounterAsync(deal.Buyer.Client, deal.Offer, 480m);

        Assert.Equal(HttpStatusCode.Conflict, counter.StatusCode);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    [PostgresOnlyFact]
    public async Task T10_30_PostgresLive_TheCounterHoldsTheRow_TheEditWaitsThenCancelsTheCounter()
    {
        var deal = await DealAsync();
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        var counter = await CreatedIdAsync(CounterAsync(buyer, deal.Offer, 480m));

        Assert.NotNull(editing);
        using (var edit = await editing)
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        await AssertCancelledAsync(counter, recorded: 0u);
        Assert.Equal(OfferStatus.Superseded, (await OfferAsync(_factory, deal.Offer)).Status);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    [PostgresOnlyFact]
    public async Task T10_30_PostgresLive_TheEditHoldsTheRow_TheCounterWaitsThen409_TheOriginalCancelled()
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

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(countering);
        using (var counter = await countering)
            await AssertEngineWriteConflictAsync(counter);
        Assert.Equal(offersBefore, (await OffersOfListingAsync(_factory, deal.Listing)).Count);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // ---- T10-31: a material edit and accepting ----------------------------------------------

    // The buyer accepts after the owner read the listing: the accept stands, and the edit cancels
    // only the offers still Open.
    [Fact]
    public async Task T10_31_AnAcceptAfterTheOwnersRead_Stands_TheEditCancelsOnlyTheOpenOffers()
    {
        var deal = await DealAsync();
        var other = await SecondNegotiationWithAnOpenOfferAsync(deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        await EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0);

        await AssertAcceptStandsAsync(deal.Offer);
        await AssertCancelledAsync(other, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The accept lands inside the edit, before its transaction: the cancel skips it.
    [Fact]
    public async Task T10_31_AnAcceptInsideTheEditBeforeItsTransaction_Stands()
    {
        var deal = await DealAsync();
        var other = await SecondNegotiationWithAnOpenOfferAsync(deal);
        await using var host = WithUnitOfWork(beforeTransaction: () => OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)));
        using var owner = ClientOf(host, deal.Owner);

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        await AssertAcceptStandsAsync(deal.Offer);
        await AssertCancelledAsync(other, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The edit lands inside the accept: the accept has read the offer as Open and changed it in
    // memory. Its save then finds the offer's version moved (R4): 409, the offer stays Cancelled,
    // and no contact grant is stored.
    [Fact]
    public async Task T10_31_AnEditInsideTheAcceptBeforeItsSave_TheAccept409_TheOfferCancelled_NoContactGrant()
    {
        var deal = await DealAsync();
        var landed = 0;
        await using var host = WithDbInterceptor(new BeforeSave<Offer>(async () =>
        {
            landed++;
            await EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0);
        }));
        using var buyer = ClientOf(host, deal.Buyer);

        using var accept = await AcceptAsync(buyer, deal.Offer);

        Assert.Equal(1, landed);
        await AssertEngineWriteConflictAsync(accept);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
        Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The accept holds the offer row, written and not committed. The edit claims the listing and
    // its cancel waits on that row; when the accept commits, the cancel skips it: Accepted stands.
    [PostgresOnlyFact]
    public async Task T10_31_PostgresLive_TheAcceptHoldsTheOffer_TheEditWaitsThenSkipsIt_AcceptStands()
    {
        var deal = await DealAsync();
        var other = await SecondNegotiationWithAnOpenOfferAsync(deal);
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithDbInterceptor(new BeforeCommit<Offer>(async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        }));
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.NotNull(editing);
        using (var edit = await editing)
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        await AssertAcceptStandsAsync(deal.Offer);
        await AssertCancelledAsync(other, recorded: 0u);
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // The edit holds the offer row: it has cancelled it and not committed. The accept's save waits
    // on that row; when the edit commits, it finds the version moved: 409, no contact grant.
    [PostgresOnlyFact]
    public async Task T10_31_PostgresLive_TheEditHoldsTheOffer_TheAcceptWaitsThen409_NoContactGrant()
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

        await EditOkAsync(owner, deal.Listing, Material(), 0);

        Assert.NotNull(accepting);
        using (var accept = await accepting)
            await AssertEngineWriteConflictAsync(accept);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
        Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
    }

    // No order arranged: an accept and a material edit sent together, several times over. An
    // Accepted offer is never Cancelled, and a Cancelled one has no contact grant.
    [PostgresOnlyFact]
    public async Task T10_31_PostgresParallel_AnEditAndAnAcceptSentTogether_AnAcceptedOfferIsNeverCancelled()
    {
        for (var round = 0; round < 10; round++)
        {
            var deal = await DealAsync();
            var editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);

            using var edit = await editing;
            using var accept = await accepting;

            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            if (accept.StatusCode == HttpStatusCode.OK)
            {
                await AssertAcceptStandsAsync(deal.Offer);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
                await AssertCancelledAsync(deal.Offer, recorded: 0u);
                Assert.Equal(0, await AcceptGrantCountAsync(_factory, deal.Offer));
            }

            await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, deal.Listing);
        }
    }

    // ---- From T10-35: the owner's edit against an admin edit of the same listing -------------

    [Fact]
    public async Task T10_35_AnAdminEditAfterTheOwnersRead_TheOwnersEdit409_TheAdminsNameStands_NoOfferCancelled()
    {
        var deal = await DealAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminETagAsync(_factory, session, deal.Listing);
        using (var rename = await AdminRenameAsync(_factory, session, deal.Listing, "The operator's name", token))
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        using var edit = await EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));

        await AssertEngineWriteConflictAsync(edit);
        await AssertNothingOfTheOwnersEditAsync(deal, "The operator's name", version: 1);
    }

    [Fact]
    public async Task T10_35_AnOwnersEditAfterTheAdminsRead_TheAdminsEdit409_TheOwnersEditStands()
    {
        var deal = await DealAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminETagAsync(_factory, session, deal.Listing);
        await EditOkAsync(deal.Owner.Client, deal.Listing, Material("The owner's name"), 0);

        using var rename = await AdminRenameAsync(_factory, session, deal.Listing, "The operator's name", token);

        Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        var listing = await ListingWithContentAsync(_factory, deal.Listing);
        Assert.Equal("The owner's name", listing.Entities.Single().Name);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(1u, listing.ContentVersion);
        Assert.Empty(await ReadAsync(_factory, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == deal.Listing).ToListAsync()));
    }

    // The admin edit lands inside the owner's edit, after it read the listing and before its
    // transaction: the claim at the If-Match version matches nothing. 409, and no offer cancelled.
    [Fact]
    public async Task T10_35_AnAdminEditInsideTheOwnersEditBeforeItsTransaction_TheOwnersEdit409()
    {
        var deal = await DealAsync();
        var session = await AdminSessionAsync(_factory);
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            var token = await AdminETagAsync(_factory, session, deal.Listing);
            using var rename = await AdminRenameAsync(_factory, session, deal.Listing, "The operator's name", token);
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        });
        using var owner = ClientOf(host, deal.Owner);

        using var edit = await EditAsync(owner, deal.Listing, Material(), Tag(0));

        await AssertEngineWriteConflictAsync(edit);
        await AssertNothingOfTheOwnersEditAsync(deal, "The operator's name", version: 1);
    }

    [PostgresOnlyFact]
    public async Task T10_35_PostgresLive_TheOwnersEditHoldsTheRow_TheAdminEditWaitsThen409()
    {
        var deal = await DealAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminETagAsync(_factory, session, deal.Listing);
        Task<HttpResponseMessage>? renaming = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            renaming = AdminRenameAsync(_factory, session, deal.Listing, "The operator's name", token);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(renaming.IsCompleted);
        });
        using var owner = ClientOf(host, deal.Owner);

        await EditOkAsync(owner, deal.Listing, Material("The owner's name"), 0);

        Assert.NotNull(renaming);
        using (var rename = await renaming)
            Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        var listing = await ListingWithContentAsync(_factory, deal.Listing);
        Assert.Equal("The owner's name", listing.Entities.Single().Name);
        Assert.Equal(1u, listing.Version);
        await AssertCancelledAsync(deal.Offer, recorded: 0u);
    }

    [PostgresOnlyFact]
    public async Task T10_35_PostgresLive_TheAdminEditHoldsTheRow_TheOwnersEditWaitsThen409()
    {
        var deal = await DealAsync();
        var session = await AdminSessionAsync(_factory);
        var token = await AdminETagAsync(_factory, session, deal.Listing);
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithAdminUnitOfWork(afterRowsClaimed: async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, Material(), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        });

        using (var rename = await AdminRenameAsync(host, session, deal.Listing, "The operator's name", token))
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        Assert.NotNull(editing);
        using (var edit = await editing)
            await AssertEngineWriteConflictAsync(edit);
        await AssertNothingOfTheOwnersEditAsync(deal, "The operator's name", version: 1);
    }

    // ---- Inside the edit's own transaction ---------------------------------------------------

    // A status change that moves no version (as T23's and T13's will be made in the database here)
    // lands after the edit read the listing: the claim, not the earlier read, decides.
    [Fact]
    public async Task AStatusChangeAfterTheEditReadTheListing_TheClaimSeesIt_409WithTheReason_NothingChanged()
    {
        var deal = await DealAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => SetStatusAsync(_factory, deal.Listing, ListingStatus.Reserved));
        using var owner = ClientOf(host, deal.Owner);

        using var edit = await EditAsync(owner, deal.Listing, Material(), Tag(0));

        var text = await edit.Content.ReadAsStringAsync();
        Assert.True(edit.StatusCode == HttpStatusCode.Conflict, $"{(int)edit.StatusCode} {text}");
        Assert.Equal("This listing is Reserved and cannot be edited.", (await JsonAsync(edit)).GetProperty("error").GetString());
        await AssertNothingOfTheOwnersEditAsync(deal, "Listing item", version: 0);
    }

    [Fact]
    public async Task ARemovalAfterTheEditReadTheListing_TheClaimSeesIt_404()
    {
        var deal = await DealAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => SetRemovedAsync(_factory, deal.Listing));
        using var owner = ClientOf(host, deal.Owner);

        using var edit = await EditAsync(owner, deal.Listing, Material(), Tag(0));

        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        var offer = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Open, offer.Status);
        Assert.Equal(0u, offer.Version);
    }

    // A fault after the claim, the cancel and the delete of the old content rows, before the
    // commit: the listing, its content rows and its offers are exactly as they were.
    [Fact]
    public async Task AFaultInsideTheEditsTransaction_LeavesTheListingItsContentAndItsOffersAsTheyWere()
    {
        var deal = await DealAsync();
        var rows = await ContentRowIdsAsync(_factory, deal.Listing);
        var offers = (await OffersOfListingAsync(_factory, deal.Listing)).Select(RowOf).ToList();
        await using var host = WithUnitOfWork(afterWrite: () => throw new InvalidOperationException("fault after the cancel"));
        using var owner = ClientOf(host, deal.Owner);

        using var edit = await EditAsync(owner, deal.Listing, Material(), Tag(0));

        Assert.Equal(HttpStatusCode.InternalServerError, edit.StatusCode);
        Assert.Equal(rows, await ContentRowIdsAsync(_factory, deal.Listing));
        Assert.Equal(offers, (await OffersOfListingAsync(_factory, deal.Listing)).Select(RowOf).ToList());
        await AssertNothingOfTheOwnersEditAsync(deal, "Listing item", version: 0);

        // The same If-Match still opens the listing: nothing moved.
        await EditOkAsync(deal.Owner.Client, deal.Listing, Material(), 0);
    }

    // ---- harness --------------------------------------------------------------------------------

    /// <summary>An owner's listing, a negotiation with a buyer, and the owner's open offer to the buyer.</summary>
    private sealed record Deal(ListingParty Owner, ListingParty Buyer, Guid Listing, Guid Negotiation, Guid Offer);

    private async Task<Deal> DealAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(owner.Client, listing, buyer.Sub);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 500m));
        return new Deal(owner, buyer, listing, negotiation, offer);
    }

    /// <summary>A second negotiation on the deal's listing, with a third participant's open offer in it.</summary>
    private async Task<Guid> SecondNegotiationWithAnOpenOfferAsync(Deal deal)
    {
        var third = await RegisterAsync(_factory, "third");
        var negotiation = await StartIdAsync(deal.Owner.Client, deal.Listing, third.Sub);
        return await CreatedIdAsync(PlaceAsync(third.Client, negotiation, 450m));
    }

    /// <summary>The offer was cancelled once, by a T10 cancel: its version moved, its time of last change set.</summary>
    private async Task AssertCancelledAsync(Guid offerId, uint recorded)
    {
        var offer = await OfferAsync(_factory, offerId);
        Assert.Equal(OfferStatus.Cancelled, offer.Status);
        Assert.Equal(1u, offer.Version);
        Assert.NotNull(offer.UpdatedAt);
        Assert.Equal(recorded, offer.ArtifactVersion);
        Assert.Equal(TermsAsSent, offer.Terms);
    }

    /// <summary>The accept is whole: Accepted, its version not moved, both contact grants stored.</summary>
    private async Task AssertAcceptStandsAsync(Guid offerId)
    {
        var offer = await OfferAsync(_factory, offerId);
        Assert.Equal(OfferStatus.Accepted, offer.Status);
        Assert.Equal(0u, offer.Version);
        Assert.Null(offer.UpdatedAt);
        Assert.Equal(TermsAsSent, offer.Terms);
        Assert.Equal(2, await AcceptGrantCountAsync(_factory, offerId));
    }

    /// <summary>The owner's edit left nothing: the name as given, the content version 0, the offer still Open.</summary>
    private async Task AssertNothingOfTheOwnersEditAsync(Deal deal, string name, uint version)
    {
        var listing = await ListingWithContentAsync(_factory, deal.Listing);
        Assert.Equal(name, listing.Entities.Single().Name);
        Assert.Equal(version, listing.Version);
        Assert.Equal(0u, listing.ContentVersion);
        var offer = await OfferAsync(_factory, deal.Offer);
        Assert.Equal(OfferStatus.Open, offer.Status);
        Assert.Equal(0u, offer.Version);
        Assert.Null(offer.UpdatedAt);
    }

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped.
    /// <paramref name="beforeTransaction"/> runs once the write has read what
    /// it needs and passed its checks, just before its transaction begins.
    /// <paramref name="afterWrite"/> runs inside the transaction, after the
    /// claim and the write's statements, before the save and the commit.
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

    /// <summary>
    /// Runs once, just before the commit of the first transaction that
    /// changed a row of <typeparamref name="T"/>: the rows are written and
    /// held, and the transaction is still live.
    /// </summary>
    private sealed class BeforeCommit<T>(Func<Task> act) : DbTransactionInterceptor
        where T : class
    {
        private Func<Task>? _act = act;

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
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
