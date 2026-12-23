using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T21c (task document 2.5): the copy that applies to one side of one negotiation. One statement
/// on the caller's context (inside its transaction when there is one, as the accept's): the
/// side's live copies whose target is the negotiation, or, for a negotiation whose start did not
/// run the copy step (the marker false), the negotiation's listing while the side owns it, joined
/// to the negotiation (the side a party) and, by a left join, its listing. It names
/// <c>AttachedStrategies</c>, <c>Negotiations</c> and <c>Artifacts</c> only, never
/// <c>Strategies</c>, takes no lock and filters on no status. At most two rows come back (one
/// live copy per side and target); the negotiation's wins (question 1 (a)).
/// <para>
/// T62 (task document 2.3): the listing's copy is read only for an unmarked negotiation (T21's
/// rule 3); for a marked one only the side's own copy on the negotiation applies, even when its
/// listing row is gone.
/// </para>
/// </summary>
public sealed class StrategyResolver : IStrategyResolver
{
    private readonly DealowareDbContext _context;

    public StrategyResolver(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<AppliedStrategy?> ForSideAsync(Guid negotiationId, string sub, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sub))
            return null;

        var copies = await (
                from c in _context.AttachedStrategies.AsNoTracking()
                where c.OwnerParticipantId == sub && c.DetachedAt == null
                from n in _context.Negotiations.AsNoTracking()
                where n.Id == negotiationId && (n.PartyAParticipantId == sub || n.PartyBParticipantId == sub)
                join l in _context.Artifacts.AsNoTracking() on n.ArtifactId equals l.Id into listings
                from l in listings.DefaultIfEmpty()
                where (c.TargetKind == StrategyTargetKind.Negotiation && c.TargetId == n.Id)
                      || (!n.StrategyCopiedAtStart
                          && c.TargetKind == StrategyTargetKind.Listing
                          && c.TargetId == l!.Id
                          && l.OwnerParticipantId == sub)
                select c)
            .ToListAsync(cancellationToken);

        var onNegotiation = copies.FirstOrDefault(c => c.TargetKind == StrategyTargetKind.Negotiation);
        if (onNegotiation is not null)
            return new AppliedStrategy(onNegotiation, StrategyTargetKind.Negotiation);

        var onListing = copies.FirstOrDefault(c => c.TargetKind == StrategyTargetKind.Listing);
        return onListing is null ? null : new AppliedStrategy(onListing, StrategyTargetKind.Listing);
    }
}
