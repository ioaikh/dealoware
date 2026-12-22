using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// What one refill pass did (T11 spec §9.4, point 6): <see cref="Listings"/> rows
/// filled; <see cref="StaleLeft"/> rows still stale at its end and last changed
/// before it started; <see cref="StaleNew"/> rows still stale at its end and
/// changed after it started, which an older release wrote while it still served.
/// </summary>
public sealed record SearchTextRefillResult(int Listings, int StaleLeft, int StaleNew)
{
    /// <summary>The listings whose refill failed in this pass (the engine's pass only).</summary>
    public int Failed { get; init; }

    /// <summary>
    /// When the pass stopped after too many listing faults in a row: the last listing it
    /// tried. The next pass starts after it, so the listings after a run of failing ones
    /// are reached. Null when the pass ran to its end.
    /// </summary>
    public Guid? StoppedAfter { get; init; }

    /// <summary>T18 (review fix N7): the listings whose stored sizes are still stale when the pass ends.</summary>
    public int SizesStale { get; init; }

    /// <summary>The pass's one line. It holds counts and nothing of the text.</summary>
    public string Line => $"Search text refilled: Listings={Listings}, StaleLeft={StaleLeft}, StaleNew={StaleNew}, SizesStale={SizesStale}";
}

/// <summary>
/// T11 (spec §9.4): the refill pass. It makes the three searchable texts again for
/// every stale listing (its mark null or not its version), whatever its status,
/// removed ones too, one listing at a time.
/// <list type="number">
/// <item>It notes the time it starts.</item>
/// <item>A round reads the IDs of up to <see cref="RoundSize"/> stale rows, lowest ID
/// first, with exactly <see cref="ListingSearchRules.StaleCondition"/>, so that the
/// stale-rows index serves it on PostgreSQL. A sweep is rounds in the order of the ID,
/// each starting after the last ID of the one before, so a listing that cannot be
/// written never holds up the ones after it. When a sweep wrote or skipped a listing,
/// another starts from the lowest ID. The pass ends when a sweep finds no stale row at
/// all; it then counts nothing, for nothing is stale. Otherwise (listings that failed,
/// or <see cref="MostRoundsWithNothingFilled"/> sweeps in a row whose listings were all
/// changed by another write first) it counts what is left.</item>
/// <item>Each listing in a transaction of its own: its version read first, then its
/// entities and properties; the three texts built by <see cref="ListingSearchText"/>;
/// one conditional write of the texts and the mark, which matches only while the
/// version is still the one read. An edit that lands in between moves the version,
/// the write matches nothing, and the row stays stale for the next round: old words
/// never get a current mark.</item>
/// <item><c>Version</c>, <c>UpdatedAt</c> and <c>ContentVersion</c> never move, so an
/// owner's <c>If-Match</c> and an operator's edit token stay good. Two passes at once
/// can at worst write the same text twice.</item>
/// </list>
/// Its callers: the migrate step (<c>DatabaseMigrateCommand</c>), right after the
/// migrations, and the engine's background service, at start and every 5 minutes.
/// It reads the text columns; nothing else in the engine does (spec §9.5).
/// <para>
/// T18 (task document §2.11): the pass also fills a listing's two stored sizes and their mark
/// (<see cref="ListingStoredSize"/>). Its rounds read the rows stale for the texts or for the
/// sizes (<see cref="ListingSearchRules.RefillCondition"/>; on PostgreSQL index 7 and the sizes'
/// own stale-rows index serve it), and its one conditional write sets the texts, the sizes and
/// both marks, still only while the version is the one read. So every listing is filled after
/// the release, and a listing the previous release edits (its version moved, its sizes not
/// made again) is corrected. The pass's counts stay those of the texts.
/// </para>
/// </summary>
public static class SearchTextRefill
{
    /// <summary>The most stale rows one round reads (spec §9.4, point 1).</summary>
    public const int RoundSize = 500;

    /// <summary>
    /// Sweeps in a row in which every listing read was changed by another write before the
    /// pass could write it. The pass then stops and leaves those rows to the next pass,
    /// rather than spin while another writer keeps changing them.
    /// </summary>
    public const int MostRoundsWithNothingFilled = 3;

    /// <summary>
    /// One round's read (spec §9.4, point 1). On PostgreSQL index 7 serves it. The ID is
    /// named <c>Value</c>, as EF Core reads a list of single values.
    /// T18 (task document §2.11): the rows stale for the texts or for the sizes
    /// (<see cref="ListingSearchRules.RefillCondition"/>), read as the first
    /// <see cref="RoundSize"/> IDs of each condition apart, merged, and the first
    /// <see cref="RoundSize"/> of the merge kept. That is the same set as one read with the
    /// two conditions joined by <c>OR</c>, but each part is served in ID order by its own
    /// partial index (index 7, and <see cref="ListingSearchRules.SizeStaleIndex"/>): with the
    /// <c>OR</c>, PostgreSQL walks the whole primary key instead.
    /// </summary>
    public static readonly string RoundSql = Round(string.Empty);

    /// <summary>A later round of a sweep: the same read, after the ID <c>{0}</c>.</summary>
    public static readonly string LaterRoundSql = Round(" AND \"Id\" > {0}");

    private static string Round(string after)
    {
        string Part(string condition, string alias)
            => $"SELECT \"Id\" FROM (SELECT \"Id\" FROM \"{ListingSearchRules.Table}\" WHERE {condition}{after} ORDER BY \"Id\" LIMIT {RoundSize}) AS {alias}";
        return $"SELECT \"Id\" AS \"Value\" FROM ({Part(ListingSearchRules.StaleCondition, "t")} UNION {Part(ListingSearchRules.SizeStaleCondition, "s")}) AS r "
            + $"ORDER BY \"Id\" LIMIT {RoundSize}";
    }

    /// <summary>
    /// The conditional write of one listing's texts and mark: <c>{0}</c> to <c>{2}</c> the
    /// texts, <c>{3}</c> the version read, <c>{4}</c> the listing's ID; T18: <c>{5}</c> and
    /// <c>{6}</c> the stored bytes and parts, with the sizes' mark the version read. Nothing
    /// else of the row is set.
    /// </summary>
    internal static readonly string WriteSql =
        $"UPDATE \"{ListingSearchRules.Table}\" SET \"{ListingSearchRules.NamesColumn}\" = {{0}}, "
        + $"\"{ListingSearchRules.DescriptionsColumn}\" = {{1}}, \"{ListingSearchRules.PropertiesColumn}\" = {{2}}, "
        + $"\"{ListingSearchRules.MarkColumn}\" = {{3}}, "
        + $"\"{ListingSearchRules.StoredBytesColumn}\" = {{5}}, \"{ListingSearchRules.StoredPartsColumn}\" = {{6}}, "
        + $"\"{ListingSearchRules.StoredSizeVersionColumn}\" = {{3}} WHERE \"Id\" = {{4}} AND \"Version\" = {{3}}";

    /// <summary>
    /// Runs the pass on <paramref name="db"/> to its end; the rows already written stay
    /// written. A fault in one listing (its transaction rolled back) goes to
    /// <paramref name="listingFault"/>, and the pass goes on with the next listing; that
    /// listing is tried again by the next pass. After <paramref name="mostFaultsInARow"/>
    /// listing faults in a row the pass stops, and says where (<see cref="SearchTextRefillResult.StoppedAfter"/>);
    /// a pass given <paramref name="startAfter"/> starts its first sweep after that ID. With no <paramref name="listingFault"/>, as
    /// in the migrate step, the first fault is thrown to the caller. A fault in a round's
    /// read or in the counts is always thrown.
    /// </summary>
    public static async Task<SearchTextRefillResult> RunAsync(
        DealowareDbContext db,
        TimeProvider? clock = null,
        CancellationToken cancellationToken = default,
        Action<Exception>? listingFault = null,
        int mostFaultsInARow = int.MaxValue,
        Guid? startAfter = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var startedAt = (clock ?? TimeProvider.System).GetUtcNow();

        var filled = 0;
        var sweepsWithNothingFilled = 0;
        var failed = new HashSet<Guid>();
        var faultsInARow = 0;
        Guid? stoppedAfter = null;
        var start = startAfter;
        while (true)
        {
            // One sweep: from the lowest ID, or the first time from where the last pass stopped.
            var fromLowest = start is null;
            var (read, filledThisSweep, skipped) = (0, 0, 0);
            var after = start;
            start = null;
            while (stoppedAfter is null)
            {
                var ids = await StaleIdsAsync(db, after, cancellationToken).ConfigureAwait(false);
                if (ids.Count == 0)
                    break;
                read += ids.Count;
                foreach (var id in ids)
                {
                    // A listing that failed is tried again by the next pass, not by this one.
                    if (failed.Contains(id))
                        continue;

                    bool written;
                    try
                    {
                        written = await RefillOneAsync(db, id, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (listingFault is not null && ex is not OperationCanceledException)
                    {
                        db.ChangeTracker.Clear();
                        failed.Add(id);
                        listingFault(ex);

                        // Many faults in a row are likely one cause (the database is away, say):
                        // the rest wait for the next pass, which starts after this listing.
                        if (++faultsInARow >= mostFaultsInARow)
                        {
                            stoppedAfter = id;
                            break;
                        }

                        continue;
                    }

                    faultsInARow = 0;
                    if (written)
                        filledThisSweep++;
                    else
                        skipped++;
                }

                after = ids[^1];
            }

            filled += filledThisSweep;
            if (stoppedAfter is not null)
                break;

            // A sweep that started from where the last pass stopped goes on from the lowest ID.
            if (!fromLowest)
                continue;

            // Nothing stale at all: nothing to count.
            if (read == 0)
                return new SearchTextRefillResult(filled, 0, 0);

            // Only listings that failed are left: the next pass tries them again.
            if (filledThisSweep == 0 && skipped == 0)
                break;

            sweepsWithNothingFilled = filledThisSweep == 0 ? sweepsWithNothingFilled + 1 : 0;
            if (sweepsWithNothingFilled >= MostRoundsWithNothingFilled)
                break;
        }

        // What is still stale, by when it last changed: its UpdatedAt, or its CreatedAt when it has none.
        var stale = db.Artifacts.AsNoTracking()
            .Where(a => a.SearchTextVersion == null || a.SearchTextVersion != a.Version);
        var staleLeft = await stale.CountAsync(a => (a.UpdatedAt ?? a.CreatedAt) < startedAt, cancellationToken).ConfigureAwait(false);
        var staleNew = await stale.CountAsync(a => (a.UpdatedAt ?? a.CreatedAt) >= startedAt, cancellationToken).ConfigureAwait(false);
        var sizesStale = await db.Artifacts.AsNoTracking()
            .CountAsync(a => a.StoredSizeVersion == null || a.StoredSizeVersion != a.Version, cancellationToken).ConfigureAwait(false);

        return new SearchTextRefillResult(filled, staleLeft, staleNew) { Failed = failed.Count, StoppedAfter = stoppedAfter, SizesStale = sizesStale };
    }

    private static Task<List<Guid>> StaleIdsAsync(DealowareDbContext db, Guid? after, CancellationToken cancellationToken)
        => after is { } last
            ? db.Database.SqlQueryRaw<Guid>(LaterRoundSql, last).ToListAsync(cancellationToken)
            : db.Database.SqlQueryRaw<Guid>(RoundSql).ToListAsync(cancellationToken);

    /// <summary>One listing, in a transaction of its own. True when its texts were written.</summary>
    private static async Task<bool> RefillOneAsync(DealowareDbContext db, Guid id, CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // The version first, then the content: an edit landing between the two moves the
        // version, and the write below then matches nothing.
        // T18: with it, what the sizes need of the row itself.
        var row = await db.Artifacts.AsNoTracking()
            .Where(a => a.Id == id)
            .Select(a => new { a.Version, a.Intent, a.LocationCity, Locations = EF.Property<List<string>>(a, "_locations") })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        var read = row.Version;

        // The entities by one statement and their properties by another: joined, each
        // property row would repeat its entity's columns, its facts included. The builder
        // sorts what it is given, so the order of the rows does not matter.
        var entities = await db.SubjectEntities.AsNoTracking()
            .Include(e => e.Properties)
            .Where(e => EF.Property<Guid?>(e, "ArtifactId") == id)
            .AsSplitQuery()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var texts = ListingSearchText.Build(entities);

        // T18: the values and the time periods, for the sizes.
        var values = await db.ArtifactValues.AsNoTracking()
            .Where(v => EF.Property<Guid?>(v, "ArtifactId") == id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var periods = await db.TimePeriods.AsNoTracking()
            .Where(p => EF.Property<Guid?>(p, "ArtifactId") == id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var size = ListingStoredSize.Of(row.Intent, row.LocationCity, entities, values, row.Locations ?? [], periods);

        // Fixed text; every value is a parameter. The version as the column's own type (bigint on PostgreSQL).
        var written = await db.Database.ExecuteSqlRawAsync(
            WriteSql,
            [texts.Names, texts.Descriptions, texts.Properties, (long)read, id, size.Bytes, size.Parts],
            cancellationToken).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return written == 1;
    }
}
