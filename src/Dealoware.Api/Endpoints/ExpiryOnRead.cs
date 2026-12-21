using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T16 (E3.7): the expiry a party's read or write applies to a negotiation past its end time
/// (<see cref="Negotiation.CheckAndApplyExpiration"/>), with a <c>cancelled</c> history entry by
/// the engine for each open offer it cancels. The entries are added to the context, and the
/// caller's save, which writes the expiry, writes them in the same transaction.
/// </summary>
internal static class ExpiryOnRead
{
    /// <summary>What <see cref="Negotiation.CheckAndApplyExpiration"/> returns: true when it is or has become Expired.</summary>
    internal static bool Apply(Negotiation negotiation, IOfferRepository offers)
    {
        var open = negotiation.Offers.Where(o => o.Status == OfferStatus.Open).ToList();
        var now = DateTimeOffset.UtcNow;
        var expired = negotiation.CheckAndApplyExpiration(now);
        foreach (var offer in open.Where(o => o.Status == OfferStatus.Cancelled))
            offers.RecordHistory(offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor, now);
        return expired;
    }
}
