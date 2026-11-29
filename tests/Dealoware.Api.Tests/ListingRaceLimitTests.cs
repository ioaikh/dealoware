using System.Net;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §7.6 and §11, table 11.5, "Two creates by one owner at one below
/// the limit": the create claims the owner's participant row first, then
/// counts, then stores. T10-36.
/// <list type="bullet">
/// <item>Between the create's sign-in and its transaction (the create's unit
/// of work is wrapped, so a change lands at exactly that point): the count
/// and the claim inside the transaction, not anything read before, decide.</item>
/// <item>Both live, one holding the participant row and the other seen to
/// wait on it, and two creates sent together. These need row locks, so they
/// run on PostgreSQL only (<see cref="PostgresOnlyFactAttribute"/>); the
/// PostgreSQL CI job runs this class by its name.</item>
/// </list>
/// Every limit here is the owner's own override, so the engine setting that
/// the other classes on this store rely on is never changed.
/// </summary>
[Collection("WebAppTests")]
public class ListingRaceLimitTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public ListingRaceLimitTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- Between the create's sign-in and its transaction ------------------------------------

    // Another listing of the owner is stored after the create was checked and before its
    // transaction: the count inside the transaction sees it. 409, nothing stored.
    [Fact]
    public async Task AListingStoredAfterTheCreateWasChecked_IsCounted_409_NothingStored()
    {
        var owner = await OneBelowTheLimitAsync(limit: 2);
        var landed = 0;
        await using var host = WithUnitOfWork(beforeTransaction: async () =>
        {
            landed++;
            await AddListingAsync(owner.Sub, "Stored first");
        });
        using var client = ClientOf(host, owner);

        using var response = await PostJsonAsync(client, "/artifacts", Body("Created second"));

        Assert.Equal(1, landed);
        await AssertAtLimitAsync(response, 2);
        Assert.Equal(2, await CountAsync(owner.Sub));
        Assert.False(await NamedAsync("Created second"));
    }

    // The owner is suspended or deleted after sign-in and before the transaction: the claim on
    // the participant row matches nothing. 401, nothing stored.
    [Theory]
    [InlineData("suspended")]
    [InlineData("deleted")]
    public async Task TheOwnerSuspendedOrDeletedAfterSignIn_TheClaimMatchesNothing_401_NothingStored(string how)
    {
        var owner = await OneBelowTheLimitAsync(limit: 5);
        await using var host = WithUnitOfWork(beforeTransaction: () => ReadAsync(_factory, db => how == "suspended"
            ? db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false))
            : db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow))));
        using var client = ClientOf(host, owner);

        using var response = await PostJsonAsync(client, "/artifacts", Body("After the suspension"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(4, await CountAsync(owner.Sub));
        Assert.False(await NamedAsync("After the suspension"));
    }

    // The override is read inside the transaction, after the claim: one set after sign-in applies.
    [Fact]
    public async Task AnOverrideSetAfterTheCreateWasChecked_IsTheLimitTheTransactionUses()
    {
        var owner = await OneBelowTheLimitAsync(limit: 5);
        await using var host = WithUnitOfWork(beforeTransaction: () => SetOverrideAsync(owner.Sub, 1));
        using var client = ClientOf(host, owner);

        using var response = await PostJsonAsync(client, "/artifacts", Body("Over the new limit"));

        await AssertAtLimitAsync(response, 1);
        Assert.Equal(4, await CountAsync(owner.Sub));
    }

    // A fault after the claim, the count and the new listing, before the commit, stores nothing.
    [Fact]
    public async Task AFaultInsideTheCreatesTransaction_StoresNothing()
    {
        var owner = await OneBelowTheLimitAsync(limit: 5);
        await using var host = WithUnitOfWork(afterWrite: () => throw new InvalidOperationException("fault after the count"));
        using var client = ClientOf(host, owner);

        using var response = await PostJsonAsync(client, "/artifacts", Body("Faulted"));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(4, await CountAsync(owner.Sub));
        Assert.False(await NamedAsync("Faulted"));
        var participant = await ReadAsync(_factory, db => db.Participants.AsNoTracking().SingleAsync(p => p.Sub == owner.Sub));
        Assert.Equal(0u, participant.Version);
    }

    // The claim sets the version to itself: a committed create leaves the participant's row as it
    // was, so an admin edit page open on that participant stays valid (spec §11.3).
    [Fact]
    public async Task ACommittedCreate_LeavesTheParticipantsVersionAndUpdatedAtAsTheyWere()
    {
        var owner = await OneBelowTheLimitAsync(limit: 5);
        var before = await StampParticipantAsync(owner.Sub);

        await CreateIdAsync(owner.Client, Body("Committed"));

        Assert.Equal(before, await ParticipantStampAsync(owner.Sub));
        Assert.Equal(5, await CountAsync(owner.Sub));
    }

    // ---- Both live: PostgreSQL row locks -----------------------------------------------------

    // An admin suspension holds the participant row and has not committed. The create's claim
    // waits on it, and when the suspension commits, matches nothing: 401, nothing stored.
    [PostgresOnlyFact]
    public async Task PostgresLive_ASuspensionHoldsTheParticipantRow_TheCreateWaits_Then401()
    {
        var owner = await OneBelowTheLimitAsync(limit: 5);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using (var suspension = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await db.Participants
                .Where(p => p.Sub == owner.Sub)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.IsActive, false)
                    .SetProperty(p => p.Version, p => p.Version + 1)
                    .SetProperty(p => p.UpdatedAt, DateTimeOffset.UtcNow)));

            var creating = PostJsonAsync(owner.Client, "/artifacts", Body("After the suspension"));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(creating.IsCompleted);
            await suspension.CommitAsync();

            using var response = await creating;
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(4, await CountAsync(owner.Sub));
        Assert.False(await NamedAsync("After the suspension"));
    }

    // An admin change of the owner's own limit holds the row. The create waits, and when the
    // change commits, counts against the new limit: 409 naming it.
    [PostgresOnlyFact]
    public async Task PostgresLive_AnOverrideChangeHoldsTheParticipantRow_TheCreateWaits_ThenUsesTheNewLimit()
    {
        var owner = await OneBelowTheLimitAsync(limit: 5);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using (var change = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await db.Participants
                .Where(p => p.Sub == owner.Sub)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.ListingLimitOverride, 2)
                    .SetProperty(p => p.Version, p => p.Version + 1)
                    .SetProperty(p => p.UpdatedAt, DateTimeOffset.UtcNow)));

            var creating = PostJsonAsync(owner.Client, "/artifacts", Body("Over the new limit"));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(creating.IsCompleted);
            await change.CommitAsync();

            await AssertAtLimitAsync(await creating, 2);
        }

        Assert.Equal(4, await CountAsync(owner.Sub));
        Assert.False(await NamedAsync("Over the new limit"));
    }

    // Another create holds the owner's participant row and has stored its listing, not yet
    // committed. This create's claim waits on the row; once the other commits, it counts the
    // other's listing: 409, nothing of it stored.
    [PostgresOnlyFact]
    public async Task PostgresLive_AnotherCreateHoldsTheParticipantRow_TheCreateWaits_ThenCountsItsListing_409()
    {
        var owner = await OneBelowTheLimitAsync(limit: 2);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using (var first = await db.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await new ParticipantRepository(db).ClaimForNewListingAsync(owner.Sub));
            db.Artifacts.Add(Artifact.Create(owner.Sub, [SubjectEntity.Create("Held first", "first")], "sell"));
            await db.SaveChangesAsync();

            var creating = PostJsonAsync(owner.Client, "/artifacts", Body("Waited second"));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(creating.IsCompleted);
            await first.CommitAsync();

            await AssertAtLimitAsync(await creating, 2);
        }

        Assert.Equal(2, await CountAsync(owner.Sub));
        Assert.False(await NamedAsync("Waited second"));
    }

    // The same, with the real create first: it holds the row inside its transaction (after its
    // claim, count and new listing). The second create waits, and when the first commits, is 409.
    [PostgresOnlyFact]
    public async Task PostgresLive_TheFirstCreateHoldsTheRow_TheSecondWaits_Then409()
    {
        var owner = await OneBelowTheLimitAsync(limit: 2);
        var stamp = await StampParticipantAsync(owner.Sub);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = PostJsonAsync(owner.Client, "/artifacts", Body("Second"));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ClientOf(host, owner);

        using var firstResponse = await PostJsonAsync(client, "/artifacts", Body("First"));

        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.NotNull(second);
        await AssertAtLimitAsync(await second, 2);
        Assert.Equal(2, await CountAsync(owner.Sub));
        Assert.True(await NamedAsync("First"));
        Assert.False(await NamedAsync("Second"));
        // The committed create, and the refused one, left the participant's row as it was.
        Assert.Equal(stamp, await ParticipantStampAsync(owner.Sub));
    }

    // T10-36: no order arranged. Two creates by one owner at one below the limit, sent together,
    // several times over: exactly one 201 and one 409 each time, and the owner holds the limit.
    [PostgresOnlyFact]
    public async Task T10_36_PostgresParallel_TwoCreatesAtOnceOneBelowTheLimit_ExactlyOne201AndOne409()
    {
        for (var round = 0; round < 10; round++)
        {
            var owner = await OneBelowTheLimitAsync(limit: 2);
            var a = PostJsonAsync(owner.Client, "/artifacts", Body($"Round {round} a"));
            var b = PostJsonAsync(owner.Client, "/artifacts", Body($"Round {round} b"));
            var replies = await Task.WhenAll(a, b);

            try
            {
                Assert.Single(replies, r => r.StatusCode == HttpStatusCode.Created);
                var refused = Assert.Single(replies, r => r.StatusCode != HttpStatusCode.Created);
                await AssertAtLimitAsync(refused, 2);
                Assert.Equal(2, await CountAsync(owner.Sub));
            }
            finally
            {
                foreach (var reply in replies)
                    reply.Dispose();
            }
        }
    }

    // ---- harness -----------------------------------------------------------------------------

    /// <summary>A new owner with an override of <paramref name="limit"/> and one listing less than that.</summary>
    private async Task<ListingParty> OneBelowTheLimitAsync(int limit)
    {
        var owner = await RegisterAsync(_factory, "owner");
        await SetOverrideAsync(owner.Sub, limit);
        for (var i = 0; i < limit - 1; i++)
            await AddListingAsync(owner.Sub, $"Held {i}");
        return owner;
    }

    /// <summary>
    /// Gives the participant a version and a time of last change, as an earlier admin edit
    /// would, so that a write moving either shows. Returns them.
    /// </summary>
    private async Task<(uint Version, DateTimeOffset? UpdatedAt)> StampParticipantAsync(string sub)
    {
        var at = new DateTimeOffset(2026, 11, 20, 8, 30, 0, TimeSpan.Zero);
        await ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, 3u).SetProperty(p => p.UpdatedAt, at)));
        var stamp = await ParticipantStampAsync(sub);
        Assert.Equal((3u, (DateTimeOffset?)at), stamp);
        return stamp;
    }

    private Task<(uint Version, DateTimeOffset? UpdatedAt)> ParticipantStampAsync(string sub)
        => ReadAsync(_factory, async db =>
        {
            var p = await db.Participants.AsNoTracking().SingleAsync(x => x.Sub == sub);
            return (p.Version, p.UpdatedAt);
        });

    private Task SetOverrideAsync(string sub, int? value)
        => ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ListingLimitOverride, value)));

    private Task<int> AddListingAsync(string owner, string name)
        => ReadAsync(_factory, db =>
        {
            db.Artifacts.Add(Artifact.Create(owner, [SubjectEntity.Create(name, "stored")], "sell"));
            return db.SaveChangesAsync();
        });

    private Task<int> CountAsync(string owner)
        => ReadAsync(_factory, db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == owner && a.DeletedAt == null));

    private Task<bool> NamedAsync(string name)
        => ReadAsync(_factory, db => db.Artifacts.AnyAsync(a => a.Entities.Any(e => e.Name == name)));

    private static async Task AssertAtLimitAsync(HttpResponseMessage response, int limit)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
            Assert.Equal(ListingLimitTests.LimitReason(limit), (await JsonAsync(response)).GetProperty("error").GetString());
        }
    }

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped.
    /// <paramref name="beforeTransaction"/> runs once the create has signed
    /// the owner in and checked the body, just before its transaction begins.
    /// <paramref name="afterWrite"/> runs inside the transaction, after the
    /// claim, the count and the new listing, before the save and the commit.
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
