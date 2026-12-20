using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Events;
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
    public async Task<int> CancelOpenOffersOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var negotiationIds = await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
        var changed = await _context.Offers
            .Where(o => o.Status == OfferStatus.Open
                        && o.DeletedAt == null
                        && negotiationIds.Contains(o.NegotiationId))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(o => o.Status, OfferStatus.Cancelled)
                    .SetProperty(o => o.Version, o => o.Version + 1)
                    .SetProperty(o => o.UpdatedAt, at),
                cancellationToken);
        await ReleaseOpenSlotsAsync(negotiationIds, at, cancellationToken);
        await WriteHistoryForNegotiationsAsync(negotiationIds, "cancelled", "engine", at, "offers-cancelled", cancellationToken);
        return changed;
    }

    public async Task<int> MoveOpenOfferAsync(
        Guid id, uint version, OfferStatus to, DateTimeOffset now, CancellationToken cancellationToken = default, string actor = "engine")
    {
        if (to is not (OfferStatus.Accepted or OfferStatus.Declined or OfferStatus.Superseded or OfferStatus.Cancelled or OfferStatus.Withdrawn))
            throw new ArgumentOutOfRangeException(nameof(to), to, "An open offer moves only to Accepted, Declined, Superseded, Cancelled or Withdrawn.");

        var at = now.ToUniversalTime();
        var changed = await _context.Offers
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
        if (changed == 1)
        {
            await ReleaseOpenSlotsOfOffersAsync([id], at, cancellationToken);
            await WriteHistoryForOffersAsync([id], OfferHistoryEntry.ActionFor(to), actor, at, EventType(to), cancellationToken);
        }

        return changed;
    }

    public async Task<int> CancelOpenOffersOfNegotiationsAsync(
        IReadOnlyCollection<Guid> negotiationIds,
        Guid? exceptOfferId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        string actor = "engine")
    {
        if (negotiationIds.Count == 0)
            return 0;

        var at = now.ToUniversalTime();
        var ids = negotiationIds.ToList();
        var changed = await _context.Offers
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
        await ReleaseOpenSlotsAsync(ids, at, cancellationToken);
        await WriteHistoryForNegotiationsAsync(ids, "cancelled", actor, at, "offers-cancelled", cancellationToken);
        return changed;
    }

    public void HoldOpenSlot(OfferOpenSlot slot) => _context.OfferOpenSlots.Add(slot);

    public void StageHistory(Offer offer, string action, string actor, DateTimeOffset now)
        => _context.OfferHistory.Add(OfferHistoryEntry.Record(
            offer.NegotiationId, offer.Id, action, actor, offer.Amount, offer.Currency, offer.Terms, now));

    public async Task<IReadOnlyList<OfferHistoryEntry>> ListHistoryForPartyAsync(
        Guid negotiationId, string participantId, CancellationToken cancellationToken = default)
    {
        var party = await _context.Negotiations.AsNoTracking().AnyAsync(
            n => n.Id == negotiationId && n.DeletedAt == null
                 && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId),
            cancellationToken);
        if (!party)
            return [];

        return await ListHistoryAsync(negotiationId, cancellationToken);
    }

    public async Task<IReadOnlyList<OfferHistoryEntry>> ListHistoryAsync(
        Guid negotiationId, CancellationToken cancellationToken = default)
        => await _context.OfferHistory.AsNoTracking()
            .Where(e => e.NegotiationId == negotiationId)
            .OrderBy(e => e.CreatedAt)
            .ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);

    private static string EventType(OfferStatus status) => status switch
    {
        OfferStatus.Accepted => "offer-accepted",
        OfferStatus.Declined => "offer-declined",
        OfferStatus.Superseded => "offer-countered",
        OfferStatus.Withdrawn => "offer-withdrawn",
        OfferStatus.Cancelled => "offers-cancelled",
        _ => "offer-recorded"
    };

    private async Task WriteHistoryForOffersAsync(
        IReadOnlyCollection<Guid> offerIds, string action, string actor, DateTimeOffset at, string eventType, CancellationToken cancellationToken)
    {
        if (offerIds.Count == 0)
            return;

        var ids = offerIds.ToList();
        var rows = await _context.Offers.AsNoTracking()
            .Where(o => ids.Contains(o.Id))
            .Select(o => new { o.NegotiationId, o.Id, o.Amount, o.Currency, o.Terms })
            .ToListAsync(cancellationToken);
        foreach (var o in rows)
        {
            _context.OfferHistory.Add(OfferHistoryEntry.Record(
                o.NegotiationId, o.Id, action, actor, o.Amount, o.Currency, o.Terms, at));
            EngineEventLog.Add(_context, eventType, at, actor, o.NegotiationId, o.Id);
        }
    }

    private async Task WriteHistoryForNegotiationsAsync(
        IReadOnlyCollection<Guid> negotiationIds, string action, string actor, DateTimeOffset at, string eventType, CancellationToken cancellationToken)
    {
        if (negotiationIds.Count == 0)
            return;

        var ids = negotiationIds.ToList();
        var rows = await _context.Offers.AsNoTracking()
            .Where(o => ids.Contains(o.NegotiationId) && o.Status == OfferStatus.Cancelled && o.UpdatedAt == at)
            .Select(o => new { o.NegotiationId, o.Id, o.Amount, o.Currency, o.Terms })
            .ToListAsync(cancellationToken);
        foreach (var o in rows)
        {
            _context.OfferHistory.Add(OfferHistoryEntry.Record(
                o.NegotiationId, o.Id, action, actor, o.Amount, o.Currency, o.Terms, at));
            EngineEventLog.Add(_context, eventType, at, actor, o.NegotiationId, o.Id);
        }
    }

    public Task ReleaseOpenSlotsOfOffersAsync(IReadOnlyCollection<Guid> offerIds, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (offerIds.Count == 0)
            return Task.CompletedTask;

        var at = now.ToUniversalTime();
        var ids = offerIds.ToList();
        return _context.OfferOpenSlots
            .Where(s => s.ReleasedAt == null && ids.Contains(s.OfferId))
            .ExecuteUpdateAsync(s => s.SetProperty(slot => slot.ReleasedAt, at), cancellationToken);
    }

    private Task ReleaseOpenSlotsAsync(List<Guid> negotiationIds, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (negotiationIds.Count == 0)
            return Task.CompletedTask;

        return _context.OfferOpenSlots
            .Where(s => s.ReleasedAt == null
                        && negotiationIds.Contains(s.NegotiationId)
                        && _context.Offers.Any(o => o.Id == s.OfferId && o.Status != OfferStatus.Open))
            .ExecuteUpdateAsync(s => s.SetProperty(slot => slot.ReleasedAt, at), cancellationToken);
    }

    public async Task<(IReadOnlyList<Offer> Items, string? NextCursor)> PageForPartyAsync(
        string participantId,
        OfferStatus? status,
        int limit,
        PartyListCursor.Place? after,
        CancellationToken cancellationToken = default)
    {
        var query =
            from o in _context.Offers.AsNoTracking()
            join n in _context.Negotiations.AsNoTracking() on o.NegotiationId equals n.Id
            where o.DeletedAt == null && n.DeletedAt == null
                  && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId)
            select o;
        if (status is { } wanted)
            query = query.Where(o => o.Status == wanted);
        if (after is { } place)
        {
            query = query.Where(o => o.CreatedAt < place.CreatedAt
                                     || (o.CreatedAt == place.CreatedAt && o.Id.CompareTo(place.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        return Page(rows, limit, o => o.CreatedAt, o => o.Id);
    }

    private static (IReadOnlyList<T> Items, string? NextCursor) Page<T>(
        List<T> rows, int limit, Func<T, DateTimeOffset> createdAt, Func<T, Guid> id)
    {
        string? next = null;
        if (rows.Count > limit)
        {
            rows.RemoveAt(rows.Count - 1);
            var last = rows[^1];
            next = PartyListCursor.Encode(createdAt(last), id(last));
        }

        return (rows, next);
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
