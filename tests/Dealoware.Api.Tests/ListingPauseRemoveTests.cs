using System.Data.Common;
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
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §6 (E1.3): the owner's pause, resume and removal, through the
/// real calls. T10-17, T10-19, T10-20, T10-21 and T10-22; the parts of
/// T10-06, T10-07 and T10-18 that need a pause, a resume or a removal; and
/// T10-14's clause that pause and resume leave the content version as it
/// was. Statuses that no T10 call reaches (Held, Reserved, Completed) are set
/// directly in the database.
/// </summary>
[Collection("WebAppTests")]
public class ListingPauseRemoveTests
{
    private static string NotPausable(string status) => $"Only an Active listing can be paused. This listing is {status}.";

    private static string NotResumable(string status) => $"Only a Paused listing can be resumed. This listing is {status}.";

    private readonly IsolatedWebApplicationFactory _factory;

    public ListingPauseRemoveTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- The domain: pause, resume and removal go through the move table --------------------

    public static TheoryData<ListingStatus> EveryStatus()
    {
        var data = new TheoryData<ListingStatus>();
        foreach (var status in Enum.GetValues<ListingStatus>())
            data.Add(status);
        return data;
    }

    // Spec §4.2, §6: from each of the six statuses, the pause moves only from Active, the resume
    // only from Paused, and the removal from all but Removed. A move made takes the next version
    // and the time; one refused changes nothing. None of them moves the content version.
    [Theory]
    [MemberData(nameof(EveryStatus))]
    public void Domain_PauseResumeAndRemoval_MoveOnlyFromTheStatusesTheSpecGives(ListingStatus from)
    {
        var now = new DateTimeOffset(2027, 3, 4, 5, 6, 7, TimeSpan.FromHours(-5));

        AssertMove(from, (a, at) => a.Pause(at), from == ListingStatus.Active, ListingStatus.Paused, now);
        AssertMove(from, (a, at) => a.Resume(at), from == ListingStatus.Paused, ListingStatus.Active, now);
        AssertMove(from, (a, at) => a.MarkRemoved(at), from != ListingStatus.Removed, ListingStatus.Removed, now);
    }

    private static void AssertMove(
        ListingStatus from, Func<Artifact, DateTimeOffset, bool> move, bool allowed, ListingStatus to, DateTimeOffset now)
    {
        var listing = InStatus(from);
        var (stored, version, contentVersion, updatedAt, deletedAt) =
            (listing.StoredStatus, listing.Version, listing.ContentVersion, listing.UpdatedAt, listing.DeletedAt);

        Assert.Equal(allowed, move(listing, now));

        Assert.Equal(contentVersion, listing.ContentVersion);
        if (!allowed)
        {
            Assert.Equal(from, listing.Status);
            Assert.Equal(stored, listing.StoredStatus);
            Assert.Equal(version, listing.Version);
            Assert.Equal(updatedAt, listing.UpdatedAt);
            Assert.Equal(deletedAt, listing.DeletedAt);
            return;
        }

        Assert.Equal(to, listing.Status);
        Assert.Equal(version + 1, listing.Version);
        Assert.Equal(now.ToUniversalTime(), listing.UpdatedAt);
        Assert.Equal(TimeSpan.Zero, listing.UpdatedAt!.Value.Offset);
        if (to == ListingStatus.Removed)
        {
            // Removed is the soft delete: the Status column keeps what the listing was.
            Assert.Equal(stored, listing.StoredStatus);
            Assert.Equal(now.ToUniversalTime(), listing.DeletedAt);
        }
        else
        {
            Assert.Equal(to, listing.StoredStatus);
            Assert.Null(listing.DeletedAt);
        }
    }

    /// <summary>A new listing brought to <paramref name="status"/> through the allowed moves.</summary>
    private static Artifact InStatus(ListingStatus status)
    {
        var listing = Artifact.Create("participant:" + Guid.NewGuid(), [SubjectEntity.Create("Lamp", "Brass")], "sell");
        var at = DateTimeOffset.UtcNow;
        var path = status switch
        {
            ListingStatus.Active => [],
            ListingStatus.Reserved => [ListingStatus.Reserved],
            ListingStatus.Completed => [ListingStatus.Reserved, ListingStatus.Completed],
            _ => new[] { status }
        };
        foreach (var step in path)
            Assert.True(listing.MoveTo(step, at));
        Assert.Equal(status, listing.Status);
        return listing;
    }

    // ---- T10-17: pause and resume -------------------------------------------------------------

    [Fact]
    public async Task T10_17_PauseFromActive_200_Paused_TheVersionMoved_TheContentVersionKept_TheNewVersionInETag()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        var from = DateTimeOffset.UtcNow.AddSeconds(-1);

        using var response = await PauseAsync(owner.Client, id);

        var body = await OkJsonAsync(response);
        Assert.Equal(Tag(1), response.Headers.ETag?.Tag);
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal("Paused", body.GetProperty("status").GetString());
        Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        Assert.Equal(0u, body.GetProperty("contentVersion").GetUInt32());

        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(1u, row.Version);
        Assert.Equal(0u, row.ContentVersion);
        Assert.NotNull(row.UpdatedAt);
        Assert.True(row.UpdatedAt >= from, "The time of last change is the pause's.");
        Assert.Null(row.DeletedAt);

        // The owner's read shows the same, with the same version in its ETag.
        using var read = await owner.Client.GetAsync($"/artifacts/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(Tag(1), read.Headers.ETag?.Tag);
        Assert.Equal("Paused", (await JsonAsync(read)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task T10_17_PauseAgain_409WithTheReason_AndNothingChanges()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, id);
        var before = await ListingAsync(_factory, id);

        using var again = await PauseAsync(owner.Client, id);

        await AssertRefusedAsync(again, NotPausable("Paused"));
        AssertSameRow(before, await ListingAsync(_factory, id));
    }

    [Fact]
    public async Task T10_17_ResumeFromPaused_200_Active_TheVersionMoved_WithItsETag()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, id);

        using var response = await ResumeAsync(owner.Client, id);

        var body = await OkJsonAsync(response);
        Assert.Equal(Tag(2), response.Headers.ETag?.Tag);
        Assert.Equal("Active", body.GetProperty("status").GetString());
        Assert.Equal(2u, body.GetProperty("version").GetUInt32());
        Assert.Equal(0u, body.GetProperty("contentVersion").GetUInt32());
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Active, row.StoredStatus);
        Assert.Equal(2u, row.Version);
    }

    [Fact]
    public async Task T10_17_ResumeFromActive_409WithTheReason_AndNothingChanges()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        var before = await ListingAsync(_factory, id);

        using var response = await ResumeAsync(owner.Client, id);

        await AssertRefusedAsync(response, NotResumable("Active"));
        AssertSameRow(before, await ListingAsync(_factory, id));
    }

    // Spec §4.2: Held, Reserved and Completed have no move to Paused, and the resume is only from
    // Paused, although the move table lets Held and Reserved go back to Active (T23's and T13's).
    [Theory]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_17_PauseAndResume_FromAnyOtherStatus_409WithTheReasonNamingIt_AndNothingChanges(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, status);
        var before = await ListingAsync(_factory, id);

        using (var pause = await PauseAsync(owner.Client, id))
            await AssertRefusedAsync(pause, NotPausable(status.ToString()));
        using (var resume = await ResumeAsync(owner.Client, id))
            await AssertRefusedAsync(resume, NotResumable(status.ToString()));

        AssertSameRow(before, await ListingAsync(_factory, id));
    }

    // Spec §6.1, §6.2: only the owner. Anyone else is 404, before any 409, so no reason tells them
    // the listing's status: the same 404 whether the owner would have got 200 or 409.
    [Fact]
    public async Task T10_17_AnotherParticipant_Is404ForPauseAndResume_InEveryStatus_BeforeAny409()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var other = await RegisterAsync(_factory, "other");
        var id = await CreateIdAsync(owner.Client);

        foreach (var paused in new[] { false, true })
        {
            if (paused)
                await PauseOkAsync(owner.Client, id);
            var before = await ListingAsync(_factory, id);

            foreach (var call in new Func<HttpClient, Guid, Task<HttpResponseMessage>>[] { PauseAsync, ResumeAsync })
            {
                using var response = await call(other.Client, id);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                var text = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain("Active", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Paused", text, StringComparison.OrdinalIgnoreCase);
            }

            AssertSameRow(before, await ListingAsync(_factory, id));
        }
    }

    [Fact]
    public async Task T10_17_ARemovedListing_Is404ForPauseAndResume()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var active = await CreateIdAsync(owner.Client);
        var paused = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, paused);
        await RemoveOkAsync(owner.Client, active);
        await RemoveOkAsync(owner.Client, paused);

        foreach (var id in new[] { active, paused })
        {
            var before = await ListingAsync(_factory, id);
            using (var pause = await PauseAsync(owner.Client, id))
                Assert.Equal(HttpStatusCode.NotFound, pause.StatusCode);
            using (var resume = await ResumeAsync(owner.Client, id))
                Assert.Equal(HttpStatusCode.NotFound, resume.StatusCode);
            AssertSameRow(before, await ListingAsync(_factory, id));
        }
    }

    [Fact]
    public async Task T10_17_AnUnknownListing_Is404_AndWithoutSignIn_EachCallIs401()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        var unknown = Guid.NewGuid();
        using var anonymous = _factory.CreateClient();

        using (var pause = await PauseAsync(owner.Client, unknown))
            Assert.Equal(HttpStatusCode.NotFound, pause.StatusCode);
        using (var resume = await ResumeAsync(owner.Client, unknown))
            Assert.Equal(HttpStatusCode.NotFound, resume.StatusCode);
        using (var remove = await RemoveAsync(owner.Client, unknown))
            Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);

        foreach (var call in new Func<HttpClient, Guid, Task<HttpResponseMessage>>[] { PauseAsync, ResumeAsync, RemoveAsync })
        {
            using var response = await call(anonymous, id);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var row = await ListingAsync(_factory, id);
        Assert.Equal(0u, row.Version);
        Assert.Null(row.DeletedAt);
    }

    // ---- T10-14: pause and resume leave the content version ---------------------------------

    // Spec §6.6: pause and resume change no offer, no negotiation, and not the content version.
    [Fact]
    public async Task T10_14_PauseAndResume_LeaveTheContentVersion_AndTouchNoOfferAndNoNegotiation()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, id);
        await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 300m));
        // A material edit first, so that the content version is not 0.
        await EditOkAsync(owner.Client, id, Body(name: "Renamed by the owner"), 0);
        var open = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 310m));
        Assert.Equal(1u, (await OfferAsync(_factory, open)).ArtifactVersion);
        var offers = (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList();
        var negotiations = (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList();

        var paused = await PauseOkAsync(owner.Client, id);
        Assert.Equal(2u, paused.GetProperty("version").GetUInt32());
        Assert.Equal(1u, paused.GetProperty("contentVersion").GetUInt32());
        Assert.Equal(1u, (await ListingAsync(_factory, id)).ContentVersion);
        Assert.Equal(offers, (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList());
        Assert.Equal(negotiations, (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList());

        var resumed = await ResumeOkAsync(owner.Client, id);
        Assert.Equal(3u, resumed.GetProperty("version").GetUInt32());
        Assert.Equal(1u, resumed.GetProperty("contentVersion").GetUInt32());
        Assert.Equal(1u, (await ListingAsync(_factory, id)).ContentVersion);
        Assert.Equal(offers, (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList());
        Assert.Equal(negotiations, (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList());

        // The offer made before the pause still matches the listing: it is not stale.
        await AssertEveryOpenOfferHasTheContentVersionAsync(_factory, id);
    }

    // ---- T10-19: open negotiations on a paused listing go on ----------------------------------

    [Fact]
    public async Task T10_19_OnAPausedListing_PlacingCounteringDecliningAcceptingAndClosing_AllSucceed()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        // T13 (spec §17.2, rule 2): repeatable, so the accept reserves nothing and the listing
        // stays Paused while the second negotiation goes on.
        var id = await CreateIdAsync(owner.Client, Body(extra: "\"kind\": \"repeatable\""));
        var first = await StartIdAsync(buyer.Client, id);
        var second = await StartIdAsync(third.Client, id);
        await PauseOkAsync(owner.Client, id);

        var placed = await CreatedIdAsync(PlaceAsync(buyer.Client, first, 300m));
        var countered = await CreatedIdAsync(CounterAsync(owner.Client, placed, 320m));
        await OkAsync(DeclineAsync(buyer.Client, countered));
        var again = await CreatedIdAsync(PlaceAsync(buyer.Client, first, 310m));
        await OkAsync(AcceptAsync(owner.Client, again));
        var inSecond = await CreatedIdAsync(PlaceAsync(third.Client, second, 200m));
        await OkAsync(CloseAsync(third.Client, second));

        Assert.Equal(OfferStatus.Superseded, (await OfferAsync(_factory, placed)).Status);
        Assert.Equal(OfferStatus.Declined, (await OfferAsync(_factory, countered)).Status);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, again)).Status);
        Assert.Equal(2, await AcceptGrantCountAsync(_factory, again));
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, inSecond)).Status);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, second)).Status);

        // The listing is still Paused, at the version its pause gave it; the offers made on it
        // record its content version.
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(1u, row.Version);
        Assert.All(await OffersOfListingAsync(_factory, id), o => Assert.Equal(0u, o.ArtifactVersion));
    }

    // ---- T10-20: a removal ends the open negotiations and cancels their open offers ----------

    [Fact]
    public async Task T10_20_ARemoval_204_EndsTheOpenNegotiations_CancelsTheirOpenOffers_AndTouchesNothingElse()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        var searcher = await RegisterAsync(_factory, "searcher");
        // T12 (spec §12, rule 5): open (the buyer) and withAccept (the third) stay live, so one
        // fourth participant starts lapsed, closed and expired in turn: lapsed has lapsed before
        // closed starts, and closed is closed before expired starts.
        var fourth = await RegisterAsync(_factory, "fourth");
        var word = $"lantern{Guid.NewGuid():N}";
        // T13 (spec §17.2, rule 2): repeatable, so the accept below reserves nothing and the
        // later starts on the listing go ahead.
        var id = await CreateIdAsync(owner.Client, Body(name: $"Brass {word}", extra: "\"kind\": \"repeatable\""));

        // Open, to be Closed: Superseded, Declined, and two Open offers.
        var open = await StartIdAsync(buyer.Client, id);
        var superseded = await CreatedIdAsync(PlaceAsync(owner.Client, open, 100m));
        var declined = await CreatedIdAsync(CounterAsync(buyer.Client, superseded, 90m));
        await OkAsync(DeclineAsync(owner.Client, declined));
        var openFromBuyer = await CreatedIdAsync(PlaceAsync(buyer.Client, open, 95m));
        var openFromOwner = await CreatedIdAsync(PlaceAsync(owner.Client, open, 98m));

        // Agreed by its accept, to be left as it is: an Accepted offer and the one that accept
        // cancelled. T13 (spec §17.2, rules 3 and 4): a place after the accept is refused with
        // row 4, so no offer is open after it.
        var withAccept = await StartIdAsync(third.Client, id);
        var accepted = await CreatedIdAsync(PlaceAsync(owner.Client, withAccept, 200m));
        var cancelledByAccept = await CreatedIdAsync(PlaceAsync(third.Client, withAccept, 150m));
        await OkAsync(AcceptAsync(third.Client, accepted));
        using (var openAfterAccept = await PlaceAsync(third.Client, withAccept, 160m))
            await AssertRefusedAsync(openAfterAccept, AgreedRefusal);

        // Open in its row but past its end time, to be Expired, with an Open offer.
        var lapsed = await StartEndingAsync(fourth.Client, id, DateTimeOffset.UtcNow.AddHours(1));
        var openInLapsed = await CreatedIdAsync(PlaceAsync(fourth.Client, lapsed, 80m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));

        // Already Closed, and already Expired (a party's read expired it): not touched.
        var closed = await StartIdAsync(fourth.Client, id);
        var cancelledByClose = await CreatedIdAsync(PlaceAsync(fourth.Client, closed, 70m));
        await OkAsync(CloseAsync(owner.Client, closed));
        var expired = await StartEndingAsync(fourth.Client, id, DateTimeOffset.UtcNow.AddHours(1));
        var cancelledByExpiry = await CreatedIdAsync(PlaceAsync(owner.Client, expired, 60m));
        await SetEndsAtAsync(_factory, expired, DateTimeOffset.UtcNow.AddMinutes(-1));
        using (var expiring = await fourth.Client.GetAsync($"/negotiations/{expired}"))
            Assert.Equal("Expired", (await JsonAsync(expiring)).GetProperty("status").GetString());

        var cancelled = new[] { openFromBuyer, openFromOwner, openInLapsed };
        var offersBefore = (await OffersOfListingAsync(_factory, id)).ToDictionary(o => o.Id, RowOf);
        Assert.Equal(9, offersBefore.Count);
        Assert.All(cancelled, o => Assert.Equal(OfferStatus.Open, offersBefore[o].Status));
        var negotiationsBefore = (await NegotiationsOfListingAsync(_factory, id)).ToDictionary(n => n.Id, NegotiationRowOf);
        Assert.Equal(NegotiationStatus.Closed, negotiationsBefore[closed].Status);
        Assert.Equal(NegotiationStatus.Expired, negotiationsBefore[expired].Status);
        Assert.Equal(NegotiationStatus.Agreed, negotiationsBefore[withAccept].Status);
        var removedFrom = DateTimeOffset.UtcNow.AddSeconds(-1);

        await RemoveOkAsync(owner.Client, id);

        // The listing: soft-deleted, its version moved, its Status column as it was.
        var listing = await ListingAsync(_factory, id);
        Assert.NotNull(listing.DeletedAt);
        Assert.True(listing.DeletedAt >= removedFrom, "The removal's time.");
        Assert.Equal(listing.DeletedAt, listing.UpdatedAt);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(0u, listing.ContentVersion);
        Assert.Equal(ListingStatus.Active, listing.StoredStatus);
        Assert.Equal(ListingStatus.Removed, listing.Status);

        // The negotiations: the open one Closed, the lapsed one Expired, each with its version moved
        // and the removal's time; the ones already ended, and the Agreed one, exactly as they were.
        var negotiationsAfter = (await NegotiationsOfListingAsync(_factory, id)).ToDictionary(n => n.Id, NegotiationRowOf);
        foreach (var (negotiation, status) in new[]
                 {
                     (open, NegotiationStatus.Closed),
                     (lapsed, NegotiationStatus.Expired),
                 })
        {
            Assert.Equal(negotiationsBefore[negotiation].AsStarted, negotiationsAfter[negotiation].AsStarted);
            Assert.Equal(status, negotiationsAfter[negotiation].Status);
            Assert.Equal(negotiationsBefore[negotiation].Version + 1, negotiationsAfter[negotiation].Version);
            Assert.Equal(listing.DeletedAt, negotiationsAfter[negotiation].UpdatedAt);
        }

        Assert.Equal(negotiationsBefore[closed], negotiationsAfter[closed]);
        Assert.Equal(negotiationsBefore[expired], negotiationsAfter[expired]);
        Assert.Equal(negotiationsBefore[withAccept], negotiationsAfter[withAccept]);
        Assert.Equal(NegotiationStatus.Agreed, negotiationsAfter[withAccept].Status);

        // The offers: the open ones Cancelled, byte for byte as sent; every other one as it was.
        var offersAfter = (await OffersOfListingAsync(_factory, id)).ToDictionary(o => o.Id, RowOf);
        Assert.Equal(offersBefore.Keys.Order(), offersAfter.Keys.Order());
        foreach (var offer in cancelled)
        {
            Assert.Equal(offersBefore[offer].AsSent, offersAfter[offer].AsSent);
            Assert.Equal(OfferStatus.Cancelled, offersAfter[offer].Status);
            Assert.Equal(offersBefore[offer].Version + 1, offersAfter[offer].Version);
            Assert.Equal(listing.DeletedAt, offersAfter[offer].UpdatedAt);
        }

        foreach (var offer in offersBefore.Keys.Except(cancelled))
            Assert.Equal(offersBefore[offer], offersAfter[offer]);
        Assert.Equal(OfferStatus.Accepted, offersAfter[accepted].Status);
        Assert.Equal(2, await AcceptGrantCountAsync(_factory, accepted));
        Assert.Equal(OfferStatus.Cancelled, offersAfter[cancelledByAccept].Status);
        Assert.Equal(OfferStatus.Cancelled, offersAfter[cancelledByClose].Status);
        Assert.Equal(OfferStatus.Cancelled, offersAfter[cancelledByExpiry].Status);
        await AssertNothingOpenOnTheListingAsync(_factory, id);

        // Gone from the owner's read and list, and from search.
        using (var read = await owner.Client.GetAsync($"/artifacts/{id}"))
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        using (var list = await owner.Client.GetAsync("/artifacts"))
            Assert.DoesNotContain(id, (await JsonAsync(list)).EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));
        Assert.Empty(await SearchAsync(searcher, word));

        // Both parties read their negotiation as Closed, Expired or Agreed, and the open offers as Cancelled.
        foreach (var (party, negotiation, status, offers) in new[]
                 {
                     (owner, open, "Closed", new[] { openFromBuyer, openFromOwner }),
                     (buyer, open, "Closed", new[] { openFromBuyer, openFromOwner }),
                     (owner, withAccept, "Agreed", new[] { cancelledByAccept }),
                     (third, withAccept, "Agreed", new[] { cancelledByAccept }),
                     (owner, lapsed, "Expired", new[] { openInLapsed }),
                     (fourth, lapsed, "Expired", new[] { openInLapsed }),
                 })
        {
            using var read = await party.Client.GetAsync($"/negotiations/{negotiation}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var body = await JsonAsync(read);
            Assert.Equal(status, body.GetProperty("status").GetString());
            var statuses = body.GetProperty("offers").EnumerateArray()
                .ToDictionary(o => o.GetProperty("id").GetGuid(), o => o.GetProperty("status").GetString());
            foreach (var offer in offers)
            {
                Assert.Equal("Cancelled", statuses[offer]);
                using var one = await party.Client.GetAsync($"/offers/{offer}");
                Assert.Equal(HttpStatusCode.OK, one.StatusCode);
                Assert.Equal("Cancelled", (await JsonAsync(one)).GetProperty("status").GetString());
            }
        }

        // Nothing more can be offered there.
        using (var late = await PlaceAsync(buyer.Client, open, 99m))
            Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(9, (await OffersOfListingAsync(_factory, id)).Count);
    }

    // Plan §4: the end of the negotiations changes only those still Open and not deleted (spec
    // §6.3 says "still Open"; the plan's repository row adds "not deleted"). The admin console
    // soft-deletes a negotiation (or a participant, with their negotiations) and its offers with
    // their status as it was, so a deleted row can still say Open. Neither of the removal's two
    // statements may touch it: not the Closed one, and not the Expired one for a deleted
    // negotiation past its end time. Their offers stay as they were too.
    [Fact]
    public async Task T10_20_ARemoval_LeavesSoftDeletedNegotiationsAndTheirOffers_StillOpenInTheirRows_AsTheyWere()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        // T12 (spec §12, rule 5): each of the three stays live while the next starts, so each
        // has its own participant: the buyer, a third and a fourth.
        var third = await RegisterAsync(_factory, "third");
        var fourth = await RegisterAsync(_factory, "fourth");
        var id = await CreateIdAsync(owner.Client);
        var live = await StartIdAsync(buyer.Client, id);
        var liveOffer = await CreatedIdAsync(PlaceAsync(buyer.Client, live, 300m));
        var deleted = await StartIdAsync(third.Client, id);
        var deletedOffer = await CreatedIdAsync(PlaceAsync(third.Client, deleted, 310m));
        var deletedLapsed = await StartEndingAsync(fourth.Client, id, DateTimeOffset.UtcNow.AddHours(1));
        var deletedLapsedOffer = await CreatedIdAsync(PlaceAsync(fourth.Client, deletedLapsed, 320m));
        await SetEndsAtAsync(_factory, deletedLapsed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var at = DateTimeOffset.UtcNow;
        await ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == deleted || n.Id == deletedLapsed)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, at)));
        await ReadAsync(_factory, db => db.Offers
            .Where(o => o.Id == deletedOffer || o.Id == deletedLapsedOffer)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.DeletedAt, at)));
        var negotiationsBefore = (await NegotiationsOfListingAsync(_factory, id)).ToDictionary(n => n.Id, NegotiationRowOf);
        var offersBefore = (await OffersOfListingAsync(_factory, id)).ToDictionary(o => o.Id, RowOf);
        Assert.Equal(NegotiationStatus.Open, negotiationsBefore[deleted].Status);
        Assert.Equal(NegotiationStatus.Open, negotiationsBefore[deletedLapsed].Status);
        Assert.Equal(OfferStatus.Open, offersBefore[deletedOffer].Status);

        await RemoveOkAsync(owner.Client, id);

        var negotiationsAfter = (await NegotiationsOfListingAsync(_factory, id)).ToDictionary(n => n.Id, NegotiationRowOf);
        var offersAfter = (await OffersOfListingAsync(_factory, id)).ToDictionary(o => o.Id, RowOf);
        Assert.Equal(negotiationsBefore[deleted], negotiationsAfter[deleted]);
        Assert.Equal(negotiationsBefore[deletedLapsed], negotiationsAfter[deletedLapsed]);
        Assert.Equal(offersBefore[deletedOffer], offersAfter[deletedOffer]);
        Assert.Equal(offersBefore[deletedLapsedOffer], offersAfter[deletedLapsedOffer]);

        // The negotiation that is not deleted is ended as usual.
        Assert.Equal(NegotiationStatus.Closed, negotiationsAfter[live].Status);
        Assert.Equal(OfferStatus.Cancelled, offersAfter[liveOffer].Status);
        await AssertNothingOpenOnTheListingAsync(_factory, id);
    }

    // Spec §8.6: the console shows an owner-removed listing as deleted, through its existing
    // "show deleted" lists, and only there; without the toggle its detail read is 404.
    [Fact]
    public async Task T10_20_AnOwnerRemovedListing_IsInTheAdminListOnlyWithShowDeleted_AndItsDetailWithoutItIs404()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await RemoveOkAsync(owner.Client, id);
        var session = await AdminSessionAsync(_factory);

        using (var hidden = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/artifacts?artifactId={id:D}", session))
        {
            Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
            var page = await JsonAsync(hidden);
            Assert.Equal(0, page.GetProperty("total").GetInt32());
            Assert.Empty(page.GetProperty("items").EnumerateArray());
        }

        using (var shown = await AdminSendAsync(
                   _factory, HttpMethod.Get, $"/admin/api/artifacts?artifactId={id:D}&includeDeleted=true", session))
        {
            Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
            var item = Assert.Single((await JsonAsync(shown)).GetProperty("items").EnumerateArray());
            Assert.Equal(id, item.GetProperty("id").GetGuid());
            Assert.NotEqual(JsonValueKind.Null, item.GetProperty("deletedAt").ValueKind);
        }

        using (var detail = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/artifacts/{id:D}", session))
            Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);

        using (var detailShown = await AdminSendAsync(
                   _factory, HttpMethod.Get, $"/admin/api/artifacts/{id:D}?includeDeleted=true", session))
        {
            Assert.Equal(HttpStatusCode.OK, detailShown.StatusCode);
            Assert.NotEqual(JsonValueKind.Null, (await JsonAsync(detailShown)).GetProperty("deletedAt").ValueKind);
        }
    }

    [Fact]
    public async Task T10_20_ARemovalOfAListingWithNoNegotiation_204_OnlyTheListingRowChanges()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        var rows = await ContentRowIdsAsync(_factory, id);

        await RemoveOkAsync(owner.Client, id);

        var listing = await ListingAsync(_factory, id);
        Assert.NotNull(listing.DeletedAt);
        Assert.Equal(1u, listing.Version);
        Assert.Equal(ListingStatus.Active, listing.StoredStatus);
        // A soft delete: the content rows stay.
        Assert.Equal(rows, await ContentRowIdsAsync(_factory, id));
    }

    // ---- T10-21: a removal is one transaction ------------------------------------------------

    /// <summary>Where inside the removal's transaction the fault is made to happen.</summary>
    public enum FaultPoint
    {
        /// <summary>After the lapsed negotiations are Expired, before the others are Closed.</summary>
        BetweenTheNegotiationStatements,

        /// <summary>After the negotiations are ended, before the offers' cancel runs.</summary>
        BeforeTheOffersAreCancelled,

        /// <summary>After the offers are cancelled, before the listing's soft delete is saved.</summary>
        BeforeTheListingIsSaved,

        /// <summary>After every statement, the listing's included, at the commit.</summary>
        AtTheCommit
    }

    // Before the removal the owner has two Open negotiations (one past its end time), none
    // Expired, three Open offers and no removed listing. The counts at each point show which of
    // the removal's steps had run when the fault came, and that each was rolled back after it.
    [Theory]
    [InlineData(FaultPoint.BetweenTheNegotiationStatements, 1L, 1L, 3L, 0L)]
    [InlineData(FaultPoint.BeforeTheOffersAreCancelled, 0L, 1L, 3L, 0L)]
    [InlineData(FaultPoint.BeforeTheListingIsSaved, 0L, 1L, 0L, 0L)]
    [InlineData(FaultPoint.AtTheCommit, 0L, 1L, 0L, 1L)]
    public async Task T10_21_AFaultInsideTheRemovalsTransaction_LeavesTheListingItsNegotiationsAndItsOffersAsTheyWere(
        FaultPoint point, long openSeen, long expiredSeen, long openOffersSeen, long removedSeen)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        // T12 (spec §12, rule 5): open (the buyer) stays live, so a third participant starts
        // lapsed and then closed: lapsed has lapsed before closed starts.
        var third = await RegisterAsync(_factory, "third");
        var id = await CreateIdAsync(owner.Client);
        var open = await StartIdAsync(buyer.Client, id);
        await CreatedIdAsync(PlaceAsync(owner.Client, open, 500m));
        await CreatedIdAsync(PlaceAsync(buyer.Client, open, 450m));
        var lapsed = await StartEndingAsync(third.Client, id, DateTimeOffset.UtcNow.AddHours(1));
        await CreatedIdAsync(PlaceAsync(third.Client, lapsed, 440m));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var closed = await StartIdAsync(third.Client, id);
        await OkAsync(CloseAsync(third.Client, closed));

        var listing = await ListingAsync(_factory, id);
        var negotiations = (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList();
        var offers = (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList();
        var mark = await EventTestSupport.MarkAsync(_factory);
        var fault = new Fault(point, owner.Sub);
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(fault.OnCommand, fault.OnCommit))));
        using var client = ClientOf(host, owner);

        using var response = await RemoveAsync(client, id);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(1, fault.Fired);
        // Inside the transaction, at the fault, the removal's steps up to that point had run.
        Assert.Equal((openSeen, expiredSeen, openOffersSeen, removedSeen), fault.Seen);

        // After it, nothing of the removal is left.
        AssertSameRow(listing, await ListingAsync(_factory, id));
        Assert.Equal(negotiations, (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList());
        Assert.Equal(offers, (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList());
        using (var read = await owner.Client.GetAsync($"/artifacts/{id}"))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Equal(Tag(0), read.Headers.ETag?.Tag);
        }

        // The lapsed negotiation is still Open in its row: its Expired write was rolled back too.
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, lapsed)).Status);

        // T17 (review D3): and none of the removal's events is left, for the listing or its negotiations.
        Assert.Empty(await EventTestSupport.EventsOfListingAsync(_factory, id, mark));

        // Without the fault, the same removal goes through, with its events.
        await RemoveOkAsync(owner.Client, id);
        Assert.Contains(
            await EventTestSupport.EventsOfListingAsync(_factory, id, mark),
            e => e.Type == Dealoware.Domain.Events.EngineEvent.ListingRemoved);
        await AssertNothingOpenOnTheListingAsync(_factory, id);
        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, lapsed)).Status);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, open)).Status);
    }

    // ---- T10-22: removal from every status, and who may remove ------------------------------

    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_22_ARemovalFromAnyOtherStatus_204_TheStatusColumnKeepsIt(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, id);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 300m));
        if (status == ListingStatus.Paused)
            await PauseOkAsync(owner.Client, id);
        else
            await SetStatusAsync(_factory, id, status);
        var version = (await ListingAsync(_factory, id)).Version;

        await RemoveOkAsync(owner.Client, id);

        var row = await ListingAsync(_factory, id);
        Assert.Equal(status, row.StoredStatus);
        Assert.Equal(ListingStatus.Removed, row.Status);
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(version + 1, row.Version);
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, offer)).Status);
    }

    [Fact]
    public async Task T10_22_ASecondRemoval_Is404_AndChangesNothing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await RemoveOkAsync(owner.Client, id);
        var before = await ListingAsync(_factory, id);

        using var again = await RemoveAsync(owner.Client, id);

        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        AssertSameRow(before, await ListingAsync(_factory, id));
    }

    // Anyone but the owner, a party to its negotiations too, gets 404, in any status.
    [Theory]
    [InlineData(ListingStatus.Active)]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_22_AnotherParticipantsRemoval_Is404_AndTheListingItsNegotiationsAndItsOffersAreUnchanged(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var stranger = await RegisterAsync(_factory, "stranger");
        var id = await CreateIdAsync(owner.Client);
        var negotiation = await StartIdAsync(buyer.Client, id);
        await CreatedIdAsync(PlaceAsync(buyer.Client, negotiation, 300m));
        await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 320m));
        if (status != ListingStatus.Active)
            await SetStatusAsync(_factory, id, status);
        var listing = await ListingAsync(_factory, id);
        var negotiations = (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList();
        var offers = (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList();

        foreach (var other in new[] { buyer, stranger })
        {
            using var response = await RemoveAsync(other.Client, id);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain(status.ToString(), await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        AssertSameRow(listing, await ListingAsync(_factory, id));
        Assert.Equal(negotiations, (await NegotiationsOfListingAsync(_factory, id)).Select(NegotiationRowOf).ToList());
        Assert.Equal(offers, (await OffersOfListingAsync(_factory, id)).Select(RowOf).ToList());
    }

    // ---- T10-06, T10-07, T10-18 through the real calls ---------------------------------------

    [Fact]
    public async Task T10_06_SearchLeavesOutAPausedAndARemovedListing_AndFindsThePausedOneAgainAfterItsResume()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = $"kettle{Guid.NewGuid():N}";
        var active = await CreateIdAsync(owner.Client, Body(name: $"Copper {word} one"));
        var paused = await CreateIdAsync(owner.Client, Body(name: $"Copper {word} two"));
        var removed = await CreateIdAsync(owner.Client, Body(name: $"Copper {word} three"));
        Assert.Equal(new[] { active, paused, removed }.Order(), (await SearchAsync(searcher, word)).Order());

        await PauseOkAsync(owner.Client, paused);
        await RemoveOkAsync(owner.Client, removed);
        Assert.Equal([active], await SearchAsync(searcher, word));

        await ResumeOkAsync(owner.Client, paused);
        Assert.Equal(new[] { active, paused }.Order(), (await SearchAsync(searcher, word)).Order());
    }

    [Fact]
    public async Task T10_07_AfterARemovalThroughTheCall_TheOwnersReadIs404_TheStatusColumnKeepsTheLastStatus_DeletedAtIsSet()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        var kept = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, id);
        using (var list = await owner.Client.GetAsync("/artifacts"))
        {
            var statuses = (await JsonAsync(list)).EnumerateArray()
                .ToDictionary(a => a.GetProperty("id").GetGuid(), a => a.GetProperty("status").GetString());
            Assert.Equal("Paused", statuses[id]);
            Assert.Equal("Active", statuses[kept]);
        }

        await RemoveOkAsync(owner.Client, id);

        using (var read = await owner.Client.GetAsync($"/artifacts/{id}"))
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        using (var list = await owner.Client.GetAsync("/artifacts"))
            Assert.Equal(new[] { kept }, (await JsonAsync(list)).EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.NotNull(row.DeletedAt);
    }

    [Fact]
    public async Task T10_18_AStartOnAListingPausedThroughTheCall_Is409_AndAfterItsResume_201()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, id);

        using (var refused = await StartAsync(buyer.Client, id))
        {
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True(refused.StatusCode == HttpStatusCode.Conflict, $"{(int)refused.StatusCode}: {text}");
            Assert.Equal("This listing is not taking new negotiations.", JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, id));

        await ResumeOkAsync(owner.Client, id);

        using var started = await StartAsync(buyer.Client, id);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        Assert.Equal(1, await NegotiationCountAsync(_factory, id));
    }

    [Fact]
    public async Task T10_18_AStartOnAListingRemovedThroughTheCall_Is404()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await RemoveOkAsync(owner.Client, id);

        using var response = await StartAsync(buyer.Client, id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static async Task<JsonElement> OkJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>A refusal of spec §9.4: 409, its one sentence, nothing else.</summary>
    private static async Task AssertRefusedAsync(HttpResponseMessage response, string error)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(error, body.GetProperty("error").GetString());
        Assert.Single(body.EnumerateObject());
    }

    /// <summary>The listing row is as it was: status, versions, times.</summary>
    private static void AssertSameRow(Artifact before, Artifact after)
    {
        Assert.Equal(before.StoredStatus, after.StoredStatus);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.ContentVersion, after.ContentVersion);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(before.DeletedAt, after.DeletedAt);
        Assert.Equal(before.OwnerParticipantId, after.OwnerParticipantId);
    }

    private static async Task<Guid[]> SearchAsync(ListingParty searcher, string word)
    {
        using var response = await searcher.Client.GetAsync($"/search/artifacts?q={word}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("id").GetGuid())
            .ToArray();
    }

    /// <summary>
    /// The test hook of T10-21, in the database layer: it throws once, at
    /// <see cref="Point"/> inside the removal's transaction. Just before it
    /// throws, it counts, on the transaction's own connection, what the
    /// removal has done so far to the owner's rows: the negotiations still
    /// Open, the negotiations Expired, the offers still Open, the listings
    /// removed.
    /// </summary>
    private sealed class Fault(FaultPoint point, string ownerSub)
    {
        private int _negotiationStatements;

        /// <summary>The transaction of the last write: the removal's, and not a transaction that only reads.</summary>
        private DbTransaction? _writer;

        public FaultPoint Point { get; } = point;

        public int Fired { get; private set; }

        public (long Open, long Expired, long Offers, long Removed) Seen { get; private set; }

        public DbCommandInterceptor OnCommand => new CommandHook(this);

        public DbTransactionInterceptor OnCommit => new CommitHook(this);

        private async Task ThrowAsync(DbConnection connection, DbTransaction? transaction)
        {
            Fired++;
            // T12 (spec §12, rule 3): the owner is party B of every negotiation on the listing.
            Seen = (
                await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM \"Negotiations\" WHERE \"PartyBParticipantId\" = @owner AND \"Status\" = 0 AND \"DeletedAt\" IS NULL"),
                await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM \"Negotiations\" WHERE \"PartyBParticipantId\" = @owner AND \"Status\" = 2"),
                await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM \"Offers\" WHERE \"Status\" = 0 AND \"DeletedAt\" IS NULL AND \"NegotiationId\" IN "
                    + "(SELECT \"Id\" FROM \"Negotiations\" WHERE \"PartyBParticipantId\" = @owner)"),
                await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM \"Artifacts\" WHERE \"OwnerParticipantId\" = @owner AND \"DeletedAt\" IS NOT NULL"));
            throw new InvalidOperationException($"fault {Point}");
        }

        private async Task<long> CountAsync(DbConnection connection, DbTransaction? transaction, string sql)
        {
            await using var count = connection.CreateCommand();
            count.Transaction = transaction;
            count.CommandText = sql;
            var owner = count.CreateParameter();
            owner.ParameterName = "@owner";
            owner.Value = ownerSub;
            count.Parameters.Add(owner);
            return Convert.ToInt64(await count.ExecuteScalarAsync());
        }

        private bool Matches(string sql)
        {
            if (sql.Contains("UPDATE \"Negotiations\"", StringComparison.Ordinal))
                _negotiationStatements++;

            return Point switch
            {
                // T17 (task document 2.1): the rows are held first, then expired, then closed, by
                // ID. The third: the Expired one has run, the Closed one has not.
                FaultPoint.BetweenTheNegotiationStatements => _negotiationStatements == 3,
                FaultPoint.BeforeTheOffersAreCancelled => sql.Contains("UPDATE \"Offers\"", StringComparison.Ordinal),
                FaultPoint.BeforeTheListingIsSaved => sql.Contains("UPDATE \"Artifacts\" SET", StringComparison.Ordinal)
                                                      && sql.Contains("\"DeletedAt\" = @", StringComparison.Ordinal),
                _ => false
            };
        }

        private sealed class CommandHook(Fault fault) : DbCommandInterceptor
        {
            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                await BeforeAsync(command);
                return result;
            }

            public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                await BeforeAsync(command);
                return result;
            }

            private async Task BeforeAsync(DbCommand command)
            {
                if (command.Transaction is not null && !command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
                    fault._writer = command.Transaction;
                if (fault.Fired == 0 && fault.Matches(command.CommandText))
                    await fault.ThrowAsync(command.Connection!, command.Transaction);
            }
        }

        private sealed class CommitHook(Fault fault) : DbTransactionInterceptor
        {
            public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
                DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                // The owner's read runs in a transaction of its own on PostgreSQL; its commit is not the removal's.
                if (fault.Fired == 0 && fault.Point == FaultPoint.AtTheCommit && ReferenceEquals(transaction, fault._writer))
                    await fault.ThrowAsync(transaction.Connection!, transaction);
                return result;
            }
        }
    }
}
