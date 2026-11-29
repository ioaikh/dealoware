using System.Globalization;
using System.Text;
using Dealoware.Domain.Artifacts;
using Npgsql;

namespace Dealoware.SearchProof;

/// <summary>The page a call must return, from the reference: its listings in order, and each one's rank.</summary>
public sealed record ReferencePage(IReadOnlyList<Guid> Ids, IReadOnlyDictionary<Guid, long> Ranks);

/// <summary>
/// Whether each timed call had the right answer (spec §13.6, rule 6): 200, none of the caller's
/// own, none that is not Active, and the listings the data says it must hold. The checks run
/// after the timed run, so they add nothing to any timed call.
/// <para>
/// The right page comes from a reference query made here, from the spec's own words and not
/// from the engine's statement builder: the match of spec §5.3 to §5.6 and §9.5 (each kept word
/// whole, the last word typed as a start when it has 3 or more letters, an all-ignored search
/// by the start of its last word with no English rule), the filters of §7.3 and §9.5, the rules
/// of who is shown (§4), and the orders of §8.1, the pages before skipped. Both orders must
/// return the reference's listings in its exact order; for best match the rank of §6.2 is
/// computed here.
/// </para>
/// </summary>
public sealed class AnswerChecker
{
    private readonly ProofDatabase _database;
    private readonly string _caller;
    private readonly Dictionary<string, bool> _ignored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReferencePage> _pages = new(StringComparer.Ordinal);

    public AnswerChecker(ProofDatabase database, string callerSub)
    {
        _database = database;
        _caller = callerSub;
    }

    /// <summary>Checks every call and sets its verdict. Returns the number of calls that were not right.</summary>
    public async Task<int> CheckAsync(IReadOnlyList<CallResult> calls, SearchCallSource source, TextWriter log, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken);

        // Who is shown: every ID returned is Active, not removed and not the caller's.
        var returned = calls.SelectMany(c => c.Ids).Distinct().ToArray();
        var shown = new HashSet<Guid>();
        foreach (var chunk in returned.Chunk(10_000))
        {
            var rows = await ProofDatabase.RowsAsync(connection,
                $"SELECT \"Id\" FROM \"Artifacts\" WHERE \"Id\" = ANY(@ids) AND {ListingSearchRules.ActiveCondition} AND \"OwnerParticipantId\" <> @c",
                cancellationToken, ("ids", chunk), ("c", _caller));
            foreach (var row in rows)
                shown.Add((Guid)row[0]!);
        }

        await LearnIgnoredAsync(connection, calls.Select(c => source(c)), cancellationToken);

        var wrong = 0;
        var done = 0;
        foreach (var call in calls)
        {
            var searchCall = source(call);
            string? fault = null;
            if (call.Status != 200)
            {
                fault = call.Status == 422 ? "time limit (422)" : $"status {call.Status}";
            }
            else
            {
                var page = await ExpectedPageAsync(connection, searchCall, cancellationToken);
                call.Expected = page.Ids.Count;
                fault = Compare(searchCall, page, call.Ids);
                if (fault is null && call.Ids.Any(id => !shown.Contains(id)))
                    fault = "a result that is the caller's, not Active, removed or unknown";
            }

            call.Right = fault is null;
            call.Fault = fault;
            if (fault is not null)
                wrong++;
            if (++done % 1000 == 0)
                await log.WriteLineAsync($"Checked {done:N0} of {calls.Count:N0} answers.");
        }

        return wrong;
    }

    /// <summary>The calls are checked against the call each was made from.</summary>
    public delegate SearchCall SearchCallSource(CallResult call);

    /// <summary>Asks PostgreSQL which words of these calls its English rules ignore.</summary>
    public async Task LearnIgnoredAsync(NpgsqlConnection connection, IEnumerable<SearchCall> calls, CancellationToken cancellationToken)
    {
        var words = calls.SelectMany(c => ListingSearchRules.Words(c.Value("q"))).Distinct(StringComparer.Ordinal).ToList();
        foreach (var ignored in await DataCounter.IgnoredAsync(connection, words, cancellationToken))
            _ignored[ignored] = true;
    }

    /// <summary>
    /// Null when <paramref name="returned"/> is the page the reference gives, in its exact order:
    /// newest first by creation time, then ID; best match by rank, then creation time, then ID
    /// (spec §8.1). Otherwise what differs.
    /// </summary>
    public static string? Compare(SearchCall call, ReferencePage page, IReadOnlyList<Guid> returned)
    {
        if (returned.Distinct().Count() != returned.Count)
            return "a result twice on one page";
        if (returned.Count != page.Ids.Count)
            return $"{returned.Count} results, not {page.Ids.Count}";
        if (call.Sort != "best")
            return returned.SequenceEqual(page.Ids) ? null : "not the listings of the reference, in its order";
        if (!returned.ToHashSet().SetEquals(page.Ids))
            return "not the listings of the reference";
        for (var i = 1; i < returned.Count; i++)
        {
            if (page.Ranks[returned[i]] > page.Ranks[returned[i - 1]])
                return "not in the order of the rank";
        }

        // Ties of rank are ordered by creation time, then by ID (spec §8.1): the order is complete.
        return returned.SequenceEqual(page.Ids) ? null : "not in the reference's order (rank, then creation time, then ID)";
    }

    /// <summary>The page <paramref name="call"/> must return: the reference's listings after the pages before it.</summary>
    public async Task<ReferencePage> ExpectedPageAsync(NpgsqlConnection connection, SearchCall call, CancellationToken cancellationToken)
    {
        var key = $"{call.Sort}|{call.Offset}|{call.Limit}|{string.Join('&', call.Parameters.Where(p => p.Key is not "cursor" and not "limit" and not "sort").Select(p => p.Key + "=" + p.Value))}";
        if (_pages.TryGetValue(key, out var cached))
            return cached;

        bool Ignored(string w) => _ignored.ContainsKey(w);
        var reference = Reference(call, _caller, Ignored);
        var page = new ReferencePage([], new Dictionary<Guid, long>());
        if (reference is { } r)
        {
            var (rank, rankParameters) = RankSql(call, Ignored);
            var order = call.Sort == "best" ? "\"Rank\" DESC, a.\"CreatedAt\" DESC, a.\"Id\" DESC" : "a.\"CreatedAt\" DESC, a.\"Id\" DESC";
            var sql = $"SELECT a.\"Id\", {rank} AS \"Rank\" FROM \"Artifacts\" AS a WHERE {r.Where} ORDER BY {order} OFFSET {call.Offset} LIMIT {call.Limit}";
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
            foreach (var (name, value) in r.Parameters.Concat(rankParameters))
                command.Parameters.Add(new NpgsqlParameter(name, value));
            var ids = new List<Guid>();
            var ranks = new Dictionary<Guid, long>();
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    ids.Add(reader.GetGuid(0));
                    ranks[reader.GetGuid(0)] = reader.GetInt64(1);
                }
            }

            page = new ReferencePage(ids, ranks);
        }

        _pages[key] = page;
        return page;
    }

    /// <summary>
    /// The rank of spec §6.2 as SQL: every kept word as a whole word, joined with "or", scored by
    /// <c>ts_rank</c> with the weights D, C, B, A of {0.1, 0.2, 0.4, 1.0} and no length
    /// adjustment, times 1,000,000, rounded. 0 when no word is kept (an ignored word typed alone).
    /// </summary>
    public static (string Sql, IReadOnlyList<KeyValuePair<string, object>> Parameters) RankSql(SearchCall call, Func<string, bool> isIgnored)
    {
        var kept = ListingSearchRules.Words(call.Value("q")).Where(w => !isIgnored(w)).Distinct(StringComparer.Ordinal).ToList();
        if (kept.Count == 0)
            return ("CAST(0 AS bigint)", []);
        var query = string.Join(" || ", kept.Select((_, k) => $"phraseto_tsquery('english', @r{k})"));
        return ($"round(ts_rank('{{0.1, 0.2, 0.4, 1.0}}', a.\"SearchWords\", {query}, 0) * 1000000)::bigint",
            kept.Select((w, k) => new KeyValuePair<string, object>($"r{k}", w)).ToList());
    }

    /// <summary>
    /// The reference condition of a call, written from the spec (§4, §5.3 to §5.6, §7.3, §9.5):
    /// null when the search sends no statement at all (no word, or only ignored words and a last
    /// word under 3 letters).
    /// </summary>
    public static (string Where, IReadOnlyList<KeyValuePair<string, object>> Parameters)? Reference(SearchCall call, string caller, Func<string, bool> isIgnored)
    {
        var words = ListingSearchRules.Words(call.Value("q"));
        if (words.Count == 0)
            return null;

        var where = new StringBuilder($"a.\"DeletedAt\" IS NULL AND a.\"Status\" = 0 AND a.\"OwnerParticipantId\" <> @caller");
        var parameters = new List<KeyValuePair<string, object>> { new("caller", caller) };
        var last = words[^1];
        var kept = words.Where(w => !isIgnored(w)).ToList();
        if (kept.Count == 0)
        {
            if (last.Length < 3)
                return null;
            where.Append(" AND a.\"SearchWords\" @@ to_tsquery('simple', @last || ':*')");
            parameters.Add(new("last", last));
        }
        else
        {
            var n = 0;
            foreach (var word in words.Take(words.Count - 1).Where(w => !isIgnored(w)).Distinct(StringComparer.Ordinal))
            {
                where.Append($" AND a.\"SearchWords\" @@ phraseto_tsquery('english', @w{n})");
                parameters.Add(new($"w{n}", word));
                n++;
            }

            if (!isIgnored(last))
            {
                where.Append(last.Length >= 3
                    ? " AND a.\"SearchWords\" @@ to_tsquery('english', @last || ':*')"
                    : " AND a.\"SearchWords\" @@ phraseto_tsquery('english', @last)");
                parameters.Add(new("last", last));
            }
        }

        if (call.Has("intent"))
        {
            where.Append(" AND lower(btrim(a.\"Intent\")) = lower(@intent)");
            parameters.Add(new("intent", call.Value("intent").Trim()));
        }

        if (call.Has("category"))
        {
            where.Append(" AND a.\"Category\" = @category");
            parameters.Add(new("category", call.Value("category").Trim().ToLowerInvariant()));
        }

        if (call.Has("state"))
        {
            where.Append(" AND a.\"LocationState\" = @state");
            parameters.Add(new("state", call.Value("state").Trim().ToUpperInvariant()));
        }

        if (call.Has("city"))
        {
            where.Append(" AND lower(a.\"LocationCity\") = lower(@city)");
            parameters.Add(new("city", call.Value("city").Trim()));
        }

        if (call.Has("zip"))
        {
            where.Append(" AND a.\"LocationZip\" = @zip");
            parameters.Add(new("zip", call.Value("zip").Trim()));
        }

        if (call.Has("valueUnit"))
        {
            where.Append(" AND EXISTS (SELECT 1 FROM \"ArtifactValues\" AS v WHERE v.\"ArtifactId\" = a.\"Id\" AND v.\"Currency\" = @unit");
            parameters.Add(new("unit", call.Value("valueUnit").Trim().ToUpperInvariant()));
            if (call.Has("valueMin"))
            {
                where.Append(" AND v.\"Amount\" >= @min");
                parameters.Add(new("min", decimal.Parse(call.Value("valueMin"), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)));
            }

            if (call.Has("valueMax"))
            {
                where.Append(" AND v.\"Amount\" <= @max");
                parameters.Add(new("max", decimal.Parse(call.Value("valueMax"), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)));
            }

            where.Append(')');
        }

        if (call.Has("timeFrom") || call.Has("timeTo"))
        {
            where.Append(" AND EXISTS (SELECT 1 FROM \"TimePeriods\" AS t WHERE t.\"ArtifactId\" = a.\"Id\"");
            if (call.Has("timeTo"))
            {
                where.Append(" AND t.\"Start\" <= @to");
                parameters.Add(new("to", DateTimeOffset.Parse(call.Value("timeTo"), CultureInfo.InvariantCulture).ToUniversalTime()));
            }

            if (call.Has("timeFrom"))
            {
                where.Append(" AND t.\"End\" >= @from");
                parameters.Add(new("from", DateTimeOffset.Parse(call.Value("timeFrom"), CultureInfo.InvariantCulture).ToUniversalTime()));
            }

            where.Append(')');
        }

        return (where.ToString(), parameters);
    }
}
