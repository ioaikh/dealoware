using Dealoware.Domain.Events;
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
    /// On PostgreSQL, read committed: the hold sees every offer committed before it starts; it
    /// waits on a row another transaction holds, and then checks its conditions again against
    /// that row as committed, so an accept that got there first is skipped (spec §11.4).
    /// T16 (E3.7): the offers are held first (their version set to itself), then read by ID, then
    /// cancelled by ID: no other writer changes a held row before this transaction ends, and the
    /// caller holds the listing row, so no offer joins meanwhile. The history entries name
    /// exactly the offers cancelled here; no time is matched.
    /// T15 (E3.8): then, in the same transaction, the slots of the listing's offers that are no
    /// longer Open are released.
    /// T17 (E7.1): and one <c>offer-cancelled</c> event per offer cancelled, with
    /// <paramref name="reason"/>, beside its history entry. T17 (review B3): before the offers,
    /// the listing's Open and Paused negotiations that have an open offer are held (their
    /// version set to itself), so the lock order is listing, negotiations, offers, as on every
    /// other path that moves offers, and each negotiation's events are numbered in its commit
    /// order (task document 2.1).
    /// </remarks>
    public async Task<int> CancelOpenOffersOfListingAsync(Guid artifactId, DateTimeOffset now, string actor, string reason, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.DeletedAt == null
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                        && _context.Offers.Any(o => o.NegotiationId == n.Id && o.Status == OfferStatus.Open && o.DeletedAt == null))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);

        IQueryable<Offer> OpenOfListing() => _context.Offers
            .Where(o => o.Status == OfferStatus.Open
                        && o.DeletedAt == null
                        && _context.Negotiations.Any(n => n.Id == o.NegotiationId && n.ArtifactId == artifactId));

        var held = await HoldAsync(OpenOfListing(), cancellationToken);
        var changed = await CancelHeldAsync(held, at, cancellationToken);
        await _context.OfferOpenSlots
            .Where(s => s.ReleasedAt == null
                        && _context.Negotiations.Any(n => n.Id == s.NegotiationId && n.ArtifactId == artifactId)
                        && _context.Offers.Any(o => o.Id == s.OfferId && o.Status != OfferStatus.Open))
            .ExecuteUpdateAsync(s => s.SetProperty(slot => slot.ReleasedAt, at), cancellationToken);
        await StageHistoryAsync(held, OfferHistoryEntry.Cancelled, actor, at, reason, doorwayBotId: null, cancellationToken);
        return changed;
    }

    public async Task<int> MoveOpenOfferAsync(Guid id, uint version, OfferStatus to, DateTimeOffset now, string actor, Guid? doorwayBotId, CancellationToken cancellationToken = default)
    {
        if (to is not (OfferStatus.Accepted or OfferStatus.Declined or OfferStatus.Superseded or OfferStatus.Cancelled or OfferStatus.Withdrawn))
            throw new ArgumentOutOfRangeException(nameof(to), to, "An open offer moves only to Accepted, Declined, Superseded, Cancelled or Withdrawn.");
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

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
            await StageHistoryAsync([id], OfferHistoryEntry.ActionFor(to), actor, at, eventReason: null, doorwayBotId, cancellationToken);
        }

        return changed;
    }

    public async Task<int> CancelOpenOffersOfNegotiationsAsync(
        IReadOnlyCollection<Guid> negotiationIds,
        Guid? exceptOfferId,
        DateTimeOffset now,
        string actor,
        string reason,
        Guid? doorwayBotId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (negotiationIds.Count == 0)
            return 0;

        var at = now.ToUniversalTime();
        var ids = negotiationIds.ToList();
        var held = await HoldAsync(
            _context.Offers.Where(o => ids.Contains(o.NegotiationId)
                                       && o.Status == OfferStatus.Open
                                       && o.DeletedAt == null
                                       && (exceptOfferId == null || o.Id != exceptOfferId)),
            cancellationToken);
        var changed = await CancelHeldAsync(held, at, cancellationToken);
        await ReleaseOpenSlotsAsync(ids, at, cancellationToken);
        await StageHistoryAsync(held, OfferHistoryEntry.Cancelled, actor, at, reason, doorwayBotId, cancellationToken);
        return changed;
    }

    /// <summary>
    /// T16 (E3.7): takes the open offers <paramref name="open"/> selects (a claim: the version set
    /// to itself), then reads their IDs. On PostgreSQL the claim waits for a writer already on a
    /// row and then skips it if that writer moved it on from Open; on SQLite the caller's
    /// transaction already holds the database's write lock. The rows read are held until the
    /// transaction ends, so the cancel by ID below changes exactly them.
    /// </summary>
    private async Task<List<Guid>> HoldAsync(IQueryable<Offer> open, CancellationToken cancellationToken)
    {
        var claimed = await open.ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, o => o.Version), cancellationToken);
        if (claimed == 0)
            return [];
        return await open.AsNoTracking().OrderBy(o => o.Id).Select(o => o.Id).ToListAsync(cancellationToken);
    }

    /// <summary>The held offers, by ID, to Cancelled: the next version and the time of change.</summary>
    private Task<int> CancelHeldAsync(List<Guid> held, DateTimeOffset at, CancellationToken cancellationToken)
        => held.Count == 0
            ? Task.FromResult(0)
            : _context.Offers
                .Where(o => held.Contains(o.Id) && o.Status == OfferStatus.Open && o.DeletedAt == null)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(o => o.Status, OfferStatus.Cancelled)
                        .SetProperty(o => o.Version, o => o.Version + 1)
                        .SetProperty(o => o.UpdatedAt, at),
                    cancellationToken);

    /// <summary>
    /// T16 (E3.7): one history entry for each of these offers, with its values as stored, added to
    /// the context; the caller's save before its commit writes them. T17 (E7.1): with an
    /// <paramref name="eventReason"/>, an <c>offer-cancelled</c> event for each too, in the same
    /// order (a single move's own event is its caller's to stage). T22b: each entry with
    /// <paramref name="doorwayBotId"/>, the assistant bot of a doorway move, or null.
    /// </summary>
    private async Task StageHistoryAsync(
        List<Guid> offerIds,
        string action,
        string actor,
        DateTimeOffset at,
        string? eventReason,
        Guid? doorwayBotId,
        CancellationToken cancellationToken)
    {
        if (offerIds.Count == 0)
            return;

        var rows = await _context.Offers.AsNoTracking()
            .Where(o => offerIds.Contains(o.Id))
            .Select(o => new { o.Id, o.NegotiationId, o.Amount, o.Currency, o.Terms })
            .ToListAsync(cancellationToken);
        foreach (var row in rows.OrderBy(r => r.Id))
        {
            _context.OfferHistory.Add(OfferHistoryEntry.Record(
                row.NegotiationId, row.Id, action, actor, row.Amount, row.Currency, row.Terms, at, doorwayBotId));
            if (eventReason is not null)
            {
                _context.EngineEvents.Add(EngineEvent.Record(
                    EngineEvent.OfferCancelled, at, actor, negotiationId: row.NegotiationId, offerId: row.Id, reason: eventReason,
                    amount: row.Amount, currency: row.Currency));
            }
        }
    }

    public void RecordHistory(Offer offer, string action, string actor, DateTimeOffset now, Guid? doorwayBotId)
        => _context.OfferHistory.Add(OfferHistoryEntry.Of(offer, action, actor, now, doorwayBotId));

    public async Task<IReadOnlyList<OfferHistoryRead>> ListHistoryAsync(Guid negotiationId, CancellationToken cancellationToken = default)
    {
        var rows = await (from h in _context.OfferHistory.AsNoTracking()
                          where h.NegotiationId == negotiationId
                          select new
                          {
                              Entry = h,
                              Removed = _context.Offers.Any(o => o.Id == h.OfferId && o.DeletedAt != null)
                          })
            .ToListAsync(cancellationToken);
        return rows
            .OrderBy(r => r.Entry.CreatedAt)
            .ThenBy(r => OfferHistoryEntry.RankOf(r.Entry.Action))
            .ThenBy(r => r.Entry.Id)
            .Select(r => new OfferHistoryRead(r.Entry, r.Removed))
            .ToList();
    }

    public void HoldOpenSlot(OfferOpenSlot slot) => _context.OfferOpenSlots.Add(slot);

    public Task ReleaseStaleOpenSlotAsync(Guid negotiationId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.OfferOpenSlots
            .Where(s => s.ReleasedAt == null
                        && s.NegotiationId == negotiationId
                        && s.FromParticipantId == participantId
                        && !_context.Offers.Any(o => o.Id == s.OfferId && o.Status == OfferStatus.Open && o.DeletedAt == null))
            .ExecuteUpdateAsync(s => s.SetProperty(slot => slot.ReleasedAt, at), cancellationToken);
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

    /// <summary>
    /// T15 (E3.8): releases the holding slots, in these negotiations, of offers no longer Open.
    /// An offer another writer left Open (the one an accept keeps) keeps its slot.
    /// </summary>
    private Task ReleaseOpenSlotsAsync(List<Guid> negotiationIds, DateTimeOffset at, CancellationToken cancellationToken)
        => _context.OfferOpenSlots
            .Where(s => s.ReleasedAt == null
                        && negotiationIds.Contains(s.NegotiationId)
                        && _context.Offers.Any(o => o.Id == s.OfferId && o.Status != OfferStatus.Open))
            .ExecuteUpdateAsync(s => s.SetProperty(slot => slot.ReleasedAt, at), cancellationToken);

    public async Task<IReadOnlyList<Offer>> PageForPartyAsync(
        string participantId,
        OfferStatus? status,
        int take,
        PartyListPlace? after,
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

        return await query
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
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

    public async Task<ILookup<Guid, Offer>> GetStandingAsync(IReadOnlyCollection<Guid> negotiationIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(negotiationIds);
        var offers = negotiationIds.Count == 0
            ? []
            : await _context.Offers
                .AsNoTracking()
                .Where(o => negotiationIds.Contains(o.NegotiationId) && o.DeletedAt == null
                            && (o.Status == OfferStatus.Open || o.Status == OfferStatus.Accepted))
                .ToListAsync(cancellationToken);
        return offers.ToLookup(o => o.NegotiationId);
    }
}
