using System.Globalization;
using System.Text;
using Dealoware.Domain.Artifacts;
using Npgsql;

namespace Dealoware.SearchProof;

/// <summary>
/// Whether each timed call had the right answer (spec §13.6, rule 6): 200, the right number of
/// results, none of the caller's own and none that is not Active. The checks run after the
/// timed run, so they add nothing to any timed call.
/// <para>
/// The right number comes from a reference count made here, from the spec's own words and not
/// from the engine's statement builder: the match of spec §5.3 to §5.6 and §9.5 (each kept word
/// whole, the last word typed as a start when it has 3 or more letters, an all-ignored search
/// by the start of its last word with no English rule), the filters of §7.3 and §9.5, and the
/// rules of who is shown (§4). A page holds the smaller of its <c>limit</c> and the matches left
/// after the pages before it.
/// </para>
/// </summary>
public sealed class AnswerChecker
{
    private readonly ProofDatabase _database;
    private readonly string _caller;
    private readonly Dictionary<string, bool> _ignored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _matches = new(StringComparer.Ordinal);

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

        var words = calls.Select(c => source(c)).SelectMany(c => ListingSearchRules.Words(c.Value("q"))).Distinct(StringComparer.Ordinal).ToList();
        foreach (var ignored in await DataCounter.IgnoredAsync(connection, words, cancellationToken))
            _ignored[ignored] = true;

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
                var expected = await ExpectedCountAsync(connection, searchCall, cancellationToken);
                call.Expected = expected;
                if (call.Results != expected)
                    fault = $"{call.Results} results, not {expected}";
                else if (call.Ids.Any(id => !shown.Contains(id)))
                    fault = "a result that is the caller's, not Active, removed or unknown";
                else if (call.Ids.Distinct().Count() != call.Ids.Count)
                    fault = "a result twice on one page";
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

    /// <summary>The number of results the page of <paramref name="call"/> must hold.</summary>
    public async Task<int> ExpectedCountAsync(NpgsqlConnection connection, SearchCall call, CancellationToken cancellationToken)
    {
        var want = call.Offset + call.Limit;
        var key = $"{want}|{string.Join('&', call.Parameters.Where(p => p.Key is not "cursor" and not "limit" and not "sort").Select(p => p.Key + "=" + p.Value))}";
        if (!_matches.TryGetValue(key, out var matches))
        {
            var reference = Reference(call, _caller, w => _ignored.ContainsKey(w));
            matches = reference is null
                ? 0
                : await ScalarAsync(connection, $"SELECT count(*) FROM (SELECT 1 FROM \"Artifacts\" AS a WHERE {reference.Value.Where} LIMIT {want}) AS s", reference.Value.Parameters, cancellationToken);
            _matches[key] = matches;
        }

        return (int)Math.Clamp(matches - call.Offset, 0, call.Limit);
    }

    private static async Task<long> ScalarAsync(NpgsqlConnection connection, string sql, IReadOnlyList<KeyValuePair<string, object>> parameters, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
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
