using System.Data;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <remarks>
/// The engine's party lookups. A soft-deleted artifact (admin delete,
/// Spec §11) is not found, exactly like an id that does not exist, and is
/// left out of the owner's list and of search. Search also leaves out every
/// listing that is not Active (T10 spec §4.3), and the caller's own (T11 spec §4).
/// </remarks>
public class ArtifactRepository : IArtifactRepository
{
    private readonly DealowareDbContext _context;
    private readonly ListingSearchStore _search;

    public ArtifactRepository(DealowareDbContext context, ListingSearchStore? search = null)
    {
        _context = context;
        _search = search ?? new ListingSearchStore(context);
    }

    /// <summary>
    /// The listings with their content: the listing rows by one statement, then each
    /// collection by its own (a split query), five statements for any number of listings.
    /// One joined statement would send a row for every combination of a property, a value
    /// and a time period: for a listing at the validator's limits, 2,500 x 20 x 50 rows,
    /// which takes about a minute and more than a gigabyte on PostgreSQL with short text,
    /// and does not finish with long text.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The order is the joined statement's, by key: entities by id, each entity's properties
    /// by id, values by id. Its time periods had no order; they now come by id too.
    /// </para>
    /// <para>
    /// The statements are separate reads. Without a transaction around them, an edit that
    /// commits between two of them is seen by the later ones and not by the earlier ones:
    /// the listing row (its version, status and other columns) from before the edit, and
    /// some or all of its entities, properties, values and time periods from after it.
    /// An entity read before the edit then has none of its properties, as the edit gave
    /// every content row a new key. Every write of a listing's content moves its version
    /// in the same commit, and every write checks the version that the listing row was
    /// read with, so no write is made from such a read: it answers 409 with nothing
    /// written. What the owner's read (<see cref="GetByIdForOwnerAsync"/>) and the owner's
    /// list (<see cref="GetByOwnerAsync"/>) answer is one snapshot on PostgreSQL, for the
    /// reason given at the read; on SQLite, and in today's search on both, a read in that
    /// race can show such a mixture once, under the version from before, which the next
    /// read corrects. The start of a negotiation asks only whether the listing is there
    /// (<see cref="ExistsAsync"/>).
    /// </para>
    /// </remarks>
    private IQueryable<Artifact> WithContent()
        => _context.Artifacts
            .Include(a => a.Entities.OrderBy(e => e.Id))
                .ThenInclude(e => e.Properties.OrderBy(p => p.Id))
            .Include(a => a.Values.OrderBy(v => v.Id))
            .Include(a => a.TimePeriods.OrderBy(t => t.Id))
            .AsSplitQuery();

    public async Task<Artifact?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await WithContent()
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);
    }

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts.AnyAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);

    public Task<bool> TakesStartOfAsync(Guid id, string callerParticipantId, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id)
            .Where(ListingSearchStore.WhoIsShown(_context, callerParticipantId))
            .AnyAsync(
                a => !_context.ParticipantBlocks.Any(b =>
                    b.OwnerSub == a.OwnerParticipantId && b.BlockedSub == callerParticipantId && b.RemovedAt == null),
                cancellationToken);

    /// <remarks>
    /// The owner's edit relies on one snapshot: when the content it is sent is the content
    /// read, it writes nothing and answers 200 with the version read, so a read that took
    /// the version from before another edit and the content from after it would answer
    /// that the listing holds the content sent, under a version it no longer has. On
    /// PostgreSQL the read runs in a repeatable read transaction of its own, whose
    /// statements all see the database as at the first; only reads, so it cannot fail
    /// for a conflict with a write. It is the same read for the owner's GET, pause,
    /// resume and removal.
    /// </remarks>
    public async Task<Artifact?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        return await InOneSnapshotOnPostgresAsync(
            ct => WithContent().FirstOrDefaultAsync(
                a => a.Id == id && a.DeletedAt == null && a.OwnerParticipantId == ownerParticipantId,
                ct),
            cancellationToken);
    }

    public Task<string?> GetRemovalReasonAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .AsNoTracking()
            .Where(a => a.Id == id && a.OwnerParticipantId == ownerParticipantId && a.DeletedAt != null)
            .Select(a => a.RemovalReason)
            .FirstOrDefaultAsync(cancellationToken);

    /// <remarks>One snapshot on PostgreSQL, as <see cref="GetByIdForOwnerAsync"/>.</remarks>
    public async Task<IReadOnlyList<Artifact>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
    {
        var artifacts = await InOneSnapshotOnPostgresAsync(
            ct => WithContent()
                .Where(a => a.OwnerParticipantId == ownerParticipantId && a.DeletedAt == null)
                .ToListAsync(ct),
            cancellationToken);

        return artifacts.OrderByDescending(a => a.CreatedAt).ToList();
    }

    /// <summary>
    /// Runs the read in a repeatable read transaction on PostgreSQL, unless one is already
    /// open; elsewhere it runs as it is.
    /// </summary>
    private async Task<T> InOneSnapshotOnPostgresAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        if (!_context.Database.IsNpgsql() || _context.Database.CurrentTransaction is not null)
            return await read(cancellationToken);

        await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var result = await read(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return result;
    }

    public async Task AddAsync(Artifact artifact, CancellationToken cancellationToken = default)
    {
        await _context.Artifacts.AddAsync(artifact, cancellationToken);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<int> ClaimForNewNegotiationAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id && a.DeletedAt == null && a.StoredStatus == ListingStatus.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> CountTowardListingLimitAsync(string ownerParticipantId, CancellationToken cancellationToken = default)
        => _context.Artifacts.CountAsync(
            a => a.OwnerParticipantId == ownerParticipantId && a.DeletedAt == null && a.StoredStatus != ListingStatus.Completed,
            cancellationToken);

    // The claims below set a column to itself, as the admin code's claims do: they change no
    // value, so another claim on the row still matches after them (spec §11.3).

    public Task<int> ClaimForOwnerEditAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id
                        && a.OwnerParticipantId == ownerParticipantId
                        && a.DeletedAt == null
                        && a.Version == version
                        // Artifact.EditableStatuses, written out so that each database gets plain conditions.
                        && (a.StoredStatus == ListingStatus.Active
                            || a.StoredStatus == ListingStatus.Paused
                            || a.StoredStatus == ListingStatus.Held))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> ClaimForOwnerRemovalAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id
                        && a.OwnerParticipantId == ownerParticipantId
                        && a.DeletedAt == null
                        && a.Version == version)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> ClaimReservedForOwnerAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id
                        && a.OwnerParticipantId == ownerParticipantId
                        && a.DeletedAt == null
                        && a.Version == version
                        && a.StoredStatus == ListingStatus.Reserved)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    public Task<int> ClaimForAcceptAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id && a.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    /// <remarks>
    /// Read after the claim, in the claim's transaction: on PostgreSQL, read committed, it sees
    /// the row as the claim left it. No include: no content table is read (T13 spec §4.3, step 2).
    /// </remarks>
    public Task<Artifact?> GetClaimedForAcceptAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);

    public Task<Artifact?> GetForDealCopyAsync(Guid id, CancellationToken cancellationToken = default)
        => WithContent()
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, cancellationToken);

    public Task<uint?> GetContentVersionAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .AsNoTracking()
            .Where(a => a.Id == id && a.DeletedAt == null)
            .Select(a => (uint?)a.ContentVersion)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<ListingOwnerAndIntent?> GetOwnerAndIntentAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .AsNoTracking()
            .Where(a => a.Id == id && a.DeletedAt == null)
            .Select(a => new ListingOwnerAndIntent(a.OwnerParticipantId, a.Intent))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<int> ClaimForOfferAsync(Guid id, uint contentVersion, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .Where(a => a.Id == id && a.DeletedAt == null && a.ContentVersion == contentVersion)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), cancellationToken);

    /// <remarks>
    /// The old rows go by explicit deletes on their tables, so that the
    /// database check's scan of the source finds them (spec §10.1); an
    /// entity's properties go with it by the cascade of their foreign key.
    /// The copies of those rows that the listing was loaded with are then
    /// let go of, so that the save neither writes them nor sets their key to
    /// null. The new rows are tracked as new: their keys are made in code, and
    /// a row found only through the listing would be taken for one that exists.
    /// The three searchable texts and the mark are written with the content, and
    /// the old texts are not read (T11 spec §9.3).
    /// </remarks>
    public async Task<ListingChange> ReplaceContentAsync(
        Artifact artifact,
        ListingContent content,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(content);

        var change = artifact.CompareContent(content);
        if (change == ListingChange.None)
            return change;

        // The deletes run at once and the new rows wait for the save: without a transaction
        // around both, a failed save would leave the listing with no content rows.
        if (_context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The content of a listing is replaced only inside the edit's transaction.");

        var id = artifact.Id;
        await _context.SubjectEntities
            .Where(e => EF.Property<Guid?>(e, ListingKey) == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.ArtifactValues
            .Where(v => EF.Property<Guid?>(v, ListingKey) == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.TimePeriods
            .Where(t => EF.Property<Guid?>(t, ListingKey) == id)
            .ExecuteDeleteAsync(cancellationToken);

        foreach (var entity in artifact.Entities)
        {
            foreach (var property in entity.Properties)
                Forget(property);
            Forget(entity);
        }

        foreach (var value in artifact.Values)
            Forget(value);
        foreach (var period in artifact.TimePeriods)
            Forget(period);

        // T11 (spec §9.3): the three searchable texts go with the content, in this
        // transaction. The listing was read without them, so their row is attached as the
        // listing's own, unread; the edit sets all three on it and the save updates them.
        if (artifact.SearchText is null)
            _context.Attach(ArtifactSearchText.ForListing(id));

        artifact.ReplaceContent(content, now);

        foreach (var entity in artifact.Entities)
            AddUnder(entity, id);
        foreach (var value in artifact.Values)
            AddUnder(value, id);
        foreach (var period in artifact.TimePeriods)
            AddUnder(period, id);

        return change;
    }

    /// <summary>The shadow key of a content row to its listing.</summary>
    private const string ListingKey = "ArtifactId";

    private void Forget(object row) => _context.Entry(row).State = EntityState.Detached;

    /// <summary>A new content row of the listing; an entity brings its properties with it.</summary>
    private void AddUnder(object row, Guid artifactId)
        => _context.Add(row).Property(ListingKey).CurrentValue = artifactId;

    // T11 (spec §9.5): search's own statements are in one store, which builds each part of
    // the find and loads the page table by table.

    public Task<IReadOnlyList<bool>> FindIgnoredSearchWordsAsync(
        IReadOnlyList<string> words,
        CancellationToken cancellationToken = default)
        => _search.FindIgnoredWordsAsync(words, cancellationToken);

    public Task<IAsyncDisposable> BeginSearchReadsAsync(CancellationToken cancellationToken = default)
        => _search.BeginReadsAsync(cancellationToken);

    public Task<IReadOnlyList<ListingSearchPlace>> FindSearchPageAsync(
        ListingSearchPageQuery query,
        CancellationToken cancellationToken = default)
        => _search.FindPageAsync(query, cancellationToken);

    public Task<IReadOnlyList<Artifact>> LoadSearchPageAsync(
        IReadOnlyList<Guid> ids,
        string callerParticipantId,
        CancellationToken cancellationToken = default)
        => _search.LoadPageAsync(ids, callerParticipantId, cancellationToken);

    public Task<ListingIntent?> GetShownIntentAsync(Guid id, string callerParticipantId, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .AsNoTracking()
            .Where(a => a.Id == id)
            .Where(ListingSearchStore.WhoIsShown(_context, callerParticipantId))
            .Select(a => new ListingIntent(a.Intent))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<string?> GetShownOwnerAsync(Guid id, string callerParticipantId, CancellationToken cancellationToken = default)
        => _context.Artifacts
            .AsNoTracking()
            .Where(a => a.Id == id)
            .Where(ListingSearchStore.WhoIsShown(_context, callerParticipantId))
            .Select(a => (string?)a.OwnerParticipantId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ListingPageBudget.Size>> ReadSearchSizesAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken cancellationToken = default)
    {
        var rows = await _context.Artifacts.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.StoredBytes, a.StoredParts, a.StoredSizeVersion, a.Version })
            .ToListAsync(cancellationToken);
        return rows
            .Select(r => r.StoredSizeVersion == r.Version
                ? new ListingPageBudget.Size(r.Id, r.StoredBytes, r.StoredParts)
                : new ListingPageBudget.Size(r.Id, null, null))
            .ToList();
    }

    /// <remarks>
    /// Which of them a search shows is read first, then the rows, then the names of those the caller
    /// may read. The callers of a list take them as three separate reads: a listing that moves
    /// between two of them is answered as before or as after its move.
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, ListingSight>> GetSightsAsync(
        IReadOnlyCollection<Guid> ids,
        string callerParticipantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0)
            return new Dictionary<Guid, ListingSight>();

        var inSearch = (await _context.Artifacts
            .AsNoTracking()
            .Where(a => wanted.Contains(a.Id))
            .Where(ListingSearchStore.WhoIsShown(_context, callerParticipantId))
            .Select(a => a.Id)
            .ToListAsync(cancellationToken)).ToHashSet();

        var rows = await _context.Artifacts
            .AsNoTracking()
            .Where(a => wanted.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                Mine = a.OwnerParticipantId == callerParticipantId,
                Removed = a.DeletedAt != null,
                OnHold = a.StoredStatus == ListingStatus.Held
                         || _context.ListingHolds.Any(h => h.ArtifactId == a.Id && h.EndedAt == null),
                IsParty = _context.Negotiations.Any(n =>
                    n.ArtifactId == a.Id && n.DeletedAt == null
                    && (n.PartyAParticipantId == callerParticipantId || n.PartyBParticipantId == callerParticipantId))
            })
            .ToListAsync(cancellationToken);

        bool MayRead(Guid id, bool mine, bool removed, bool onHold, bool isParty)
            => !removed && (mine || inSearch.Contains(id) || (isParty && !onHold));

        var names = await PartNamesAsync(
            rows.Where(r => MayRead(r.Id, r.Mine, r.Removed, r.OnHold, r.IsParty)).Select(r => r.Id).ToList(), cancellationToken);
        return rows.ToDictionary(
            r => r.Id,
            r => MayRead(r.Id, r.Mine, r.Removed, r.OnHold, r.IsParty)
                ? new ListingSight(r.Mine, true, inSearch.Contains(r.Id), ListingName.Of(names[r.Id]))
                : new ListingSight(r.Mine, false, false, null));
    }

    /// <remarks>One snapshot on PostgreSQL, as <see cref="GetByIdForOwnerAsync"/>: the content is that of the listing the caller may read.</remarks>
    public Task<ListingOfAnother?> GetForReaderAsync(Guid id, string callerParticipantId, CancellationToken cancellationToken = default)
        => InOneSnapshotOnPostgresAsync(
            async ct =>
            {
                var sights = await GetSightsAsync([id], callerParticipantId, ct);
                if (!sights.TryGetValue(id, out var sight) || sight.Mine || !sight.MayRead)
                    return null;
                var listing = await WithContent().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, ct);
                return listing is null ? null : new ListingOfAnother(listing, sight.InSearch);
            },
            cancellationToken);

    /// <remarks>One snapshot on PostgreSQL, as <see cref="GetByOwnerAsync"/>.</remarks>
    public Task<IReadOnlyList<ListingSummary>> PageSummariesOfOwnerAsync(
        string ownerParticipantId,
        int take,
        PartyListPlace? after,
        CancellationToken cancellationToken = default)
        => InOneSnapshotOnPostgresAsync<IReadOnlyList<ListingSummary>>(
            async ct =>
            {
                var query = _context.Artifacts.AsNoTracking()
                    .Where(a => a.OwnerParticipantId == ownerParticipantId && a.DeletedAt == null);
                if (after is { } place)
                {
                    query = query.Where(a => a.CreatedAt < place.CreatedAt
                                             || (a.CreatedAt == place.CreatedAt && a.Id.CompareTo(place.Id) < 0));
                }

                var rows = await query
                    .OrderByDescending(a => a.CreatedAt)
                    .ThenByDescending(a => a.Id)
                    .Take(take)
                    .Select(a => new { a.Id, a.StoredStatus, a.Intent, a.CreatedAt })
                    .ToListAsync(ct);
                var ids = rows.Select(r => r.Id).ToList();
                var names = await PartNamesAsync(ids, ct);
                var prices = (await _context.ArtifactValues
                    .AsNoTracking()
                    .Where(v => ids.Contains(EF.Property<Guid?>(v, ListingKey)!.Value))
                    .OrderBy(v => v.Id)
                    .Select(v => new { Listing = EF.Property<Guid?>(v, ListingKey)!.Value, v.Amount, v.Currency })
                    .ToListAsync(ct)).ToLookup(v => v.Listing, v => new ListingPrice(v.Amount, v.Currency));
                return rows
                    .Select(r => new ListingSummary(r.Id, ListingName.Of(names[r.Id]), r.StoredStatus, r.Intent, [.. prices[r.Id]], r.CreatedAt))
                    .ToList();
            },
            cancellationToken);

    /// <summary>The names of the parts of these listings, and nothing else of them.</summary>
    private async Task<ILookup<Guid, string>> PartNamesAsync(List<Guid> ids, CancellationToken cancellationToken)
        => (ids.Count == 0
                ? []
                : await _context.SubjectEntities
                    .AsNoTracking()
                    .Where(e => ids.Contains(EF.Property<Guid?>(e, ListingKey)!.Value))
                    .Select(e => new { Listing = EF.Property<Guid?>(e, ListingKey)!.Value, e.Name })
                    .ToListAsync(cancellationToken))
            .ToLookup(e => e.Listing, e => e.Name);
}
