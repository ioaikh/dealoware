using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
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
    /// T17 (task document 2.1): the listing's Open and Paused, not deleted rows are held first (a
    /// claim: <c>Version</c> set to itself), then read with their end times, then moved by ID, one
    /// statement per outcome, with one time for both, so a negotiation's end time is compared once
    /// (the domain's test, <see cref="Negotiation.CheckAndApplyExpiration"/>, is "now at or after
    /// the end"). On PostgreSQL, read committed: the hold sees every negotiation committed before
    /// it starts, a start that held the listing before the removal's claim included; it waits on
    /// a row another transaction holds, and then checks its conditions again against that row as
    /// committed, so a close or an expiry that got there first is skipped and not reported
    /// (spec §11.4). The caller holds the listing row, so no row joins meanwhile.
    /// </remarks>
    public async Task<NegotiationsMoved> EndLiveNegotiationsOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        IQueryable<Negotiation> Live() => _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && (n.Status == NegotiationStatus.Open || n.Status == NegotiationStatus.Paused)
                        && n.DeletedAt == null);

        var held = await HoldAsync(Live(), r => new HeldRow(r.Id, r.EndsAt), cancellationToken);
        if (held.Count == 0)
            return NegotiationsMoved.None;

        var lapsed = held.Where(r => r.EndsAt is { } end && end <= at).Select(r => r.Id).ToList();
        var rest = held.Select(r => r.Id).Except(lapsed).ToList();
        await MoveByIdAsync(Live(), lapsed, NegotiationStatus.Expired, at, cancellationToken);
        await MoveByIdAsync(Live(), rest, NegotiationStatus.Closed, at, cancellationToken);
        return new NegotiationsMoved(lapsed, rest, []);
    }

    /// <summary>A held negotiation's ID and the end time that decides its outcome.</summary>
    private sealed record HeldRow(Guid Id, DateTimeOffset? EndsAt);

    /// <summary>
    /// T17: takes the rows <paramref name="rows"/> selects (a claim: <c>Version</c> set to itself),
    /// then reads them, in ID order. On PostgreSQL the claim waits for a writer already on a row
    /// and then skips it if that writer moved it out of the selection; on SQLite the caller's
    /// transaction already holds the database's write lock. The rows read are held until the
    /// transaction ends, so the moves by ID below change exactly them.
    /// </summary>
    private static async Task<List<T>> HoldAsync<T>(
        IQueryable<Negotiation> rows,
        System.Linq.Expressions.Expression<Func<Negotiation, T>> read,
        CancellationToken cancellationToken)
    {
        if (await rows.ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken) == 0)
            return [];
        return await rows.AsNoTracking().OrderBy(n => n.Id).Select(read).ToListAsync(cancellationToken);
    }

    /// <summary>The held rows among <paramref name="ids"/>, still in <paramref name="rows"/>, to <paramref name="to"/>.</summary>
    private static Task<int> MoveByIdAsync(
        IQueryable<Negotiation> rows,
        List<Guid> ids,
        NegotiationStatus to,
        DateTimeOffset at,
        CancellationToken cancellationToken)
        => ids.Count == 0
            ? Task.FromResult(0)
            : rows.Where(n => ids.Contains(n.Id))
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(n => n.Status, to)
                        .SetProperty(n => n.Version, n => n.Version + 1)
                        .SetProperty(n => n.UpdatedAt, at),
                    cancellationToken);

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

    public async Task<IReadOnlyList<Guid>> PauseOthersOnListingAsync(Guid artifactId, Guid agreedId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        IQueryable<Negotiation> Others() => _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.Id != agreedId
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null
                        && (n.EndsAt == null || n.EndsAt > at));

        var held = await HoldAsync(Others(), n => n.Id, cancellationToken);
        if (held.Count == 0)
            return held;

        await Others()
            .Where(n => held.Contains(n.Id))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.Status, NegotiationStatus.Paused)
                    .SetProperty(n => n.PausedAt, at)
                    .SetProperty(n => n.Version, n => n.Version + 1)
                    .SetProperty(n => n.UpdatedAt, at),
                cancellationToken);
        return held;
    }

    /// <remarks>
    /// T17 (task document 2.1, review R1): the lapsed others are held first, then read, then
    /// expired by ID. The accept holds the listing row, so no start, removal or other accept
    /// changes them in between; a party's close, the end-time task, an expiry on read or an
    /// operator's soft delete that gets in first is not held, so it is neither expired here nor
    /// reported, and the caller cancels the offers of no negotiation this skipped.
    /// </remarks>
    public async Task<IReadOnlyList<Guid>> ExpireLapsedOthersOnListingAsync(Guid artifactId, Guid agreedId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        IQueryable<Negotiation> Lapsed() => _context.Negotiations
            .Where(n => n.ArtifactId == artifactId
                        && n.Id != agreedId
                        && n.Status == NegotiationStatus.Open
                        && n.DeletedAt == null
                        && n.EndsAt != null
                        && n.EndsAt <= at);

        var held = await HoldAsync(Lapsed(), n => n.Id, cancellationToken);
        await MoveByIdAsync(Lapsed(), held, NegotiationStatus.Expired, at, cancellationToken);
        return held;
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
    public async Task<NegotiationsMoved> EndPausedOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var paused = await HoldPausedOfListingAsync(artifactId, cancellationToken);
        if (paused.Count == 0)
            return NegotiationsMoved.None;

        // T17: the outcome of each held row is decided by what was read with it.
        var expired = paused.Where(r => r.EndsAt is { } end && end <= at).Select(r => r.Id).ToList();
        var closed = paused.Select(r => r.Id).Except(expired).ToList();
        await EndPausedByIdAsync(expired, at, NegotiationStatus.Expired, cancellationToken);
        await EndPausedByIdAsync(closed, at, NegotiationStatus.Closed, cancellationToken);
        return new NegotiationsMoved(expired, closed, []);
    }

    /// <remarks>
    /// Three statements on the held rows (as <see cref="EndPausedOfListingAsync"/>), each by ID on
    /// <c>Status = Paused</c>: the lapsed ones expired, then those paused past the limit (or with
    /// no time) closed, then the rest resumed. The outcome of each is decided by the end time and
    /// the pause time read with it while it is held. The limit is the caller's, read once (spec
    /// §7.3, step 3). T17: returns the three lists apart.
    /// </remarks>
    public async Task<NegotiationsMoved> ResumePausedOfListingAsync(Guid artifactId, DateTimeOffset now, int pauseLimitDays, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var paused = await HoldPausedOfListingAsync(artifactId, cancellationToken);
        if (paused.Count == 0)
            return NegotiationsMoved.None;

        var cutoff = at.AddDays(-pauseLimitDays);
        var expired = paused.Where(r => r.EndsAt is { } end && end <= at).Select(r => r.Id).ToList();
        var closed = paused
            .Where(r => !expired.Contains(r.Id) && (r.PausedAt is null || r.PausedAt <= cutoff))
            .Select(r => r.Id)
            .ToList();
        var resumed = paused.Select(r => r.Id).Except(expired).Except(closed).ToList();
        await EndPausedByIdAsync(expired, at, NegotiationStatus.Expired, cancellationToken);
        await EndPausedByIdAsync(closed, at, NegotiationStatus.Closed, cancellationToken);
        if (resumed.Count > 0)
        {
            await _context.Negotiations
                .Where(n => resumed.Contains(n.Id) && n.Status == NegotiationStatus.Paused && n.DeletedAt == null)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(n => n.Status, NegotiationStatus.Open)
                        .SetProperty(n => n.PausedAt, (DateTimeOffset?)null)
                        .SetProperty(n => n.Version, n => n.Version + 1)
                        .SetProperty(n => n.UpdatedAt, at),
                    cancellationToken);
        }

        return new NegotiationsMoved(expired, closed, resumed);
    }

    /// <summary>A held Paused row of the listing, with what decides its outcome.</summary>
    private sealed record PausedRow(Guid Id, DateTimeOffset? EndsAt, DateTimeOffset? PausedAt);

    /// <summary>
    /// Takes the listing's Paused, not deleted rows (a claim: <c>Version</c> set to itself), then
    /// reads them. On PostgreSQL the claim waits for a writer already on a row and then skips
    /// it if that writer moved it on from Paused; on SQLite the caller's transaction already holds
    /// the database's write lock. The caller holds the listing row, so no row becomes Paused
    /// meanwhile; the rows read are held, still Paused, until the transaction ends.
    /// </summary>
    private Task<List<PausedRow>> HoldPausedOfListingAsync(Guid artifactId, CancellationToken cancellationToken)
        => HoldAsync(
            _context.Negotiations.Where(n => n.ArtifactId == artifactId
                                             && n.Status == NegotiationStatus.Paused
                                             && n.DeletedAt == null),
            n => new PausedRow(n.Id, n.EndsAt, n.PausedAt),
            cancellationToken);

    /// <summary>Ends the held Paused, not deleted rows among <paramref name="ids"/>, by ID.</summary>
    private Task<int> EndPausedByIdAsync(List<Guid> ids, DateTimeOffset at, NegotiationStatus to, CancellationToken cancellationToken)
        => MoveByIdAsync(
            _context.Negotiations.Where(n => n.Status == NegotiationStatus.Paused && n.DeletedAt == null),
            ids, to, at, cancellationToken);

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

    public Task<int> HoldAnyStatusAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Negotiations
            .Where(n => n.Id == id && n.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);

    public Task<int> HoldForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default)
        => _context.Negotiations
            .Where(n => n.Id == id
                        && n.DeletedAt == null
                        && (n.PartyAParticipantId == participantId || n.PartyBParticipantId == participantId))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Version, n => n.Version), cancellationToken);

    public async Task<NegotiationContactState> GetContactStateAsync(Guid id, string participantId, CancellationToken cancellationToken = default)
    {
        var row = await _context.Negotiations.AsNoTracking().FirstAsync(n => n.Id == id, cancellationToken);
        return new NegotiationContactState(row.Status, row.EndsAt, row.Contacts().Of(participantId));
    }

    public async Task<NegotiationContacts?> GetContactsAsync(Guid id, CancellationToken cancellationToken = default)
        => (await _context.Negotiations.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, cancellationToken))?.Contacts();

    public async Task SetContactAsync(Guid id, string participantId, VerifiedContact contact, DateTimeOffset? updatedAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        string? email = contact.Email;
        DateTimeOffset? at = contact.VerifiedAt.ToUniversalTime();
        var changed = updatedAt?.ToUniversalTime();
        var negotiation = _context.Negotiations.Where(n => n.Id == id);
        var written = await negotiation.Where(n => n.PartyAParticipantId == participantId).ExecuteUpdateAsync(
            s => s
                .SetProperty(n => n.PartyAContactEmail, email)
                .SetProperty(n => n.PartyAContactEmailVerifiedAt, at)
                .SetProperty(n => n.UpdatedAt, n => changed ?? n.UpdatedAt),
            cancellationToken);
        if (written == 0)
        {
            written = await negotiation.Where(n => n.PartyBParticipantId == participantId).ExecuteUpdateAsync(
                s => s
                    .SetProperty(n => n.PartyBContactEmail, email)
                    .SetProperty(n => n.PartyBContactEmailVerifiedAt, at)
                    .SetProperty(n => n.UpdatedAt, n => changed ?? n.UpdatedAt),
                cancellationToken);
        }

        if (written != 1)
            throw new InvalidOperationException("The contact email of a side was not written: no such negotiation of this party.");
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

    public async Task<IReadOnlyList<Negotiation>> PageForPartyAsync(
        string participantId,
        NegotiationStatus? status,
        int take,
        PartyListPlace? after,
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

        return await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountStartsSinceAsync(string participantId, DateTimeOffset since, CancellationToken cancellationToken = default)
        => _context.Negotiations
            .Where(n => n.PartyAParticipantId == participantId && n.CreatedAt > since)
            .CountAsync(cancellationToken);

    public async Task<DateTimeOffset?> StartTimeSinceAsync(string participantId, DateTimeOffset since, int skip, CancellationToken cancellationToken = default)
    {
        var times = await _context.Negotiations
            .Where(n => n.PartyAParticipantId == participantId && n.CreatedAt > since)
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id)
            .Skip(skip)
            .Select(n => n.CreatedAt)
            .Take(1)
            .ToListAsync(cancellationToken);
        return times.Count == 0 ? null : times[0];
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
