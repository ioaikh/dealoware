using Dealoware.Application.Paging;
using Dealoware.Domain.Artifacts;
using Microsoft.Extensions.Logging;

namespace Dealoware.Application.Search;

/// <summary>
/// T11 (spec §3.2, §3.3): the parameters of one search call, as the route read them, before
/// any check: each the query string's value, a repeat joined with commas, or null when left
/// out. <see cref="Limit"/> is the web framework's reading, as built (spec §3.3, rule 6).
/// The filters are checked by <see cref="ListingSearchFilterReader"/> (spec §3.5, rows 2 and
/// 8 to 20).
/// </summary>
public sealed record ListingSearchRequest(
    string? Q,
    int? Limit = null,
    string? Sort = null,
    string? Cursor = null,
    string? Intent = null,
    string? Category = null,
    string? State = null,
    string? City = null,
    string? Zip = null,
    string? ValueUnit = null,
    string? ValueMin = null,
    string? ValueMax = null,
    string? TimeFrom = null,
    string? TimeTo = null);

/// <summary>What a search came to.</summary>
public enum ListingSearchOutcome
{
    /// <summary>200: the page, possibly empty.</summary>
    Found,

    /// <summary>400: a parameter failed its check; <see cref="ListingSearchResult.Error"/> says which.</summary>
    Refused,

    /// <summary>422: the search reached its time limit (spec §10.2).</summary>
    TimeLimitReached
}

/// <summary>
/// The time-limit line's five values (spec §10.3). None of them holds the search text, a word,
/// a filter value, a cursor or the caller.
/// </summary>
public sealed record ListingSearchTimeLimitLine(string Sort, int Words, string Filters, string Page, long LimitMs);

/// <summary>A search's result: its outcome, and the page, the refusal or the line that goes with it.</summary>
public sealed record ListingSearchResult(
    ListingSearchOutcome Outcome,
    IReadOnlyList<Artifact> Listings,
    string? NextCursor,
    string? Error,
    ListingSearchTimeLimitLine? TimeLimitLine)
{
    public static ListingSearchResult Found(IReadOnlyList<Artifact> listings, string? nextCursor)
        => new(ListingSearchOutcome.Found, listings, nextCursor, null, null);

    public static ListingSearchResult Refused(string error)
        => new(ListingSearchOutcome.Refused, [], null, error, null);

    public static ListingSearchResult TimeLimit(ListingSearchTimeLimitLine line)
        => new(ListingSearchOutcome.TimeLimitReached, [], null, ListingSearch.TimeLimitMessage, line);
}

/// <summary>
/// T11 (spec §10.2): how long the database's work for one search call may take, all its
/// statements together. One named number; tests replace it with a short one.
/// </summary>
public sealed record ListingSearchTimeLimit(TimeSpan Value)
{
    /// <summary>The limit, 2,000 ms, fixed after the speed proof (spec §10.2).</summary>
    public const int Milliseconds = 2_000;

    public static ListingSearchTimeLimit Default { get; } = new(TimeSpan.FromMilliseconds(Milliseconds));
}

/// <summary>
/// T11 (spec §3.1): the one search function. The route reads the caller and the parameters;
/// this does the rest, so that T22 and T39 can call it too.
/// <list type="number">
/// <item>The checks, in the order of spec §3.5; the first that fails is the answer, and
/// nothing is sent to the database.</item>
/// <item>A search text with no word is answered with no results, and no statement is sent
/// (spec §5.2).</item>
/// <item>The database is asked which words it ignores (statement 1, on PostgreSQL); they are
/// left out, and a search with nothing left to match is answered with no results and no
/// further statement (spec §5.6, <see cref="WordsToSend"/>).</item>
/// <item>The find (statement 2) asks for one listing more than the page holds; the page's
/// listings are then loaded by their IDs, with the rules of who is shown again, and put in
/// the find's order. The cursor is made from what the find returned (spec §8.2).</item>
/// <item>One cancellation source, joined to the caller's and set to fire at the time limit,
/// is given to every statement. When the limit fires the answer is 422 and its one line is
/// written; a call the caller drops is cancelled and is not a time-limit refusal (spec
/// §10.2). Where a running statement cannot be cancelled (SQLite), the limit is checked after
/// each step.</item>
/// </list>
/// </summary>
public sealed class ListingSearch
{
    /// <summary>The most characters of the search text, after trimming (spec §3.2).</summary>
    public const int MostCharacters = 200;

    /// <summary>The most words of the search text (spec §3.2).</summary>
    public const int MostWords = 10;

    /// <summary>The page's size when <c>limit</c> is left out, and its bounds (spec §3.2).</summary>
    public const int DefaultLimit = 50;

    public const int LeastLimit = 1;

    public const int MostLimit = 100;

    // The refusals of spec §3.5, word for word. Row 3 is kept as it is today, without a full stop.
    public const string QRequiredMessage = "Query parameter 'q' is required";
    public const string QTooLongMessage = "Query parameter 'q' must be at most 200 characters.";
    public const string QTooManyWordsMessage = "Query parameter 'q' must have at most 10 words.";
    public const string SortMessage = "Query parameter 'sort' must be newest or best.";
    public const string CursorMessage = "Query parameter 'cursor' is not valid. Start the search again without it.";
    public const string CursorOrderMessage = "Query parameter 'cursor' belongs to another sort order. Start the search again without it.";
    public const string TimeLimitMessage = "This search took too long. Add a word or a filter to narrow it.";

    /// <summary>The time-limit line's message (spec §10.3); its values are <see cref="ListingSearchTimeLimitLine"/>.</summary>
    public const string TimeLimitLogTemplate =
        "Search time limit reached: Sort={Sort}, Words={Words}, Filters={Filters}, Page={Page}, LimitMs={LimitMs}";

    /// <summary>The cursor's order letters (spec §8.3).</summary>
    public const char NewestLetter = 'n';

    public const char BestLetter = 'b';

    /// <summary>
    /// The listing cursor (spec §8.3): newest holds the time and the ID; best match the rank,
    /// the time and the ID. The rank's bound is the largest 64-bit whole number; the time's,
    /// the last moment the engine's time type holds, in 100-nanosecond steps since year 1.
    /// </summary>
    public static PageCursor Cursor { get; } = new(new Dictionary<char, IReadOnlyList<ulong>>
    {
        [NewestLetter] = [(ulong)DateTimeOffset.MaxValue.UtcTicks],
        [BestLetter] = [long.MaxValue, (ulong)DateTimeOffset.MaxValue.UtcTicks]
    });

    /// <summary>The category of the time-limit line (spec §10.3).</summary>
    public const string LogCategory = "Dealoware.Api.Search";

    private readonly IArtifactRepository _listings;
    private readonly TimeSpan _timeLimit;
    private readonly ILogger _log;

    public ListingSearch(IArtifactRepository listings, ListingSearchTimeLimit timeLimit, ILoggerFactory loggerFactory)
    {
        _listings = listings;
        _timeLimit = timeLimit.Value;
        _log = loggerFactory.CreateLogger(LogCategory);
    }

    /// <summary>
    /// The search for <paramref name="callerParticipantId"/>, signed in. A call the caller
    /// drops ends with <see cref="OperationCanceledException"/>, as today.
    /// </summary>
    public async Task<ListingSearchResult> SearchAsync(
        string callerParticipantId,
        ListingSearchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callerParticipantId);
        ArgumentNullException.ThrowIfNull(request);

        var (query, error) = Check(callerParticipantId, request);
        if (query is null)
            return ListingSearchResult.Refused(error!);

        if (query.Words.Count == 0)
            return ListingSearchResult.Found([], null);

        using var limit = new CancellationTokenSource(_timeLimit);
        using var joined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            // Statement 1 (spec §5.4, §5.6): which words are ignored. They are left out; when no
            // word is left and the last is too short to be tried as a start, no search is sent.
            var ignored = await _listings.FindIgnoredSearchWordsAsync(query.Words, joined.Token);
            if (limit.IsCancellationRequested)
                return TimeLimitReached(query);
            if (WordsToSend(query.Words, ignored) is not { } sent)
                return ListingSearchResult.Found([], null);

            // T11g (spec §10.2): the find and the loads in one read-only transaction that sets,
            // for it alone, the read-ahead and the memory of a sort or bitmap. It ends when this
            // block is left, by any way: an answer, the time limit or the caller's cancel.
            await using var reads = await _listings.BeginSearchReadsAsync(joined.Token);
            if (limit.IsCancellationRequested)
                return TimeLimitReached(query);

            var found = await _listings.FindSearchPageAsync(
                new ListingSearchPageQuery(callerParticipantId, sent.Words, query.Order, query.After, query.Limit + 1, sent.LastWord, Filters: query.Filters),
                joined.Token);
            if (limit.IsCancellationRequested)
                return TimeLimitReached(query);

            // T18 (task document §2.11, owner's decision 4 (a)): the page keeps, in the find's
            // order, the listings whose stored sizes fit the page's budgets of bytes and parts,
            // always at least one; a listing with stale sizes counts as the whole of both, so it
            // is loaded alone. The cursor is the place of the last listing kept (this changes T11
            // spec §8.2, rules 2 and 7), so the next page starts right after it.
            var candidates = found.Take(query.Limit).ToList();
            var page = candidates;
            if (candidates.Count > 1)
            {
                var sizes = (await _listings.ReadSearchSizesAsync(candidates.Select(p => p.Id).ToList(), joined.Token))
                    .ToDictionary(s => s.Id);
                if (limit.IsCancellationRequested)
                    return TimeLimitReached(query);
                // A listing gone since the find is not loaded either: it weighs nothing.
                var kept = ListingPageBudget.Keep(candidates
                    .Select(p => sizes.TryGetValue(p.Id, out var size) ? size : new ListingPageBudget.Size(p.Id, 0, 0))
                    .ToList());
                page = candidates.Take(kept).ToList();
            }

            IReadOnlyList<Artifact> loaded = page.Count == 0
                ? []
                : await _listings.LoadSearchPageAsync(page.Select(p => p.Id).ToList(), callerParticipantId, joined.Token);
            if (limit.IsCancellationRequested)
                return TimeLimitReached(query);

            var byId = loaded.ToDictionary(a => a.Id);
            var listings = page.Where(p => byId.ContainsKey(p.Id)).Select(p => byId[p.Id]).ToList();
            var nextCursor = found.Count > query.Limit || page.Count < candidates.Count ? CursorFor(query.Order, page[^1]) : null;
            return ListingSearchResult.Found(listings, nextCursor);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return TimeLimitReached(query);
        }
    }

    /// <summary>The fewest characters of a last word that is matched as the start of a word (spec §5.5).</summary>
    public const int LeastStart = 3;

    /// <summary>
    /// The words a search sends, and how its last is matched (spec §5.5, §5.6), from the words
    /// typed and, for each, whether the database ignores it. Null when nothing is to be sent.
    /// <list type="number">
    /// <item>An ignored word is left out and asks nothing of a listing (§5.6, rule 2).</item>
    /// <item>The word typed last, kept and of 3 characters or more, is matched as the start of a
    /// word. Kept and shorter, or ignored, it gives no start to the word before it: every word
    /// sent is matched whole (§5.5, rules 1, 3 and 4).</item>
    /// <item>When every word is ignored, the last is tried as the start of a word, as typed, if it
    /// has 3 characters or more; else nothing is sent (§5.5, rule 5; §5.6, rule 3).</item>
    /// <item>A word typed twice asks nothing more than the word typed once (§5.1, rule 6): it is
    /// sent once, and an earlier copy of the last word gives way to the last word's start.</item>
    /// </list>
    /// </summary>
    public static (IReadOnlyList<string> Words, ListingSearchLastWord LastWord)? WordsToSend(
        IReadOnlyList<string> words, IReadOnlyList<bool> ignored)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(ignored);
        if (words.Count != ignored.Count)
            throw new ArgumentException("One answer for each word is needed.", nameof(ignored));
        if (words.Count == 0)
            return null;

        var last = words[^1];
        var kept = words.Where((_, i) => !ignored[i]).ToList();
        if (kept.Count == 0)
            return last.Length >= LeastStart ? ([last], ListingSearchLastWord.StartAsTyped) : null;

        if (!ignored[^1] && last.Length >= LeastStart)
        {
            var whole = kept.Where(w => !string.Equals(w, last, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
            return ([.. whole, last], ListingSearchLastWord.Start);
        }

        return (kept.Distinct(StringComparer.Ordinal).ToList(), ListingSearchLastWord.Whole);
    }

    /// <summary>The checks of spec §3.5, in its order. The query, or the first refusal.</summary>
    private static (ListingSearchQuery? Query, string? Error) Check(string caller, ListingSearchRequest request)
    {
        // Row 2, a control character in intent, city or valueUnit, comes first.
        if (ListingSearchFilterReader.ControlCharacterRefusal(request) is { } controlCharacters)
            return (null, controlCharacters);

        // Rows 3 to 5: the search text.
        if (string.IsNullOrWhiteSpace(request.Q))
            return (null, QRequiredMessage);
        var q = request.Q.Trim();
        if (q.Length > MostCharacters)
            return (null, QTooLongMessage);
        var words = ListingSearchRules.Words(q);
        if (words.Count > MostWords)
            return (null, QTooManyWordsMessage);

        // Row 6, limit, is the web framework's, before sign-in. Values out of bounds move to the nearest.
        var limit = Math.Clamp(request.Limit ?? DefaultLimit, LeastLimit, MostLimit);

        // Row 7: the order.
        ListingSearchOrder order;
        if (string.IsNullOrWhiteSpace(request.Sort))
            order = ListingSearchOrder.Newest;
        else if (AsciiEquals(request.Sort.Trim(), "newest"))
            order = ListingSearchOrder.Newest;
        else if (AsciiEquals(request.Sort.Trim(), "best"))
            order = ListingSearchOrder.Best;
        else
            return (null, SortMessage);

        // Rows 8 to 20: the filters.
        if (!ListingSearchFilterReader.TryRead(request, out var filters, out var filterError))
            return (null, filterError);

        // Rows 21 and 22: the cursor, not trimmed.
        ListingSearchPlace? after = null;
        if (!string.IsNullOrWhiteSpace(request.Cursor))
        {
            if (!Cursor.TryDecode(request.Cursor, out var place))
                return (null, CursorMessage);
            var letter = order == ListingSearchOrder.Best ? BestLetter : NewestLetter;
            if (place!.Order != letter)
                return (null, CursorOrderMessage);
            after = order == ListingSearchOrder.Best
                ? new ListingSearchPlace((long)place.Numbers[0], Time(place.Numbers[1]), place.Id)
                : new ListingSearchPlace(0, Time(place.Numbers[0]), place.Id);
        }

        return (new ListingSearchQuery(caller, words, order, after, limit, filters), null);
    }

    /// <summary>The cursor of the last listing of a page, from its place as the find returned it.</summary>
    public static string CursorFor(ListingSearchOrder order, ListingSearchPlace last)
        => order == ListingSearchOrder.Best
            ? Cursor.Encode(BestLetter, [(ulong)last.Rank, (ulong)last.CreatedAt.UtcTicks], last.Id)
            : Cursor.Encode(NewestLetter, [(ulong)last.CreatedAt.UtcTicks], last.Id);

    /// <summary>The 422 outcome, and its one line at Warning (spec §10.3), written here for every caller of the search.</summary>
    private ListingSearchResult TimeLimitReached(ListingSearchQuery query)
    {
        var line = new ListingSearchTimeLimitLine(
            query.Order == ListingSearchOrder.Best ? "best" : "newest",
            query.Words.Count,
            query.FilterNames(),
            query.After is null ? "first" : "later",
            (long)_timeLimit.TotalMilliseconds);
        _log.LogWarning(TimeLimitLogTemplate, line.Sort, line.Words, line.Filters, line.Page, line.LimitMs);
        return ListingSearchResult.TimeLimit(line);
    }

    private static DateTimeOffset Time(ulong ticks) => new((long)ticks, TimeSpan.Zero);

    /// <summary>Equal without regard to the case of the 26 English letters, and of no other.</summary>
    private static bool AsciiEquals(string value, string lowerCaseWord)
    {
        if (value.Length != lowerCaseWord.Length)
            return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is >= 'A' and <= 'Z')
                c = (char)(c + ('a' - 'A'));
            if (c != lowerCaseWord[i])
                return false;
        }

        return true;
    }
}
