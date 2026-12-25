using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T63d (task document 2.3, 2.5, 2.11, 2.15): the platform defaults in use, read without a lock,
/// as the person's routes and the default finder read them. Only rows in use and not deleted.
/// </summary>
public sealed class PlatformDefaultStrategyRepository : IPlatformDefaultStrategyRepository
{
    private readonly DealowareDbContext _db;

    public PlatformDefaultStrategyRepository(DealowareDbContext db)
    {
        _db = db;
    }

    private IQueryable<PlatformDefaultStrategy> InUse()
        => _db.PlatformDefaultStrategies.AsNoTracking().Where(p => p.InUse && p.DeletedAt == null);

    public async Task<IReadOnlyList<PlatformDefaultStrategy>> ListInUseAsync(CancellationToken cancellationToken = default)
    {
        var rows = await InUse().ToListAsync(cancellationToken);
        // The filtered unique index allows one live row in use per type; the order is the types'.
        return rows
            .Where(r => NegotiationTypes.IsCode(r.NegotiationType))
            .OrderBy(r => IndexOf(r.NegotiationType))
            .ThenBy(r => r.Id)
            .ToList();
    }

    public Task<PlatformDefaultStrategy?> GetInUseAsync(Guid id, CancellationToken cancellationToken = default)
        => InUse().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    private static int IndexOf(string type)
    {
        for (var i = 0; i < NegotiationTypes.All.Count; i++)
        {
            if (string.Equals(NegotiationTypes.All[i], type, StringComparison.Ordinal))
                return i;
        }

        return NegotiationTypes.All.Count;
    }
}
