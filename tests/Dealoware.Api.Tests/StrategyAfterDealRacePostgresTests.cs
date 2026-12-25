using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21d (task document 2.6, 2.8, "The races"): a change to the owner's copies against an accept on
/// a repeatable listing. An attach of a stricter original, a detach of a stricter copy, an edit of
/// a stricter copy's flag to false, and the delete of a stricter copy's original, each on the
/// listing and on the negotiation. The accept reads the copy that applies once, with no lock,
/// after its listing claim and its move to Agreed; the change holds the same target row first
/// (the original's delete holds only the original's row). So the reservation always matches the
/// copies committed before the rule's read; an attach or a copy edit on the negotiation that
/// loses the negotiation row to the accept finds it Agreed and gets 409; the delete never changes
/// the rule's answer. No deadlock and no lost answer. These need row locks, so they run on
/// PostgreSQL only (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs this
/// class by its name. Each change has three forms: the change first (it holds its rows inside its
/// transaction when the accept starts, and the accept is seen to wait on them), the accept first
/// (it holds its rows just before its commit when the change starts, and the change is seen to
/// wait), and the two sent together several times over. T21-27.
/// </summary>
[Collection("WebAppTests")]
public class StrategyAfterDealRacePostgresTests
{
    private const int Rounds = 5;

    private const string Stricter = """{"name":"TEST stricter","strategyBody":"Treat it as one item.","guardrails":{"stricterAfterDeal":true}}""";

    private const string FlagFalse = """{"guardrails":{"stricterAfterDeal":false}}""";

    /// <summary>
    /// How long the accept and the original's delete may take while the other holds its rows:
    /// neither waits on the other, so a lock taken by mistake fails the test after this.
    /// </summary>
    private static readonly TimeSpan NoWaitLimit = TimeSpan.FromSeconds(30);

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyAfterDealRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The four changes of T21-27.</summary>
    public enum Change
    {
        /// <summary>Attach a stricter original where the owner has no copy.</summary>
        Attach,

        /// <summary>Detach the owner's stricter copy.</summary>
        Detach,

        /// <summary>Edit the owner's stricter copy's flag to false.</summary>
        FlagEdit,

        /// <summary>Delete the original of the owner's stricter copy.</summary>
        Delete
    }

    /// <summary>A repeatable deal with another live negotiation, the owner's stricter original, and the copy's address.</summary>
    private sealed record Race(Deal Deal, Side Other, Guid Original, string Target, Guid TargetId, Change Change, bool OnNegotiation);

    /// <summary>
    /// The deal, and, for every change but the attach, the owner's stricter original attached at
    /// the target (on the listing, or on the negotiation).
    /// </summary>
    private async Task<Race> SetUpAsync(Change change, bool onNegotiation)
    {
        var deal = await DealAsync(_factory, repeatable: true);
        // T62 (task document 2.3, T62-24): the agreed negotiation made one a release before T62
        // started (unmarked), where the owner's listing copy, changed after the start, still
        // applies, as these races of T21 need.
        await UnmarkAsync(_factory, deal.Negotiation);
        var other = await AnotherSideAsync(_factory, deal);
        var original = await CreateIdAsync(deal.Owner.Client, Stricter);
        var (target, targetId) = onNegotiation ? (OnNegotiation(deal.Negotiation), deal.Negotiation) : (OnListing(deal.Listing), deal.Listing);
        if (change != Change.Attach)
            await AttachOkAsync(deal.Owner.Client, target, original);
        return new Race(deal, other, original, target, targetId, change, onNegotiation);
    }

    /// <summary>Sends the race's change as the owner, through <paramref name="owner"/>.</summary>
    private static Task<HttpResponseMessage> SendChangeAsync(HttpClient owner, Race race) => race.Change switch
    {
        Change.Attach => AttachAsync(owner, race.Target, race.Original),
        Change.Detach => DetachAsync(owner, race.Target),
        Change.FlagEdit => EditCopyAsync(owner, race.Target, FlagFalse),
        _ => owner.DeleteAsync($"/strategies/{race.Original}")
    };

    private static Task<HttpResponseMessage> SendAcceptAsync(HttpClient buyer, Race race)
        => ListingTestHarness.AcceptAsync(buyer, race.Deal.Offer);

    /// <summary>
    /// Whether the change was seen by the accept's read, given whether it committed first: the
    /// attach and the detach and the edit are seen only when first; the delete changes nothing
    /// the rule reads. And so whether the listing is reserved.
    /// </summary>
    private static bool Reserved(Change change, bool changeFirst) => change switch
    {
        Change.Attach => changeFirst,
        Change.Delete => true,
        _ => !changeFirst
    };

    /// <summary>
    /// Asserts everything the race left: the accept 200; the listing reserved for the rule or not,
    /// as <paramref name="reserved"/> says, with its events; the change's answer; and the owner's
    /// copy rows on the target. Whether the change lost the negotiation row (409) is the answer's.
    /// </summary>
    private async Task AssertOutcomeAsync(Race race, HttpResponseMessage accept, HttpResponseMessage change, bool reserved, long mark)
    {
        Assert.True(accept.StatusCode == HttpStatusCode.OK, $"accept: {(int)accept.StatusCode} {await accept.Content.ReadAsStringAsync()}");
        if (reserved)
            await AssertReservedByTheRuleAsync(_factory, race.Deal, race.Other, mark);
        else
            await AssertNotReservedAsync(_factory, race.Deal, race.Other, mark);

        var rows = await SideRowsAsync(_factory, race.Deal.Owner.Sub, race.TargetId);
        var live = rows.Where(r => r.DetachedAt is null).ToList();
        switch (race.Change)
        {
            case Change.Attach when change.StatusCode == HttpStatusCode.Conflict:
                Assert.True(race.OnNegotiation, "only an attach on the negotiation can lose its row to the accept");
                await AssertErrorAsync(change, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);
                Assert.Empty(rows);
                break;
            case Change.Attach:
                await JsonOfAsync(change, HttpStatusCode.OK);
                Assert.True(Assert.Single(live).StricterAfterDeal);
                break;
            case Change.Detach:
                Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
                var detached = Assert.Single(rows, r => r.DetachedAt is not null);
                Assert.Equal((AttachedStrategy.ReasonDetached, true), (detached.DetachReason, detached.StricterAfterDeal));
                // T63 (task document 2.12, T63-28): a detach on the negotiation while it is Open,
                // so the detach first, gives the side its default copy: the platform's here, its
                // flag false, so the accept that reads it reserves nothing. On the listing, or
                // after the accept (the negotiation Agreed), none is given.
                if (race.OnNegotiation && !reserved)
                {
                    var given = Assert.Single(live);
                    Assert.Equal(
                        (StrategyDefaultKind.Platform, (Guid?)null, false),
                        (given.DefaultKind, given.SourceCopyId, given.StricterAfterDeal));
                    Assert.NotNull(given.DefaultType);
                    Assert.Equal(2, rows.Count);
                }
                else
                {
                    Assert.Single(rows);
                }

                break;
            case Change.FlagEdit when change.StatusCode == HttpStatusCode.Conflict:
                Assert.True(race.OnNegotiation, "only an edit on the negotiation can lose its row to the accept");
                await AssertErrorAsync(change, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);
                var kept = Assert.Single(live);
                Assert.Equal((true, 0u, (DateTimeOffset?)null), (kept.StricterAfterDeal, kept.Version, kept.UpdatedAt));
                break;
            case Change.FlagEdit:
                await JsonOfAsync(change, HttpStatusCode.OK);
                var edited = Assert.Single(live);
                Assert.Equal((false, 1u), (edited.StricterAfterDeal, edited.Version));
                break;
            default:
                Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
                Assert.True(Assert.Single(live).StricterAfterDeal);
                Assert.False((await StoredAsync(_factory, race.Original))!.IsActive);
                break;
        }
    }

    // ---- The change first ---------------------------------------------------------------------

    /// <summary>
    /// The change holds its rows inside its transaction when the accept starts. The accept waits
    /// on the target row (at its listing claim, or at its move to Agreed); the original's delete
    /// holds no row the accept takes, so the accept runs to its end then. The change commits
    /// first and the accept's read sees it, except for the original's delete, which the accept
    /// does not wait on: it commits after the accept, and the rule's answer is the same either way
    /// (T21-19's <c>AfterTheOriginalIsDeleted</c> covers a delete committed before the accept).
    /// </summary>
    private async Task ChangeFirstAsync(Change change, bool onNegotiation)
    {
        var race = await SetUpAsync(change, onNegotiation);
        var mark = await EventTestSupport.MarkAsync(_factory);
        Task<HttpResponseMessage>? accept = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            accept = SendAcceptAsync(race.Deal.Buyer.Client, race);
            if (change == Change.Delete)
            {
                // Bounded: should the delete ever hold a row the accept takes, this fails here
                // instead of waiting for CI's own time limit.
                (await accept.WaitAsync(NoWaitLimit)).EnsureSuccessStatusCode();
                return;
            }

            await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, TargetRowWrite(onNegotiation));
            Assert.False(accept.IsCompleted);
        });
        using var owner = ListingTestHarness.ClientOf(host, race.Deal.Owner);

        using var changed = await SendChangeAsync(owner, race);
        Assert.NotNull(accept);
        using var accepted = await accept;

        await AssertOutcomeAsync(race, accepted, changed, Reserved(change, changeFirst: true), mark);
        Assert.NotEqual(HttpStatusCode.Conflict, changed.StatusCode);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheAttachFirst_TheAcceptWaits_ThenSeesTheNewCopy_Reserved()
    {
        foreach (var onNegotiation in new[] { false, true })
            await ChangeFirstAsync(Change.Attach, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheDetachFirst_TheAcceptWaits_ThenSeesNoCopy_NotReserved()
    {
        foreach (var onNegotiation in new[] { false, true })
            await ChangeFirstAsync(Change.Detach, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheFlagEditFirst_TheAcceptWaits_ThenSeesTheFlagFalse_NotReserved()
    {
        foreach (var onNegotiation in new[] { false, true })
            await ChangeFirstAsync(Change.FlagEdit, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheOriginalsDeleteHoldsFirst_TheAcceptCommitsFirst_StillSeesTheCopy_Reserved()
    {
        foreach (var onNegotiation in new[] { false, true })
            await ChangeFirstAsync(Change.Delete, onNegotiation);
    }

    // ---- The accept first ---------------------------------------------------------------------

    /// <summary>
    /// The accept holds the listing and negotiation rows just before its commit, its read made,
    /// when the change starts. The change waits on its target row; the original's delete takes no
    /// row the accept holds, so it runs to its end then. The accept commits first: its read did not
    /// see the change. A change on the negotiation then finds it Agreed: an attach or an edit gets
    /// 409; a detach works whatever the status, as on the listing.
    /// </summary>
    private async Task AcceptFirstAsync(Change change, bool onNegotiation)
    {
        var race = await SetUpAsync(change, onNegotiation);
        var mark = await EventTestSupport.MarkAsync(_factory);
        Task<HttpResponseMessage>? changing = null;
        await using var host = ListingTestHarness.WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            changing = SendChangeAsync(race.Deal.Owner.Client, race);
            if (change == Change.Delete)
            {
                // Bounded, as in the change first.
                (await changing.WaitAsync(NoWaitLimit)).EnsureSuccessStatusCode();
                return;
            }

            await ListingTestHarness.WaitUntilARequestWaitsAtAsync(_factory, TargetRowWrite(onNegotiation));
            Assert.False(changing.IsCompleted);
        });
        using var buyer = ListingTestHarness.ClientOf(host, race.Deal.Buyer);

        using var accepted = await SendAcceptAsync(buyer, race);
        Assert.NotNull(changing);
        using var changed = await changing;

        await AssertOutcomeAsync(race, accepted, changed, Reserved(change, changeFirst: false), mark);
        var losesTheNegotiationRow = onNegotiation && change is Change.Attach or Change.FlagEdit;
        Assert.Equal(losesTheNegotiationRow, changed.StatusCode == HttpStatusCode.Conflict);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheAcceptFirst_TheAttachWaits_NotReserved_OnTheNegotiation409()
    {
        foreach (var onNegotiation in new[] { false, true })
            await AcceptFirstAsync(Change.Attach, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheAcceptFirst_TheDetachWaits_Reserved_ThenDetached()
    {
        foreach (var onNegotiation in new[] { false, true })
            await AcceptFirstAsync(Change.Detach, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheAcceptFirst_TheFlagEditWaits_Reserved_OnTheNegotiation409()
    {
        foreach (var onNegotiation in new[] { false, true })
            await AcceptFirstAsync(Change.FlagEdit, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_PostgresOrdered_TheAcceptFirst_TheOriginalsDelete_Reserved_The204()
    {
        foreach (var onNegotiation in new[] { false, true })
            await AcceptFirstAsync(Change.Delete, onNegotiation);
    }

    // ---- Together -----------------------------------------------------------------------------

    /// <summary>
    /// The change and the accept sent together, several times over, with no order arranged. Both
    /// are answered (no deadlock, no lost answer), the accept with 200, and the outcome is that of
    /// one of the two orders. On the negotiation, the attach's and the edit's answers tell which
    /// order it was (200: the change first; 409: the accept first), and the reservation follows it;
    /// the delete never changes the rule's answer.
    /// <para>
    /// These runs prove consistency, not ordering: where the answers are the same in both orders
    /// (on the listing, and the detach on the negotiation), the order is read from the reservation
    /// itself, so they check that the outcome is one of the two orders as a whole (events, pauses,
    /// copy rows) and that nothing deadlocks or is lost. The ordered tests above carry the claim
    /// that the reservation follows the order of the commits.
    /// </para>
    /// </summary>
    private async Task TogetherAsync(Change change, bool onNegotiation)
    {
        for (var round = 0; round < Rounds; round++)
        {
            var race = await SetUpAsync(change, onNegotiation);
            var mark = await EventTestSupport.MarkAsync(_factory);

            var answers = await Task.WhenAll(
                Task.Run(() => SendChangeAsync(race.Deal.Owner.Client, race)),
                Task.Run(() => SendAcceptAsync(race.Deal.Buyer.Client, race)));
            try
            {
                var (changed, accepted) = (answers[0], answers[1]);
                bool changeFirst;
                if (onNegotiation && change is Change.Attach or Change.FlagEdit)
                {
                    Assert.Contains(changed.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
                    changeFirst = changed.StatusCode == HttpStatusCode.OK;
                }
                else
                {
                    // Either order is possible and both answer the same; the reservation says which,
                    // so this checks consistency only (the ordered tests carry the ordering claim).
                    changeFirst = Reserved(change, changeFirst: true)
                        == (await ReservationsAsync(_factory, race.Deal.Listing)).Count > 0;
                }

                await AssertOutcomeAsync(race, accepted, changed, Reserved(change, changeFirst), mark);
            }
            finally
            {
                foreach (var answer in answers)
                    answer.Dispose();
            }
        }
    }

    [PostgresOnlyFact]
    public async Task T21_27_TheAttachAndTheAccept_Together_OneOrderOrTheOther()
    {
        foreach (var onNegotiation in new[] { false, true })
            await TogetherAsync(Change.Attach, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_TheDetachAndTheAccept_Together_OneOrderOrTheOther()
    {
        foreach (var onNegotiation in new[] { false, true })
            await TogetherAsync(Change.Detach, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_TheFlagEditAndTheAccept_Together_OneOrderOrTheOther()
    {
        foreach (var onNegotiation in new[] { false, true })
            await TogetherAsync(Change.FlagEdit, onNegotiation);
    }

    [PostgresOnlyFact]
    public async Task T21_27_TheOriginalsDeleteAndTheAccept_Together_AlwaysReserved()
    {
        foreach (var onNegotiation in new[] { false, true })
            await TogetherAsync(Change.Delete, onNegotiation);
    }

    /// <summary>
    /// The start of the statement, as PostgreSQL shows it, that waits on the target row held by
    /// the other request: with the change first, the accept's listing claim, or its move to
    /// Agreed for a change on the negotiation; with the accept first, the change's hold of its
    /// target. Each is a conditional update of the listing's or the negotiation's row.
    /// </summary>
    private static string TargetRowWrite(bool onNegotiation)
        => onNegotiation ? "UPDATE \"Negotiations\"" : ListingTestHarness.ListingRowClaim;

    /// <summary>The same host and store, with the engine's unit of work wrapped: <paramref name="afterWrite"/> runs inside the transaction, once the write has succeeded and before it commits.</summary>
    private WebApplicationFactory<Program> WithUnitOfWork(Func<Task> afterWrite)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), afterWrite));
        }));

    private sealed class HookedUnitOfWork(IEngineUnitOfWork inner, Func<Task> afterWrite) : IEngineUnitOfWork
    {
        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
            => inner.ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    if (write)
                        await afterWrite();
                    return write;
                },
                cancellationToken);
    }
}
