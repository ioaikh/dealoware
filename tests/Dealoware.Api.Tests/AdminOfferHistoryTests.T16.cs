using System.Text.Json;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// T16 (E3.7), the operator's paths into the offer history (decision 6 of 20 December 2026):
/// close and expire of a negotiation (a cancelled entry for each of its open offers), the cancel
/// of one offer (an operator-correction entry), and every delete that removes offers (a removed
/// entry for each live offer it removes), all by <c>operator</c>, in the action's transaction.
/// The operator's read, <c>/admin/api/negotiations/{id}/history</c>, shows every entry with its
/// terms, those of a removed offer too (decision 8), and follows the admin read rules.
/// </summary>
public partial class AdminOfferHistoryTests
{
    public static TheoryData<string> HistoryActions => new()
    {
        "close-negotiation", "expire-negotiation", "cancel-offer",
        "delete-offer", "delete-open-negotiation", "delete-closed-negotiation", "delete-participant",
        // The listing's delete is refused while any of its negotiations is not deleted, so it
        // removes no offer itself: its last negotiation's delete, which comes first, removes them.
        "delete-artifact"
    };

    [Theory]
    [MemberData(nameof(HistoryActions))]
    public async Task T16_AnOperatorAction_WritesOneEntryForEachOfferItEndsOrRemoves(string action)
    {
        var seed = await SeedAsync();
        var session = await NewSessionAsync();
        var before = await OffersAsync();

        var reply = await ActAsync(action, seed, session);

        Assert.True(reply.Status == 200, $"{action}: {reply.Status} {reply.Body}");
        var after = await OffersAsync();
        var (expectedAction, offers) = action switch
        {
            "close-negotiation" => (OfferHistoryEntry.Cancelled, Changed(before, after)),
            "expire-negotiation" => (OfferHistoryEntry.Cancelled, Changed(before, after)),
            "cancel-offer" => (OfferHistoryEntry.OperatorCorrection, new[] { seed.Open1.Id }),
            _ => (OfferHistoryEntry.Removed, NewlyDeleted(before, after))
        };
        Assert.NotEmpty(offers);

        var entries = await HistoryOfAsync(seed.AllOffers.Select(o => o.Id));
        Assert.Equal(offers.Order(), entries.Select(e => e.OfferId).Order());
        Assert.All(entries, e =>
        {
            Assert.Equal(expectedAction, e.Action);
            Assert.Equal(OfferHistoryEntry.OperatorActor, e.Actor);
            Assert.Equal(Terms, e.Terms);
            Assert.Equal(before[e.OfferId].NegotiationId, e.NegotiationId);
        });
    }

    [Fact]
    public async Task T16_ARefusedOperatorAction_WritesNoEntry()
    {
        var seed = await SeedAsync();
        var session = await NewSessionAsync();

        var stale = await PatchAsync("offers", seed.Open1.Id, new { status = "Cancelled" }, session, "\"999\"");
        Assert.NotEqual(200, stale.Status);
        var noToken = await SendAsync(HttpMethod.Delete, $"/admin/api/offers/{seed.Open2.Id}", session);
        Assert.NotEqual(200, noToken.Status);

        Assert.Empty(await HistoryOfAsync(seed.AllOffers.Select(o => o.Id)));
    }

    [Fact]
    public async Task T16_TheOperatorsRead_ShowsEveryEntry_TheTermsOfARemovedOfferToo()
    {
        var seed = await SeedAsync();
        var session = await NewSessionAsync();
        Assert.Equal(200, (await ActAsync("cancel-offer", seed, session)).Status);
        Assert.Equal(200, (await ActAsync("delete-offer", seed, session)).Status);

        var reply = await SendAsync(HttpMethod.Get, $"/admin/api/negotiations/{seed.Open.Id}/history", session);
        Assert.True(reply.Status == 200, $"{reply.Status} {reply.Body}");
        var items = JsonDocument.Parse(reply.Body).RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);

        var corrected = Assert.Single(items, i => i.GetProperty("offerId").GetGuid() == seed.Open1.Id);
        Assert.Equal(OfferHistoryEntry.OperatorCorrection, corrected.GetProperty("action").GetString());
        Assert.False(corrected.TryGetProperty("offerDeleted", out _));

        var removed = Assert.Single(items, i => i.GetProperty("offerId").GetGuid() == seed.Open2.Id);
        Assert.Equal(OfferHistoryEntry.Removed, removed.GetProperty("action").GetString());
        Assert.Equal(OfferHistoryEntry.OperatorActor, removed.GetProperty("actor").GetString());
        Assert.Equal(Terms, removed.GetProperty("terms").GetString());
        Assert.Equal(200.20m, removed.GetProperty("amount").GetDecimal());
        Assert.True(removed.GetProperty("offerDeleted").GetBoolean());
        Assert.True(removed.TryGetProperty("createdAt", out _));

        // A deleted negotiation: shown only with the "Show deleted" toggle; none at all is 404.
        Assert.Equal(200, (await ActAsync("delete-open-negotiation", seed, session)).Status);
        Assert.Equal(404, (await SendAsync(HttpMethod.Get, $"/admin/api/negotiations/{seed.Open.Id}/history", session)).Status);
        var shown = await SendAsync(HttpMethod.Get, $"/admin/api/negotiations/{seed.Open.Id}/history?includeDeleted=true", session);
        Assert.True(shown.Status == 200, $"{shown.Status} {shown.Body}");
        Assert.True(JsonDocument.Parse(shown.Body).RootElement.GetProperty("items").GetArrayLength() > 2);
        Assert.Equal(404, (await SendAsync(HttpMethod.Get, $"/admin/api/negotiations/{Guid.NewGuid()}/history", session)).Status);
    }

    private static Guid[] Changed(IReadOnlyDictionary<Guid, OfferRow> before, IReadOnlyDictionary<Guid, OfferRow> after)
        => before.Where(b => b.Value.Status != after[b.Key].Status).Select(b => b.Key).ToArray();

    private static Guid[] NewlyDeleted(IReadOnlyDictionary<Guid, OfferRow> before, IReadOnlyDictionary<Guid, OfferRow> after)
        => before.Where(b => b.Value.DeletedAt is null && after[b.Key].DeletedAt is not null).Select(b => b.Key).ToArray();

    private async Task<List<OfferHistoryEntry>> HistoryOfAsync(IEnumerable<Guid> offers)
    {
        var ids = offers.ToList();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        return await db.OfferHistory.AsNoTracking().Where(e => ids.Contains(e.OfferId)).ToListAsync();
    }
}
