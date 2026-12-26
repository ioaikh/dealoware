using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Dealoware.Domain.Artifacts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T11 (spec §9.5): the search's statements. Statement 2 finds the places of one page, in
/// either order; statements 3 to 7 load the listings of the page, one statement for each
/// table. A PostgreSQL branch and a SQLite branch, in the pattern of the engine's other
/// two-database stores.
/// <para>
/// Statement 2 is built from separate parts: who is shown, the words, the filters and the
/// place after the cursor. Every value reaches the database as a parameter; the
/// statement's text is fixed text and never holds a typed value (spec §11.1). The statements
/// only read: none writes, none opens a transaction (spec §5.4).
/// </para>
/// <para>
/// Newest first on PostgreSQL is sent as one statement in two steps (<see cref="BuildNewestFind"/>,
/// spec §9.5, corrected after the speed proof): the newest K listings first, and the word
/// index only when they do not fill the page. Its answer is that of <see cref="BuildFind"/>,
/// which best match and SQLite still send.
/// </para>
/// <para>
/// The words. On PostgreSQL (spec §5.4, §9.5) statement 1 asks which words the English rules
/// ignore, and statement 2 matches each word it is given in the listing's word list: whole,
/// but the last, which may be the start of a word (spec §5.5). Best match orders by the rank
/// of spec §6.2, a whole number. On SQLite (spec §5.7) no statement 1 is sent, each word is
/// found as a run of characters in one of the three text columns or the intent, without
/// regard to the case of the 26 letters, and every rank is 0.
/// </para>
/// </summary>
public sealed class ListingSearchStore
{
    private readonly DealowareDbContext _db;
    private readonly ListingSearchGate _gate;
    private readonly string _settingsSql;

    /// <param name="db">The engine's database.</param>
    /// <param name="gate">The engine's one gate of searches at once (T11g); <see cref="ListingSearchGate.Default"/> when none is given.</param>
    /// <param name="options">The engine's search settings, checked at start-up (T11g); the defaults when none are given.</param>
    public ListingSearchStore(DealowareDbContext db, ListingSearchGate? gate = null, ListingSearchOptions? options = null)
    {
        _db = db;
        _gate = gate ?? ListingSearchGate.Default;
        _settingsSql = SearchSettingsSql((options ?? new ListingSearchOptions()).WorkMemMegabytes);
    }

    // ---- Who is shown (spec §4): its rules, in every statement --------------------------------

    /// <summary>
    /// Section 4, rules 1, 2 and 4, as statement 2's condition: Active and not removed, as
    /// fixed text from the one class, so that PostgreSQL can tell the statement fits an index
    /// that covers only such rows (spec §9.5); and not the caller's own listing. Rule 3 (the
    /// owner is never shown) is kept by what the statements select and the answer's type.
    /// <para>
    /// T24 (E6.7, T24 task document 3.3), the fifth rule: not the listing of a suspended or a
    /// removed owner. Those owners are read by <c>IX_Participants_NotShown</c>, whose condition this
    /// repeats: each listing's owner looked up, or the list read once, as PostgreSQL finds cheaper.
    /// Not <c>NOT IN</c>: it would read the whole list again for every listing once the list no
    /// longer fits in <c>work_mem</c>.
    /// </para>
    /// </summary>
    internal const string WhoIsShownSql =
        ListingSearchRules.ActiveCondition + " AND a.\"OwnerParticipantId\" <> @caller"
        + " AND NOT EXISTS (SELECT 1 FROM \"Participants\" AS p WHERE p.\"Sub\" = a.\"OwnerParticipantId\""
        + " AND (NOT p.\"IsActive\" OR p.\"DeletedAt\" IS NOT NULL))";

    /// <summary>
    /// The same rules for the statements that load the page (statements 3 to 7), and for every
    /// other read of a shown listing. T24: on <paramref name="db"/>, the context of the query it is
    /// used in, since the owner's state is in another table.
    /// </summary>
    internal static Expression<Func<Artifact, bool>> WhoIsShown(DealowareDbContext db, string callerParticipantId)
        => a => a.DeletedAt == null
                && a.StoredStatus == ListingStatus.Active
                && a.OwnerParticipantId != callerParticipantId
                && !db.Participants.Any(p => p.Sub == a.OwnerParticipantId && (!p.IsActive || p.DeletedAt != null));

    // ---- Statement 2 ------------------------------------------------------------------------

    /// <summary>One statement's text and its parameters, each value typed for its database.</summary>
    internal sealed record Statement(string Sql, IReadOnlyList<KeyValuePair<string, object>> Parameters)
    {
        /// <summary>
        /// The text as EF Core's raw query takes it: that reads the text as a format string, so
        /// each brace is doubled (the rank's weights are written in braces, spec §6.2). What is
        /// sent is <see cref="Sql"/>, unchanged.
        /// </summary>
        public string ForRawQuery => Sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

        public object[] DbParameters(bool postgres)
            => Parameters
                .Select(p => postgres
                    ? (object)new NpgsqlParameter(p.Key, p.Value)
                    : new SqliteParameter("@" + p.Key, p.Value))
                .ToArray();
    }

    /// <summary>
    /// Statement 2 of spec §9.5 for <paramref name="query"/>: newest first, or best match,
    /// with the place after the cursor on a later page.
    /// </summary>
    internal static Statement BuildFind(ListingSearchPageQuery query, bool postgres)
    {
        var (where, parameters) = Conditions(query, postgres);

        var sql = new StringBuilder();
        if (query.Order == ListingSearchOrder.Newest)
        {
            if (query.After is { } after)
            {
                where.Append(" AND (a.\"CreatedAt\", a.\"Id\") < (@time, @id)");
                AddPlace(parameters, after, postgres, withRank: false);
            }

            sql.Append("SELECT a.\"Id\", a.\"CreatedAt\" FROM \"Artifacts\" AS a WHERE ")
                .Append(where)
                .Append(" ORDER BY a.\"CreatedAt\" DESC, a.\"Id\" DESC LIMIT @take");
        }
        else
        {
            sql.Append("SELECT s.\"Id\", s.\"CreatedAt\", s.\"Rank\" FROM (SELECT a.\"Id\", a.\"CreatedAt\", ")
                .Append(postgres ? PostgresRank(query.Words, query.LastWord) : "0")
                .Append(" AS \"Rank\" FROM \"Artifacts\" AS a WHERE ")
                .Append(where)
                .Append(") AS s");
            if (query.After is { } after)
            {
                sql.Append(" WHERE (s.\"Rank\", s.\"CreatedAt\", s.\"Id\") < (@rank, @time, @id)");
                AddPlace(parameters, after, postgres, withRank: true);
            }

            sql.Append(" ORDER BY s.\"Rank\" DESC, s.\"CreatedAt\" DESC, s.\"Id\" DESC LIMIT @take");
        }

        parameters.Add(new("take", query.Take));
        return new Statement(sql.ToString(), parameters);
    }

    /// <summary>
    /// Who is shown, the words and the filters of <paramref name="query"/>, as one condition on
    /// the listing <c>a</c>, with their parameters: every line of statement 2 but the place
    /// after the cursor (spec §9.5).
    /// </summary>
    private static (StringBuilder Where, List<KeyValuePair<string, object>> Parameters) Conditions(ListingSearchPageQuery query, bool postgres)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Words.Count == 0)
            throw new ArgumentException("A search is never sent without a text condition.", nameof(query));

        var parameters = new List<KeyValuePair<string, object>> { new("caller", query.CallerParticipantId) };
        var where = new StringBuilder(WhoIsShownSql);
        if (postgres)
            AppendPostgresWords(where, parameters, query.Words, query.LastWord);
        else
            AppendWords(where, parameters, query.Words);
        AppendFilters(where, parameters, query.Filters, postgres);
        return (where, parameters);
    }

    // ---- Statement 2, newest first, on PostgreSQL: two steps (T11f, spec §9.5) ---------------

    /// <summary>
    /// K of spec §9.5: how many of the newest Active listings after the cursor's place the
    /// first step reads, at most, before the second step is taken. A search whose matches are
    /// at least about 51 / K of the newest Active listings, about 0.1% at 50,000, fills a page
    /// of 50 in the first step. A miss reads K rows that lie together on disk, the newest ones,
    /// which every newest-first search reads and so are mostly in memory: about 6,000 pages,
    /// 27 to 36 ms warm, measured in T11f on 500,000 listings (spec §10.2). Below that share,
    /// the second step reads about one page a match, and at 10 million listings that costs
    /// fewer pages than walking on at about 0.09% (about 8 listings a page): K is set near
    /// that point. 20,000 left searches of 0.1% to 0.25% to the second step, which at 10
    /// million reads 8,000 to 20,000 pages where walking on reads 6,000 to 2,500; 100,000
    /// doubled every miss (51 to 69 ms warm).
    /// </summary>
    internal const int RecentListings = 50_000;

    /// <summary>
    /// The columns the first step carries from the newest-order walk to its conditions: those
    /// that who is shown, the words and the filters read (a filter on values or periods reads
    /// <c>"Id"</c>), and nothing else, so that no text column but the word list is carried.
    /// It is a fixed list: a new filter on another column must be added here (the T11-59 walks
    /// catch a miss once the filter is added to their searches).
    /// </summary>
    private const string RecentColumns =
        "\"Id\", \"CreatedAt\", \"DeletedAt\", \"Status\", \"OwnerParticipantId\", \"" + ListingSearchRules.WordListColumn + "\", "
        + "\"Intent\", \"Category\", \"LocationState\", \"LocationCity\", \"LocationZip\"";

    /// <summary>
    /// Statement 2, newest first, as PostgreSQL is sent it (spec §9.5, corrected after the
    /// speed proof). One statement in two steps, so that the planner never has to choose
    /// between the word index and the newest-order walk on its guess of how many listings
    /// match:
    /// <list type="number">
    /// <item><b>The newest.</b> At most <paramref name="recent"/> (K) of the newest Active
    /// listings after the cursor's place, by the newest-order index (index 2) with a row bound;
    /// then the conditions on those rows, and the first <c>@take</c> in newest order.</item>
    /// <item><b>By the words.</b> Taken only when the first step did not fill its <c>@take</c>
    /// rows: every match of the conditions after the cursor's place, in a common table
    /// expression kept apart (<c>MATERIALIZED</c>) and with no order and no row bound inside,
    /// so that the planner finds the matches through the word index or a filter's index, and
    /// never by walking the newest order; then ordered and bounded outside.</item>
    /// </list>
    /// When the first step fills its rows, they are the answer, and the second step is never
    /// run: the K rows read are the newest after the place, so no listing outside them comes
    /// before any of them in newest order, and the order (time, then ID) has no ties. Otherwise
    /// the second step's rows are the answer, and they are by construction those of the single
    /// statement of <see cref="BuildFind"/>: the same conditions, the same place, the same order.
    /// Every value is a parameter, as in <see cref="BuildFind"/>; K is a parameter too. The
    /// statement starts with <c>SELECT</c>, the two steps inside it, so that, like every other
    /// statement of the search, it is plainly a read (spec §11.1, T11-35).
    /// </summary>
    internal static Statement BuildNewestFind(ListingSearchPageQuery query, int recent = RecentListings)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Order != ListingSearchOrder.Newest)
            throw new ArgumentException("The two steps are for newest first only.", nameof(query));
        if (recent < query.Take)
            throw new ArgumentOutOfRangeException(nameof(recent), "The first step must be able to fill a page.");

        var (where, parameters) = Conditions(query, postgres: true);
        var after = query.After is not null;

        var sql = new StringBuilder()
            .Append("SELECT s.\"Id\", s.\"CreatedAt\" FROM (WITH \"Recent\" AS MATERIALIZED (SELECT a.\"Id\", a.\"CreatedAt\" FROM (SELECT ")
            .Append(RecentColumns)
            .Append(" FROM \"Artifacts\" WHERE ")
            .Append(ListingSearchRules.ActiveCondition)
            .Append(after ? " AND (\"CreatedAt\", \"Id\") < (@time, @id)" : string.Empty)
            .Append(" ORDER BY \"CreatedAt\" DESC, \"Id\" DESC LIMIT @recent) AS a WHERE ")
            .Append(where)
            .Append(" ORDER BY a.\"CreatedAt\" DESC, a.\"Id\" DESC LIMIT @take), ")
            .Append("\"Matched\" AS MATERIALIZED (SELECT a.\"Id\", a.\"CreatedAt\" FROM \"Artifacts\" AS a WHERE ")
            .Append(where)
            .Append(after ? " AND (a.\"CreatedAt\", a.\"Id\") < (@time, @id)" : string.Empty)
            .Append(") SELECT r.\"Id\", r.\"CreatedAt\" FROM \"Recent\" AS r WHERE (SELECT count(*) FROM \"Recent\") = @take")
            .Append(" UNION ALL ")
            .Append("SELECT m.\"Id\", m.\"CreatedAt\" FROM \"Matched\" AS m WHERE (SELECT count(*) FROM \"Recent\") < @take")
            .Append(") AS s ORDER BY s.\"CreatedAt\" DESC, s.\"Id\" DESC LIMIT @take");

        if (query.After is { } place)
            AddPlace(parameters, place, postgres: true, withRank: false);
        parameters.Add(new("recent", recent));
        parameters.Add(new("take", query.Take));
        return new Statement(sql.ToString(), parameters);
    }

    /// <summary>
    /// The statement 2 the store sends: newest first on PostgreSQL, the two steps of
    /// <see cref="BuildNewestFind"/>, but when <see cref="NoIndexNarrowsTheFilters"/>; then,
    /// best match on PostgreSQL, and both orders on SQLite, the single statement of
    /// <see cref="BuildFind"/>. Best match scores every match anyway, so a first step would only
    /// add to it; SQLite has no word index to choose.
    /// </summary>
    internal static Statement BuildFindToSend(ListingSearchPageQuery query, bool postgres)
        => postgres && query.Order == ListingSearchOrder.Newest && !NoIndexNarrowsTheFilters(query.Filters)
            ? BuildNewestFind(query)
            : BuildFind(query, postgres);

    /// <summary>
    /// Filters set, and none of them one that an index of spec §9.6 narrows: a value range or a
    /// time window, or both, with no intent, category, state, city or ZIP. For such a search
    /// the second step would read every match of the words and every value or period in range,
    /// in full, however close to the newest K its matches lie (measured in review on 2 million
    /// listings: 398 to 419 ms, against 44 to 56 ms for the single statement, and growing with
    /// the table). So newest first sends the single statement for it, which walks index 2 under
    /// its page's row limit, or takes the word index for a rare word. Step 1 is not sent first:
    /// it is a bounded prefix of that same walk, so it saves nothing when it fills the page and
    /// costs up to K rows when it does not (spec §9.5).
    /// </summary>
    internal static bool NoIndexNarrowsTheFilters(ListingSearchFilters? filters)
        => filters is { Intent: null, Category: null, State: null, City: null, Zip: null }
           && (filters.ValueUnit is not null || filters.TimeFrom is not null || filters.TimeTo is not null);

    /// <summary>The columns a word is looked for in (spec §5.3, rule 3; §5.7, rule 2).</summary>
    private static readonly string[] WordColumns =
    [
        ListingSearchRules.NamesColumn,
        ListingSearchRules.DescriptionsColumn,
        ListingSearchRules.PropertiesColumn,
        "Intent"
    ];

    // ---- The words on PostgreSQL (spec §5.4, §5.5, §6.2, §9.5) -------------------------------

    /// <summary>
    /// Statement 1 of spec §9.5: for each word, in order, whether the English rules leave
    /// nothing of it. The words are one array parameter; it reads no table.
    /// </summary>
    internal const string IgnoredWordsSql =
        "SELECT n, numnode(phraseto_tsquery('english', w)) = 0 AS ignored "
        + "FROM unnest(@words::text[]) WITH ORDINALITY AS t(w, n) ORDER BY n";

    /// <summary>The word list's column, as statement 2 names it.</summary>
    private const string WordList = "a.\"" + ListingSearchRules.WordListColumn + "\"";

    /// <summary>A word as a whole word, by the English rules (spec §5.4).</summary>
    private static string Whole(string parameter) => "phraseto_tsquery('english', @" + parameter + ")";

    /// <summary>
    /// The words' lines of statement 2 on PostgreSQL: one line for each word, matched whole,
    /// but the last, which <paramref name="lastWord"/> may make the start of a word, by the
    /// English rules or, when every typed word is ignored, as typed (spec §5.5, rules 2 and 5).
    /// The only symbol added to a word is the engine's own <c>:*</c>, outside the parameter
    /// (spec §11.1). The words are sent as given: the search function has left out the
    /// ignored words and the repeats (spec §5.6; §5.1, rule 6).
    /// </summary>
    private static void AppendPostgresWords(
        StringBuilder where, List<KeyValuePair<string, object>> parameters, IReadOnlyList<string> words, ListingSearchLastWord lastWord)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var name = WordParameter(i);
            parameters.Add(new(name, words[i]));
            var last = i == words.Count - 1;
            where.Append(" AND ").Append(WordList).Append(" @@ ").Append(
                !last || lastWord == ListingSearchLastWord.Whole ? Whole(name)
                : lastWord == ListingSearchLastWord.Start ? "to_tsquery('english', @" + name + " || ':*')"
                : "to_tsquery('simple', @" + name + " || ':*')");
        }
    }

    /// <summary>
    /// The rank of spec §6.2, a whole number: the four weights, every word as a whole word
    /// joined with "or", the last word too, and no adjustment for length. When the only word
    /// is an ignored word tried as a start, every match has rank 0.
    /// </summary>
    private static string PostgresRank(IReadOnlyList<string> words, ListingSearchLastWord lastWord)
    {
        if (lastWord == ListingSearchLastWord.StartAsTyped)
            return "CAST(0 AS bigint)";
        var any = string.Join(" || ", words.Select((_, i) => Whole(WordParameter(i))));
        return "round(ts_rank('{0.1, 0.2, 0.4, 1.0}', " + WordList + ", " + any + ", 0) * 1000000)::bigint";
    }

    private static string WordParameter(int i) => "w" + i.ToString(CultureInfo.InvariantCulture);

    // ---- The words on SQLite (spec §5.7) -----------------------------------------------------

    /// <summary>
    /// The words on SQLite (spec §5.7): each found as a run of characters in one of the four
    /// columns, different words in different columns allowed. A word repeated asks nothing more.
    /// </summary>
    private static void AppendWords(StringBuilder where, List<KeyValuePair<string, object>> parameters, IReadOnlyList<string> words)
    {
        const string like = "LIKE";
        var n = 0;
        foreach (var word in words.Distinct(StringComparer.Ordinal))
        {
            var name = "w" + n.ToString(CultureInfo.InvariantCulture);
            parameters.Add(new(name, EscapeLike(word)));
            where.Append(" AND (");
            for (var c = 0; c < WordColumns.Length; c++)
            {
                if (c > 0)
                    where.Append(" OR ");
                where.Append("a.\"").Append(WordColumns[c]).Append("\" ").Append(like)
                    .Append(" ('%' || @").Append(name).Append(" || '%') ESCAPE '\\'");
            }

            where.Append(')');
            n++;
        }
    }

    /// <summary>
    /// The characters <c>LIKE</c> reads specially, escaped (spec §5.7, rule 3). A word holds
    /// only letters and digits, so this changes nothing today; it keeps the match safe if the
    /// cut is ever changed.
    /// </summary>
    internal static string EscapeLike(string word)
        => word.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>
    /// The filters (spec §7, §9.5): one line for each filter set, and for a value range or a
    /// time window only the bounds given. Each value is a parameter; the lines are fixed text.
    /// Intent and city are compared by the database's own <c>lower</c> on both sides, and the
    /// stored intent with its ordinary spaces removed (spec §7.3); the rest exactly. A listing
    /// without the field never meets its line (spec §7.2).
    /// <para>
    /// On SQLite an amount is kept as text, so <c>&gt;=</c> would compare it as text ("9.0" is
    /// above "10.0"). There it is compared by <c>ef_compare</c>, the function EF Core's SQLite
    /// provider adds to every connection it opens for its own decimal comparisons, which reads
    /// both sides as decimals. A time is kept there as fixed-width UTC text
    /// (<see cref="SqliteSortableUtcDateTimeOffsetConverter"/>), which compares in time order.
    /// </para>
    /// </summary>
    private static void AppendFilters(StringBuilder where, List<KeyValuePair<string, object>> parameters, ListingSearchFilters? filters, bool postgres)
    {
        if (filters is null)
            return;

        if (filters.Intent is { } intent)
        {
            where.Append(postgres
                ? " AND lower(btrim(a.\"Intent\")) = lower(@intent)"
                : " AND lower(trim(a.\"Intent\")) = lower(@intent)");
            parameters.Add(new("intent", intent));
        }

        if (filters.Category is { } category)
        {
            where.Append(" AND a.\"Category\" = @category");
            parameters.Add(new("category", category));
        }

        if (filters.State is { } state)
        {
            where.Append(" AND a.\"LocationState\" = @state");
            parameters.Add(new("state", state));
        }

        if (filters.City is { } city)
        {
            where.Append(" AND lower(a.\"LocationCity\") = lower(@city)");
            parameters.Add(new("city", city));
        }

        if (filters.Zip is { } zip)
        {
            where.Append(" AND a.\"LocationZip\" = @zip");
            parameters.Add(new("zip", zip));
        }

        if (filters.ValueUnit is { } unit)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM \"ArtifactValues\" AS v WHERE v.\"ArtifactId\" = a.\"Id\" AND v.\"Currency\" = @unit");
            parameters.Add(new("unit", unit));
            if (filters.ValueMin is { } min)
            {
                where.Append(postgres ? " AND v.\"Amount\" >= @min" : " AND ef_compare(v.\"Amount\", @min) >= 0");
                parameters.Add(new("min", min));
            }

            if (filters.ValueMax is { } max)
            {
                where.Append(postgres ? " AND v.\"Amount\" <= @max" : " AND ef_compare(v.\"Amount\", @max) <= 0");
                parameters.Add(new("max", max));
            }

            where.Append(')');
        }

        if (filters.TimeFrom is not null || filters.TimeTo is not null)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM \"TimePeriods\" AS t WHERE t.\"ArtifactId\" = a.\"Id\"");
            if (filters.TimeTo is { } to)
            {
                where.Append(" AND t.\"Start\" <= @to");
                parameters.Add(new("to", Moment(to, postgres, roundUp: false)));
            }

            if (filters.TimeFrom is { } from)
            {
                where.Append(" AND t.\"End\" >= @from");
                parameters.Add(new("from", Moment(from, postgres, roundUp: true)));
            }

            where.Append(')');
        }
    }

    /// <summary>
    /// A moment as the database stores one: UTC; on SQLite as its fixed-width text, to the
    /// 100-nanosecond step. PostgreSQL keeps a time to the microsecond, and its driver would
    /// round a finer bound to the nearest one, so that <c>timeFrom</c> 12:00:00.0000001 met a
    /// period that ends at 12:00:00. There the bound goes to the whole microsecond on its own
    /// side: <c>timeFrom</c> up (<paramref name="roundUp"/>) and <c>timeTo</c> down. A stored
    /// time is a whole microsecond, so the comparison is the exact one.
    /// </summary>
    private static object Moment(DateTimeOffset moment, bool postgres, bool roundUp)
    {
        var utc = moment.ToUniversalTime();
        if (!postgres)
            return utc.ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture);

        const long TicksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000;
        var below = utc.UtcTicks % TicksPerMicrosecond;
        // The last moment is kept by the driver as infinity, and is left as it is.
        if (below == 0 || utc.UtcTicks == DateTimeOffset.MaxValue.UtcTicks)
            return utc;
        if (!roundUp)
            return new DateTimeOffset(utc.UtcTicks - below, TimeSpan.Zero);
        var up = utc.UtcTicks - below + TicksPerMicrosecond;
        return up > DateTimeOffset.MaxValue.UtcTicks ? DateTimeOffset.MaxValue : new DateTimeOffset(up, TimeSpan.Zero);
    }

    /// <summary>
    /// The cursor's place as parameters, in the form each database stores: on PostgreSQL a
    /// time and a uuid; on SQLite the time as the store's sortable text and the ID as the
    /// text EF Core stores, so that the comparison is the one the order makes.
    /// </summary>
    private static void AddPlace(List<KeyValuePair<string, object>> parameters, ListingSearchPlace after, bool postgres, bool withRank)
    {
        if (withRank)
            parameters.Add(new("rank", after.Rank));
        if (postgres)
        {
            parameters.Add(new("time", after.CreatedAt.ToUniversalTime()));
            parameters.Add(new("id", after.Id));
        }
        else
        {
            parameters.Add(new("time", after.CreatedAt.ToUniversalTime().ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture)));
            parameters.Add(new("id", SqliteId(after.Id)));
        }
    }

    /// <summary>A listing ID as EF Core stores it on SQLite: text, upper case, with hyphens.</summary>
    internal static string SqliteId(Guid id) => id.ToString("D").ToUpperInvariant();

    /// <summary>
    /// Statement 1, run on PostgreSQL: for each word, in order, whether it is ignored. On SQLite
    /// no word is ignored and nothing is sent (spec §5.7, rule 4).
    /// </summary>
    public async Task<IReadOnlyList<bool>> FindIgnoredWordsAsync(IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0 || !_db.Database.IsNpgsql())
            return words.Select(_ => false).ToList();

        var rows = await _db.Database
            .SqlQueryRaw<IgnoredWordRow>(IgnoredWordsSql, new NpgsqlParameter("words", words.ToArray()))
            .ToListAsync(cancellationToken);
        if (rows.Count != words.Count)
            throw new InvalidOperationException("Statement 1 did not answer for every word.");
        return rows.OrderBy(r => r.Position).Select(r => r.Ignored).ToList();
    }

    /// <summary>A row of statement 1: a word's place, from 1, and whether it is ignored.</summary>
    private sealed class IgnoredWordRow
    {
        [System.ComponentModel.DataAnnotations.Schema.Column("n")]
        public long Position { get; set; }

        [System.ComponentModel.DataAnnotations.Schema.Column("ignored")]
        public bool Ignored { get; set; }
    }

    // ---- The search's reads and their two settings (T11g, spec §10.2) -----------------------

    /// <summary>
    /// How many pages PostgreSQL may ask the disk for at once in a bitmap heap scan
    /// (<c>effective_io_concurrency</c>), for the search's statements only. The server's
    /// default, 1, reads one page after another. Measured on the 10-million-listing proof
    /// database in 4 GB, with <c>work_mem</c> 64 MB: cold best match on a 0.1%
    /// word fell from a 95th percentile of 3,122 ms to 445 ms, as the pages of the matches are
    /// read ahead, many at once, in page order (spec §10.2).
    /// </summary>
    public const int SearchReadAhead = 64;

    // The memory each step of a search statement that holds rows may use (work_mem) is the
    // engine setting ListingSearchOptions.WorkMemMegabytes, 16 to 64 MB, default 16, for the
    // search's statements only. At the server's default, 4 MB, the bitmap of a large set of
    // candidates turns lossy: PostgreSQL reads whole pages and checks every row on them
    // (330,000 pages for one many-filter search in the measurement of spec §10.2). An exact
    // bitmap takes about 64 bytes a page: 16 MB holds about 262,000 pages, 32 MB about
    // 524,000, against the 111,920 of M1, the largest measured. A hash larger than work_mem
    // goes to disk in batches. It is per step, per connection, so it is never a server or
    // connection default, only a setting of the search's own transaction.

    /// <summary>
    /// How many times the search's <c>work_mem</c> a hash step of a search statement may use
    /// (<c>hash_mem_multiplier</c>), for the search's statements only, fixed: 1, so that every
    /// step of a statement that takes memory, hash or not, takes at most <c>work_mem</c>. The
    /// server's value, 2, would let each hash step take twice that (spec §10.2).
    /// </summary>
    public const int SearchHashMemMultiplier = 1;

    /// <summary>
    /// The first command of the search's transaction on PostgreSQL: read only, the read-ahead,
    /// <paramref name="workMemMegabytes"/> as <c>work_mem</c>, hash steps held to it, no
    /// parallel workers, so that a search holds the memory of one process and the gate bounds
    /// the whole (each parallel worker would take its own <c>work_mem</c>), and no JIT
    /// compilation (T11h): the two-step statement's cost counts its second step even when that
    /// step never runs, about 1,080,000 on 10 million listings, over every JIT threshold, so
    /// PostgreSQL spent up to about a second compiling a statement whose work took under a
    /// millisecond (spec §10.2). <c>SET LOCAL</c> keeps all five to this transaction. The speed
    /// proof's plan step runs its plans under this same text.
    /// <para>
    /// Fixed text, no value typed by a caller (spec §11.1): <c>SET</c> takes no parameter, so
    /// the one value that varies, the engine setting, goes in as an <see cref="int"/>, checked
    /// here against its range whatever checked it before, and written with the invariant
    /// culture: digits only. No text from configuration or from a caller ever reaches it.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workMemMegabytes"/> is outside 16 to 64.</exception>
    public static string SearchSettingsSql(int workMemMegabytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workMemMegabytes, ListingSearchOptions.LeastWorkMemMegabytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workMemMegabytes, ListingSearchOptions.MostWorkMemMegabytes);
        return "SET TRANSACTION READ ONLY; "
            + "SET LOCAL effective_io_concurrency = " + SearchReadAhead.ToString(CultureInfo.InvariantCulture) + "; "
            + "SET LOCAL work_mem = '" + workMemMegabytes.ToString(CultureInfo.InvariantCulture) + "MB'; "
            + "SET LOCAL hash_mem_multiplier = " + SearchHashMemMultiplier.ToString(CultureInfo.InvariantCulture) + "; "
            + "SET LOCAL max_parallel_workers_per_gather = 0; "
            + "SET LOCAL jit = off";
    }

    /// <summary>This store's first command of the search's transaction: <see cref="SearchSettingsSql"/> at the engine's work_mem.</summary>
    internal string SettingsSql => _settingsSql;

    /// <summary>
    /// Opens the reads of one search (T11g, spec §10.2): on PostgreSQL it first waits for a
    /// place at the engine's gate (<see cref="ListingSearchGate"/>), within
    /// <paramref name="cancellationToken"/>, which carries the search's time limit; then a
    /// read-only transaction, at read committed as each statement had before, that begins with
    /// <see cref="SearchSettingsSql"/> and holds only the search's reads. On SQLite, or inside
    /// a transaction already open, nothing. Disposing it ends the transaction by a rollback (it
    /// wrote nothing), also after a cancelled statement, so that the connection goes back to
    /// the pool with no transaction and the server's own settings; then it gives the place
    /// back. If the settings command fails or is cancelled, the transaction is rolled back and
    /// the place given back before the fault goes on.
    /// </summary>
    public async Task<IAsyncDisposable> BeginReadsAsync(CancellationToken cancellationToken)
    {
        if (!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction is not null)
            return NoReads.Instance;

        await _gate.EnterAsync(cancellationToken);
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        try
        {
            transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
            await _db.Database.ExecuteSqlRawAsync(_settingsSql, cancellationToken);
            return new Reads(transaction, _gate);
        }
        catch
        {
            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            finally
            {
                _gate.Leave();
            }

            throw;
        }
    }

    /// <summary>The search's transaction, and its place at the gate, given back after the transaction ends.</summary>
    private sealed class Reads(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, ListingSearchGate gate) : IAsyncDisposable
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try
            {
                await transaction.DisposeAsync();
            }
            finally
            {
                gate.Leave();
            }
        }
    }

    private sealed class NoReads : IAsyncDisposable
    {
        public static readonly NoReads Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Statement 2, run: the places of the page, in the order asked for.</summary>
    public async Task<IReadOnlyList<ListingSearchPlace>> FindPageAsync(ListingSearchPageQuery query, CancellationToken cancellationToken)
    {
        var postgres = _db.Database.IsNpgsql();
        var statement = BuildFindToSend(query, postgres);
        var parameters = statement.DbParameters(postgres);
        var sql = statement.ForRawQuery;
        var ranked = query.Order == ListingSearchOrder.Best;

        if (postgres)
        {
            if (ranked)
            {
                var rows = await _db.Database.SqlQueryRaw<PostgresRankedRow>(sql, parameters).ToListAsync(cancellationToken);
                return rows.Select(r => new ListingSearchPlace(r.Rank, r.CreatedAt, r.Id)).ToList();
            }

            var newest = await _db.Database.SqlQueryRaw<PostgresRow>(sql, parameters).ToListAsync(cancellationToken);
            return newest.Select(r => new ListingSearchPlace(0, r.CreatedAt, r.Id)).ToList();
        }

        if (ranked)
        {
            var rows = await _db.Database.SqlQueryRaw<SqliteRankedRow>(sql, parameters).ToListAsync(cancellationToken);
            return rows.Select(r => new ListingSearchPlace(r.Rank, SqliteTime(r.CreatedAt), Guid.Parse(r.Id))).ToList();
        }

        var sqliteNewest = await _db.Database.SqlQueryRaw<SqliteRow>(sql, parameters).ToListAsync(cancellationToken);
        return sqliteNewest.Select(r => new ListingSearchPlace(0, SqliteTime(r.CreatedAt), Guid.Parse(r.Id))).ToList();
    }

    private static DateTimeOffset SqliteTime(string stored) => SqliteSortableUtcDateTimeOffsetConverter.Parse(stored);

    // The rows statement 2 returns. On SQLite the ID and the time are read as the text
    // stored, and parsed here, so that the cursor holds exactly what is stored.

    private class PostgresRow
    {
        public Guid Id { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }

    private sealed class PostgresRankedRow : PostgresRow
    {
        public long Rank { get; set; }
    }

    private class SqliteRow
    {
        public string Id { get; set; } = string.Empty;

        public string CreatedAt { get; set; } = string.Empty;
    }

    private sealed class SqliteRankedRow : SqliteRow
    {
        public long Rank { get; set; }
    }

    // ---- Statements 3 to 7 ------------------------------------------------------------------

    /// <summary>
    /// The listings of the page by their IDs: the listing rows, then their entities, the
    /// properties, the values and the time periods, one statement for each table, each with
    /// the rules of who is shown again. A join of all of them would return one row for every combination
    /// (spec §9.5). The three text columns are not selected.
    /// </summary>
    public async Task<IReadOnlyList<Artifact>> LoadPageAsync(IReadOnlyList<Guid> ids, string callerParticipantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return [];

        var wanted = ids.ToList();
        return await _db.Artifacts
            .AsNoTracking()
            .Where(a => wanted.Contains(a.Id))
            .Where(WhoIsShown(_db, callerParticipantId))
            .Include(a => a.Entities)
                .ThenInclude(e => e.Properties)
            .Include(a => a.Values)
            .Include(a => a.TimePeriods)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }
}
