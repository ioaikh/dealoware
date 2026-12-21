using Dealoware.Api.Negotiations;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-05 (task document 2.1): the bulk paths under PostgreSQL races. Whichever writer gets a
/// row first moves it and writes its events; the other neither moves it nor reports it. So every
/// ended negotiation has exactly one end event, of its outcome, and every cancelled offer
/// exactly one <c>offer-cancelled</c>; a negotiation or offer still live has none. Each race
/// runs several rounds. In the PostgreSQL job's filter.
/// </summary>
[Collection("WebAppTests")]
public class EventRacePostgresTests
{
    private const int Rounds = 5;

    private readonly IsolatedWebApplicationFactory _factory;

    public EventRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [PostgresOnlyFact]
    public async Task T17_05_TheAcceptsExpiryOfLapsedOthers_AgainstTheEndTimeTask()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var lapsed = await AnotherSideAsync(_factory, deal);
            await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

            await Task.WhenAll(
                OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)),
                ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow, _ => { })));

            Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, lapsed.Negotiation)).Status);
            await AssertOneEventPerMoveAsync(deal.Listing);
        }
    }

    [PostgresOnlyFact]
    public async Task T17_05_TheAcceptsExpiryOfLapsedOthers_AgainstTheExpiryOnRead()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var lapsed = await AnotherSideAsync(_factory, deal);
            await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

            await Task.WhenAll(
                OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer)),
                StatusReadAsync(lapsed.Buyer.Client, lapsed.Negotiation));

            Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, lapsed.Negotiation)).Status);
            await AssertOneEventPerMoveAsync(deal.Listing);
        }
    }

    [PostgresOnlyFact]
    public async Task T17_05_TheRemoval_AgainstAPartysClose()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            var other = await AnotherSideAsync(_factory, deal);

            var removal = RemoveAsync(deal.Owner.Client, deal.Listing);
            var close = CloseAsync(other.Buyer.Client, other.Negotiation);
            (await removal).Dispose();
            (await close).Dispose();

            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, other.Negotiation)).Status);
            await AssertOneEventPerMoveAsync(deal.Listing);
        }
    }

    [PostgresOnlyFact]
    public async Task T17_05_TheComplete_AgainstThePauseLimitTask()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, paused) = await PausedPastTheLimitAsync();

            await Task.WhenAll(
                OkAsync(CompleteAsync(deal.Owner.Client, deal.Listing)),
                ReadAsync(_factory, db => NegotiationPauseLimitPass.RunAsync(db, DateTimeOffset.UtcNow, negotiationFault: _ => { })));

            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, paused.Negotiation)).Status);
            await AssertOneEventPerMoveAsync(deal.Listing);
        }
    }

    [PostgresOnlyFact]
    public async Task T17_05_TheReopen_AgainstThePauseLimitTask()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (deal, paused) = await PausedPastTheLimitAsync();

            await Task.WhenAll(
                OkAsync(ReopenAsync(deal.Owner.Client, deal.Listing)),
                ReadAsync(_factory, db => NegotiationPauseLimitPass.RunAsync(db, DateTimeOffset.UtcNow, negotiationFault: _ => { })));

            Assert.Equal(NegotiationStatus.Closed, (await NegotiationAsync(_factory, paused.Negotiation)).Status);
            await AssertOneEventPerMoveAsync(deal.Listing);
        }
    }

    [PostgresOnlyFact]
    public async Task T17_05_TwoOverlappingExpiriesOnRead()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var deal = await DealAsync(_factory);
            await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
            await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

            await Task.WhenAll(
                StatusReadAsync(deal.Buyer.Client, deal.Negotiation),
                StatusReadAsync(deal.Owner.Client, deal.Negotiation));

            await AssertOneEventPerMoveAsync(deal.Listing);
            Assert.Single(await EventsOfNegotiationAsync(_factory, deal.Negotiation), e => e.Type == EngineEvent.NegotiationExpired);
        }
    }

    /// <summary>A reserved listing with another negotiation paused for longer than the limit.</summary>
    private async Task<(Deal Deal, Side Paused)> PausedPastTheLimitAsync()
    {
        var deal = await DealAsync(_factory);
        var paused = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        await SetPausedAtAsync(_factory, paused.Negotiation, DateTimeOffset.UtcNow.AddDays(-30));
        return (deal, paused);
    }

    /// <summary>
    /// Each ended negotiation of the listing has exactly one end event, of its outcome; each
    /// cancelled offer exactly one <c>offer-cancelled</c>; the rest none.
    /// </summary>
    private async Task AssertOneEventPerMoveAsync(Guid listing)
    {
        var events = await EventsOfListingAsync(_factory, listing);
        foreach (var n in await NegotiationsOfListingAsync(_factory, listing))
        {
            var ends = events
                .Where(e => e.NegotiationId == n.Id && e.Type is EngineEvent.NegotiationExpired or EngineEvent.NegotiationClosed)
                .Select(e => e.Type)
                .ToList();
            var expected = n.Status switch
            {
                NegotiationStatus.Expired => new[] { EngineEvent.NegotiationExpired },
                NegotiationStatus.Closed => new[] { EngineEvent.NegotiationClosed },
                _ => Array.Empty<string>()
            };
            Assert.True(expected.SequenceEqual(ends), $"Negotiation {n.Id} is {n.Status}; its end events: {string.Join(", ", ends)}");
        }

        foreach (var o in await OffersOfListingAsync(_factory, listing))
        {
            var cancels = events.Count(e => e.OfferId == o.Id && e.Type == EngineEvent.OfferCancelled);
            Assert.True(
                cancels == (o.Status == OfferStatus.Cancelled ? 1 : 0),
                $"Offer {o.Id} is {o.Status}; {cancels} offer-cancelled events.");
        }
    }
}
