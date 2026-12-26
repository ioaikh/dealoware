using System.Net;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-09 (E5.5, E6.7, task document 3.2): an accept that waits for its owner's approval stays waiting
/// while the owner is suspended: nobody can approve or reject it. It ends with its offer, as built, and
/// after the reinstatement the owner decides it. Runs on both databases; in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionWaitingAcceptTests : IClassFixture<WaitingAcceptHost>
{
    private readonly WaitingAcceptHost _host;

    public SuspensionWaitingAcceptTests(WaitingAcceptHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>A waiting accept of the owner's offer to the buyer, and a pass the buyer has in hand.</summary>
    private async Task<(Deal Deal, Guid Offer, Guid Waiting, string Pass)> WaitingAsync()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host);
        return (deal, offer, await WaitsOkAsync(deal.Buyer.Assistant, offer), await IssuePassAsync(_host, deal.Buyer.Sub, NewSession()));
    }

    /// <summary>Every way there is to decide it, or to see it, refused; and nothing of it changed.</summary>
    private async Task AssertNobodyDecidesAsync(Deal deal, Guid offer, Guid waiting, string pass)
    {
        var rows = await RowsAsync(_host, deal.Negotiation);
        foreach (var send in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => ApproveAsync(deal.Buyer.Client, waiting),
                     () => ApproveAsync(deal.Buyer.Client, waiting, "approve-" + TestIds.Letters(8)),
                     () => RejectAsync(deal.Buyer.Client, waiting),
                     () => deal.Buyer.Client.GetAsync($"/waiting-accepts/{waiting}"),
                     () => deal.Buyer.Client.GetAsync("/waiting-accepts"),
                     () => ListingTestHarness.AcceptAsync(deal.Buyer.Client, offer),
                     () => WithPassAsync(_host, pass, HttpMethod.Post, $"/waiting-accepts/{waiting}/approve"),
                     () => WithPassAsync(_host, pass, HttpMethod.Post, $"/waiting-accepts/{waiting}/reject"),
                     () => WithPassAsync(_host, pass, HttpMethod.Get, "/waiting-accepts"),
                 })
            await AssertSuspendedAsync(send());

        // Their assistant neither, and with no reason; the other party has no say in it, as built.
        await AssertSuspendedAsync(AcceptAsync(deal.Buyer, offer), reason: null);
        await AssertSuspendedAsync(ApproveAsync(deal.Buyer.Assistant, waiting), reason: null);
        using (var foreign = await ApproveAsync(deal.Owner.Client, waiting))
            await AssertNotFoundAsync(foreign);

        var row = await RowAsync(_host, waiting);
        Assert.Equal((WaitingAccept.Waiting, null, null), (row.Status, row.DecidedAt, row.DecidedVia));
        Assert.Equal(rows, await RowsAsync(_host, deal.Negotiation));
        Assert.Empty(await EventsAsync(_host, deal.Negotiation, EngineEvent.ApprovalAnswered));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T24_09_AWaitingAccept_CannotBeDecidedWhileSuspended_AndCanAfterTheReinstatement(bool approve)
    {
        var (deal, offer, waiting, pass) = await WaitingAsync();
        await SuspendAsync(_host, deal.Buyer.Sub);

        await AssertNobodyDecidesAsync(deal, offer, waiting, pass);
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));

        await ReinstateAsync(_host, deal.Buyer.Sub);
        Assert.Equal("waiting", await StatusOfAsync(deal.Buyer.Client, waiting));
        Assert.Contains(waiting, await ListWaitingAsync(deal.Buyer.Client));
        using (var decided = approve ? await ApproveAsync(deal.Buyer.Client, waiting) : await RejectAsync(deal.Buyer.Client, waiting))
            Assert.True(decided.StatusCode == HttpStatusCode.OK, $"{(int)decided.StatusCode} {await decided.Content.ReadAsStringAsync()}");
        Assert.Equal(approve ? WaitingAccept.Approved : WaitingAccept.Rejected, (await RowAsync(_host, waiting)).Status);
        Assert.Equal(approve ? OfferStatus.Accepted : OfferStatus.Open, await OfferStatusAsync(_host, offer));
        Assert.Equal(approve ? NegotiationStatus.Agreed : NegotiationStatus.Open, await NegotiationStatusAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T24_09_AWaitingAccept_EndsWithItsOffer_WhileItsOwnerIsSuspended()
    {
        var (deal, offer, waiting, pass) = await WaitingAsync();
        await SuspendAsync(_host, deal.Buyer.Sub);
        await ListingTestHarness.OkAsync(deal.Owner.Client.PostAsync($"/offers/{offer}/withdraw", null));

        await AssertNobodyDecidesAsync(deal, offer, waiting, pass);

        await ReinstateAsync(_host, deal.Buyer.Sub);
        Assert.Equal("ended", await StatusOfAsync(deal.Buyer.Client, waiting));
        Assert.DoesNotContain(waiting, await ListWaitingAsync(deal.Buyer.Client));
        using (var approve = await ApproveAsync(deal.Buyer.Client, waiting))
            await AssertConflictAsync(approve, NoLongerWaiting);
        using (var reject = await RejectAsync(deal.Buyer.Client, waiting))
            await AssertConflictAsync(reject, NoLongerWaiting);
    }

    /// <summary>The other side suspended: their offer still stands, the wait too, and the approval makes the deal (3.5).</summary>
    [Fact]
    public async Task T24_09_TheOwnerOfTheWait_CanApprove_WhileTheOtherSideIsSuspended()
    {
        var (deal, offer, waiting, _) = await WaitingAsync();
        await SuspendAsync(_host, deal.Owner.Sub);

        using (var approved = await ApproveAsync(deal.Buyer.Client, waiting))
        {
            var text = await approved.Content.ReadAsStringAsync();
            Assert.True(approved.StatusCode == HttpStatusCode.OK, $"{(int)approved.StatusCode} {text}");
            Assert.DoesNotContain(deal.Owner.ContactEmail, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(OfferStatus.Accepted, await OfferStatusAsync(_host, offer));
        Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
    }
}
