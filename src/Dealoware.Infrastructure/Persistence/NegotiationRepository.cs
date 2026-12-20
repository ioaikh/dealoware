using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Events;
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
    public async Task<int> EndLiveNegotiationsOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var expired = await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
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
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                        && n.DeletedAt == null)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Closed)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
        await StageMovedOnListingAsync(artifactId, at, cancellationToken);
        return expired + closed;
    }

    public Task<int> AgreeAsync(Guid id, uint version, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.Negotiations
            .Where(n => n.Id == id
                        && n.Status == NegotiationStatus.Open
                        && n.Version == version
                        && n.DeletedAt == null
                        && (n.EndsAt == null || n.EndsAt > at))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Agreed)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
    }

    public async Task<int> PauseOthersOnListingAsync(Guid artifactId, Guid agreedId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var changed = await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.Id != agreedId
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null
                        && (n.EndsAt == null || n.EndsAt > at))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Paused)
                    .SetProperty(n => n.PausedAt, at)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
        if (changed == 0)
            return 0;

        var paused = await _context.Negotiations.AsNoTracking()
            .Where(n => n.ArtifactId == artifactId && n.Id != agreedId && n.Status == NegotiationStatus.Paused && n.PausedAt == at)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in paused)
            EngineEventLog.Add(_context, "negotiation-paused", at, "engine", id, artifactId: artifactId);
        return changed;
    }

    /// <remarks>
    /// The lapsed ones are read first, then expired by ID with the same conditions. The accept
    /// holds the listing row, so no start, removal or other accept changes them in between; a
    /// party's close, or an operator's soft delete (which does not take the listing row), that
    /// gets in first is skipped by the update's conditions. The IDs returned are those of the
    /// read that are now Expired and not deleted, read again after the update, so the caller
    /// cancels the offers of no negotiation the update skipped (spec §2: never written).
    /// </remarks>
    public async Task<IReadOnlyList<Guid>> ExpireLapsedOthersOnListingAsync(Guid artifactId, Guid agreedId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var lapsed = await _context.Negotiations
            .AsNoTracking()
            .Where(n => n.ArtifactId == artifactId
                        && n.Id != agreedId
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null
                        && n.EndsAt != null
                        && n.EndsAt <= at)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
        if (lapsed.Count == 0)
            return lapsed;

        await _context.Negotiations
            .Where(n => lapsed.Contains(n.Id)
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
        var expired = await _context.Negotiations
            .AsNoTracking()
            .Where(n => lapsed.Contains(n.Id) && n.Status == NegotiationStatus.Expired && n.DeletedAt == null)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
        await StageMovedAsync(expired, at, cancellationToken);
        return expired;
    }

    /// <remarks>
    /// The listing's Paused rows are held first (<see cref="HoldPausedOfListingAsync"/>), then
    /// ended by ID with <c>Status = Paused</c> in the conditions, one statement per outcome. The
    /// IDs returned are those of the held rows now Expired or Closed: each was Paused when this
    /// transaction took its row, and no other writer changes it until this one ends, so every ID
    /// returned is one these statements ended. A row another writer ended first (a party's close,
    /// a list read's expiry, the operator, the task) is not held, not reported, and its offers are
    /// left as they are (spec §7.2, step 3). The complete holds the listing row, so no accept
    /// pauses another one meanwhile (spec §13).
    /// </remarks>
    public async Task<IReadOnlyList<Guid>> EndPausedOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var paused = await HoldPausedOfListingAsync(artifactId, cancellationToken);
        if (paused.Count == 0)
            return paused;

        await EndPausedAsync(paused, at, NegotiationStatus.Expired, lapsedOnly: true, cutoff: null, cancellationToken);
        await EndPausedAsync(paused, at, NegotiationStatus.Closed, lapsedOnly: false, cutoff: null, cancellationToken);
        await StageMovedAsync(paused, at, cancellationToken);
        return await EndedOfAsync(paused, cancellationToken);
    }

    /// <remarks>
    /// Three statements on the held rows (as <see cref="EndPausedOfListingAsync"/>), each on
    /// <c>Status = Paused</c>: the lapsed ones expired, then those paused past the limit (or with
    /// no time) closed, then the rest resumed. The IDs returned are those these statements ended.
    /// The limit is the caller's, read once (spec §7.3, step 3).
    /// </remarks>
    public async Task<IReadOnlyList<Guid>> ResumePausedOfListingAsync(Guid artifactId, DateTimeOffset now, int pauseLimitDays, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var paused = await HoldPausedOfListingAsync(artifactId, cancellationToken);
        if (paused.Count == 0)
            return paused;

        var cutoff = at.AddDays(-pauseLimitDays);
        await EndPausedAsync(paused, at, NegotiationStatus.Expired, lapsedOnly: true, cutoff: null, cancellationToken);
        await EndPausedAsync(paused, at, NegotiationStatus.Closed, lapsedOnly: false, cutoff: cutoff, cancellationToken);
        await _context.Negotiations
            .Where(n => paused.Contains(n.Id)
                        && n.Status == NegotiationStatus.Paused
                        && n.DeletedAt == null
                        && (n.EndsAt == null || n.EndsAt > at)
                        && n.PausedAt != null
                        && n.PausedAt > cutoff)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Open)
                    .SetProperty(n => n.PausedAt, (DateTimeOffset?)null)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
        await StageMovedAsync(paused, at, cancellationToken);
        return await EndedOfAsync(paused, cancellationToken);
    }

    /// <summary>
    /// Takes the listing's Paused, not deleted rows (a claim: <c>Version</c> set to itself), then
    /// reads their IDs. On PostgreSQL the claim waits for a writer already on a row and then skips
    /// it if that writer moved it on from Paused; on SQLite the caller's transaction already holds
    /// the database's write lock. The caller holds the listing row, so no row becomes Paused
    /// meanwhile; the IDs read are of rows held, still Paused, until the transaction ends.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> HoldPausedOfListingAsync(Guid artifactId, CancellationToken cancellationToken)
    {
        await _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.Status == NegotiationStatus.Paused
                        && n.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);
        return await _context.Negotiations
            .AsNoTracking()
            .Where(n => n.ArtifactId == artifactId
                        && n.Status == NegotiationStatus.Paused
                        && n.DeletedAt == null)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Ends the Paused, not deleted rows among <paramref name="ids"/>: with
    /// <paramref name="lapsedOnly"/> those lapsed at <paramref name="at"/>; otherwise, with a
    /// <paramref name="cutoff"/>, those paused at or before it or with no time; otherwise all.
    /// </summary>
    private Task<int> EndPausedAsync(
        IReadOnlyList<Guid> ids,
        DateTimeOffset at,
        NegotiationStatus to,
        bool lapsedOnly,
        DateTimeOffset? cutoff,
        CancellationToken cancellationToken)
    {
        var rows = _context.Negotiations
            .Where(n => ids.Contains(n.Id) && n.Status == NegotiationStatus.Paused && n.DeletedAt == null);
        if (lapsedOnly)
            rows = rows.Where(n => n.EndsAt != null && n.EndsAt <= at);
        else if (cutoff is { } before)
            rows = rows.Where(n => n.PausedAt == null || n.PausedAt <= before);

        return rows.ExecuteUpdateAsync(
            s => s
                .SetProperty(n => n.Status, to)
                .SetProperty(n => n.Version, n => n.Version + 1)
                .SetProperty(n => n.UpdatedAt, at),
            cancellationToken);
    }

    private async Task<IReadOnlyList<Guid>> EndedOfAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        => await _context.Negotiations
            .AsNoTracking()
            .Where(n => ids.Contains(n.Id)
                        && (n.Status == NegotiationStatus.Expired || n.Status == NegotiationStatus.Closed)
                        && n.DeletedAt == null)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);

    public Task<int> ClaimOpenAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.Negotiations
            .Where(n => n.Id == id
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null
                        && (n.EndsAt == null || n.EndsAt > at))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);
    }

    public Task<int> CloseAsync(Guid id, NegotiationStatus statusRead, uint version, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (statusRead is not (NegotiationStatus.Open or NegotiationStatus.Paused))
            return Task.FromResult(0);

        var at = now.ToUniversalTime();
        return _context.Negotiations
            .Where(n => n.Id == id
                        && n.Status == statusRead
                        && n.Version == version
                        && n.DeletedAt == null
                        && (n.EndsAt == null || n.EndsAt > at))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Closed)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
    }

    public Task<NegotiationStatus?> GetStatusAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Negotiations
            .AsNoTracking()
            .Where(n => n.Id == id && n.DeletedAt == null)
            .Select(n => (NegotiationStatus?)n.Status)
            .FirstOrDefaultAsync(cancellationToken);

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
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                        && (n.EndsAt == null || n.EndsAt > at)
                        && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId))
            .OrderBy(n => n.CreatedAt)
            .ThenBy(n => n.Id)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<Negotiation> Items, string? NextCursor)> PageForPartyAsync(
        string participantId,
        NegotiationStatus? status,
        int limit,
        PartyListCursor.Place? after,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Negotiations.AsNoTracking()
            .Where(n => n.DeletedAt == null
                        && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId));
        if (status is { } wanted)
            query = query.Where(n => n.Status == wanted);
        if (after is { } place)
        {
            query = query.Where(n => n.CreatedAt < place.CreatedAt
                                     || (n.CreatedAt == place.CreatedAt && n.Id.CompareTo(place.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        string? next = null;
        if (rows.Count > limit)
        {
            rows.RemoveAt(rows.Count - 1);
            var last = rows[^1];
            next = PartyListCursor.Encode(last.CreatedAt, last.Id);
        }

        return (rows, next);
    }

    public void StageEvent(string type, DateTimeOffset now, string actor, Guid? negotiationId = null, Guid? offerId = null, Guid? artifactId = null)
        => EngineEventLog.Add(_context, type, now, actor, negotiationId, offerId, artifactId);

    /// <summary>
    /// T17 (E7.1): one event for each negotiation this call just moved. A row another
    /// writer moved at a different time is left out, so the event is not written twice.
    /// </summary>
    private async Task StageMovedAsync(IReadOnlyList<Guid> ids, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return;

        var rows = await _context.Negotiations.AsNoTracking()
            .Where(n => ids.Contains(n.Id) && n.UpdatedAt == at && n.DeletedAt == null)
            .Select(n => new { n.Id, n.ArtifactId, n.Status })
            .ToListAsync(cancellationToken);
        foreach (var n in rows)
            StageStatus(n.Id, n.ArtifactId, n.Status, at);
    }

    private async Task StageMovedOnListingAsync(Guid artifactId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var rows = await _context.Negotiations.AsNoTracking()
            .Where(n => n.ArtifactId == artifactId && n.UpdatedAt == at && n.DeletedAt == null)
            .Select(n => new { n.Id, n.Status })
            .ToListAsync(cancellationToken);
        foreach (var n in rows)
            StageStatus(n.Id, artifactId, n.Status, at);
    }

    private void StageStatus(Guid id, Guid artifactId, NegotiationStatus status, DateTimeOffset at)
    {
        var type = status switch
        {
            NegotiationStatus.Open => "negotiation-resumed",
            NegotiationStatus.Expired => "negotiation-expired",
            NegotiationStatus.Closed => "negotiation-closed",
            _ => null
        };
        if (type is not null)
            EngineEventLog.Add(_context, type, at, "engine", id, artifactId: artifactId);
    }

    public void StageDeal(Dealoware.Domain.Events.DealRecord record) => _context.DealRecords.Add(record);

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
