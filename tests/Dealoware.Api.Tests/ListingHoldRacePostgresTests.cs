using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-11 and T61-12 (task document 2.6, 2.9), the races on a listing's hold: an edit that puts the
/// listing on hold against an accept; two releases at once; a release against the owner's resume in
/// both orders. The listing's row settles each: whoever holds it first commits, the other is seen to
/// wait on it and then finds what the first one left. These need row locks, so they run on PostgreSQL
/// only (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingHoldRacePostgresTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private readonly FieldCheckHost _host;

    public ListingHoldRacePostgresTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    /// <summary>The owner's edit: <c>PUT /artifacts/{id}</c>.</summary>
    private static bool IsEdit(HttpContext context)
        => HttpMethods.IsPut(context.Request.Method) && context.Request.Path.StartsWithSegments("/artifacts");

    /// <summary>Waits, with the other's transaction open, until the request is seen to wait on its row.</summary>
    private async Task WaitsOnTheRowAsync(Task<HttpResponseMessage> request)
    {
        await WaitUntilARequestWaitsOnARowLockAsync(_host);
        Assert.False(request.IsCompleted);
    }

    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
        => Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");

    private async Task<ListingHold> OnlyHoldAsync(Guid listing) => Assert.Single(await HoldsAsync(_host, listing));

    // ---- A hold against an accept ----------------------------------------------------------------------

    [PostgresOnlyFact]
    public Task T61_11_TheHoldFirst_TheAcceptWaits_Then409() => HoldFirstAsync(repeatable: false);

    [PostgresOnlyFact]
    public Task T61_11_TheHoldFirst_OnARepeatableListing_TheAcceptWaits_Then409() => HoldFirstAsync(repeatable: true);

    /// <summary>The edit holds the listing's row: the accept waits, then sees the open hold: 409, nothing accepted.</summary>
    private async Task HoldFirstAsync(bool repeatable)
    {
        var deal = await OpenDealAsync(_host, repeatable);
        Task<HttpResponseMessage>? accepting = null;
        await using var host = WithEngineWriteHooks(_host, IsEdit, afterWrite: async () =>
        {
            accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            await WaitsOnTheRowAsync(accepting);
        });
        using var owner = ClientOf(host, deal.Owner);

        var edited = await HoldByEditAsync(_host, owner, deal.Listing, repeatable);
        Assert.Equal("Held", edited.GetProperty("status").GetString());

        Assert.NotNull(accepting);
        using (var refused = await accepting)
            await NegotiationStartHelper.AssertErrorAsync(refused, HttpStatusCode.Conflict, OfferEndpoints.ListingOnHold);
        Assert.Equal(OfferStatus.Open, (await OfferAsync(_host, deal.Offer)).Status);
        Assert.Equal(0, await AcceptGrantCountAsync(_host, deal.Offer));
        Assert.Null((await OnlyHoldAsync(deal.Listing)).EndedAt);
    }

    [PostgresOnlyFact]
    public Task T61_11_TheAcceptFirst_TheEditWaits_Then409_NoHold() => AcceptFirstAsync(repeatable: false);

    [PostgresOnlyFact]
    public Task T61_11_TheAcceptFirst_OnARepeatableListing_TheEditWaits_ThenHolds_TheDealStands() => AcceptFirstAsync(repeatable: true);

    /// <summary>
    /// The accept holds the listing's row: the edit waits. On a repeatable listing it then goes
    /// through and the listing is on hold, the deal standing; a single one is Reserved by then: 409,
    /// and no hold.
    /// </summary>
    private async Task AcceptFirstAsync(bool repeatable)
    {
        var deal = await OpenDealAsync(_host, repeatable);
        await SetChainAsync(_host, "location", "hold");
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithAcceptHooks(_host, beforeCommit: async () =>
        {
            editing = EditAsync(deal.Owner.Client, deal.Listing, WithLocation("by the mill", repeatable), Tag(0));
            await WaitsOnTheRowAsync(editing);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        Assert.NotNull(editing);
        using (var edit = await editing)
            await AssertStatusAsync(repeatable ? HttpStatusCode.OK : HttpStatusCode.Conflict, edit);
        Assert.Equal(OfferStatus.Accepted, (await OfferAsync(_host, deal.Offer)).Status);
        Assert.True(await AcceptGrantCountAsync(_host, deal.Offer) > 0);
        Assert.Equal(repeatable ? ListingStatus.Held : ListingStatus.Reserved, (await ListingAsync(_host, deal.Listing)).Status);
        Assert.Equal(repeatable ? 1 : 0, (await HoldsAsync(_host, deal.Listing)).Count);
    }

    // ---- The release -----------------------------------------------------------------------------------

    /// <summary>Two releases with the same token: one 200, one 409, one audit row, one event.</summary>
    [PostgresOnlyFact]
    public async Task T61_12_TwoReleasesAtOnce_OneWins()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await HoldByEditAsync(_host, owner.Client, listing);
        var version = (await ListingAsync(_host, listing)).Version;
        var session = await AdminSessionAsync(_host);
        var token = await AdminETagAsync(_host, session, listing);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithAdminAfterClaim(_host, async () =>
        {
            second = ReleaseAsync(_host, session, listing, token);
            await WaitsOnTheRowAsync(second);
        });

        using (var first = await ReleaseAsync(host, session, listing, token))
            await AssertStatusAsync(HttpStatusCode.OK, first);
        Assert.NotNull(second);
        using (var lost = await second)
            await AssertStatusAsync(HttpStatusCode.Conflict, lost);

        var stored = await ListingAsync(_host, listing);
        Assert.Equal((ListingStatus.Active, version + 1), (stored.Status, stored.Version));
        Assert.Equal(ListingHold.EndedByOperator, (await OnlyHoldAsync(listing)).EndedBy);
        Assert.Single((await EventsOfListingAsync(_host, listing)).Where(e => e.Type == EngineEvent.ListingReleased));
        Assert.Equal(1, await ReadAsync(_host, db => db.AdminAuditLog.CountAsync(a => a.EntityId == listing)));
    }

    private async Task<(ListingParty Owner, Guid Listing)> PausedOnHoldAsync()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await OkAsync(owner.Client.PostAsync($"/artifacts/{listing}/pause", null));
        await HoldByEditAsync(_host, owner.Client, listing);
        return (owner, listing);
    }

    /// <summary>
    /// The owner's resume holds the row: the release waits, then finds another version: 409. The
    /// listing is Held with its hold open, and the operator's next release makes it Active.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T61_12_TheResumeFirst_TheReleaseWaits_Then409_TheListingKeepsItsWayOut()
    {
        var (owner, listing) = await PausedOnHoldAsync();
        var session = await AdminSessionAsync(_host);
        var token = await AdminETagAsync(_host, session, listing);
        Task<HttpResponseMessage>? releasing = null;
        await using var host = WithEngineWriteHooks(_host, PostEndingWith("/resume"), afterWrite: async () =>
        {
            releasing = ReleaseAsync(_host, session, listing, token);
            await WaitsOnTheRowAsync(releasing);
        });
        using var resuming = ClientOf(host, owner);

        using (var resume = await resuming.PostAsync($"/artifacts/{listing}/resume", null))
        {
            await AssertStatusAsync(HttpStatusCode.OK, resume);
            Assert.Equal("Held", (await JsonAsync(resume)).GetProperty("status").GetString());
        }

        Assert.NotNull(releasing);
        using (var lost = await releasing)
            await AssertStatusAsync(HttpStatusCode.Conflict, lost);
        Assert.Equal(ListingStatus.Held, (await ListingAsync(_host, listing)).Status);
        Assert.Null((await OnlyHoldAsync(listing)).EndedAt);

        await ReleaseOkAsync(_host, listing);
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_host, listing)).Status);
    }

    /// <summary>
    /// The release holds the row: the resume waits, then finds another version: 409, still Paused
    /// with no hold; sent again it makes the listing Active. T23 (task document 3.9): its owner was
    /// told of the hold when it opened, and so is told of the release.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T61_12_TheReleaseFirst_TheResumeWaits_Then409_ThenActive()
    {
        var (owner, listing) = await PausedOnHoldAsync();
        var session = await AdminSessionAsync(_host);
        Task<HttpResponseMessage>? resuming = null;
        await using var host = WithAdminAfterClaim(_host, async () =>
        {
            resuming = owner.Client.PostAsync($"/artifacts/{listing}/resume", null);
            await WaitsOnTheRowAsync(resuming);
        });

        using (var release = await ReleaseAsync(host, session, listing, await AdminETagAsync(_host, session, listing)))
            await AssertStatusAsync(HttpStatusCode.OK, release);
        Assert.NotNull(resuming);
        using (var lost = await resuming)
            await AssertEngineWriteConflictAsync(lost);
        Assert.Equal(ListingStatus.Paused, (await ListingAsync(_host, listing)).Status);
        Assert.Equal(ListingHold.EndedByOperator, (await OnlyHoldAsync(listing)).EndedBy);

        await OkAsync(owner.Client.PostAsync($"/artifacts/{listing}/resume", null));
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_host, listing)).Status);
        Assert.Equal(
            [EngineEvent.ListingHeld, EngineEvent.ListingReleased],
            (await EventsOfListingAsync(_host, listing)).Select(e => e.Type));
    }
}
