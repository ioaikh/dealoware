using System.Net;
using System.Text.Json;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §11.3 (decision 91): the operator's owner move is refused while the listing is
/// Reserved or has stored negotiations that are Open or Paused and not soft-deleted, inside
/// the move's transaction, after its claim on the listing row. Nothing is written and no audit
/// row is made when it is refused. T13-33.
/// </summary>
[Collection("WebAppTests")]
public partial class NegotiationDealAdminTests
{
    private const int Rounds = 10;

    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealAdminTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T13_33_AReservedListing_TheMoveRefused_NothingWritten_NoAuditRow()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        var deal = await DealAsync(_factory);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var before = await SnapshotAsync(_factory, deal.Listing);
        var audits = await AuditCountAsync();

        using var move = await OwnerMoveAsync(_factory, deal.Listing, newOwner.Sub, session);

        await AssertOwnerMoveRefusedAsync(move, OwnerMoveReserved);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(deal.Owner.Sub, (await ListingAsync(_factory, deal.Listing)).OwnerParticipantId);
        Assert.Equal(audits, await AuditCountAsync());
    }

    // Naming the current owner moves nothing: on a Reserved listing, or one with an Open
    // negotiation, the rest of the edit is saved.
    [Fact]
    public async Task T13_33_TheCurrentOwnerNamed_ReservedOrLive_NotRefused_TheNameSaved()
    {
        var session = await AdminSessionAsync(_factory);
        var reserved = await DealAsync(_factory);
        await OkAsync(AcceptAsync(reserved.Buyer.Client, reserved.Offer));
        var live = await DealAsync(_factory);

        foreach (var (deal, name) in new[] { (reserved, "Kept by its owner"), (live, "Still its owner") })
        {
            var audits = await AuditCountAsync();
            using var edit = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{deal.Listing}", session,
                JsonSerializer.Serialize(new { ownerParticipantId = deal.Owner.Sub, name }),
                await AdminETagAsync(_factory, session, deal.Listing));

            var text = await edit.Content.ReadAsStringAsync();
            Assert.True(edit.StatusCode == HttpStatusCode.OK, $"{(int)edit.StatusCode}: {text}");
            Assert.Equal(name, JsonDocument.Parse(text).RootElement.GetProperty("name").GetString());
            Assert.Equal(deal.Owner.Sub, (await ListingAsync(_factory, deal.Listing)).OwnerParticipantId);
            Assert.Equal(audits + 1, await AuditCountAsync());
        }

        Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, reserved.Listing)).StoredStatus);
    }

    [Fact]
    public async Task T13_33_OneOpenNegotiation_TheOneNegotiationMessage_TwoOpenAndPaused_TheCountedMessage()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");

        var one = await DealAsync(_factory);
        var before = await SnapshotAsync(_factory, one.Listing);
        var audits = await AuditCountAsync();
        using (var move = await OwnerMoveAsync(_factory, one.Listing, newOwner.Sub, session))
            await AssertOwnerMoveRefusedAsync(move, OwnerMoveOneLive);
        Assert.Equal(before, await SnapshotAsync(_factory, one.Listing));
        Assert.Equal(audits, await AuditCountAsync());

        // One Open and one Paused (seeded: on an Active listing no call of T13a makes a Paused
        // negotiation), and an Agreed, a Closed and an Expired one, which do not count.
        var two = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, two);
        await SetNegotiationStatusAsync(_factory, paused.Negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        foreach (var status in new[] { NegotiationStatus.Agreed, NegotiationStatus.Closed, NegotiationStatus.Expired })
            await SetNegotiationStatusAsync(_factory, (await AnotherSideAsync(_factory, two)).Negotiation, status);
        before = await SnapshotAsync(_factory, two.Listing);
        using (var move = await OwnerMoveAsync(_factory, two.Listing, newOwner.Sub, session))
            await AssertOwnerMoveRefusedAsync(move, OwnerMoveLive(2));
        Assert.Equal("This listing has 2 open or paused negotiations. Close them first, then move the listing.", OwnerMoveLive(2));
        Assert.Equal(before, await SnapshotAsync(_factory, two.Listing));
        Assert.Equal(audits, await AuditCountAsync());
    }

    // A lapsed Open negotiation counts until something expires it; a soft-deleted Open one
    // does not count.
    [Fact]
    public async Task T13_33_ALapsedOpenNegotiationCounts_ASoftDeletedOneDoesNot()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");

        var lapsed = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-1));
        using (var move = await OwnerMoveAsync(_factory, lapsed.Listing, newOwner.Sub, session))
            await AssertOwnerMoveRefusedAsync(move, OwnerMoveOneLive);
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, lapsed.Negotiation)).Status);

        var deleted = await DealAsync(_factory);
        await ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == deleted.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        using (var move = await OwnerMoveAsync(_factory, deleted.Listing, newOwner.Sub, session))
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal(newOwner.Sub, (await ListingAsync(_factory, deleted.Listing)).OwnerParticipantId);
    }

    [Fact]
    public async Task T13_33_OnlyAgreedClosedAndExpired_TheMoveAllowed_TheyKeepTheOldOwner_OneAuditRow()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        var deal = await DealAsync(_factory, repeatable: true);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var closed = await AnotherSideAsync(_factory, deal);
        await OkAsync(CloseAsync(closed.Buyer.Client, closed.Negotiation));
        var expired = await AnotherSideAsync(_factory, deal);
        await SetNegotiationStatusAsync(_factory, expired.Negotiation, NegotiationStatus.Expired);
        var negotiations = await NegotiationsOfListingAsync(_factory, deal.Listing);
        var audits = await AuditCountAsync();

        using var move = await OwnerMoveAsync(_factory, deal.Listing, newOwner.Sub, session);

        var text = await move.Content.ReadAsStringAsync();
        Assert.True(move.StatusCode == HttpStatusCode.OK, $"{(int)move.StatusCode}: {text}");
        Assert.Equal(newOwner.Sub, JsonDocument.Parse(text).RootElement.GetProperty("ownerParticipantId").GetString());
        Assert.Equal(newOwner.Sub, (await ListingAsync(_factory, deal.Listing)).OwnerParticipantId);
        Assert.Equal(audits + 1, await AuditCountAsync());
        foreach (var before in negotiations)
        {
            var after = await NegotiationAsync(_factory, before.Id);
            Assert.Equal(NegotiationRowOf(before), NegotiationRowOf(after));
            Assert.Equal(deal.Owner.Sub, after.PartyBParticipantId);
        }
    }

    // ---- PG: against a start and an accept, both orders ----

    // The start holds the listing row: the move waits, then counts the new Open negotiation.
    [PostgresOnlyFact]
    public async Task T13_33_PostgresLive_TheStartHoldsTheRow_TheMoveWaitsThenIsRefused()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var etag = await AdminETagAsync(_factory, session, listing);
        Task<HttpResponseMessage>? moving = null;
        await using var host = WithEngineAfterWrite(async () =>
        {
            moving = MoveWithAsync(listing, newOwner.Sub, session, etag);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(moving.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        var id = await StartIdAsync(client, listing);

        using (var move = await moving!)
            await AssertOwnerMoveRefusedAsync(move, OwnerMoveOneLive);
        Assert.Equal(owner.Sub, (await ListingAsync(_factory, listing)).OwnerParticipantId);
        Assert.Equal(owner.Sub, (await NegotiationAsync(_factory, id)).PartyBParticipantId);
    }

    // The move holds the listing row (no negotiation yet, so it is allowed): the start waits,
    // then starts with the new owner as party B.
    [PostgresOnlyFact]
    public async Task T13_33_PostgresLive_TheMoveHoldsTheRow_TheStartWaitsThenStartsWithTheNewOwner()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var etag = await AdminETagAsync(_factory, session, listing);
        Task<HttpResponseMessage>? starting = null;
        await using var host = WithAdminAfterRowsClaimed(async () =>
        {
            starting = StartAsync(buyer.Client, listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
        });

        using (var move = await MoveWithAsync(listing, newOwner.Sub, session, etag, host))
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);

        using var start = await starting!;
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var id = (await JsonAsync(start)).GetProperty("id").GetGuid();
        Assert.Equal(newOwner.Sub, (await NegotiationAsync(_factory, id)).PartyBParticipantId);
    }

    // The accept holds the listing row of a repeatable listing: the move waits; the Agreed
    // negotiation does not count, the claim still matches (a repeatable accept does not move
    // the listing's version), and the move succeeds. The deal stays with the old owner.
    [PostgresOnlyFact]
    public async Task T13_33_PostgresLive_TheAcceptHoldsARepeatableListing_TheMoveWaitsThenSucceeds()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        var deal = await DealAsync(_factory, repeatable: true);
        var etag = await AdminETagAsync(_factory, session, deal.Listing);
        Task<HttpResponseMessage>? moving = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            moving = MoveWithAsync(deal.Listing, newOwner.Sub, session, etag);
            await WaitUntilARequestWaitsAtAsync(_factory, "UPDATE \"Artifacts\"");
            Assert.False(moving.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        using (var move = await moving!)
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal(newOwner.Sub, (await ListingAsync(_factory, deal.Listing)).OwnerParticipantId);
        var agreed = await NegotiationAsync(_factory, deal.Negotiation);
        Assert.Equal(NegotiationStatus.Agreed, agreed.Status);
        Assert.Equal(deal.Owner.Sub, agreed.PartyBParticipantId);
    }

    // Sent together, many rounds, on a single listing: before the accept the negotiation is
    // Open, after it the listing is Reserved; the move is refused either way (or loses its
    // claim), and the accept always stands.
    [PostgresOnlyFact]
    public async Task T13_33_PostgresParallel_AMoveAndAnAcceptSentTogether_TheMoveNeverLands()
    {
        var session = await AdminSessionAsync(_factory);
        var newOwner = await RegisterAsync(_factory, "new-owner");
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var etag = await AdminETagAsync(_factory, session, deal.Listing);
            var moving = MoveWithAsync(deal.Listing, newOwner.Sub, session, etag);
            var accepting = AcceptAsync(deal.Buyer.Client, deal.Offer);
            using var move = await moving;
            using var accept = await accepting;

            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
            var text = await move.Content.ReadAsStringAsync();
            Assert.True(
                move.StatusCode == HttpStatusCode.Conflict
                || text.Contains(OwnerMoveOneLive, StringComparison.Ordinal)
                || text.Contains(JsonEncodedText.Encode(OwnerMoveReserved).ToString(), StringComparison.Ordinal),
                $"round {round}: {(int)move.StatusCode}: {text}");
            Assert.Equal(deal.Owner.Sub, (await ListingAsync(_factory, deal.Listing)).OwnerParticipantId);
            Assert.Equal(ListingStatus.Reserved, (await ListingAsync(_factory, deal.Listing)).StoredStatus);
        }
    }

    // ---- Support ----

    private Task<int> AuditCountAsync()
        => ReadAsync(_factory, db => db.AdminAuditLog.CountAsync());

    private Task<HttpResponseMessage> MoveWithAsync(
        Guid listing, string newOwner, Guid session, string etag, WebApplicationFactory<Program>? host = null)
        => AdminSendAsync(host ?? _factory, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
            JsonSerializer.Serialize(new { ownerParticipantId = newOwner }), etag);

    /// <summary>The engine's unit of work wrapped: <paramref name="afterWrite"/> runs inside its transaction, after the write.</summary>
    private WebApplicationFactory<Program> WithEngineAfterWrite(Func<Task> afterWrite)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new AfterWriteUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), afterWrite));
        }));

    /// <summary>
    /// The admin console's unit of work wrapped: <paramref name="afterRowsClaimed"/> runs inside
    /// its transaction, after its rows are claimed and before anything is saved. The host's
    /// admin clock is set to the store's, so the session seeded through it is still valid.
    /// </summary>
    private WebApplicationFactory<Program> WithAdminAfterRowsClaimed(Func<Task> afterRowsClaimed)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp => new AfterClaimAdminUnitOfWork(
                new AdminAuditUnitOfWork(
                    sp.GetRequiredService<DealowareDbContext>(),
                    sp.GetRequiredService<IAdminAuditRepository>()),
                afterRowsClaimed));
        }));
        host.Services.GetRequiredService<FakeAdminClock>().UtcNow = _factory.Services.GetRequiredService<FakeAdminClock>().UtcNow;
        return host;
    }

    private sealed class AfterWriteUnitOfWork(IEngineUnitOfWork inner, Func<Task> afterWrite) : IEngineUnitOfWork
    {
        private Func<Task>? _afterWrite = afterWrite;

        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
            => inner.ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    if (write && Interlocked.Exchange(ref _afterWrite, null) is { } run)
                        await run();
                    return write;
                },
                cancellationToken);
    }

    private sealed class AfterClaimAdminUnitOfWork(IAdminAuditUnitOfWork inner, Func<Task> afterRowsClaimed) : IAdminAuditUnitOfWork
    {
        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            AdminAuditEntry auditEntry,
            CancellationToken cancellationToken = default)
            => ExecutePairedAsync(mutateAsync, [auditEntry], cancellationToken);

        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            IReadOnlyList<AdminAuditEntry> auditEntries,
            CancellationToken cancellationToken = default)
            => inner.ExecutePairedAsync(
                async ct =>
                {
                    await mutateAsync(ct);
                    await afterRowsClaimed();
                },
                auditEntries,
                cancellationToken);
    }
}
