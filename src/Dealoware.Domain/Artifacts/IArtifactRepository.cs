using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// Repository interface for Artifact persistence.
/// </summary>
public interface IArtifactRepository
{
    Task<Artifact?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a listing with this id is there and not removed, the test
    /// <see cref="GetByIdAsync"/> makes, without loading the listing.
    /// </summary>
    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T61 (task document 2.4): whether the listing takes a start of this caller, read with no claim:
    /// Active and not removed, not the caller's own, and (T24) its owner neither suspended nor
    /// removed and with no block of the caller. Asked before a text of a start would be sent to an
    /// outside service, which a start that is refused anyway does not need. The start itself decides.
    /// </summary>
    Task<bool> TakesStartOfAsync(Guid id, string callerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets an artifact by ID only if the caller is the owner.
    /// Returns null if the artifact doesn't exist OR if the caller is not the owner.
    /// This enforces owner-scope authorization at the query plane (not fetch-then-filter).
    /// </summary>
    Task<Artifact?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default);
    
    Task<IReadOnlyList<Artifact>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default);
    
    Task AddAsync(Artifact artifact, CancellationToken cancellationToken = default);
    
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §6.4, §11.3): the start's claim on the listing row, the first
    /// statement of the start's transaction. An update that changes nothing
    /// and matches only while the listing is not removed and is Active.
    /// Matching, it holds the row until the transaction ends, so a pause or a
    /// removal waits for the start, or the start waits for it and then sees
    /// it. Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForNewNegotiationAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §7.1): how many of the owner's listings count toward the
    /// listing limit: those that are not Completed and not removed (Active,
    /// Paused, Held and Reserved).
    /// </summary>
    Task<int> CountTowardListingLimitAsync(string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §11.3): the owner's edit's claim on the listing row, the
    /// first statement of the edit's transaction. Matches only while the
    /// listing is the owner's, not removed, at the version the edit's
    /// <c>If-Match</c> named, and in a status the owner may edit
    /// (<see cref="Artifact.EditableStatuses"/>). Returns the rows matched,
    /// 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForOwnerEditAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §6.3, §11.3): the owner's removal's claim on the listing
    /// row, the first statement of the removal's transaction, before its
    /// negotiations and offers (R6). Matches only while the listing is the
    /// owner's, not removed, and at the version the removal read, in any
    /// status. Matching, it holds the row, so a start, an offer or a counter
    /// that comes after waits for the removal and then sees it, and one that
    /// held the row first is committed before the removal ends what it made.
    /// Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForOwnerRemovalAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §7.2, §7.3): the claim of the owner's complete and reopen on the listing row,
    /// the first statement of their transaction, before the reservation, the negotiations and
    /// the offers (R6). Matches only while the listing is the owner's, not removed, Reserved and
    /// at the version read. Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimReservedForOwnerAsync(Guid id, string ownerParticipantId, uint version, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, step 1): the accept's claim, the first statement of its transaction.
    /// Matches while the listing is not removed, in any status. Matching, it holds the row,
    /// so a second accept on the same listing, a start, an edit, a pause, a removal and the
    /// operator's owner move wait for the accept, or the accept waits for them. It changes no
    /// value. Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForAcceptAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, steps 2 and 5.2): the listing row the accept claimed, tracked, with
    /// nothing of its content: its status, kind and owner are read from it, and a single-item
    /// accept moves it to Reserved on this copy. Null when it is removed or gone.
    /// </summary>
    Task<Artifact?> GetClaimedForAcceptAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T17 (task document 2.8): the listing with its content (entities with their facts and
    /// properties, values), not tracked, for the signed deal's copy, read inside the accept's
    /// transaction after its claim. Null when it is removed or gone.
    /// </summary>
    Task<Artifact?> GetForDealCopyAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §5.8, §11.3): the listing's content version as it stands,
    /// for an offer write to claim; null when the listing is removed or gone.
    /// </summary>
    Task<uint?> GetContentVersionAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T12 (spec §6.1): the listing's owner and intent, for the start, read inside the
    /// start's transaction after its claim on the row. Two columns and nothing of the
    /// listing's content; null when the listing is removed or gone.
    /// </summary>
    Task<ListingOwnerAndIntent?> GetOwnerAndIntentAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §11.3): the claim of placing an offer or countering, the
    /// first statement of that write's transaction. Matches only while the
    /// listing is not removed and still at the content version read before.
    /// Matching, it holds the row, so a material edit waits for the offer, or
    /// the offer waits for the edit and then matches nothing. Returns the rows
    /// matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForOfferAsync(Guid id, uint contentVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §5.1, §10.1): the owner's edit of a listing loaded for its
    /// owner, inside the edit's transaction, after its claim. When the content
    /// changes, the old content rows are deleted in the database, the copies
    /// loaded with the listing are let go of, the listing takes the new content
    /// (<see cref="Artifact.ReplaceContent"/>), and the new rows are written by
    /// the next save. Returns what changed; for <see cref="ListingChange.None"/>
    /// nothing is touched. Outside a transaction it throws
    /// <see cref="InvalidOperationException"/> before it deletes anything: the
    /// deletes and the save must be stored together or not at all.
    /// </summary>
    Task<ListingChange> ReplaceContentAsync(
        Artifact artifact,
        ListingContent content,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T11 (spec §5.4, §5.6, §9.5, statement 1): for each of <paramref name="words"/>, in
    /// order, whether the database's English word rules leave nothing of it (an ignored word).
    /// On PostgreSQL one statement asks, with the words as one parameter, and reads no table.
    /// On a database with no word rules (SQLite) no word is ignored and nothing is sent
    /// (spec §5.7, rule 4).
    /// </summary>
    Task<IReadOnlyList<bool>> FindIgnoredSearchWordsAsync(
        IReadOnlyList<string> words,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T11g (spec §10.2, corrected after the speed proof): opens the reads of one search, the
    /// find and the loads of its page. On PostgreSQL a read-only transaction whose first command
    /// sets, for it alone, how many pages may be read at once and the memory of a sort or a
    /// bitmap; it holds nothing but the search's reads. On SQLite nothing is sent. Disposing it
    /// ends the transaction, also after a cancelled statement, and leaves the connection as it was.
    /// </summary>
    Task<IAsyncDisposable> BeginSearchReadsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// T11 (spec §9.5, statement 2): the places of the listings of one search page, in the
    /// query's order, at most <see cref="ListingSearchPageQuery.Take"/> of them. A
    /// DISCOVERY surface, separate from the owner's own list (<see cref="GetByOwnerAsync"/>).
    /// <para>
    /// Who is shown (spec §4): only listings that are Active and not removed, and never one
    /// whose owner is the caller: the caller's ID is compared with each listing's owner as
    /// stored, and the caller's own listings are left out. The match and the order are
    /// made by the database, not by reading every listing into memory. Each place's time is
    /// the creation time as read from the database, from which the cursor is made.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ListingSearchPlace>> FindSearchPageAsync(
        ListingSearchPageQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T11 (spec §9.5, statements 3 to 7): the listings of a search page, by the IDs that
    /// <see cref="FindSearchPageAsync"/> returned, each with its entities, properties,
    /// values and time periods, loaded table by table. The rules of who is shown apply
    /// again, with the caller's ID left out the same way: a listing paused, removed or
    /// moved to the caller since the find is not returned. No searchable text is loaded.
    /// The order is not kept; the caller puts the listings in the find's order.
    /// </summary>
    Task<IReadOnlyList<Artifact>> LoadSearchPageAsync(
        IReadOnlyList<Guid> ids,
        string callerParticipantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T18 (task document §2.11, owner's decision 4 (a)): the stored sizes of the listings
    /// <see cref="FindSearchPageAsync"/> returned, by ID, before the page is loaded: one read of
    /// the listing rows, in the search's own read transaction. A listing whose sizes are stale (no
    /// mark, or a mark that is not its version) has null sizes. A listing not found is left out.
    /// </summary>
    Task<IReadOnlyList<ListingPageBudget.Size>> ReadSearchSizesAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T24 (ADM-2, task document 3.8): why the operator removed this listing, for the person who
    /// owns it; null for every other listing: not theirs, not there, not removed, or removed in
    /// another way.
    /// </summary>
    Task<string?> GetRemovalReasonAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T63d (P4.3, task document 2.11): the intent of a listing a search would show the caller
    /// (Active, not removed, not the caller's own: T11's rules of who is shown), by a query that
    /// selects no other column, its owner's included; null for any other listing.
    /// </summary>
    Task<ListingIntent?> GetShownIntentAsync(
        Guid id,
        string callerParticipantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T47 (E9.5, task document 2.3): the owner's sub of a listing a search would show the caller,
    /// by the same rules as <see cref="GetShownIntentAsync"/>; null for any other listing. For
    /// finding its owner's public knowledge file; never answered to anyone.
    /// </summary>
    Task<string?> GetShownOwnerAsync(
        Guid id,
        string callerParticipantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T28 (E2.1, E3.10): what the caller may see of each of these listings, by ID: the one rule of
    /// who may read a listing, for the read of one listing and for the <c>listing</c> of a
    /// negotiation. A listing with no row is left out.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ListingSight>> GetSightsAsync(
        IReadOnlyCollection<Guid> ids,
        string callerParticipantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T28 (E2.1): one listing of somebody else with its content, when the caller may read it
    /// (<see cref="ListingSight.MayRead"/>), and whether a search would show it to them; null for
    /// every other ID, the caller's own listing among them.
    /// </summary>
    Task<ListingOfAnother?> GetForReaderAsync(
        Guid id,
        string callerParticipantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T28 (E2.1): the owner's listings as short rows, newest first by creation time and then ID, at
    /// most <paramref name="take"/> after the place given; without the removed ones.
    /// </summary>
    Task<IReadOnlyList<ListingSummary>> PageSummariesOfOwnerAsync(
        string ownerParticipantId,
        int take,
        PartyListPlace? after,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// T28 (E2.1, E3.10): what one caller may see of one listing. A person may read a listing of somebody
/// else while a search would show it to them, or while they have a negotiation on it, in any state,
/// and it is neither removed nor on hold; their own until it is removed.
/// </summary>
/// <param name="Mine">The caller owns it, also once it is removed.</param>
/// <param name="MayRead">The caller may read it now.</param>
/// <param name="InSearch">A search would show it to the caller: only then may anyone but its owner see its photos.</param>
/// <param name="Name">Its name (<see cref="ListingName.Of"/>); null when the caller may not read it.</param>
public sealed record ListingSight(bool Mine, bool MayRead, bool InSearch, string? Name)
{
    /// <summary>Whether the caller may see its photos: T23's rule.</summary>
    public bool MayReadPhotos => InSearch || (Mine && MayRead);
}

/// <summary>T28 (E2.1): a listing of somebody else that the caller may read, and whether a search would show it.</summary>
public sealed record ListingOfAnother(Artifact Listing, bool InSearch);

/// <summary>T28 (E2.1): one of the owner's listings, in short.</summary>
public sealed record ListingSummary(
    Guid Id, string Name, ListingStatus Status, string Intent, IReadOnlyList<ListingPrice> Prices, DateTimeOffset CreatedAt);

/// <summary>T28: one price of a listing.</summary>
public sealed record ListingPrice(decimal Amount, string Currency);

/// <summary>
/// T28 (E2.1): a listing has no name of its own; it goes by the name of its part, and of several the
/// first in the alphabet, whatever their case. The engine keeps no order of the parts.
/// </summary>
public static class ListingName
{
    public static string Of(IEnumerable<string> partNames)
        => partNames.Order(StringComparer.OrdinalIgnoreCase).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault() ?? string.Empty;
}

/// <summary>T63d (task document 2.11): a listing's intent, as stored, and nothing else of it.</summary>
public sealed record ListingIntent(string Intent);

/// <summary>T12 (spec §6.1): a listing's owner and its intent, as stored.</summary>
public sealed record ListingOwnerAndIntent(string OwnerParticipantId, string Intent);
