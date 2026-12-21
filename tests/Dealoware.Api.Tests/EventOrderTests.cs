using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-07 (task document 2.1, "Order"): events staged in one change get ascending
/// <see cref="EngineEvent.Sequence"/> numbers in the order they were staged, and a later change's
/// events come after an earlier one's. Run on both databases (the PostgreSQL job's filter names
/// the class).
/// </summary>
[Collection("WebAppTests")]
public class EventOrderTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public EventOrderTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_07_EventsStagedInOneSave_AreNumberedInStagingOrder()
    {
        var listing = Guid.NewGuid();
        var staged = new List<Guid>();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            var log = scope.ServiceProvider.GetRequiredService<IEngineEventLog>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 40; i++)
            {
                // Mixed types and IDs, so no other key could give the same order by chance.
                var e = EngineEvent.Record(
                    i % 2 == 0 ? EngineEvent.ListingReopened : EngineEvent.ListingReserved,
                    now.AddSeconds(-i),
                    EngineEvent.ActorEngine,
                    artifactId: listing);
                log.Stage(e);
                staged.Add(e.Id);
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        var stored = await EventsOfListingAsync(_factory, listing);
        Assert.Equal(staged, stored.Select(e => e.Id));
        Assert.True(stored.Zip(stored.Skip(1)).All(p => p.First.Sequence < p.Second.Sequence));
    }

    [Fact]
    public async Task T17_07_AChangesEvents_FollowItsMoves_AndALaterChangeComesAfter()
    {
        var deal = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, deal);
        var spare = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        await OkAsync(ReopenAsync(deal.Owner.Client, deal.Listing));

        var events = await EventsOfListingAsync(_factory, deal.Listing);
        var types = events.Select(e => (e.Type, e.NegotiationId, e.OfferId)).ToList();
        int At(string type, Guid? negotiation = null, Guid? offer = null)
            => types.FindIndex(t => t.Type == type && (negotiation is null || t.NegotiationId == negotiation) && (offer is null || t.OfferId == offer));

        Assert.True(At(EngineEvent.NegotiationStarted, deal.Negotiation) < At(EngineEvent.OfferPlaced, deal.Negotiation, deal.Offer));
        Assert.True(At(EngineEvent.OfferPlaced, deal.Negotiation, spare) < At(EngineEvent.ListingReserved));
        Assert.True(At(EngineEvent.ListingReserved) < At(EngineEvent.NegotiationPaused, paused.Negotiation));
        Assert.True(At(EngineEvent.NegotiationPaused, paused.Negotiation) < At(EngineEvent.OfferAccepted, deal.Negotiation, deal.Offer));
        Assert.True(At(EngineEvent.OfferAccepted, deal.Negotiation, deal.Offer) < At(EngineEvent.OfferCancelled, deal.Negotiation, spare));
        Assert.True(At(EngineEvent.OfferCancelled, deal.Negotiation, spare) < At(EngineEvent.NegotiationResumed, paused.Negotiation));
        Assert.True(At(EngineEvent.NegotiationResumed, paused.Negotiation) < At(EngineEvent.ListingReopened));
        Assert.Equal(events.OrderBy(e => e.Sequence).Select(e => e.Id), events.Select(e => e.Id));
    }
}
