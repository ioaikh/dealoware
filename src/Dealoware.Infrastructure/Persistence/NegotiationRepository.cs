using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <remarks>
/// The engine's party lookups. A soft-deleted negotiation (admin delete,
/// Spec §11) is not found, exactly like an id that does not exist, and the
/// soft-deleted offers of a negotiation are left out of its offers.
/// </remarks>
public class NegotiationRepository : INegotiationRepository
{
    private readonly DealowareDbContext _context;

    public NegotiationRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<Negotiation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Negotiations
            .Include(n => n.Offers.Where(o => o.DeletedAt == null))
            .FirstOrDefaultAsync(n => n.Id == id && n.DeletedAt == null, cancellationToken);
    }

    public async Task<Negotiation?> GetByIdForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default)
    {
        return await _context.Negotiations
            .Include(n => n.Offers.Where(o => o.DeletedAt == null))
            .FirstOrDefaultAsync(n => n.Id == id && n.DeletedAt == null &&
                (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId), 
                cancellationToken);
    }

    public async Task<IReadOnlyList<Negotiation>> GetByParticipantAsync(string participantId, CancellationToken cancellationToken = default)
    {
        var negotiations = await _context.Negotiations
            .Include(n => n.Offers.Where(o => o.DeletedAt == null))
            .Where(n => n.DeletedAt == null
                        && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId))
            .ToListAsync(cancellationToken);

        return negotiations.OrderByDescending(n => n.CreatedAt).ToList();
    }

    /// <remarks>
    /// Two statements, the lapsed ones first, with one time for both, so a
    /// negotiation's end time is compared once (the domain's test,
    /// <see cref="Negotiation.CheckAndApplyExpiration"/>, is "now at or after
    /// the end"). On PostgreSQL, read committed: each statement sees every
    /// negotiation committed before it starts, a start that held the listing
    /// before the removal's claim included; it waits on a row another
    /// transaction holds, and then checks its conditions again against that
    /// row as committed, so a close or an expiry that got there first is
    /// skipped (spec §11.4).
    /// </remarks>
    public async Task<int> EndOpenNegotiationsOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var expired = await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null
                        && n.EndsAt != null
                        && n.EndsAt <= at)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Expired)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
        var closed = await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Closed)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
        return expired + closed;
    }

    /// <remarks>
    /// One statement. On PostgreSQL, read committed: run after the start's claim on the
    /// listing, it sees every negotiation committed before it starts, so a start that held
    /// the listing first is seen (T12 spec §8.1). The indexes on the listing and on each
    /// party serve it; no index is added (spec §7.2).
    /// </remarks>
    public Task<Guid?> FindLiveNegotiationAsync(Guid artifactId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.Negotiations
            .AsNoTracking()
            .Where(n => n.ArtifactId == artifactId
                        && n.DeletedAt == null
                        && n.Status == NegotiationStatus.Open
                        && (n.EndsAt == null || n.EndsAt > at)
                        && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId))
            .OrderBy(n => n.CreatedAt)
            .ThenBy(n => n.Id)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task AddAsync(Negotiation negotiation, CancellationToken cancellationToken = default)
    {
        await _context.Negotiations.AddAsync(negotiation, cancellationToken);
    }

    public void Update(Negotiation negotiation)
    {
        _context.Negotiations.Update(negotiation);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }
}
