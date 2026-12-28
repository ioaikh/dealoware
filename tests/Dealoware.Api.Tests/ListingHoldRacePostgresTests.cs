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
/// both orders; T23-25 and T23-29, the owner's edit against a release in both orders, and two edits at
/// once. The listing's row settles each: whoever holds it first commits, the other is seen to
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

    // ---- T23: what a release covers, and what a hold keeps ----------------------------------------------

    /// <summary>The hash of the listing's text as it is stored now.</summary>
    private async Task<string> StoredTextHashAsync(Guid listing)
        => ListingTextHash.Of(ListingContent.Of(await ReadAsync(_host, db => db.Artifacts.AsNoTracking()
            .Include(a => a.Entities).ThenInclude(e => e.Properties).Include(a => a.Values).SingleAsync(a => a.Id == listing))));

    private static string[] WordsOf(ListingHold hold) => hold.ReadFindings().Entries.Select(e => e.Word!).ToArray();

    /// <summary>A listing held for one word of the prohibited list.</summary>
    private async Task<(ListingParty Owner, Guid Listing)> HeldForAWordAsync()
    {
        var owner = await RegisterAsync(_host, "owner");
        var listing = (await CreateAsync(owner.Client, WithLocation("a rifle range"))).GetProperty("id").GetGuid();
        Assert.Equal(["rifle"], WordsOf(await OnlyHoldAsync(listing)));
        return (owner, listing);
    }

    /// <summary>The release holds the row: the owner's edit waits, then 409. The hash is of the text that was released, and the edit sent again is held for its own word.</summary>
    [PostgresOnlyFact]
    public async Task T23_25_TheReleaseFirst_TheEditWaits_Then409_TheHashIsOfTheReleasedText()
    {
        var (owner, listing) = await HeldForAWordAsync();
        var released = await StoredTextHashAsync(listing);
        var session = await AdminSessionAsync(_host);
        var version = (await ListingAsync(_host, listing)).Version;
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithAdminAfterClaim(_host, async () =>
        {
            editing = EditAsync(owner.Client, listing, WithLocation("a pistol range"), Tag(version));
            await WaitsOnTheRowAsync(editing);
        });

        using (var release = await ReleaseAsync(host, session, listing, await AdminETagAsync(_host, session, listing)))
            await AssertStatusAsync(HttpStatusCode.OK, release);
        Assert.NotNull(editing);
        using (var lost = await editing)
            await AssertStatusAsync(HttpStatusCode.Conflict, lost);

        var hold = await OnlyHoldAsync(listing);
        Assert.Equal((ListingHold.EndedByOperator, released), (hold.EndedBy, hold.ReleasedTextHash));
        Assert.Equal(released, await StoredTextHashAsync(listing));
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_host, listing)).Status);

        await EditOkAsync(owner.Client, listing, WithLocation("a pistol range"), version + 1);
        var holds = await HoldsAsync(_host, listing);
        Assert.Equal(["pistol"], WordsOf(Assert.Single(holds, h => h.EndedAt is null)));
        Assert.Equal(2, holds.Count);
    }

    /// <summary>The owner's edit holds the row: the release waits, then 409, and nothing is released; the next release covers the edited text.</summary>
    [PostgresOnlyFact]
    public async Task T23_25_TheEditFirst_TheReleaseWaits_Then409_TheNextReleaseCoversTheEditedText()
    {
        var (owner, listing) = await HeldForAWordAsync();
        var before = await StoredTextHashAsync(listing);
        var session = await AdminSessionAsync(_host);
        var token = await AdminETagAsync(_host, session, listing);
        var version = (await ListingAsync(_host, listing)).Version;
        Task<HttpResponseMessage>? releasing = null;
        await using var host = WithEngineWriteHooks(_host, IsEdit, afterWrite: async () =>
        {
            releasing = ReleaseAsync(_host, session, listing, token);
            await WaitsOnTheRowAsync(releasing);
        });
        using var editing = ClientOf(host, owner);

        await EditOkAsync(editing, listing, WithLocation("a pistol range"), version);
        Assert.NotNull(releasing);
        using (var lost = await releasing)
            await AssertStatusAsync(HttpStatusCode.Conflict, lost);
        var hold = await OnlyHoldAsync(listing);
        Assert.Equal((null, null), (hold.EndedAt, hold.ReleasedTextHash));
        Assert.Equal(["pistol"], WordsOf(hold));

        await ReleaseOkAsync(_host, listing);
        var after = await StoredTextHashAsync(listing);
        Assert.NotEqual(before, after);
        Assert.Equal(after, (await OnlyHoldAsync(listing)).ReleasedTextHash);
    }

    /// <summary>Two edits of one version with a word each: the second waits, then 409; the hold names the stored text's word alone.</summary>
    [PostgresOnlyFact]
    public async Task T23_29_TwoEditsAtOnce_OneWins_AndTheHoldHasItsFindingsAlone()
    {
        var (owner, listing) = await HeldForAWordAsync();
        var version = (await ListingAsync(_host, listing)).Version;
        Task<HttpResponseMessage>? second = null;
        await using var host = WithEngineWriteHooks(_host, IsEdit, afterWrite: async () =>
        {
            second = EditAsync(owner.Client, listing, WithLocation("a shotgun range"), Tag(version));
            await WaitsOnTheRowAsync(second);
        });
        using var first = ClientOf(host, owner);

        await EditOkAsync(first, listing, WithLocation("a pistol range"), version);
        Assert.NotNull(second);
        using (var lost = await second)
            await AssertStatusAsync(HttpStatusCode.Conflict, lost);
        Assert.Equal(["pistol"], WordsOf(await OnlyHoldAsync(listing)));
        Assert.Equal(version + 1, (await ListingAsync(_host, listing)).Version);

        await EditOkAsync(owner.Client, listing, WithLocation("a shotgun range"), version + 1);
        Assert.Equal(["shotgun"], WordsOf(await OnlyHoldAsync(listing)));
        Assert.Single((await EventsOfListingAsync(_host, listing)).Where(e => e.Type == EngineEvent.ListingHeld));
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
