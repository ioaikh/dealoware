using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T24 (E6.8, task document 3.9): a participant's blocks. The live-pair index serves every read.</summary>
public sealed class ParticipantBlockRepository : IParticipantBlockRepository
{
    private readonly DealowareDbContext _context;

    public ParticipantBlockRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public Task<bool> IsBlockedAsync(string ownerSub, string blockedSub, CancellationToken cancellationToken = default)
        => _context.ParticipantBlocks
            .AsNoTracking()
            .AnyAsync(b => b.OwnerSub == ownerSub && b.BlockedSub == blockedSub && b.RemovedAt == null, cancellationToken);

    public Task<ParticipantBlock?> FindLiveAsync(string ownerSub, string blockedSub, CancellationToken cancellationToken = default)
        => _context.ParticipantBlocks
            .FirstOrDefaultAsync(b => b.OwnerSub == ownerSub && b.BlockedSub == blockedSub && b.RemovedAt == null, cancellationToken);

    public Task<int> CountLiveAsync(string ownerSub, CancellationToken cancellationToken = default)
        => _context.ParticipantBlocks
            .AsNoTracking()
            .CountAsync(b => b.OwnerSub == ownerSub && b.RemovedAt == null, cancellationToken);

    public async Task<IReadOnlyList<ParticipantBlock>> ListLiveAsync(string ownerSub, CancellationToken cancellationToken = default)
        => await _context.ParticipantBlocks
            .AsNoTracking()
            .Where(b => b.OwnerSub == ownerSub && b.RemovedAt == null)
            .OrderByDescending(b => b.CreatedAt)
            .ThenBy(b => b.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(ParticipantBlock block, CancellationToken cancellationToken = default)
        => await _context.ParticipantBlocks.AddAsync(block, cancellationToken);
}
