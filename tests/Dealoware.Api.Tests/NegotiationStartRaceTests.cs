using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §8 (T12-12 to T12-14): the start against itself, against the owner's edit that
/// changes the listing's intent, and against the operator's move of the listing to another
/// owner, in the placements of <see cref="ListingRaceStartTests"/>:
/// <list type="bullet">
/// <item>The other write lands between the start's first read and its transaction (the
/// engine's unit of work is wrapped, so it lands at exactly that point): what the start reads
/// after its claim decides. These run on both databases.</item>
/// <item>Both live, one holding the listing row and the other seen to wait on it, both
/// orders; and sent together, several times over. These need row locks, so they run on
/// PostgreSQL only; CI's PostgreSQL job runs every NegotiationStart class.</item>
/// </list>
/// The operator's move is the admin console's real edit, through its session gate, on the
/// host with a CoreOwner that the admin edit tests use.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartRaceTests : IClassFixture<EditWebApplicationFactory>
{
    private const string AdminHost = "admin.core.dealoware.com";

    private readonly EditWebApplicationFactory _factory;

    public NegotiationStartRaceTests(EditWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T12-12: two starts by the same caller on one listing ----------------------------

    // The second start lands after the first has checked its body and the listing is there,
    // before its transaction: the first's live check, after its claim, sees the second.
    [Fact]
    public async Task T12_12_ASecondStartLandsBeforeTheFirstsTransaction_TheFirstGetsRow12WithItsId()
    {
        var (_, buyer, listing) = await ListingWithBuyerAsync();
        Guid? landed = null;
        await using var host = WithEngineUnitOfWork(beforeTransaction: async () =>
        {
            landed ??= await StartIdAsync(buyer.Client, listing);
        });
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, listing);

        Assert.NotNull(landed);
        await AssertRow12Async(response, landed.Value);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    // The first start holds the row: claimed, checked, its negotiation added, nothing committed.
    // The second's claim waits; when the first commits, its live check sees the first: 409.
    [PostgresOnlyFact]
    public async Task T12_12_PostgresLive_TheFirstStartHoldsTheRow_TheSecondWaitsThenGetsRow12()
    {
        var (_, buyer, listing) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? second = null;
        await using var host = WithEngineUnitOfWork(afterWrite: async () =>
        {
            second = StartAsync(buyer.Client, listing);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        var first = await StartIdAsync(client, listing);

        Assert.NotNull(second);
        using (var refused = await second)
            await AssertRow12Async(refused, first);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    // No order arranged: two starts by one caller sent together, several times over. Exactly
    // one 201 and one 409 naming the stored one; one row.
    [PostgresOnlyFact]
    public async Task T12_12_PostgresParallel_TwoStartsByOneCallerSentTogether_OneStored_TheOtherNamesIt()
    {
        for (var round = 0; round < 10; round++)
        {
            var (_, buyer, listing) = await ListingWithBuyerAsync();
            var one = StartAsync(buyer.Client, listing);
            var two = StartAsync(buyer.Client, listing);
            using var a = await one;
            using var b = await two;

            var (won, lost) = a.StatusCode == HttpStatusCode.Created ? (a, b) : (b, a);
            var text = await won.Content.ReadAsStringAsync();
            Assert.True(won.StatusCode == HttpStatusCode.Created, $"round {round}: {(int)a.StatusCode} and {(int)b.StatusCode}: {text}");
            var stored = JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
            await AssertRow12Async(lost, stored);
            Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
        }
    }

    // ---- T12-13: the start against the owner's edit of the intent, sell to rent out -------

    // The edit lands before the start's transaction: the start reads the new intent after its
    // claim and judges buy against it: row 11, naming rent out.
    [Fact]
    public async Task T12_13_TheEditLandsBeforeTheStartsTransaction_TheStartGetsRow11NamingRentOut()
    {
        var (owner, buyer, listing) = await ListingWithBuyerAsync();
        var landed = 0;
        await using var host = WithEngineUnitOfWork(beforeTransaction: async () =>
        {
            if (landed++ == 0)
                await EditOkAsync(owner.Client, listing, Body(intent: "rent out"), 0);
        });
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, listing, "buy");

        await AssertRentOutRefusalAsync(response);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // The start holds the row: the edit waits. The negotiation holds sell; the edit succeeds.
    [PostgresOnlyFact]
    public async Task T12_13_PostgresLive_TheStartHoldsTheRow_TheEditWaits_TheNegotiationHoldsSell()
    {
        var (owner, buyer, listing) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? editing = null;
        await using var host = WithEngineUnitOfWork(afterWrite: async () =>
        {
            editing = EditAsync(owner.Client, listing, Body(intent: "rent out"), Tag(0));
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(editing.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        var id = await StartIdAsync(client, listing, "buy");

        Assert.NotNull(editing);
        using (var edit = await editing)
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var negotiation = await NegotiationAsync(id);
        Assert.Equal("buy", negotiation.PartyAIntent);
        Assert.Equal("sell", negotiation.PartyBIntent);
        Assert.Equal("rent out", (await ListingAsync(_factory, listing)).Intent);
    }

    // The edit holds the row: the start waits, then reads rent out: row 11.
    [PostgresOnlyFact]
    public async Task T12_13_PostgresLive_TheEditHoldsTheRow_TheStartWaitsThenGetsRow11NamingRentOut()
    {
        var (owner, buyer, listing) = await ListingWithBuyerAsync();
        Task<HttpResponseMessage>? starting = null;
        await using var host = WithEngineUnitOfWork(afterWrite: async () =>
        {
            starting = StartAsync(buyer.Client, listing, "buy");
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
        });
        using var ownerClient = ClientOf(host, owner);

        await EditOkAsync(ownerClient, listing, Body(intent: "rent out"), 0);

        Assert.NotNull(starting);
        using (var response = await starting)
            await AssertRentOutRefusalAsync(response);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // ---- T12-14: the start against the operator's move of the listing to the caller ------

    // The move lands before the start's transaction: the start reads the new owner, the
    // caller: row 9.
    [Fact]
    public async Task T12_14_TheMoveLandsBeforeTheStartsTransaction_TheStartGetsRow9()
    {
        var (_, buyer, listing) = await ListingWithBuyerAsync();
        var session = await NewSessionAsync();
        var etag = await AdminETagAsync(listing, session);
        var landed = 0;
        await using var host = WithEngineUnitOfWork(beforeTransaction: async () =>
        {
            if (landed++ == 0)
                await AssertMovedAsync(MoveAsync(listing, buyer.Sub, session, etag));
        });
        using var client = ClientOf(host, buyer);

        using var response = await StartAsync(client, listing, "buy");

        await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.OwnListing);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
        Assert.Equal(buyer.Sub, (await ListingAsync(_factory, listing)).OwnerParticipantId);
    }

    // The move holds the row (its rows claimed, nothing saved): the start waits, then reads
    // the new owner, the caller: row 9.
    [PostgresOnlyFact]
    public async Task T12_14_PostgresLive_TheMoveHoldsTheRow_TheStartWaitsThenGetsRow9()
    {
        var (_, buyer, listing) = await ListingWithBuyerAsync();
        var session = await NewSessionAsync();
        var etag = await AdminETagAsync(listing, session);
        Task<HttpResponseMessage>? starting = null;
        await using var host = WithAdminUnitOfWork(afterRowsClaimed: async () =>
        {
            starting = StartAsync(buyer.Client, listing, "buy");
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(starting.IsCompleted);
        });

        await AssertMovedAsync(MoveAsync(listing, buyer.Sub, session, etag, host));

        Assert.NotNull(starting);
        using (var response = await starting)
            await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.OwnListing);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // The start holds the row: the move waits. The negotiation keeps the old owner as party B
    // (decision 81). T13 (spec §11.3, decision 91): the move, once it has the row, counts the
    // new Open negotiation and is refused, so the listing keeps its owner too.
    [PostgresOnlyFact]
    public async Task T12_14_PostgresLive_TheStartHoldsTheRow_TheMoveWaits_TheNegotiationKeepsTheOldOwner()
    {
        var (owner, buyer, listing) = await ListingWithBuyerAsync();
        var session = await NewSessionAsync();
        var etag = await AdminETagAsync(listing, session);
        Task<HttpResponseMessage>? moving = null;
        await using var host = WithEngineUnitOfWork(afterWrite: async () =>
        {
            moving = MoveAsync(listing, buyer.Sub, session, etag);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(moving.IsCompleted);
        });
        using var client = ClientOf(host, buyer);

        var id = await StartIdAsync(client, listing, "buy");
        var started = await NegotiationAsync(id);

        Assert.NotNull(moving);
        using (var move = await moving)
            await NegotiationDealHelper.AssertOwnerMoveRefusedAsync(move, NegotiationDealHelper.OwnerMoveOneLive);
        Assert.Equal(owner.Sub, (await ListingAsync(_factory, listing)).OwnerParticipantId);
        var after = await NegotiationAsync(id);
        Assert.Equal(buyer.Sub, after.PartyAParticipantId);
        Assert.Equal(owner.Sub, after.PartyBParticipantId);
        Assert.Equal(started.Version, after.Version);
        Assert.Equal(started.UpdatedAt, after.UpdatedAt);
        Assert.Equal(NegotiationStatus.Open, after.Status);
    }

    // ---- harness ----------------------------------------------------------------------------

    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Listing)> ListingWithBuyerAsync()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        return (owner, buyer, listing);
    }

    private Task<Negotiation> NegotiationAsync(Guid id)
        => ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));

    private static async Task AssertRow12Async(HttpResponseMessage response, Guid live)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(NegotiationEndpoints.LiveNegotiationExists, body.GetProperty("error").GetString());
        Assert.Equal(live, body.GetProperty("negotiationId").GetGuid());
    }

    private static Task AssertRentOutRefusalAsync(HttpResponseMessage response)
        => AssertValidationAsync(
            response,
            (NegotiationEndpoints.CallerIntentField,
                ["Intents are not complementary. This listing's intent is \"rent out\"; send callerIntent \"rent\" or \"rent in\"."]));

    private static async Task AssertMovedAsync(Task<HttpResponseMessage> moving)
    {
        using var response = await moving;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"move: {(int)response.StatusCode}: {text}");
    }

    /// <summary>
    /// The same host and store, with the engine's unit of work wrapped, as in
    /// <see cref="ListingRaceStartTests"/>. <paramref name="beforeTransaction"/> runs just
    /// before each transaction begins; <paramref name="afterWrite"/> inside it, after the
    /// claim and the write, before the save and the commit.
    /// </summary>
    private WebApplicationFactory<Program> WithEngineUnitOfWork(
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

    /// <summary>
    /// The same host and store, with the admin console's unit of work wrapped:
    /// <paramref name="afterRowsClaimed"/> runs inside its transaction, after the rows are
    /// claimed and before anything is saved (as in the admin edit's race tests).
    /// </summary>
    private WebApplicationFactory<Program> WithAdminUnitOfWork(Func<Task> afterRowsClaimed)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp => new HookedAdminUnitOfWork(
                new AdminAuditUnitOfWork(
                    sp.GetRequiredService<DealowareDbContext>(),
                    sp.GetRequiredService<IAdminAuditRepository>()),
                afterRowsClaimed));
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

    private sealed class HookedAdminUnitOfWork(
        IAdminAuditUnitOfWork inner,
        Func<Task> afterRowsClaimed) : IAdminAuditUnitOfWork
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

    // ---- the operator's move, through the admin console's edit ----------------------------

    private async Task<Guid> NewSessionAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<FakeAdminClock>();
        var session = AdminSession.Create(EditWebApplicationFactory.OwnerEmail, "testhmac-not-an-ip", clock.UtcNow);
        session.MarkTotpVerified();
        db.AdminSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    private async Task<string> AdminETagAsync(Guid listing, Guid session)
    {
        using var response = await AdminSendAsync(HttpMethod.Get, $"/admin/api/artifacts/{listing}", null, session, null, _factory);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("ETag", out var values), "The reply has no ETag.");
        return Assert.Single(values!);
    }

    /// <summary>The operator's edit of the listing's owner, <c>PATCH /admin/api/artifacts/{id}</c>.</summary>
    private Task<HttpResponseMessage> MoveAsync(
        Guid listing,
        string newOwner,
        Guid session,
        string etag,
        WebApplicationFactory<Program>? host = null)
        => AdminSendAsync(
            HttpMethod.Patch,
            $"/admin/api/artifacts/{listing}",
            JsonSerializer.Serialize(new { ownerParticipantId = newOwner }),
            session,
            etag,
            host ?? _factory);

    private static async Task<HttpResponseMessage> AdminSendAsync(
        HttpMethod method,
        string path,
        string? body,
        Guid session,
        string? ifMatch,
        WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Remove("Origin");

        var request = new HttpRequestMessage(method, path);
        request.Headers.Host = AdminHost;
        var cookies = new List<string> { $"{AdminSessionCookie.Name}={session:D}" };
        if (method != HttpMethod.Get)
        {
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            cookies.Add($"{AdminAntiForgeryCookie.Name}={nonce}");
            request.Headers.TryAddWithoutValidation(
                AdminAntiForgeryCookie.HeaderName,
                host.Services.GetRequiredService<AdminAntiForgeryService>().ComputeRequestToken(nonce));
        }

        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        request.Headers.TryAddWithoutValidation("Origin", AdminHostOptions.ProductionAdminOrigin);
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }
}
