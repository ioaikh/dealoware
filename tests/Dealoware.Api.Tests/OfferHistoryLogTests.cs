using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Negotiations;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T16 (E3.7), the offer history a party reads: an entry on every path that adds, ends or
/// removes an offer (decision 6 of 20 December 2026), written in the move's own transaction,
/// with the actor and the offer's values at the time. The party's read
/// (<c>GET /negotiations/{id}/history</c>) is the parties' only, and withholds the terms of an
/// offer the operator removed (decision 8). The operator's paths are in
/// <see cref="AdminOfferHistoryTests"/>. Run on both databases (the PostgreSQL job's filter
/// names the class).
/// </summary>
[Collection("WebAppTests")]
public class OfferHistoryLogTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IsolatedWebApplicationFactory _factory;

    public OfferHistoryLogTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaceCounterAccept_EachMoveHasItsEntry_InOrder_WithItsActorAndValues()
    {
        var deal = await DealAsync(_factory);
        var counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m));
        var spare = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 470m));
        await OkAsync(AcceptAsync(deal.Owner.Client, counter));

        var entries = await HistoryAsync(deal.Buyer.Client, deal.Negotiation);

        Assert.Equal(
            new[]
            {
                (deal.Offer, OfferHistoryEntry.Placed, deal.Owner.Sub, 500m),
                (deal.Offer, OfferHistoryEntry.Superseded, deal.Buyer.Sub, 500m),
                (counter, OfferHistoryEntry.Countered, deal.Buyer.Sub, 450m),
                (spare, OfferHistoryEntry.Placed, deal.Owner.Sub, 470m),
                (counter, OfferHistoryEntry.Accepted, deal.Owner.Sub, 450m),
                (spare, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor, 470m),
            },
            entries.Select(e => (e.OfferId, e.Action, e.Actor, e.Amount!.Value)));
        Assert.All(entries, e =>
        {
            Assert.Equal("USD", e.Currency);
            Assert.Equal(TermsAsSent, e.Terms);
            Assert.False(e.TermsWithheld);
        });

        // The other party reads the same history; one who is not a party reads nothing.
        Assert.Equal(
            entries.Select(e => e.Id),
            (await HistoryAsync(deal.Owner.Client, deal.Negotiation)).Select(e => e.Id));
        var stranger = await RegisterAsync(_factory, "stranger");
        using var hidden = await stranger.Client.GetAsync($"/negotiations/{deal.Negotiation}/history");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var anonymous = await _factory.CreateClient().GetAsync($"/negotiations/{deal.Negotiation}/history");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Accept_OnASingleListing_ExpiredOthers_GetEngineEntries()
    {
        var deal = await DealAsync(_factory);
        var lapsed = await AnotherSideAsync(_factory, deal);
        await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        var entry = Assert.Single(await StoredAsync(lapsed.Negotiation), e => e.Action != OfferHistoryEntry.Placed);
        Assert.Equal((lapsed.Offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor), (entry.OfferId, entry.Action, entry.Actor));
    }

    [Fact]
    public async Task DeclineWithdrawClose_EachHasItsEntry_ByThePartyThatMoved()
    {
        var declined = await DealAsync(_factory);
        await OkAsync(DeclineAsync(declined.Buyer.Client, declined.Offer));
        AssertLast(await StoredAsync(declined.Negotiation), declined.Offer, OfferHistoryEntry.Declined, declined.Buyer.Sub);

        var withdrawn = await DealAsync(_factory);
        await OkAsync(withdrawn.Owner.Client.PostAsync($"/offers/{withdrawn.Offer}/withdraw", null));
        AssertLast(await StoredAsync(withdrawn.Negotiation), withdrawn.Offer, OfferHistoryEntry.Withdrawn, withdrawn.Owner.Sub);

        var closed = await DealAsync(_factory);
        await OkAsync(CloseAsync(closed.Owner.Client, closed.Negotiation));
        AssertLast(await StoredAsync(closed.Negotiation), closed.Offer, OfferHistoryEntry.Cancelled, closed.Owner.Sub);
    }

    [Fact]
    public async Task ExpiryOnRead_TheReadThatExpiresTheNegotiation_WritesTheEntries()
    {
        var deal = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

        using (var read = await deal.Buyer.Client.GetAsync($"/negotiations/{deal.Negotiation}"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
        AssertLast(await StoredAsync(deal.Negotiation), deal.Offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor);

        // An action that finds the end time passed writes them too.
        var other = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, other.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
        using (var accept = await AcceptAsync(other.Buyer.Client, other.Offer))
            Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
        AssertLast(await StoredAsync(other.Negotiation), other.Offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor);
    }

    // Review of pull request #127: readers that loaded the same lapsed negotiation all apply the
    // expiry. It moves the version, so only the first save matches: the entries are written once.
    // A plain read that loses reads the negotiation again and answers Expired, as before T16; a
    // party move that loses gets the engine's write conflict.
    [Fact]
    public async Task ExpiryOnRead_TwoOverlappingReaders_WriteOneSetOfEntries()
    {
        var deal = await DealAsync(_factory);
        var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
        var version = (await NegotiationAsync(_factory, deal.Negotiation)).Version;

        using var first = _factory.Services.CreateScope();
        using var second = _factory.Services.CreateScope();
        using var third = _factory.Services.CreateScope();
        var (dbA, a) = await LoadAsync(first, deal);
        var (dbB, b) = await LoadAsync(second, deal);
        var (dbC, c) = await LoadAsync(third, deal);

        var readA = await ReadOnceAsync(first, dbA, a, deal);
        var readB = await ReadOnceAsync(second, dbB, b, deal);
        Assert.Equal(NegotiationStatus.Expired, readA!.Status);
        Assert.Equal(NegotiationStatus.Expired, readB!.Status);
        Assert.All(readB.Offers, o => Assert.Equal(OfferStatus.Cancelled, o.Status));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => Dealoware.Api.Endpoints.ExpiryOnRead.ApplyAsync(c, dbC, CancellationToken.None));

        await AssertExpiredOnceAsync(deal.Negotiation, version, deal.Offer, buyersOwn);

        // Read again by both parties: 200, Expired, and nothing more is written.
        foreach (var party in new[] { deal.Buyer.Client, deal.Owner.Client })
            await AssertReadsExpiredAsync(party, deal.Negotiation);
        await AssertExpiredOnceAsync(deal.Negotiation, version, deal.Offer, buyersOwn);
    }

    [PostgresOnlyFact]
    public async Task ExpiryOnRead_TwoReadersAtOnce_BothGet200Expired_OneSetOfEntries()
    {
        for (var round = 0; round < 5; round++)
        {
            var deal = await DealAsync(_factory);
            var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
            await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
            var version = (await NegotiationAsync(_factory, deal.Negotiation)).Version;

            await Task.WhenAll(
                AssertReadsExpiredAsync(deal.Buyer.Client, deal.Negotiation),
                AssertReadsExpiredAsync(deal.Owner.Client, deal.Negotiation));

            await AssertExpiredOnceAsync(deal.Negotiation, version, deal.Offer, buyersOwn);
        }
    }

    [PostgresOnlyFact]
    public async Task ExpiryOnRead_TwoScopesAtOnce_OneExpires_TheOtherReadsAgain_OneSetOfEntries()
    {
        for (var round = 0; round < 5; round++)
        {
            var deal = await DealAsync(_factory);
            var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
            await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
            var version = (await NegotiationAsync(_factory, deal.Negotiation)).Version;

            using var first = _factory.Services.CreateScope();
            using var second = _factory.Services.CreateScope();
            var (dbA, a) = await LoadAsync(first, deal);
            var (dbB, b) = await LoadAsync(second, deal);

            var both = await Task.WhenAll(ReadOnceAsync(first, dbA, a, deal), ReadOnceAsync(second, dbB, b, deal));

            Assert.All(both, n => Assert.Equal(NegotiationStatus.Expired, n!.Status));
            await AssertExpiredOnceAsync(deal.Negotiation, version, deal.Offer, buyersOwn);
        }
    }

    [Fact]
    public async Task ExpiryPass_WritesTheEntries_OnceEach()
    {
        var deal = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

        Assert.True(await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow)) >= 1);
        await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));

        var entries = await StoredAsync(deal.Negotiation);
        AssertLast(entries, deal.Offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor);
        Assert.Single(entries, e => e.Action == OfferHistoryEntry.Cancelled);
    }

    [Fact]
    public async Task PauseLimitPass_WritesTheEntries()
    {
        var deal = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, paused.Negotiation)).Status);
        await SetPausedAtAsync(_factory, paused.Negotiation, DateTimeOffset.UtcNow.AddDays(-30));

        using (var scope = _factory.Services.CreateScope())
            await NegotiationPauseLimitPass.RunAsync(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), DateTimeOffset.UtcNow);

        Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, paused.Negotiation)).Status);
        AssertLast(await StoredAsync(paused.Negotiation), paused.Offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor);
    }

    [Fact]
    public async Task CompleteAndReopen_WriteTheEntries_ByTheOwner()
    {
        var completed = await DealAsync(_factory);
        var pausedByComplete = await AnotherSideAsync(_factory, completed);
        await OkAsync(AcceptAsync(completed.Buyer.Client, completed.Offer));
        await OkAsync(CompleteAsync(completed.Owner.Client, completed.Listing));
        AssertLast(await StoredAsync(pausedByComplete.Negotiation), pausedByComplete.Offer, OfferHistoryEntry.Cancelled, completed.Owner.Sub);

        var reopened = await DealAsync(_factory);
        var pausedLong = await AnotherSideAsync(_factory, reopened);
        await OkAsync(AcceptAsync(reopened.Buyer.Client, reopened.Offer));
        await SetPausedAtAsync(_factory, pausedLong.Negotiation, DateTimeOffset.UtcNow.AddDays(-30));
        await OkAsync(ReopenAsync(reopened.Owner.Client, reopened.Listing));
        AssertLast(await StoredAsync(pausedLong.Negotiation), pausedLong.Offer, OfferHistoryEntry.Cancelled, reopened.Owner.Sub);
    }

    [Fact]
    public async Task ListingMaterialEditAndRemove_WriteTheEntries_ByTheOwner()
    {
        var edited = await DealAsync(_factory);
        var version = (await ListingAsync(_factory, edited.Listing)).Version;
        await EditOkAsync(edited.Owner.Client, edited.Listing, Body(name: "Another item"), version);
        AssertLast(await StoredAsync(edited.Negotiation), edited.Offer, OfferHistoryEntry.Cancelled, edited.Owner.Sub);

        var removed = await DealAsync(_factory);
        await RemoveOkAsync(removed.Owner.Client, removed.Listing);
        AssertLast(await StoredAsync(removed.Negotiation), removed.Offer, OfferHistoryEntry.Cancelled, removed.Owner.Sub);
    }

    [Fact]
    public async Task PartyRead_WithholdsTheTermsOfARemovedOffer_TheEntryStays()
    {
        var deal = await DealAsync(_factory);
        var counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m));
        await ReadAsync(_factory, db => db.Offers
            .Where(o => o.Id == deal.Offer)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.DeletedAt, DateTimeOffset.UtcNow)));

        var entries = await HistoryAsync(deal.Buyer.Client, deal.Negotiation);

        Assert.Equal(3, entries.Count);
        Assert.All(entries.Where(e => e.OfferId == deal.Offer), e =>
        {
            Assert.True(e.TermsWithheld);
            Assert.Null(e.Terms);
            Assert.Equal(500m, e.Amount);
        });
        var kept = Assert.Single(entries, e => e.OfferId == counter);
        Assert.False(kept.TermsWithheld);
        Assert.Equal(TermsAsSent, kept.Terms);

        // The stored entries themselves are as written.
        Assert.All(await StoredAsync(deal.Negotiation), e => Assert.Equal(TermsAsSent, e.Terms));
    }

    // ---- support --------------------------------------------------------------------------------

    private static async Task<(DealowareDbContext Db, Negotiation Negotiation)> LoadAsync(IServiceScope scope, Deal deal)
    {
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var negotiation = await scope.ServiceProvider.GetRequiredService<INegotiationRepository>()
            .GetByIdForPartyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.NotNull(negotiation);
        Assert.Equal(NegotiationStatus.Open, negotiation!.Status);
        return (db, negotiation);
    }

    /// <summary>The plain read's expiry, as <c>GET /negotiations/{id}</c> applies it.</summary>
    private static Task<Negotiation?> ReadOnceAsync(IServiceScope scope, DealowareDbContext db, Negotiation copy, Deal deal)
        => Dealoware.Api.Endpoints.ExpiryOnRead.ApplyOnReadAsync(
            copy,
            db,
            ct => scope.ServiceProvider.GetRequiredService<INegotiationRepository>().GetByIdForPartyAsync(deal.Negotiation, deal.Buyer.Sub, ct),
            CancellationToken.None);

    private static async Task AssertReadsExpiredAsync(HttpClient party, Guid negotiation)
    {
        using var read = await party.GetAsync($"/negotiations/{negotiation}");
        var text = await read.Content.ReadAsStringAsync();
        Assert.True(read.StatusCode == HttpStatusCode.OK, $"{(int)read.StatusCode} {text}");
        Assert.Equal("Expired", JsonDocument.Parse(text).RootElement.GetProperty("status").GetString());
    }

    /// <summary>Expired once (one version step), and one cancelled entry by the engine per offer.</summary>
    private async Task AssertExpiredOnceAsync(Guid negotiation, uint versionBefore, params Guid[] offers)
    {
        var stored = await NegotiationAsync(_factory, negotiation);
        Assert.Equal(NegotiationStatus.Expired, stored.Status);
        Assert.Equal(versionBefore + 1, stored.Version);
        foreach (var offer in offers)
            Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, offer)).Status);
        var cancelled = (await StoredAsync(negotiation)).Where(e => e.Action == OfferHistoryEntry.Cancelled).ToList();
        Assert.Equal(offers.Order(), cancelled.Select(e => e.OfferId).Order());
        Assert.All(cancelled, e => Assert.Equal(OfferHistoryEntry.EngineActor, e.Actor));
    }

    private static async Task<List<OfferHistoryEntryResponse>> HistoryAsync(HttpClient party, Guid negotiation)
    {
        using var response = await party.GetAsync($"/negotiations/{negotiation}/history");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        return JsonSerializer.Deserialize<List<OfferHistoryEntryResponse>>(text, Json)!;
    }

    private Task<List<OfferHistoryEntry>> StoredAsync(Guid negotiation)
        => ReadAsync(_factory, async db => (await db.OfferHistory.AsNoTracking()
                .Where(e => e.NegotiationId == negotiation)
                .ToListAsync())
            .OrderBy(e => e.CreatedAt).ThenBy(e => OfferHistoryEntry.RankOf(e.Action)).ThenBy(e => e.Id)
            .ToList());

    /// <summary>The last entry is the given move, with the offer's values as sent.</summary>
    private static void AssertLast(IReadOnlyList<OfferHistoryEntry> entries, Guid offer, string action, string actor)
    {
        Assert.NotEmpty(entries);
        var last = entries[^1];
        Assert.Equal((offer, action, actor), (last.OfferId, last.Action, last.Actor));
        Assert.Equal(TermsAsSent, last.Terms);
        Assert.Equal("USD", last.Currency);
        Assert.Single(entries, e => e.OfferId == offer && e.Action == action);
    }
}
