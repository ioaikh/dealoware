using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T21b (task document 2.4, 2.8, 3.6): the copies of strategies and the holds of their paths.
/// The holds set a column to itself, as the engine's other claims do: they change no value, so a
/// later claim on the row still matches, and on PostgreSQL (read committed) a hold that waits on a
/// row another transaction holds checks its conditions again against the row as committed. The
/// reads after a hold run in the hold's transaction and see what it took. Nothing here deletes a
/// row of <c>AttachedStrategies</c>.
/// </summary>
public class StrategyCopyRepository : IStrategyCopyRepository
{
    private readonly DealowareDbContext _context;

    public StrategyCopyRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<Strategy?> HoldOriginalAsync(Guid strategyId, string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        IQueryable<Strategy> Kept() => _context.Strategies
            .Where(s => s.Id == strategyId && s.OwnerParticipantId == ownerParticipantId && s.IsActive);

        if (await Kept().ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, x => x.Version), cancellationToken) == 0)
            return null;
        return await Kept().AsNoTracking().FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<StrategyTargetHold> HoldListingAsync(Guid listingId, string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        var held = await _context.Artifacts
            .Where(a => a.Id == listingId
                        && a.OwnerParticipantId == ownerParticipantId
                        && a.DeletedAt == null
                        && a.StoredStatus != ListingStatus.Completed)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);
        if (held == 1)
            return StrategyTargetHold.Held;

        var ownAndKept = await _context.Artifacts.AsNoTracking()
            .AnyAsync(a => a.Id == listingId && a.OwnerParticipantId == ownerParticipantId && a.DeletedAt == null, cancellationToken);
        return ownAndKept ? StrategyTargetHold.Ended : StrategyTargetHold.NotFound;
    }

    public async Task<StrategyTargetHold> HoldNegotiationAsync(Guid negotiationId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var held = await _context.Negotiations
            .Where(n => n.Id == negotiationId
                        && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId)
                        && n.DeletedAt == null
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                        && (n.EndsAt == null || n.EndsAt > at))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);
        if (held == 1)
            return StrategyTargetHold.Held;

        return await IsVisibleTargetAsync(StrategyTargetKind.Negotiation, negotiationId, participantId, cancellationToken)
            ? StrategyTargetHold.Ended
            : StrategyTargetHold.NotFound;
    }

    public async Task<bool> HoldForDetachAsync(StrategyTargetKind targetKind, Guid targetId, string participantId, CancellationToken cancellationToken = default)
    {
        var held = targetKind == StrategyTargetKind.Listing
            ? await _context.Artifacts
                .Where(a => a.Id == targetId && a.OwnerParticipantId == participantId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken)
            : await _context.Negotiations
                .Where(n => n.Id == targetId && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);
        return held == 1;
    }

    public Task<bool> IsVisibleTargetAsync(StrategyTargetKind targetKind, Guid targetId, string participantId, CancellationToken cancellationToken = default)
        => targetKind == StrategyTargetKind.Listing
            ? _context.Artifacts.AsNoTracking()
                .AnyAsync(a => a.Id == targetId && a.OwnerParticipantId == participantId && a.DeletedAt == null, cancellationToken)
            : _context.Negotiations.AsNoTracking()
                .AnyAsync(
                    n => n.Id == targetId
                         && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId)
                         && n.DeletedAt == null,
                    cancellationToken);

    public async Task<StrategyCopyView?> GetLiveAsync(string ownerParticipantId, StrategyTargetKind targetKind, Guid targetId, CancellationToken cancellationToken = default)
    {
        // One statement: the live copy, left-joined to the owner's own original, deleted or not,
        // and (T63d, task document 2.11) to the platform default of that ID, deleted or not. A
        // platform default's ID never equals an original's, so at most one of the two is found;
        // the copy's DefaultKind says which one its state is read against.
        var row = await (
                from a in _context.AttachedStrategies.AsNoTracking()
                where a.OwnerParticipantId == ownerParticipantId
                      && a.TargetKind == targetKind
                      && a.TargetId == targetId
                      && a.DetachedAt == null
                join s in _context.Strategies.AsNoTracking().Where(s => s.OwnerParticipantId == ownerParticipantId)
                    on a.SourceStrategyId equals s.Id into originals
                from s in originals.DefaultIfEmpty()
                join p in _context.PlatformDefaultStrategies.AsNoTracking()
                    on a.SourceStrategyId equals p.Id into platforms
                from p in platforms.DefaultIfEmpty()
                select new
                {
                    Copy = a,
                    Kept = (bool?)s!.IsActive,
                    Version = (uint?)s!.Version,
                    PlatformId = (Guid?)p!.Id,
                    PlatformDeletedAt = p!.DeletedAt,
                    PlatformVersion = (uint?)p!.Version
                })
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
            return null;

        var state = row.Copy.DefaultKind == StrategyDefaultKind.Platform
            ? StrategyCopyView.StateOf(row.Copy, row.PlatformId is not null && row.PlatformDeletedAt is null, row.PlatformVersion)
            : StrategyCopyView.StateOf(row.Copy, row.Kept, row.Version);
        return new StrategyCopyView(row.Copy, state);
    }

    public Task<AttachedStrategy?> GetLiveCopyAsync(string ownerParticipantId, StrategyTargetKind targetKind, Guid targetId, CancellationToken cancellationToken = default)
        => _context.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == ownerParticipantId
                        && a.TargetKind == targetKind
                        && a.TargetId == targetId
                        && a.DetachedAt == null)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<uint?> HighestVersionAsync(string ownerParticipantId, StrategyTargetKind targetKind, Guid targetId, CancellationToken cancellationToken = default)
        => _context.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == ownerParticipantId && a.TargetKind == targetKind && a.TargetId == targetId)
            .OrderByDescending(a => a.Version)
            .Select(a => (uint?)a.Version)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(AttachedStrategy copy, CancellationToken cancellationToken = default)
    {
        await _context.AttachedStrategies.AddAsync(copy, cancellationToken);
    }

    public Task<int> DetachLiveAsync(
        string ownerParticipantId,
        StrategyTargetKind targetKind,
        Guid targetId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset? at = now;
        return _context.AttachedStrategies
            .Where(a => a.OwnerParticipantId == ownerParticipantId
                        && a.TargetKind == targetKind
                        && a.TargetId == targetId
                        && a.DetachedAt == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(a => a.DetachedAt, at)
                    .SetProperty(a => a.DetachReason, reason),
                cancellationToken);
    }

    public Task<int> SaveEditAsync(AttachedStrategy edited, uint expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edited);
        return _context.AttachedStrategies
            .Where(a => a.Id == edited.Id
                        && a.OwnerParticipantId == edited.OwnerParticipantId
                        && a.DetachedAt == null
                        && a.Version == expectedVersion)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.Name, edited.Name)
                    .SetProperty(a => a.StrategyBody, edited.StrategyBody)
                    .SetProperty(a => a.LowestValue, edited.LowestValue)
                    .SetProperty(a => a.HighestValue, edited.HighestValue)
                    .SetProperty(a => a.Currency, edited.Currency)
                    .SetProperty(a => a.MaxRounds, edited.MaxRounds)
                    .SetProperty(a => a.LatestEndAt, edited.LatestEndAt)
                    .SetProperty(a => a.AcceptNeedsOwner, edited.AcceptNeedsOwner)
                    .SetProperty(a => a.AcceptedTermsJson, edited.AcceptedTermsJson)
                    .SetProperty(a => a.StricterAfterDeal, edited.StricterAfterDeal)
                    .SetProperty(a => a.EndsAfterMinutes, edited.EndsAfterMinutes)
                    .SetProperty(a => a.NotSet, edited.NotSet)
                    .SetProperty(a => a.UpdatedAt, edited.UpdatedAt)
                    .SetProperty(a => a.Version, edited.Version),
                cancellationToken);
    }

    public async Task<IReadOnlyList<AttachedStrategy>> GetLiveCopiesOfAsync(
        string ownerParticipantId,
        IReadOnlyCollection<Guid> strategyIds,
        CancellationToken cancellationToken = default)
    {
        if (strategyIds.Count == 0)
            return [];

        var ids = strategyIds.ToList();
        // T62 (task document 3.5, 2.13): a start copy is listed only while its negotiation is
        // live, so the list does not grow with every negotiation ever started on a listing.
        // T63d (task document 2.17, 3.5): so is a default copy, made from the original that is
        // its owner's own default.
        return await _context.AttachedStrategies.AsNoTracking()
            .Where(a => a.OwnerParticipantId == ownerParticipantId && a.DetachedAt == null && ids.Contains(a.SourceStrategyId))
            .Where(a => (a.SourceCopyId == null && a.DefaultKind == StrategyDefaultKind.None)
                        || _context.Negotiations.Any(n => n.Id == a.TargetId
                                                          && n.DeletedAt == null
                                                          && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)))
            .OrderBy(a => a.AttachedAt)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);
    }
}
