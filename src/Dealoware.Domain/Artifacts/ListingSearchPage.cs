namespace Dealoware.Domain.Artifacts;

/// <summary>T11 (spec §8.1): the two orders of search. A named choice, so that T51 can add one.</summary>
public enum ListingSearchOrder
{
    /// <summary>Creation time, newest first; then the ID, larger first.</summary>
    Newest,

    /// <summary>Rank, highest first; then creation time, newest first; then the ID, larger first.</summary>
    Best
}

/// <summary>
/// T11 (spec §8.3): one listing's place in an order, as the search's find statement
/// (statement 2 of spec §9.5) returned it, or as a cursor names it. <see cref="CreatedAt"/>
/// is the creation time as read from the database, never a value held in memory.
/// <see cref="Rank"/> is 0 in the newest order.
/// </summary>
public sealed record ListingSearchPlace(long Rank, DateTimeOffset CreatedAt, Guid Id);

/// <summary>
/// T11 (spec §9.5): what the find statement of one page is given. The words reach the
/// database only as parameters (spec §11.1). <see cref="Take"/> is the page's
/// <c>limit</c> and one more (spec §8.2, rule 2). <see cref="After"/> is the cursor's
/// place, or null for the first page. <see cref="Filters"/> are the checked filters (spec §7),
/// null for none.
/// <para>
/// <see cref="Words"/> are the words the search sends, each matched whole on PostgreSQL but the
/// last, which <see cref="LastWord"/> says how to match (spec §5.4, §5.5). The ignored words are
/// already left out (spec §5.6).
/// </para>
/// </summary>
public sealed record ListingSearchPageQuery(
    string CallerParticipantId,
    IReadOnlyList<string> Words,
    ListingSearchOrder Order,
    ListingSearchPlace? After,
    int Take,
    ListingSearchLastWord LastWord = ListingSearchLastWord.Whole,
    ListingSearchFilters? Filters = null);
