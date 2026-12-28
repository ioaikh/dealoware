using Dealoware.Domain.Prohibited;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T23 (E1.6, task document 3.7): the stored prohibited list, in the engine's context.</summary>
public sealed class ProhibitedListRepository : IProhibitedListRepository
{
    private readonly DealowareDbContext _context;

    public ProhibitedListRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<ProhibitedEntry>> GetLiveAsync(CancellationToken cancellationToken = default)
        => await _context.ProhibitedEntries.AsNoTracking().Where(e => e.DeletedAt == null).ToListAsync(cancellationToken);
}
