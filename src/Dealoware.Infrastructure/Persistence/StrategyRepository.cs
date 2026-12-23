using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// Repository for Strategy persistence.
/// All queries enforce owner-scope at query plane (not fetch-then-filter).
/// </summary>
public class StrategyRepository : IStrategyRepository
{
    private readonly DealowareDbContext _context;

    public StrategyRepository(DealowareDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Gets a strategy by ID only if the caller is the owner.
    /// Query-plane authorization: WHERE Id = @id AND OwnerParticipantId = @ownerParticipantId.
    /// Untracked: an edit is written by <see cref="SaveEditAsync"/>, never by a tracked save.
    /// </summary>
    public async Task<Strategy?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        return await _context.Strategies
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id && s.OwnerParticipantId == ownerParticipantId && s.IsActive, cancellationToken);
    }

    /// <summary>
    /// Gets all strategies owned by the specified participant.
    /// Query-plane authorization: WHERE OwnerParticipantId = @ownerParticipantId.
    /// T21 (task document 3.5): sorted in the database, the newest change first.
    /// </summary>
    public async Task<IReadOnlyList<Strategy>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        return await _context.Strategies
            .AsNoTracking()
            .Where(s => s.OwnerParticipantId == ownerParticipantId && s.IsActive)
            .OrderByDescending(s => s.UpdatedAt)
            .ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountKeptAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
        => _context.Strategies.CountAsync(s => s.OwnerParticipantId == ownerParticipantId && s.IsActive, cancellationToken);

    public async Task AddAsync(Strategy strategy, CancellationToken cancellationToken = default)
    {
        await _context.Strategies.AddAsync(strategy, cancellationToken);
    }

    public Task<int> SaveEditAsync(Strategy edited, uint expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edited);
        return _context.Strategies
            .Where(s => s.Id == edited.Id
                        && s.OwnerParticipantId == edited.OwnerParticipantId
                        && s.IsActive
                        && s.Version == expectedVersion)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.Name, edited.Name)
                .SetProperty(s => s.StrategyBody, edited.StrategyBody)
                .SetProperty(s => s.LowestValue, edited.LowestValue)
                .SetProperty(s => s.HighestValue, edited.HighestValue)
                .SetProperty(s => s.Currency, edited.Currency)
                .SetProperty(s => s.MaxRounds, edited.MaxRounds)
                .SetProperty(s => s.LatestEndAt, edited.LatestEndAt)
                .SetProperty(s => s.AcceptNeedsOwner, edited.AcceptNeedsOwner)
                .SetProperty(s => s.AcceptedTermsJson, edited.AcceptedTermsJson)
                .SetProperty(s => s.StricterAfterDeal, edited.StricterAfterDeal)
                .SetProperty(s => s.EndsAfterMinutes, edited.EndsAfterMinutes)
                .SetProperty(s => s.NoLimitDefaults, edited.NoLimitDefaults)
                .SetProperty(s => s.UpdatedAt, edited.UpdatedAt)
                .SetProperty(s => s.Version, edited.Version),
                cancellationToken);
    }

    public Task<int> DeleteAsync(Guid id, string ownerParticipantId, DateTimeOffset now, CancellationToken cancellationToken = default)
        => _context.Strategies
            .Where(s => s.Id == id && s.OwnerParticipantId == ownerParticipantId && s.IsActive)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.IsActive, false)
                .SetProperty(s => s.Version, s => s.Version + 1)
                .SetProperty(s => s.UpdatedAt, now),
                cancellationToken);
}
