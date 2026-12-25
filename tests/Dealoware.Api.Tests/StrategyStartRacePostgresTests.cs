using System.Globalization;
using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62a (task document 2.8, "The races"): the start copy and the fill against the writes they
/// race with. A start against an attach, an edit and a detach of the listing's copy, both orders
/// and together: the start copy is exactly one committed state of the listing copy, or none. A
/// start against the operator's owner move, both orders: the new owner's copy (or none), never the
/// old owner's; or the move refused. The fill against an attach and a detach on the same
/// negotiation, both orders: at most one live seller copy, a copy after a detach first. The fill
/// against an attach (a replace), an edit and a detach of the listing's copy, both orders: one
/// committed state, or none.
/// No deadlock and no lost answer. These need row locks, so they run on PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs this class by its name.
/// "First" means it holds its rows inside its transaction when the other starts, and the other is
/// seen to wait on them. T62-17. T62b: a start naming an original against its delete and its
/// edit, both orders and together, and ten starts by ten buyers on one listing at once (T62-18).
/// </summary>
[Collection("WebAppTests")]
public partial class StrategyStartRacePostgresTests
{
    private const int Rounds = 3;

    private const string Before = """{"name":"TEST before","strategyBody":"Before.","guardrails":{"maxRounds":3,"stricterAfterDeal":true}}""";

    private const string After = """{"name":"TEST after","strategyBody":"After.","guardrails":{"maxRounds":7}}""";

    private const string EditToAfter = """{"name":"TEST after","strategyBody":"After.","guardrails":{"maxRounds":7,"stricterAfterDeal":false}}""";

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyStartRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The three writes of the listing's copy a start or a fill races with.</summary>
    public enum Change
    {
        /// <summary>Attach an original where the seller has no listing copy.</summary>
        Attach,

        /// <summary>Edit the seller's listing copy.</summary>
        Edit,

        /// <summary>Attach another original where the seller has a listing copy: the old one replaced, a new one made, in one write.</summary>
        Replace,

        /// <summary>Detach the seller's listing copy.</summary>
        Detach
    }

    private sealed record Setup(ListingParty Seller, ListingParty Buyer, Guid Listing, Guid After);

    /// <summary>A seller's listing, a buyer, and the seller's "after" original; the listing copy made from "before", except for the attach.</summary>
    private async Task<Setup> SetUpAsync(Change change)
    {
        var seller = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-seller");
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var after = await CreateIdAsync(seller.Client, After);
        if (change != Change.Attach)
            await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, Before));
        return new Setup(seller, buyer, listing, after);
    }

    private static Task<HttpResponseMessage> SendChangeAsync(HttpClient seller, Setup setup, Change change) => change switch
    {
        Change.Attach or Change.Replace => AttachAsync(seller, OnListing(setup.Listing), setup.After),
        Change.Edit => EditCopyAsync(seller, OnListing(setup.Listing), EditToAfter),
        _ => DetachAsync(seller, OnListing(setup.Listing))
    };

    private static async Task AssertChangeDoneAsync(HttpResponseMessage response, Change change)
    {
        var text = await response.Content.ReadAsStringAsync();
        var expected = change == Change.Detach ? HttpStatusCode.NoContent : HttpStatusCode.OK;
        Assert.True(response.StatusCode == expected, $"{change}: {(int)response.StatusCode} {text}");
    }

    /// <summary>A copy's content: its name, body and guardrails.</summary>
    private static string Content(AttachedStrategy a) => $"{a.Name}|{a.StrategyBody}|{a.Guardrails}";

    /// <summary>The seller's listing copy rows, oldest first: the states the listing copy went through.</summary>
    private Task<List<AttachedStrategy>> ListingRowsAsync(Setup setup) => SideRowsAsync(_factory, setup.Seller.Sub, setup.Listing);

    /// <summary>
    /// The start copy, given whether the change committed before the start read the listing copy:
    /// the "before" content from the listing copy of that time, the "after" content from the copy
    /// the change left, or none (no copy before an attach, none after a detach). After a replace
    /// first, the new listing copy; before it, the old one. T63 (task document 2.2, T63-28): where
    /// the start finds no listing copy it gives the seller's side its default copy, the platform's
    /// (the seller marked none), so with <paramref name="byTheStart"/> "none" is that default copy
    /// alone. T62's fill (<paramref name="byTheStart"/> false) gives no default: none is no row.
    /// </summary>
    private async Task AssertStartCopyAsync(Setup setup, Guid negotiation, Change change, bool changeFirst, bool byTheStart = true)
    {
        var listingRows = await ListingRowsAsync(setup);
        var startRows = await SideRowsAsync(_factory, setup.Seller.Sub, negotiation);
        var expectNone = change == Change.Attach ? !changeFirst : change == Change.Detach && changeFirst;
        if (expectNone)
        {
            if (byTheStart)
                AssertOnlyThePlatformDefault(startRows);
            else
                Assert.Empty(startRows);
            return;
        }

        var start = Assert.Single(startRows);
        Assert.Null(start.DetachedAt);
        Assert.Equal(StrategyDefaultKind.None, start.DefaultKind);
        var name = changeFirst && change != Change.Detach ? "TEST after" : "TEST before";
        Assert.Equal(name, start.Name);
        // The listing copy it came from held that very content when it was read.
        var source = Assert.Single(listingRows, r => r.Id == start.SourceCopyId);
        if (change == Change.Edit && !changeFirst)
        {
            Assert.Equal("TEST after", source.Name);
            Assert.Equal("Before.", start.StrategyBody);
            Assert.Equal(3, start.MaxRounds);
        }
        else
        {
            Assert.Equal(Content(source), Content(start));
        }
    }

    /// <summary>
    /// T63 (task document 2.2, 2.12): the side's only copy row is a live default copy, the
    /// platform's (its source the platform default's row, its type named), made from no listing
    /// copy.
    /// </summary>
    private static void AssertOnlyThePlatformDefault(List<AttachedStrategy> rows)
    {
        var given = Assert.Single(rows);
        Assert.Equal(
            (StrategyDefaultKind.Platform, (Guid?)null, (DateTimeOffset?)null),
            (given.DefaultKind, given.SourceCopyId, given.DetachedAt));
        Assert.NotNull(given.DefaultType);
    }

    /// <summary>
    /// T63 (task document 2.12): the seller's copy on the negotiation detached, then the default
    /// copy the detach gave, at the next version. (The start's own default copy, replaced by the
    /// set-up's attach, was taken out of the store with the marker, so the versions start at 1.)
    /// </summary>
    private static void AssertDetachedThenTheDefault(List<AttachedStrategy> rows)
    {
        Assert.Equal([AttachedStrategy.ReasonDetached, null], rows.Select(r => r.DetachReason).ToArray());
        Assert.Equal((StrategyDefaultKind.None, rows[0].Version + 1), (rows[0].DefaultKind, rows[1].Version));
        AssertOnlyThePlatformDefault([rows[1]]);
    }

    private static Func<HttpContext, bool> IsStart
        => context => HttpMethods.IsPost(context.Request.Method) && context.Request.Path.Value == "/negotiations";

    private static Func<HttpContext, bool> IsStrategyWrite
        => context => !HttpMethods.IsGet(context.Request.Method)
                      && context.Request.Path.Value!.EndsWith("/strategy", StringComparison.Ordinal);

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage start)
    {
        var text = await start.Content.ReadAsStringAsync();
        Assert.True(start.StatusCode == HttpStatusCode.Created, $"start: {(int)start.StatusCode} {text}");
        return System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    // ---- A start against a write of the listing's copy ------------------------------------------

    /// <summary>
    /// The change holds the listing row (and its own) inside its transaction when the start
    /// begins; the start waits at its claim of the listing row, then reads the changed copy.
    /// </summary>
    private async Task ChangeFirstThenStartAsync(Change change)
    {
        var setup = await SetUpAsync(change);
        Task<HttpResponseMessage>? start = null;
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStrategyWrite, afterWrite: async () =>
        {
            start = NegotiationStartHelper.StartAsync(setup.Buyer.Client, setup.Listing);
            await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, ListingTestHarness.ListingRowClaim);
            Assert.False(start.IsCompleted);
        });
        using var seller = ListingTestHarness.ClientOf(host, setup.Seller);

        using (var changed = await SendChangeAsync(seller, setup, change))
            await AssertChangeDoneAsync(changed, change);
        Assert.NotNull(start);
        using var started = await start;
        await AssertStartCopyAsync(setup, await CreatedIdAsync(started), change, changeFirst: true);
    }

    /// <summary>
    /// The start holds the listing row, its copy read and added, when the change begins; the change
    /// waits at its hold of the listing row, then changes the listing copy only.
    /// </summary>
    private async Task StartFirstThenChangeAsync(Change change)
    {
        var setup = await SetUpAsync(change);
        Task<HttpResponseMessage>? changing = null;
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStart, afterWrite: async () =>
        {
            changing = SendChangeAsync(setup.Seller.Client, setup, change);
            await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, ListingTestHarness.ListingRowClaim);
            Assert.False(changing.IsCompleted);
        });
        using var buyer = ListingTestHarness.ClientOf(host, setup.Buyer);

        using var started = await NegotiationStartHelper.StartAsync(buyer, setup.Listing);
        var negotiation = await CreatedIdAsync(started);
        Assert.NotNull(changing);
        using (var changed = await changing)
            await AssertChangeDoneAsync(changed, change);
        await AssertStartCopyAsync(setup, negotiation, change, changeFirst: false);
    }

    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_AStartAgainstTheListingCopysAttach_EditAndDetach_TheChangeFirst_TheStartCopiesTheChangedState()
    {
        foreach (var change in Enum.GetValues<Change>())
            await ChangeFirstThenStartAsync(change);
    }

    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_AStartAgainstTheListingCopysAttach_EditAndDetach_TheStartFirst_TheStartCopiesTheStateBefore()
    {
        foreach (var change in Enum.GetValues<Change>())
            await StartFirstThenChangeAsync(change);
    }

    /// <summary>
    /// The start and the change sent together, several times over: both answered, and the start
    /// copy is one of the two committed states as a whole. Which one is read from the start copy
    /// itself; the ordered tests carry the claim that it follows the order of the commits.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T62_17_AStartAndTheListingCopysAttach_EditOrDetach_Together_OneStateOrTheOther()
    {
        foreach (var change in Enum.GetValues<Change>())
        {
            for (var round = 0; round < Rounds; round++)
            {
                var setup = await SetUpAsync(change);
                var answers = await Task.WhenAll(
                    Task.Run(() => SendChangeAsync(setup.Seller.Client, setup, change)),
                    Task.Run(() => NegotiationStartHelper.StartAsync(setup.Buyer.Client, setup.Listing)));
                try
                {
                    await AssertChangeDoneAsync(answers[0], change);
                    var negotiation = await CreatedIdAsync(answers[1]);
                    // T63: where the start found no listing copy, the seller's side holds its
                    // default copy instead (task document 2.2).
                    var start = Assert.Single(await SideRowsAsync(_factory, setup.Seller.Sub, negotiation));
                    var changeFirst = change switch
                    {
                        Change.Attach => start.DefaultKind == StrategyDefaultKind.None,
                        Change.Detach => start.DefaultKind != StrategyDefaultKind.None,
                        _ => start.Name == "TEST after"
                    };
                    await AssertStartCopyAsync(setup, negotiation, change, changeFirst);
                }
                finally
                {
                    foreach (var answer in answers)
                        answer.Dispose();
                }
            }
        }
    }

    // ---- A start against the operator's owner move -----------------------------------------------

    // The move first: it holds the listing row when the start begins; the start waits at its claim,
    // then reads the new owner, who has no listing copy yet: no start copy, and never the old
    // owner's (detached by the move). T63 (task document 2.2): the new owner's side gets its
    // default copy, the platform's, instead.
    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_TheOwnerMoveFirst_TheStartWaits_ThenCopiesNothingOfTheOldOwners()
    {
        var setup = await SetUpAsync(Change.Edit);
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        Task<HttpResponseMessage>? start = null;
        await using var host = NegotiationDealHelper.WithAdminAfterClaim(_factory, async () =>
        {
            start = NegotiationStartHelper.StartAsync(setup.Buyer.Client, setup.Listing);
            await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, ListingTestHarness.ListingRowClaim);
            Assert.False(start.IsCompleted);
        });

        using (var move = await NegotiationDealHelper.OwnerMoveAsync(host, setup.Listing, newOwner.Sub, session))
            Assert.True(move.StatusCode == HttpStatusCode.OK, $"move: {(int)move.StatusCode} {await move.Content.ReadAsStringAsync()}");
        Assert.NotNull(start);
        using var started = await start;
        var negotiation = await CreatedIdAsync(started);

        var stored = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));
        Assert.Contains(newOwner.Sub, new[] { stored.PartyAParticipantId, stored.PartyBParticipantId });
        Assert.True(stored.StrategyCopiedAtStart);
        Assert.Empty(await SideRowsAsync(_factory, setup.Seller.Sub, negotiation));
        AssertOnlyThePlatformDefault(await SideRowsAsync(_factory, newOwner.Sub, negotiation));
        Assert.Equal(AttachedStrategy.ReasonOwnerMoved, Assert.Single(await ListingRowsAsync(setup)).DetachReason);
    }

    // The start first: it holds the listing row, the old owner's copy read and copied, when the move
    // begins; the move waits, then finds an Open negotiation and is refused. The old owner keeps
    // the listing and its copy.
    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_TheStartFirst_TheOwnerMoveWaits_ThenIsRefused_TheStartCopyIsTheOwners()
    {
        var setup = await SetUpAsync(Change.Edit);
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        Task<HttpResponseMessage>? move = null;
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStart, afterWrite: async () =>
        {
            move = NegotiationDealHelper.OwnerMoveAsync(_factory, setup.Listing, newOwner.Sub, session);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(move.IsCompleted);
        });
        using var buyer = ListingTestHarness.ClientOf(host, setup.Buyer);

        using var started = await NegotiationStartHelper.StartAsync(buyer, setup.Listing);
        var negotiation = await CreatedIdAsync(started);
        Assert.NotNull(move);
        // The start's claim sets the listing's version to itself, so the move's edit token still
        // matches: it is refused for the Open negotiation (decision 91).
        using (var refused = await move)
            await NegotiationDealHelper.AssertOwnerMoveRefusedAsync(refused, NegotiationDealHelper.OwnerMoveOneLive);

        Assert.Equal(setup.Seller.Sub, (await ListingTestHarness.ListingAsync(_factory, setup.Listing)).OwnerParticipantId);
        var listingCopy = Assert.Single(await ListingRowsAsync(setup));
        Assert.Null(listingCopy.DetachedAt);
        var start = Assert.Single(await SideRowsAsync(_factory, setup.Seller.Sub, negotiation));
        Assert.Equal((listingCopy.Id, Content(listingCopy)), (start.SourceCopyId!.Value, Content(start)));
    }

    // ---- The fill against a write on the negotiation or of the listing's copy ----------------------

    /// <summary>
    /// A negotiation as a release before T62 left it: started with no listing copy, the seller's
    /// listing copy ("before") attached afterwards, the marker false; and, when
    /// <paramref name="withNegotiationCopy"/>, a live copy of the seller's on the negotiation.
    /// Nothing else in the store is due when it returns.
    /// </summary>
    private async Task<(Setup Setup, Guid Negotiation)> UnfilledAsync(bool withNegotiationCopy)
    {
        await RunFillAsync();
        var setup = await SetUpAsync(Change.Attach);
        var negotiation = await NegotiationStartHelper.StartIdAsync(setup.Buyer.Client, setup.Listing);
        if (withNegotiationCopy)
            await AttachOkAsync(setup.Seller.Client, OnNegotiation(negotiation), await CreateIdAsync(setup.Seller.Client));
        await AttachOkAsync(setup.Seller.Client, OnListing(setup.Listing), await CreateIdAsync(setup.Seller.Client, Before));
        await UnmarkAsync(_factory, negotiation);
        return (setup, negotiation);
    }

    private async Task<StrategyFillResult> RunFillAsync(ListingSearchHookInterceptor? hook = null)
    {
        using var scope = _factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<DealowareDbContext>>();
        if (hook is not null)
            options = new DbContextOptionsBuilder<DealowareDbContext>(options).AddInterceptors(hook).Options;
        await using var db = new DealowareDbContext(options);
        return await StrategyFill.RunAsync(db);
    }

    /// <summary>
    /// A hook on the fill's first read of the copies, which comes after both its holds (the listing
    /// row, then the negotiation's by the marker's update): <paramref name="other"/> is sent then
    /// and seen to wait on a row the fill holds.
    /// </summary>
    private ListingSearchHookInterceptor FillHeld(Func<Task<HttpResponseMessage>> other, Action<Task<HttpResponseMessage>> sent)
    {
        var once = 0;
        var hook = new ListingSearchHookInterceptor { Marker = "FROM \"AttachedStrategies\"" };
        hook.Hook = async _ =>
        {
            if (Interlocked.Exchange(ref once, 1) == 1)
                return;
            var sending = other();
            sent(sending);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(sending.IsCompleted);
        };
        return hook;
    }

    /// <summary>The write holds its rows when the fill begins; the fill is seen to wait on one of them.</summary>
    private WebApplicationFactory<Program> WriteHeld(Func<Task<StrategyFillResult>> fill, Action<Task<StrategyFillResult>> started)
        => NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStrategyWrite, afterWrite: async () =>
        {
            var running = Task.Run(fill);
            started(running);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(running.IsCompleted);
        });

    // An attach on the negotiation first: the fill waits, then finds the seller's live copy and
    // makes none. The fill first: it makes the start copy; the attach waits, then replaces it.
    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_TheFillAgainstAnAttachOnTheNegotiation_BothOrders_AtMostOneLiveSellerCopy()
    {
        // The attach first.
        {
            var (setup, negotiation) = await UnfilledAsync(withNegotiationCopy: false);
            var original = await CreateIdAsync(setup.Seller.Client);
            Task<StrategyFillResult>? fill = null;
            await using (var host = WriteHeld(() => RunFillAsync(), t => fill = t))
            {
                using var seller = ListingTestHarness.ClientOf(host, setup.Seller);
                await AttachOkAsync(seller, OnNegotiation(negotiation), original);
            }

            Assert.NotNull(fill);
            Assert.Equal(new StrategyFillResult(1, 0), await fill);
            var rows = await SideRowsAsync(_factory, setup.Seller.Sub, negotiation);
            Assert.Equal((original, (DateTimeOffset?)null, (Guid?)null), (Assert.Single(rows).SourceStrategyId, rows[0].DetachedAt, rows[0].SourceCopyId));
            Assert.True(await MarkedAsync(_factory, negotiation));
        }

        // The fill first.
        {
            var (setup, negotiation) = await UnfilledAsync(withNegotiationCopy: false);
            var original = await CreateIdAsync(setup.Seller.Client);
            Task<HttpResponseMessage>? attach = null;
            var hook = FillHeld(() => AttachAsync(setup.Seller.Client, OnNegotiation(negotiation), original), t => attach = t);

            Assert.Equal(new StrategyFillResult(1, 1), await RunFillAsync(hook));
            Assert.NotNull(attach);
            using (var attached = await attach)
                await JsonOfAsync(attached, HttpStatusCode.OK);
            var rows = await SideRowsAsync(_factory, setup.Seller.Sub, negotiation);
            Assert.Equal(2, rows.Count);
            Assert.Equal((0u, AttachedStrategy.ReasonReplaced), (rows[0].Version, rows[0].DetachReason));
            Assert.NotNull(rows[0].SourceCopyId);
            Assert.Equal((1u, original, (DateTimeOffset?)null), (rows[1].Version, rows[1].SourceStrategyId, rows[1].DetachedAt));
        }
    }

    // A detach on the negotiation first: the fill waits, then copies the listing copy at the next
    // version. The fill first: it finds the live copy and makes none; the detach waits, then
    // detaches it, leaving none. T63 (task document 2.12, 2.15, T63-28): a detach on the Open
    // negotiation gives the side its default copy, so there is a live copy after it either way:
    // the detach first, the fill then finds the default copy and makes none; the fill first, the
    // detach then leaves the default copy.
    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_TheFillAgainstADetachOnTheNegotiation_BothOrders_ACopyAfterADetachFirst()
    {
        // The detach first.
        {
            var (setup, negotiation) = await UnfilledAsync(withNegotiationCopy: true);
            Task<StrategyFillResult>? fill = null;
            await using (var host = WriteHeld(() => RunFillAsync(), t => fill = t))
            {
                using var seller = ListingTestHarness.ClientOf(host, setup.Seller);
                using var detach = await DetachAsync(seller, OnNegotiation(negotiation));
                Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
            }

            Assert.NotNull(fill);
            Assert.Equal(new StrategyFillResult(1, 0), await fill);
            var rows = await SideRowsAsync(_factory, setup.Seller.Sub, negotiation);
            AssertDetachedThenTheDefault(rows);
            Assert.True(await MarkedAsync(_factory, negotiation));
        }

        // The fill first.
        {
            var (setup, negotiation) = await UnfilledAsync(withNegotiationCopy: true);
            Task<HttpResponseMessage>? detach = null;
            var hook = FillHeld(() => DetachAsync(setup.Seller.Client, OnNegotiation(negotiation)), t => detach = t);

            Assert.Equal(new StrategyFillResult(1, 0), await RunFillAsync(hook));
            Assert.NotNull(detach);
            using (var detached = await detach)
                Assert.Equal(HttpStatusCode.NoContent, detached.StatusCode);
            var rows = await SideRowsAsync(_factory, setup.Seller.Sub, negotiation);
            AssertDetachedThenTheDefault(rows);
            Assert.True(await MarkedAsync(_factory, negotiation));
        }
    }

    // A replace, an edit or a detach of the listing's copy first: the fill waits at its hold of the
    // listing row, then copies the new or edited state, or makes none. The fill first: it copies
    // the state before; the change waits, then changes the listing copy only.
    [PostgresOnlyFact]
    public async Task T62_17_PostgresOrdered_TheFillAgainstAReplaceAnEditAndADetachOfTheListingCopy_BothOrders_OneCommittedStateOrNone()
    {
        foreach (var change in new[] { Change.Replace, Change.Edit, Change.Detach })
        {
            // The change first.
            {
                var (setup, negotiation) = await UnfilledAsync(withNegotiationCopy: false);
                Task<StrategyFillResult>? fill = null;
                await using (var host = WriteHeld(() => RunFillAsync(), t => fill = t))
                {
                    using var seller = ListingTestHarness.ClientOf(host, setup.Seller);
                    using var changed = await SendChangeAsync(seller, setup, change);
                    await AssertChangeDoneAsync(changed, change);
                }

                Assert.NotNull(fill);
                Assert.Equal(new StrategyFillResult(1, change == Change.Detach ? 0 : 1), await fill);
                await AssertStartCopyAsync(setup, negotiation, change, changeFirst: true, byTheStart: false);
            }

            // The fill first.
            {
                var (setup, negotiation) = await UnfilledAsync(withNegotiationCopy: false);
                Task<HttpResponseMessage>? changing = null;
                var hook = FillHeld(() => SendChangeAsync(setup.Seller.Client, setup, change), t => changing = t);

                Assert.Equal(new StrategyFillResult(1, 1), await RunFillAsync(hook));
                Assert.NotNull(changing);
                using (var changed = await changing)
                    await AssertChangeDoneAsync(changed, change);
                await AssertStartCopyAsync(setup, negotiation, change, changeFirst: false, byTheStart: false);
            }
        }
    }

    // ---- T62-32: the profile defaults' writes ------------------------------------------------------

    /// <summary>The start of every write of the profile defaults row, as PostgreSQL shows it.</summary>
    private const string DefaultsWrite = "INSERT INTO \"ParticipantStrategyDefaults\"";

    private const string DefaultsRoute = "/profile/strategy-defaults";

    private static Func<HttpContext, bool> IsDefaultsPut
        => context => HttpMethods.IsPut(context.Request.Method) && context.Request.Path.Value == DefaultsRoute;

    /// <summary>
    /// A participant with two listings and two originals with no defaults (two, so two assignments
    /// do not queue on one original's hold, which comes before the defaults are read); no profile
    /// defaults yet.
    /// </summary>
    private async Task<(ListingParty Owner, Guid First, Guid Second, Guid Bare, Guid OtherBare)> DefaultsSetUpAsync()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-owner");
        var first = await ListingTestHarness.CreateIdAsync(owner.Client);
        var second = await ListingTestHarness.CreateIdAsync(owner.Client);
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        var otherBare = await CreateIdAsync(owner.Client, """{"name":"TEST none either"}""");
        return (owner, first, second, bare, otherBare);
    }

    /// <summary>An assignment on the listing that saves its parameters to the profile.</summary>
    private static Task<HttpResponseMessage> SavingAsync(HttpClient client, Guid listing, Guid strategy, object parameters)
        => SendAsync(client, HttpMethod.Put, OnListing(listing),
            System.Text.Json.JsonSerializer.Serialize(new { strategyId = strategy, parameters, saveAsMyDefaults = true }));

    private static Task<HttpResponseMessage> DefaultsPutAsync(HttpClient client, object body)
        => SendAsync(client, HttpMethod.Put, DefaultsRoute, System.Text.Json.JsonSerializer.Serialize(body));

    private Task<ParticipantStrategyDefaults?> DefaultsRowAsync(string sub)
        => ReadAsync(_factory, db => (
                from d in db.ParticipantStrategyDefaults.AsNoTracking()
                join p in db.Participants on d.ParticipantId equals p.Id
                where p.Sub == sub
                select d)
            .SingleOrDefaultAsync());

    private static string Values(ParticipantStrategyDefaults row)
        => string.Join('|',
            row.EndsAfterMinutes?.ToString(CultureInfo.InvariantCulture),
            row.LowestValue?.ToString("0.00", CultureInfo.InvariantCulture),
            row.HighestValue?.ToString("0.00", CultureInfo.InvariantCulture),
            row.Currency,
            row.NoLimit.ToString(CultureInfo.InvariantCulture),
            row.Version.ToString(CultureInfo.InvariantCulture));

    /// <summary>The 200 answer's <c>defaultsNotSaved</c>; null when it is left out.</summary>
    private static async Task<string?> NotSavedAsync(HttpResponseMessage response)
        => (await JsonOfAsync(response, HttpStatusCode.OK)).TryGetProperty("defaultsNotSaved", out var text) ? text.GetString() : null;

    private static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode expected, string what)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{what}: {(int)response.StatusCode} {text}");
    }

    /// <summary>The assignment's parameters: the end time and "no limit" for both prices, all saved on a first write.</summary>
    private static readonly object SavedEnd = new { endsAfterMinutes = 30, noLimit = new[] { "lowestValue", "highestValue" } };

    // The assignment first: it holds the defaults row (its first write) when the PUT begins; the PUT
    // waits at its write of the row, then is refused for the version it read (none, 0), or, with no
    // version, replaces the whole set: the last write wins.
    [PostgresOnlyFact]
    public async Task T62_32_PostgresOrdered_AnAssignmentsSaveFirst_ThenAPut_RefusedForItsVersion_OrTheLastWrite()
    {
        foreach (var withVersion in new[] { true, false })
        {
            var (owner, listing, _, bare, _) = await DefaultsSetUpAsync();
            object body = withVersion ? new { lowestValue = 10, currency = "USD", version = 0 } : new { lowestValue = 10, currency = "USD" };
            Task<HttpResponseMessage>? put = null;
            await using (var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStrategyWrite, afterWrite: async () =>
                         {
                             put = DefaultsPutAsync(owner.Client, body);
                             await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, DefaultsWrite);
                             Assert.False(put.IsCompleted);
                         }))
            {
                using var client = ListingTestHarness.ClientOf(host, owner);
                using var saved = await SavingAsync(client, listing, bare, SavedEnd);
                await AssertStatusAsync(saved, HttpStatusCode.OK, "assignment");
            }

            Assert.NotNull(put);
            using var answered = await put;
            var row = (await DefaultsRowAsync(owner.Sub))!;
            if (withVersion)
            {
                await AssertErrorAsync(answered, HttpStatusCode.Conflict, StrategyDefaultsEndpoints.ChangedByAnother, 1u);
                Assert.Equal("30||||6|1", Values(row));
            }
            else
            {
                await AssertStatusAsync(answered, HttpStatusCode.OK, "put");
                Assert.Equal("|10.00||USD|0|2", Values(row));
            }
        }
    }

    // The PUT first: it holds the row when the assignment begins; the assignment, which read the
    // defaults as committed (none), waits at its save; its save is conditional on the version it
    // read (none), so once the PUT commits it writes nothing: the assignment is made, its answer
    // says why, and the row is the PUT's.
    [PostgresOnlyFact]
    public async Task T62_32_PostgresOrdered_APutFirst_ThenAnAssignmentsSave_WhichFindsTheRowChanged_NothingSaved()
    {
        var (owner, listing, _, bare, _) = await DefaultsSetUpAsync();
        Task<HttpResponseMessage>? saving = null;
        await using (var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsDefaultsPut, afterWrite: async () =>
                     {
                         saving = SavingAsync(owner.Client, listing, bare, SavedEnd);
                         await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, DefaultsWrite);
                         Assert.False(saving.IsCompleted);
                     }))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            using var put = await DefaultsPutAsync(client, new { lowestValue = 10, currency = "USD", version = 0 });
            await AssertStatusAsync(put, HttpStatusCode.OK, "put");
        }

        Assert.NotNull(saving);
        using (var saved = await saving)
            Assert.Equal(StrategyParameters.DefaultsChanged, await NotSavedAsync(saved));
        Assert.Equal("|10.00||USD|0|1", Values((await DefaultsRowAsync(owner.Sub))!));
    }

    // Two assignments that both save, on two listings: the second, which read none, waits at its
    // write of the row; once the first commits, its save, conditional on the version it read,
    // writes nothing: it is made, its answer says why, and the row is the first's.
    [PostgresOnlyFact]
    public async Task T62_32_PostgresOrdered_TwoAssignmentsThatBothSave_TheSecondFindsTheRowChanged_NothingSaved()
    {
        var (owner, first, second, bare, otherBare) = await DefaultsSetUpAsync();
        Task<HttpResponseMessage>? later = null;
        await using (var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStrategyWrite, afterWrite: async () =>
                     {
                         later = SavingAsync(owner.Client, second, otherBare, new { endsAfterMinutes = 45, highestValue = 100, currency = "EUR", noLimit = new[] { "lowestValue" } });
                         await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, DefaultsWrite);
                         Assert.False(later.IsCompleted);
                     }))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            using var saved = await SavingAsync(client, first, bare, SavedEnd);
            await AssertStatusAsync(saved, HttpStatusCode.OK, "first assignment");
        }

        Assert.NotNull(later);
        using (var saved = await later)
            Assert.Equal(StrategyParameters.DefaultsChanged, await NotSavedAsync(saved));
        Assert.Equal("30||||6|1", Values((await DefaultsRowAsync(owner.Sub))!));
    }

    // Sent together, several times over: both answered, no deadlock, the row one of the two orders.
    [PostgresOnlyFact]
    public async Task T62_32_AnAssignmentAndAPut_AndTwoAssignments_Together_BothAnswered_OneOrderOrTheOther()
    {
        for (var round = 0; round < Rounds; round++)
        {
            {
                var (owner, listing, _, bare, _) = await DefaultsSetUpAsync();
                var answers = await Task.WhenAll(
                    Task.Run(() => SavingAsync(owner.Client, listing, bare, SavedEnd)),
                    Task.Run(() => DefaultsPutAsync(owner.Client, new { lowestValue = 10, currency = "USD" })));
                try
                {
                    var notSaved = await NotSavedAsync(answers[0]);
                    await AssertStatusAsync(answers[1], HttpStatusCode.OK, "put");
                    // The PUT last: its set. The save after the PUT, having read it: its columns
                    // over the PUT's set (the PUT's lowest value read as a default). The save
                    // having read none, after the PUT's row was made: nothing saved, and said so.
                    var row = Values((await DefaultsRowAsync(owner.Sub))!);
                    Assert.Contains((row, notSaved), new (string, string?)[]
                    {
                        ("|10.00||USD|0|2", null), ("30|10.00||USD|4|2", null), ("|10.00||USD|0|1", StrategyParameters.DefaultsChanged)
                    });
                }
                finally
                {
                    foreach (var answer in answers)
                        answer.Dispose();
                }
            }

            {
                var (owner, first, second, bare, otherBare) = await DefaultsSetUpAsync();
                var answers = await Task.WhenAll(
                    Task.Run(() => SavingAsync(owner.Client, first, bare, SavedEnd)),
                    Task.Run(() => SavingAsync(owner.Client, second, otherBare, new { endsAfterMinutes = 45, highestValue = 100, currency = "EUR", noLimit = new[] { "lowestValue" } })));
                try
                {
                    var firstNotSaved = await NotSavedAsync(answers[0]);
                    var secondNotSaved = await NotSavedAsync(answers[1]);
                    // Both read none: the first to write is saved, the other finds the row
                    // changed and says so. One read the other's: it saves only what still had no
                    // default (the currency, or nothing).
                    var row = Values((await DefaultsRowAsync(owner.Sub))!);
                    Assert.Contains((row, firstNotSaved, secondNotSaved), new (string, string?, string?)[]
                    {
                        ("30||||6|1", null, StrategyParameters.DefaultsChanged),
                        ("45||100.00|EUR|2|1", StrategyParameters.DefaultsChanged, null),
                        ("30|||EUR|6|2", null, null),
                        ("45||100.00|EUR|2|1", null, null),
                    });
                }
                finally
                {
                    foreach (var answer in answers)
                        answer.Dispose();
                }
            }
        }
    }

    // ---- T62-18: a start naming an original, against its delete and its edit (T62b) --------------

    /// <summary>The two writes of an original a start naming it races with.</summary>
    public enum OriginalChange
    {
        /// <summary><c>DELETE /strategies/{id}</c>.</summary>
        Delete,

        /// <summary><c>PUT /strategies/{id}</c>, "before" made "after".</summary>
        Edit
    }

    /// <summary>"No limit" for each parameter: neither "before" nor "after" has a default.</summary>
    private static readonly object NoLimits = new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } };

    private sealed record NamedSetup(ListingParty Buyer, Guid Listing, Guid Original);

    /// <summary>A seller's listing with no copy, and a buyer with the "before" original.</summary>
    private async Task<NamedSetup> NamedSetUpAsync()
    {
        var seller = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-seller");
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "strategy-race-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        return new NamedSetup(buyer, listing, await CreateIdAsync(buyer.Client, Before));
    }

    private static Task<HttpResponseMessage> SendOriginalChangeAsync(HttpClient buyer, NamedSetup setup, OriginalChange change)
        => change == OriginalChange.Delete
            ? buyer.DeleteAsync($"/strategies/{setup.Original}")
            : SendAsync(buyer, HttpMethod.Put, $"/strategies/{setup.Original}", After);

    private static async Task AssertOriginalChangeDoneAsync(HttpResponseMessage response, OriginalChange change)
    {
        var text = await response.Content.ReadAsStringAsync();
        var expected = change == OriginalChange.Delete ? HttpStatusCode.NoContent : HttpStatusCode.OK;
        Assert.True(response.StatusCode == expected, $"{change}: {(int)response.StatusCode} {text}");
    }

    private static Task<HttpResponseMessage> NamedStartAsync(HttpClient buyer, NamedSetup setup)
        => NegotiationStartHelper.StartWithStrategyAsync(buyer, setup.Listing, setup.Original, NoLimits);

    private static Func<HttpContext, bool> IsOriginalWrite
        => context => (HttpMethods.IsPut(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method))
                      && context.Request.Path.StartsWithSegments("/strategies");

    /// <summary>
    /// The start's outcome, given whether the change committed before the start held the
    /// original: after a delete, 404 and nothing stored (no negotiation, no copy); otherwise 201
    /// with the buyer's copy of one committed state of the original as a whole ("after" once the
    /// edit was first, else "before"), whose <c>copiedFrom.state</c> tells what became of it since.
    /// </summary>
    private async Task AssertNamedStartAsync(NamedSetup setup, HttpResponseMessage started, OriginalChange change, bool changeFirst)
    {
        if (change == OriginalChange.Delete && changeFirst)
        {
            var text = await started.Content.ReadAsStringAsync();
            Assert.True(started.StatusCode == HttpStatusCode.NotFound, $"start: {(int)started.StatusCode} {text}");
            Assert.Contains(StrategyCopyEndpoints.StrategyNotFound, text, StringComparison.Ordinal);
            Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, setup.Listing));
            Assert.Empty(await CopyRowsAsync(_factory, setup.Buyer.Sub));
            return;
        }

        var negotiation = await CreatedIdAsync(started);
        var copy = Assert.Single(await SideRowsAsync(_factory, setup.Buyer.Sub, negotiation));
        var edited = change == OriginalChange.Edit && changeFirst;
        Assert.Equal(edited ? ("TEST after", "After.", (int?)7, 1u) : ("TEST before", "Before.", (int?)3, 0u),
            (copy.Name, copy.StrategyBody, copy.MaxRounds, copy.SourceVersion));
        var state = (await ReadTargetAsync(setup.Buyer.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("copiedFrom").GetProperty("state").GetString();
        Assert.Equal(change == OriginalChange.Delete ? "deleted" : edited ? "same" : "changed", state);
    }

    // The change first: it holds the original's row when the start begins; the start waits at its
    // hold of the original, then finds it deleted (404, nothing stored) or copies the edit.
    [PostgresOnlyFact]
    public async Task T62_18_PostgresOrdered_TheOriginalsDeleteOrEditFirst_TheStartWaits_404NothingStored_OrACopyOfTheEdit()
    {
        foreach (var change in Enum.GetValues<OriginalChange>())
        {
            var setup = await NamedSetUpAsync();
            Task<HttpResponseMessage>? start = null;
            await using var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsOriginalWrite, afterWrite: async () =>
            {
                start = NamedStartAsync(setup.Buyer.Client, setup);
                await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, "UPDATE \"Strategies\"");
                Assert.False(start.IsCompleted);
            });
            using var buyer = ListingTestHarness.ClientOf(host, setup.Buyer);

            using (var changed = await SendOriginalChangeAsync(buyer, setup, change))
                await AssertOriginalChangeDoneAsync(changed, change);
            Assert.NotNull(start);
            using var started = await start;
            await AssertNamedStartAsync(setup, started, change, changeFirst: true);
        }
    }

    // The start first: it holds the original (and every row after it) when the change begins; the
    // change waits on the original's row, then deletes or edits the original only: the copy keeps
    // the state the start read.
    [PostgresOnlyFact]
    public async Task T62_18_PostgresOrdered_TheStartFirst_TheDeleteOrEditWaits_TheCopyKeepsTheStateBefore()
    {
        foreach (var change in Enum.GetValues<OriginalChange>())
        {
            var setup = await NamedSetUpAsync();
            Task<HttpResponseMessage>? changing = null;
            await using var host = NegotiationDealHelper.WithEngineWriteHooks(_factory, IsStart, afterWrite: async () =>
            {
                changing = SendOriginalChangeAsync(setup.Buyer.Client, setup, change);
                await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, "UPDATE \"Strategies\"");
                Assert.False(changing.IsCompleted);
            });
            using var buyer = ListingTestHarness.ClientOf(host, setup.Buyer);

            using var started = await NamedStartAsync(buyer, setup);
            Assert.NotNull(changing);
            using (var changed = await changing)
                await AssertOriginalChangeDoneAsync(changed, change);
            await AssertNamedStartAsync(setup, started, change, changeFirst: false);
        }
    }

    // Sent together, several times over: both answered, no deadlock; the start is either 404 with
    // nothing stored (the delete first) or a copy of one committed state as a whole.
    [PostgresOnlyFact]
    public async Task T62_18_AStartNamingAnOriginal_AndItsDeleteOrEdit_Together_OneStateOrTheOther()
    {
        foreach (var change in Enum.GetValues<OriginalChange>())
        {
            for (var round = 0; round < Rounds; round++)
            {
                var setup = await NamedSetUpAsync();
                var answers = await Task.WhenAll(
                    Task.Run(() => SendOriginalChangeAsync(setup.Buyer.Client, setup, change)),
                    Task.Run(() => NamedStartAsync(setup.Buyer.Client, setup)));
                try
                {
                    await AssertOriginalChangeDoneAsync(answers[0], change);
                    var changeFirst = change == OriginalChange.Delete
                        ? answers[1].StatusCode == HttpStatusCode.NotFound
                        : (await CopyRowsAsync(_factory, setup.Buyer.Sub)).Single().Name == "TEST after";
                    await AssertNamedStartAsync(setup, answers[1], change, changeFirst);
                }
                finally
                {
                    foreach (var answer in answers)
                        answer.Dispose();
                }
            }
        }
    }

    // Ten buyers start on one listing at once: they claim the listing row in turn, and each gets
    // a start copy of the seller's listing copy, as it stands.
    [PostgresOnlyFact]
    public async Task T62_18_TenStartsByTenBuyersOnOneListingAtOnce_EachGetsAStartCopy()
    {
        var setup = await SetUpAsync(Change.Edit);
        var buyers = new List<ListingParty>();
        for (var i = 0; i < 10; i++)
            buyers.Add(await ListingTestHarness.RegisterAsync(_factory, "strategy-race-buyer"));

        var answers = await Task.WhenAll(buyers.Select(b => Task.Run(() => NegotiationStartHelper.StartAsync(b.Client, setup.Listing))));
        try
        {
            var listingCopy = Assert.Single(await ListingRowsAsync(setup));
            foreach (var answer in answers)
            {
                var negotiation = await CreatedIdAsync(answer);
                var start = Assert.Single(await SideRowsAsync(_factory, setup.Seller.Sub, negotiation));
                Assert.Equal((listingCopy.Id, Content(listingCopy), 0u), (start.SourceCopyId!.Value, Content(start), start.Version));
            }
        }
        finally
        {
            foreach (var answer in answers)
                answer.Dispose();
        }

        Assert.Equal(10, await ListingTestHarness.NegotiationCountAsync(_factory, setup.Listing));
    }
}
