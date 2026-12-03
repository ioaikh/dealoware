using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §14 and §8: the live check counts a Paused negotiation and not an Agreed one; the
/// owner's removal ends the Paused negotiations and leaves the Agreed one as it is. T13-30,
/// T13-31.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealLiveAndRemovalTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealLiveAndRemovalTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T13-30: the live check ----------------------------------------------------------

    // A Paused negotiation exists only on a Reserved listing in T13a's calls; on an Active
    // listing it is seeded, so the start reaches the live check.
    [Fact]
    public async Task T13_30_APausedNegotiationOfTheCaller_OnAnActiveListing_409NamingIt()
    {
        var deal = await DealAsync(_factory);
        await SetNegotiationStatusAsync(_factory, deal.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);

        using var start = await StartAsync(deal.Buyer.Client, deal.Listing);

        var text = await start.Content.ReadAsStringAsync();
        Assert.True(start.StatusCode == HttpStatusCode.Conflict, $"{(int)start.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(NegotiationEndpoints.LiveNegotiationExists, body.GetProperty("error").GetString());
        Assert.Equal(deal.Negotiation, body.GetProperty("negotiationId").GetGuid());
        Assert.Single(await NegotiationsOfListingAsync(_factory, deal.Listing));
    }

    [Fact]
    public async Task T13_30_APausedNegotiationPastItsEndTime_NotCounted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var paused = await StartEndingAsync(buyer.Client, listing, DateTimeOffset.UtcNow.AddDays(1));
        await SetNegotiationStatusAsync(_factory, paused, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        await SetEndsAtAsync(_factory, paused, DateTimeOffset.UtcNow.AddMinutes(-1));

        var fresh = await StartIdAsync(buyer.Client, listing);

        Assert.NotEqual(paused, fresh);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, fresh)).Status);
    }

    [Fact]
    public async Task T13_30_AnAgreedNegotiation_NotCounted_TheBuyerStartsAgainOnARepeatableListing_201()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);

        using var start = await StartAsync(deal.Buyer.Client, deal.Listing);

        var text = await start.Content.ReadAsStringAsync();
        Assert.True(start.StatusCode == HttpStatusCode.Created, $"{(int)start.StatusCode}: {text}");
        Assert.NotEqual(deal.Negotiation, JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid());
    }

    // ---- T13-31: the removal -------------------------------------------------------------

    [Fact]
    public async Task T13_31_TheRemovalOfAReservedListing_LeavesAgreed_EndsPaused_KeepsTheReservation()
    {
        var deal = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, deal);
        var lapsing = await AnotherSideEndingAsync(deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, paused.Negotiation)).Status);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, lapsing.Negotiation)).Status);
        await SetEndsAtAsync(_factory, lapsing.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-1));
        var agreed = await NegotiationAsync(_factory, deal.Negotiation);
        var pausedBefore = await NegotiationAsync(_factory, paused.Negotiation);
        var lapsingBefore = await NegotiationAsync(_factory, lapsing.Negotiation);
        var reservations = await ReservationsAsync(_factory, deal.Listing);

        await RemoveOkAsync(deal.Owner.Client, deal.Listing);

        Assert.Equal(ListingStatus.Removed, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        var agreedAfter = await NegotiationAsync(_factory, deal.Negotiation);
        Assert.Equal(NegotiationRowOf(agreed), NegotiationRowOf(agreedAfter));
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_factory, deal.Offer)).Status);

        foreach (var (before, side, status) in new[]
                 {
                     (pausedBefore, paused, NegotiationStatus.Closed),
                     (lapsingBefore, lapsing, NegotiationStatus.Expired),
                 })
        {
            var after = await NegotiationAsync(_factory, side.Negotiation);
            Assert.Equal(status, after.Status);
            Assert.Equal(before.Version + 1, after.Version);
            Assert.Equal(before.PausedAt, after.PausedAt);
            Assert.NotNull(after.PausedAt);
            Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, side.Offer)).Status);
        }

        var kept = Assert.Single(await ReservationsAsync(_factory, deal.Listing));
        Assert.Equal(Assert.Single(reservations).Id, kept.Id);
        Assert.Null(kept.ReleasedAt);
    }

    [Fact]
    public async Task T13_31_TheRemovalOfARepeatableListing_LeavesItsAgreedNegotiation_ClosesTheOpenOne()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        var open = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var agreed = await NegotiationAsync(_factory, deal.Negotiation);

        await RemoveOkAsync(deal.Owner.Client, deal.Listing);

        Assert.Equal(NegotiationRowOf(agreed), NegotiationRowOf(await NegotiationAsync(_factory, deal.Negotiation)));
        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, open.Negotiation)).Status);
        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, open.Offer)).Status);
        Assert.Empty(await ReservationsAsync(_factory, deal.Listing));
    }

    /// <summary>Another buyer on the deal's listing, with an end time a day ahead and an open offer from the owner.</summary>
    private async Task<Side> AnotherSideEndingAsync(Deal deal)
    {
        var buyer = await RegisterAsync(_factory, "ending");
        var negotiation = await StartEndingAsync(buyer.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(1));
        var offer = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, negotiation, 470m));
        return new Side(buyer, negotiation, offer);
    }
}
