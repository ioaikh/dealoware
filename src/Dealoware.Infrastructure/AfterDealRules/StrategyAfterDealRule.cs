using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.AfterDealRules;

/// <summary>
/// T21 (E5.1, E3.6): a repeatable listing is treated as single only when the
/// owner's attached strategy says so. A single listing is never asked, so no
/// strategy can make it repeatable.
/// </summary>
public sealed class StrategyAfterDealRule : IAfterDealRule
{
    private readonly DealowareDbContext _db;

    public StrategyAfterDealRule(DealowareDbContext db) => _db = db;

    public async Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken cancellationToken)
    {
        var strategyIds = await _db.StrategyAttachments.AsNoTracking()
            .Where(a => a.DetachedAt == null
                        && a.OwnerSub == question.OwnerParticipantId
                        && (a.ArtifactId == question.ArtifactId || a.NegotiationId == question.NegotiationId))
            .Select(a => a.StrategyId)
            .ToListAsync(cancellationToken);
        if (strategyIds.Count == 0)
            return false;

        return await _db.Strategies.AsNoTracking()
            .AnyAsync(s => strategyIds.Contains(s.Id) && s.IsActive && s.StricterAfterDeal == true, cancellationToken);
    }
}
