using System.Net;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63f (answer Q1, "Their default (Recommended)"; E5.8, E5.2; T63 task document 2.12): the detach
/// of a copy on a negotiation, <c>DELETE /negotiations/{id}/strategy</c>. On an Open or a Paused
/// negotiation the side's default copy is made in the detach's transaction, with the next
/// version, so no move ever finds that side without a copy; on an Agreed, Closed or Expired one,
/// and on a soft-deleted one, none is made. A detach of a default copy gives the default again:
/// the side's own, if marked since. A listing's detach is unchanged. The answer stays 204 with no
/// body. T63-11. On both databases (the PostgreSQL CI job runs this class by name).
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyDetachTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DefaultStrategyDetachTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role) => ListingTestHarness.RegisterAsync(_factory, role);

    private async Task<(ListingParty Seller, ListingParty Buyer, Guid Listing, Guid Negotiation)> NegotiationAsync()
    {
        var seller = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        return (seller, buyer, listing, await NegotiationStartHelper.StartIdAsync(buyer.Client, listing));
    }

    private static async Task DetachOkAsync(ListingParty party, string path)
    {
        using var detach = await DetachAsync(party.Client, path);
        Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal(string.Empty, await detach.Content.ReadAsStringAsync());
    }

    private static AttachedStrategy LiveOf(IEnumerable<AttachedStrategy> rows) => Assert.Single(rows, r => r.DetachedAt is null);

    [Theory]
    [InlineData(NegotiationStatus.Open)]
    [InlineData(NegotiationStatus.Paused)]
    public async Task T63_11_OnAnOpenOrAPausedNegotiation_TheSidesDefaultCopy_TheNextVersion_ItApplies_TheOtherSideUntouched(NegotiationStatus status)
    {
        var (seller, buyer, _, negotiation) = await NegotiationAsync();
        var attached = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, """{"name":"TEST attached"}"""));
        var sellersBefore = (await SideRowsAsync(_factory, seller.Sub, negotiation)).Select(RowOf).ToList();
        if (status == NegotiationStatus.Paused)
            await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);

        await DetachOkAsync(buyer, OnNegotiation(negotiation));

        // The start's default copy (0, replaced), the attach (1, detached), the detach's default (2).
        var rows = await SideRowsAsync(_factory, buyer.Sub, negotiation);
        Assert.Equal([0u, 1u, 2u], rows.Select(r => r.Version).ToArray());
        Assert.Equal((attached.GetProperty("copyId").GetGuid(), AttachedStrategy.ReasonDetached), (rows[1].Id, rows[1].DetachReason));
        var given = LiveOf(rows);
        Assert.Equal((2u, StrategyDefaultKind.Platform, NegotiationTypes.Sale, StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit),
            (given.Version, given.DefaultKind, given.DefaultType, given.NotSet));
        Assert.Null(given.UpdatedAt);
        Assert.Equal(rows[1].DetachedAt, given.AttachedAt);

        // It is what applies to the buyer's side; the seller's side is as it was.
        var read = await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation));
        Assert.Equal(given.Id, read.GetProperty("attached").GetProperty("copyId").GetGuid());
        Assert.Equal(given.Id, read.GetProperty("applies").GetProperty("copyId").GetGuid());
        Assert.Equal("""{"kind":"platform","type":"sale"}""", read.GetProperty("attached").GetProperty("copiedFrom").GetProperty("default").GetRawText());
        Assert.Equal(sellersBefore, (await SideRowsAsync(_factory, seller.Sub, negotiation)).Select(RowOf).ToList());
        Assert.Equal(status, (await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation))).Status);
    }

    [Theory]
    [InlineData(NegotiationStatus.Agreed, false)]
    [InlineData(NegotiationStatus.Closed, false)]
    [InlineData(NegotiationStatus.Expired, false)]
    [InlineData(NegotiationStatus.Open, true)]
    public async Task T63_11_OnAnEndedOrASoftDeletedNegotiation_NoneMade_The204AsBuilt(NegotiationStatus status, bool softDeleted)
    {
        var (_, buyer, _, negotiation) = await NegotiationAsync();
        await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, """{"name":"TEST attached"}"""));
        if (status != NegotiationStatus.Open)
            await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, status);
        if (softDeleted)
            await NegotiationDealHelper.SoftDeleteNegotiationAsync(_factory, negotiation);

        await DetachOkAsync(buyer, OnNegotiation(negotiation));

        var rows = await SideRowsAsync(_factory, buyer.Sub, negotiation);
        Assert.Equal([0u, 1u], rows.Select(r => r.Version).ToArray());
        Assert.DoesNotContain(rows, r => r.DetachedAt is null);
        Assert.Equal(AttachedStrategy.ReasonDetached, rows[1].DetachReason);
    }

    [Fact]
    public async Task T63_11_ADetachOfADefaultCopy_GivesTheDefaultAgain_TheOwnOneIfMarkedSince()
    {
        var (_, buyer, _, negotiation) = await NegotiationAsync();
        var start = LiveOf(await SideRowsAsync(_factory, buyer.Sub, negotiation));
        Assert.Equal(StrategyDefaultKind.Platform, start.DefaultKind);

        // The platform's default copy detached: the platform's again, the next version.
        await DetachOkAsync(buyer, OnNegotiation(negotiation));
        var again = LiveOf(await SideRowsAsync(_factory, buyer.Sub, negotiation));
        Assert.NotEqual(start.Id, again.Id);
        Assert.Equal((1u, StrategyDefaultKind.Platform, start.SourceStrategyId), (again.Version, again.DefaultKind, again.SourceStrategyId));

        // Marked since: the detach gives the buyer's own default.
        var own = await CreateIdAsync(buyer.Client, """{"name":"TEST own default","strategyBody":"Start low.","guardrails":{"lowestValue":10,"highestValue":20,"currency":"USD","noLimit":["endTime"]}}""");
        using (var mark = await SendAsync(buyer.Client, HttpMethod.Put, $"/strategies/{own}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        await DetachOkAsync(buyer, OnNegotiation(negotiation));
        var mine = LiveOf(await SideRowsAsync(_factory, buyer.Sub, negotiation));
        Assert.Equal((2u, StrategyDefaultKind.Own, own, (string?)null, 0), (mine.Version, mine.DefaultKind, mine.SourceStrategyId, mine.DefaultType, mine.NotSet));
        Assert.Equal((10m, 20m, "USD", (DateTimeOffset?)null), (mine.LowestValue, mine.HighestValue, mine.Currency, mine.LatestEndAt));
        Assert.Equal(
            [AttachedStrategy.ReasonDetached, AttachedStrategy.ReasonDetached, null],
            (await SideRowsAsync(_factory, buyer.Sub, negotiation)).Select(r => r.DetachReason).ToArray());
    }

    [Fact]
    public async Task T63_11_AListingsDetach_Unchanged_NoDefaultOnTheListing_NorOnItsNegotiations()
    {
        var (seller, _, listing, negotiation) = await NegotiationAsync();
        var sellersOnNegotiation = (await SideRowsAsync(_factory, seller.Sub, negotiation)).Select(RowOf).ToList();
        await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, """{"name":"TEST on the listing"}"""));

        await DetachOkAsync(seller, OnListing(listing));

        var row = Assert.Single(await SideRowsAsync(_factory, seller.Sub, listing));
        Assert.Equal((AttachedStrategy.ReasonDetached, StrategyDefaultKind.None), (row.DetachReason, row.DefaultKind));
        Assert.Equal(sellersOnNegotiation, (await SideRowsAsync(_factory, seller.Sub, negotiation)).Select(RowOf).ToList());
    }
}
