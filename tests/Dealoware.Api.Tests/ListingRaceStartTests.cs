using System.Net;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §11 (R2), table 11.5, "Pause and starting a negotiation": the
/// start and a change of the listing's status, at each place the change can
/// fall. The status change is made in the database, as the pause of T10c
/// will make it: the row's status, the next version.
/// <list type="bullet">
/// <item>Between the start's read of the listing and its transaction (the
/// start's unit of work is wrapped, so the change lands at exactly that
/// point): the claim, not the earlier read, decides.</item>
/// <item>Both live, one holding the row and the other seen to wait on it.
/// These need row locks, so they run on PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs
/// this class by its name.</item>
/// </list>
/// </summary>
[Collection("WebAppTests")]
public class ListingRaceStartTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public ListingRaceStartTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- Between the start's read and its transaction ---------------------------------

    [Fact]
    public async Task APauseLandsAfterTheStartReadTheListing_TheClaimSeesIt_409_NothingStored()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            Assert.Equal(1, await PauseInTheDatabaseAsync(id));
        });
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, id, owner.Sub);

        Assert.Equal(1, landed);
        await AssertNotTakingNegotiationsAsync(response);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
        Assert.Equal(ListingStatus.Paused, (await ListingAsync(_factory, id)).StoredStatus);
    }

    [Fact]
    public async Task ARemovalLandsAfterTheStartReadTheListing_TheClaimSeesIt_404_NothingStored()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        await using var host = WithUnitOfWork(beforeTransaction: () => SetRemovedAsync(_factory, id));
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, id, owner.Sub);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    // A fault after the claim and the new negotiation, before the commit, leaves nothing stored.
    [Fact]
    public async Task AFaultInsideTheStartsTransaction_StoresNothing()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        await using var host = WithUnitOfWork(afterWrite: () => throw new InvalidOperationException("fault after the claim"));
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, id, owner.Sub);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Active, row.StoredStatus);
        Assert.Equal(0u, row.Version);
    }

    // ---- Both live: PostgreSQL row locks ----------------------------------------------------

    // The pause holds the row and has not committed. The start's claim waits on it, and when the
    // pause commits, matches nothing: 409, nothing stored.
    [PostgresOnlyFact]
    public async Task PostgresLive_APauseHoldsTheRow_TheStartWaitsThen409()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using (var pause = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await PauseAsync(db, id));
            var starting = StartAsync(buyer.Client, id, owner.Sub);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
            await pause.CommitAsync();

            using var response = await starting;
            await AssertNotTakingNegotiationsAsync(response);
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(1u, row.Version);
    }

    // The same, with a removal holding the row: when it commits, the start finds the listing gone.
    [PostgresOnlyFact]
    public async Task PostgresLive_ARemovalHoldsTheRow_TheStartWaitsThen404()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using (var removal = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await db.Artifacts
                .Where(a => a.Id == id && a.DeletedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.DeletedAt, DateTimeOffset.UtcNow)
                    .SetProperty(a => a.Version, a => a.Version + 1)));
            var starting = StartAsync(buyer.Client, id, owner.Sub);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
            await removal.CommitAsync();

            using var response = await starting;
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    // The start holds the row: its claim has matched and its negotiation is added, nothing is
    // committed. The pause waits on the row, and lands only after the start commits. The
    // negotiation stands, Open, on a listing that is now Paused (spec §6.5).
    [PostgresOnlyFact]
    public async Task PostgresLive_TheStartHoldsTheRow_APauseWaitsThenLands_TheNegotiationStands()
    {
        var (owner, buyer, id) = await ListingWithBuyerAsync();
        Task<int>? pausing = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            pausing = PauseInTheDatabaseAsync(id);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(pausing.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, id, owner.Sub);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(pausing);
        Assert.Equal(1, await pausing);
        var negotiation = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.ArtifactId == id));
        Assert.Equal(NegotiationStatus.Open, negotiation.Status);
        var row = await ListingAsync(_factory, id);
        Assert.Equal(ListingStatus.Paused, row.StoredStatus);
        Assert.Equal(1u, row.Version);
    }

    // No order arranged: a start and a pause sent together, several times over. Each time the
    // listing ends Paused, and a negotiation is stored only if the start answered 201.
    [PostgresOnlyFact]
    public async Task PostgresParallel_AStartAndAPauseSentTogether_ANegotiationIsStoredOnlyWhenTheStartWon()
    {
        for (var round = 0; round < 10; round++)
        {
            var (owner, buyer, id) = await ListingWithBuyerAsync();
            var starting = StartAsync(buyer.Client, id, owner.Sub);
            var pausing = PauseInTheDatabaseAsync(id);

            using var response = await starting;
            Assert.Equal(1, await pausing);

            var stored = await NegotiationCountAsync(_factory, id);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                Assert.Equal(1, stored);
            }
            else
            {
                await AssertNotTakingNegotiationsAsync(response);
                Assert.Equal(0, stored);
            }

            Assert.Equal(ListingStatus.Paused, (await ListingAsync(_factory, id)).StoredStatus);
        }
    }

    // ---- harness ----------------------------------------------------------------------------

    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Id)> ListingWithBuyerAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        return (owner, buyer, id);
    }

    /// <summary>A pause as T10c will write it: Active to Paused, the next version, in its own statement.</summary>
    private async Task<int> PauseInTheDatabaseAsync(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        return await PauseAsync(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), id);
    }

    private static Task<int> PauseAsync(DealowareDbContext db, Guid id)
        => db.Artifacts
            .Where(a => a.Id == id && a.DeletedAt == null && a.StoredStatus == ListingStatus.Active)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.StoredStatus, ListingStatus.Paused)
                .SetProperty(a => a.Version, a => a.Version + 1)
                .SetProperty(a => a.UpdatedAt, DateTimeOffset.UtcNow));

    private static async Task AssertNotTakingNegotiationsAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(
            "This listing is not taking new negotiations.",
            (await JsonAsync(response)).GetProperty("error").GetString());
    }

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped.
    /// <paramref name="beforeTransaction"/> runs once the start has read the
    /// listing and passed its checks, just before its transaction begins.
    /// <paramref name="afterWrite"/> runs inside the transaction, after the
    /// claim and the new negotiation, before the save and the commit.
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
}
