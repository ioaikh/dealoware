using Dealoware.Domain.FieldChecks;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T61 (task document 2.5, 2.8): the stored chains and term lists, in the engine's context.</summary>
public sealed class FieldCheckRepository : IFieldCheckRepository
{
    private readonly DealowareDbContext _context;

    public FieldCheckRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<FieldCheckChain>> GetChainsAsync(CancellationToken cancellationToken = default)
        => await _context.FieldCheckChains.AsNoTracking().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<(string Kind, string List, string Term)>> GetTermsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _context.FieldCheckTerms
            .AsNoTracking()
            .Select(t => new { t.Kind, t.List, t.Term })
            .ToListAsync(cancellationToken);
        return rows.Select(t => (t.Kind, t.List, t.Term)).ToList();
    }

    public Task<int> DeleteTermAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.FieldCheckTerms
            .Where(t => t.Id == id)
            .ExecuteDeleteAsync(cancellationToken);
}
