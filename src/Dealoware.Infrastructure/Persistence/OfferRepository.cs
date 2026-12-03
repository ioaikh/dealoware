using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <remarks>
/// The engine's party lookups. A soft-deleted offer, or an offer of a
/// soft-deleted negotiation (admin delete, Spec §11), is not found, exactly
/// like an id that does not exist, and is left out of every list.
/// </remarks>
public class OfferRepository : IOfferRepository
{
    private readonly DealowareDbContext _context;

    public OfferRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<Offer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Offers
            .FirstOrDefaultAsync(o => o.Id == id && o.DeletedAt == null, cancellationToken);
    }

    public async Task<Offer?> GetByIdForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default)
    {
        return await (from o in _context.Offers
                      join n in _context.Negotiations on o.NegotiationId equals n.Id
                      where o.Id == id && o.DeletedAt == null && n.DeletedAt == null &&
                            (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId)
                      select o)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Offer>> GetByParticipantAsync(string participantId, CancellationToken cancellationToken = default)
    {
        var offers = await (from o in _context.Offers
                            join n in _context.Negotiations on o.NegotiationId equals n.Id
                            where o.DeletedAt == null && n.DeletedAt == null
                                  && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId)
                            select o)
            .ToListAsync(cancellationToken);
        
        return offers.OrderByDescending(o => o.CreatedAt).ToList();
    }

    public async Task<IReadOnlyList<Offer>> GetByNegotiationAsync(Guid negotiationId, CancellationToken cancellationToken = default)
    {
        return await _context.Offers
            .Where(o => o.NegotiationId == negotiationId && o.DeletedAt == null)
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Offer>> GetOpenByNegotiationAsync(Guid negotiationId, CancellationToken cancellationToken = default)
    {
        return await _context.Offers
            .Where(o => o.NegotiationId == negotiationId && o.Status == OfferStatus.Open && o.DeletedAt == null)
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// On PostgreSQL, read committed: the statement sees every offer committed
    /// before it starts; it waits on a row another transaction holds, and then
    /// checks its conditions again against that row as committed, so an
    /// accept that got there first is skipped (spec §11.4).
    /// </remarks>
    public Task<int> CancelOpenOffersOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.Offers
            .Where(o => o.Status == OfferStatus.Open
                        && o.DeletedAt == null
                        && _context.Negotiations.Any(n => n.Id == o.NegotiationId && n.ArtifactId == artifactId))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(o => o.Status, OfferStatus.Cancelled)
                    .SetProperty(o => o.Version, o => o.Version + 1)
                    .SetProperty(o => o.UpdatedAt, at),
                cancellationToken);
    }

    public Task<int> MoveOpenOfferAsync(Guid id, uint version, OfferStatus to, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (to is not (OfferStatus.Accepted or OfferStatus.Declined or OfferStatus.Superseded or OfferStatus.Cancelled))
            throw new ArgumentOutOfRangeException(nameof(to), to, "An open offer moves only to Accepted, Declined, Superseded or Cancelled.");

        var at = now.ToUniversalTime();
        return _context.Offers
            .Where(o => o.Id == id
                        && o.Status == OfferStatus.Open
                        && o.Version == version
                        && o.DeletedAt == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(o => o.Status, to)
                    .SetProperty(o => o.Version, o => o.Version + 1)
                    .SetProperty(o => o.UpdatedAt, at),
                cancellationToken);
    }

    public Task<int> CancelOpenOffersOfNegotiationsAsync(
        IReadOnlyCollection<Guid> negotiationIds,
        Guid? exceptOfferId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (negotiationIds.Count == 0)
            return Task.FromResult(0);

        var at = now.ToUniversalTime();
        var ids = negotiationIds.ToList();
        return _context.Offers
            .Where(o => ids.Contains(o.NegotiationId)
                        && o.Status == OfferStatus.Open
                        && o.DeletedAt == null
                        && (exceptOfferId == null || o.Id != exceptOfferId))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(o => o.Status, OfferStatus.Cancelled)
                    .SetProperty(o => o.Version, o => o.Version + 1)
                    .SetProperty(o => o.UpdatedAt, at),
                cancellationToken);
    }

    public async Task AddAsync(Offer offer, CancellationToken cancellationToken = default)
    {
        await _context.Offers.AddAsync(offer, cancellationToken);
    }

    public void Update(Offer offer)
    {
        _context.Offers.Update(offer);
    }

    public void UpdateRange(IEnumerable<Offer> offers)
    {
        _context.Offers.UpdateRange(offers);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }
}
