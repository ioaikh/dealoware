using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-16 (E3.1, E6.7, task document 3.5): a start and the owner's suspension at once, the operator's
/// suspension through the console's real edit. The suspension holds the owner's listings until its
/// commit: a start that held its listing first is kept, as one made before; one that came later waits
/// and is refused. These need row locks: PostgreSQL only, in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionRacePostgresTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public SuspensionRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<(ListingParty Owner, string Path, ListingParty Buyer, Guid Listing)> OwnerAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        return (owner, await PathOfAsync(owner), buyer, await CreateIdAsync(owner.Client));
    }

    private Task<string> PathOfAsync(ListingParty party)
        => ReadAsync(_factory, async db => $"/admin/api/participants/{await db.Participants.Where(p => p.Sub == party.Sub).Select(p => p.Id).SingleAsync()}");

    private static async Task<HttpResponseMessage> SuspendAsync(WebApplicationFactory<Program> host, Guid session, string path)
        => await AdminSendAsync(host, HttpMethod.Patch, path, session,
            JsonSerializer.Serialize(new { isActive = false, reason = SuspensionTestSupport.Reason }), await AdminETagOfAsync(host, session, path));

    private Task<bool> ActiveAsync(ListingParty party)
        => ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == party.Sub).Select(p => p.IsActive).SingleAsync());

    [PostgresOnlyFact]
    public async Task T24_16_TheStartHoldsItsListingFirst_TheSuspensionWaits_AndTheStartIsKept()
    {
        var (owner, path, buyer, listing) = await OwnerAsync();
        var session = await AdminSessionAsync(_factory);
        Task<HttpResponseMessage>? suspending = null;
        await using var host = WithEngineWriteHooks(_factory, PostEndingWith("/negotiations"), afterWrite: async () =>
        {
            suspending = SuspendAsync(_factory, session, path);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(suspending.IsCompleted);
            Assert.True(await ActiveAsync(owner));
        });
        using var client = ClientOf(host, buyer);

        var negotiation = await ListingTestHarness.StartIdAsync(client, listing);

        Assert.NotNull(suspending);
        using (var suspended = await suspending)
            Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);
        Assert.False(await ActiveAsync(owner));
        Assert.Equal("Open", await StatusReadAsync(buyer.Client, negotiation));

        // The next start meets the suspension.
        var second = await RegisterAsync(_factory, "second");
        using (var late = await ListingTestHarness.StartAsync(second.Client, listing))
            await AssertErrorAsync(late, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    [PostgresOnlyFact]
    public async Task T24_16_TheSuspensionHoldsTheListingsFirst_TheStartWaits_ThenIsRefused()
    {
        var (owner, path, buyer, listing) = await OwnerAsync();
        var session = await AdminSessionAsync(_factory);
        Task<HttpResponseMessage>? starting = null;
        await using var host = WithAdminAfterClaim(_factory, async () =>
        {
            starting = ListingTestHarness.StartAsync(buyer.Client, listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
        });

        using (var suspended = await SuspendAsync(host, session, path))
            Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);

        Assert.NotNull(starting);
        using (var refused = await starting)
            await AssertErrorAsync(refused, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
        Assert.False(await ActiveAsync(owner));
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    /// <summary>
    /// No order arranged, many times over: starts on each of the owner's listings, the owner's edits
    /// and removals of them, a new listing, a move in a running negotiation, and the suspension. The
    /// suspension is always saved, no request fails, every stored negotiation is one that was answered
    /// 201, and PostgreSQL ends no transaction for a deadlock.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T24_16_StartsEditsRemovalsAndTheSuspension_SentTogether_NeverDeadlock()
    {
        var session = await AdminSessionAsync(_factory);
        var buyers = new List<ListingParty>();
        for (var i = 0; i < 3; i++)
            buyers.Add(await RegisterAsync(_factory, "buyer"));
        var before = await DeadlocksAsync();
        var (kept, refused) = (0, 0);
        for (var round = 0; round < 12; round++)
        {
            var (owner, path, first, running) = await OwnerAsync();
            var side = await SideAsync(owner, first, running);
            var listings = new List<Guid>();
            for (var i = 0; i < 4; i++)
                listings.Add(await CreateIdAsync(owner.Client));

            var starts = buyers.SelectMany(b => listings.Select(l => ListingTestHarness.StartAsync(b.Client, l))).ToList();
            var owners = new List<Task<HttpResponseMessage>>
            {
                EditAsync(owner.Client, listings[3], Body("Edited"), Tag(0)),
                RemoveAsync(owner.Client, listings[1]),
                EditAsync(owner.Client, listings[0], Body("Edited too"), Tag(0)),
                PostJsonAsync(owner.Client, "/artifacts", Body("One more")),
                DeclineOrCounterAsync(first, side),
            };
            // At another moment of the burst each round.
            await Task.Delay(round * 3);
            using (var suspended = await SuspendAsync(_factory, session, path))
                Assert.True(suspended.StatusCode == HttpStatusCode.OK, $"round {round}: {(int)suspended.StatusCode} {await suspended.Content.ReadAsStringAsync()}");
            Assert.False(await ActiveAsync(owner));

            var created = 0;
            foreach (var start in starts)
            {
                using var response = await start;
                Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"round {round}, start: {(int)response.StatusCode}");
                created += response.StatusCode == HttpStatusCode.Created ? 1 : 0;
            }

            foreach (var own in owners)
            {
                using var response = await own;
                // Saved before the suspension, or refused by it: at the door, or at the claim inside the write.
                Assert.True(
                    response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent or HttpStatusCode.Unauthorized or HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict,
                    $"round {round}, {response.RequestMessage!.Method} {response.RequestMessage.RequestUri!.AbsolutePath}: {(int)response.StatusCode}");
            }

            Assert.Equal(created, await ReadAsync(_factory, db => db.Negotiations.IgnoreQueryFilters().CountAsync(n => listings.Contains(n.ArtifactId))));
            kept += created;
            refused += starts.Count - created;

            // After it all, nothing starts.
            using var late = await ListingTestHarness.StartAsync(buyers[0].Client, listings[2]);
            Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        }

        Assert.True(kept > 0 && refused > 0, $"{kept} starts kept, {refused} refused");
        Assert.Equal(before, await DeadlocksAsync());
        Assert.DoesNotContain(_factory.LogCollector.Lines, l => l.Contains("40P01", StringComparison.Ordinal));
    }

    private static Task<HttpResponseMessage> DeclineOrCounterAsync(ListingParty buyer, Side side)
        => CounterAsync(buyer.Client, side.Offer, 450m);

    /// <summary>The deadlocks PostgreSQL has counted in this database, its sessions' own counts sent first.</summary>
    private async Task<long> DeadlocksAsync()
    {
        // A session sends its counts when it goes idle, at most once a second.
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        return await ReadAsync(_factory, db => db.Database
            .SqlQueryRaw<long>("SELECT deadlocks AS \"Value\" FROM pg_stat_database WHERE datname = current_database()")
            .SingleAsync());
    }
}
