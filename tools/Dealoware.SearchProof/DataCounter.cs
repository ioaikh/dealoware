using System.Text;
using Dealoware.Domain.Artifacts;
using Npgsql;

namespace Dealoware.SearchProof;

/// <summary>The count of one word: Active listings it matches as the word typed last (spec §13.3).</summary>
public sealed record WordCount(string Group, string Word, long ActiveMatches, double ShareOfActive);

/// <summary>What <c>count</c> wrote (T11-47, spec §13.8 item 1 and item 5).</summary>
public sealed record CountResult
{
    public required Dictionary<string, long> Rows { get; init; }
    /// <summary>
    /// Rows that lie on disk after a newer one. The maker writes every row in creation order;
    /// PostgreSQL may still put a short row in the free space left on an earlier page.
    /// </summary>
    public required long ListingsOutOfCreationOrder { get; init; }

    /// <summary>The planner's statistic of how closely the creation times follow the rows' order on disk: 1 is the same order.</summary>
    public required double CreationOrderCorrelation { get; init; }
    public required Dictionary<string, long> Statuses { get; init; }
    public required Dictionary<string, long> Categories { get; init; }
    public required Dictionary<string, long> Intents { get; init; }
    public required Dictionary<string, long> Shapes { get; init; }
    public required long ActiveListings { get; init; }
    public required List<WordCount> Words { get; init; }

    /// <summary>N9: the three-letter start with the most matches in the data, and its count.</summary>
    public required string MostMatchedStart { get; init; }
    public required long MostMatchedStartMatches { get; init; }

    /// <summary>N16: the ignored word <c>the</c> typed alone, searched as a start of a word.</summary>
    public required long TheAloneMatches { get; init; }

    /// <summary>The old-only words held by a listing of the last year: must be 0.</summary>
    public required long OldOnlyWordsOnNewListings { get; init; }

    /// <summary>N18: Active matches of the 10% words under its state and category: must be 0.</summary>
    public required long Share10UnderVoid { get; init; }

    /// <summary>N19: for each word, its share of all listings, its spread over time, and the shown matches its filter leaves (1 to 50, as placed).</summary>
    public required List<FewUnderFilterCount> FewUnderFilter { get; init; }

    /// <summary>The caller's listings, all Active, each holding every 10% word.</summary>
    public required long CallerListings { get; init; }
    public required long CallerListingsActiveWithEvery10Word { get; init; }

    /// <summary>Bytes of the listing table and of each of the seven indexes (spec §13.8, item 5).</summary>
    public required Dictionary<string, long> Sizes { get; init; }
}

public sealed record FewUnderFilterCount(
    string Word, string Category, string State, string City, double ShareOfAll, long OlderThanAYear, long Newer, int Placed, long ShownUnderFilter);

/// <summary>
/// <c>count</c> (T11-47): the counts in the database after filling. The rows of each table; that
/// the listings lie in the order of their creation times; the share in each status; and, for
/// every class word, the number of Active listings it matches, typed as the last word, so as a
/// start of a word (spec §13.3). Most counts come from one pass over the listing table.
/// </summary>
public static class DataCounter
{
    /// <summary>
    /// N9's candidates are the three-letter starts of the intents, the 10% and 5% words and this
    /// many of the most common ordinary words: the words with the most matches. Rarer words cannot
    /// lend their start the most matches, and each candidate costs a test on every row of the pass.
    /// </summary>
    public const int StartCandidatesFromCommonWords = 200;

    public static async Task<CountResult> CountAsync(
        ProofDatabase database, ProofWords words, MakeResult made, ProofFiles files, TextWriter log, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        async Task<long> Scalar(string sql, params (string, object)[] p) => await ProofDatabase.ScalarAsync<long>(connection, sql, cancellationToken, p);
        async Task<Dictionary<string, long>> Grouped(string sql, params (string, object)[] p)
            => (await ProofDatabase.RowsAsync(connection, sql, cancellationToken, p)).ToDictionary(r => Convert.ToString(r[0], System.Globalization.CultureInfo.InvariantCulture) ?? "(none)", r => Convert.ToInt64(r[1], System.Globalization.CultureInfo.InvariantCulture));

        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in ProofDatabase.ListingTables)
            rows[table] = await Scalar($"SELECT count(*) FROM \"{table}\"");
        await log.WriteLineAsync($"Rows: {string.Join(", ", rows.Select(r => $"{r.Key} {r.Value:N0}"))}");

        // Rows in the order of their creation times: no row is older than the row before it on disk.
        var outOfOrder = await Scalar(
            "SELECT count(*) FROM (SELECT \"CreatedAt\" < lag(\"CreatedAt\") OVER (ORDER BY ctid) AS back FROM \"Artifacts\") s WHERE back");

        var correlation = (await ProofDatabase.RowsAsync(connection,
            "SELECT correlation FROM pg_stats WHERE schemaname = 'public' AND tablename = 'Artifacts' AND attname = 'CreatedAt'", cancellationToken))
            .Select(r => Convert.ToDouble(r[0], System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();

        var statuses = await Grouped(
            "SELECT CASE WHEN \"DeletedAt\" IS NOT NULL THEN 'Removed' ELSE CASE \"Status\" WHEN 0 THEN 'Active' WHEN 1 THEN 'Paused' "
            + "WHEN 2 THEN 'Held' WHEN 3 THEN 'Reserved' WHEN 4 THEN 'Completed' ELSE 'Other' END END, count(*) FROM \"Artifacts\" GROUP BY 1");
        var categories = await Grouped("SELECT \"Category\", count(*) FROM \"Artifacts\" GROUP BY 1");
        var intents = await Grouped("SELECT \"Intent\", count(*) FROM \"Artifacts\" GROUP BY 1");
        var shapes = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["listings with a location"] = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"LocationState\" IS NOT NULL"),
            ["listings with the largest state"] = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"LocationState\" = @s", ("s", ProofDataSpec.LargestState)),
            ["listings with the smallest state"] = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"LocationState\" = @s", ("s", ProofDataSpec.SmallestState)),
            ["listings with the state of M2"] = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"LocationState\" = @s", ("s", ProofDataSpec.EightPercentState)),
            ["different cities"] = await Scalar("SELECT count(DISTINCT (\"LocationState\", \"LocationCity\")) FROM \"Artifacts\" WHERE \"LocationCity\" IS NOT NULL"),
            ["different ZIPs"] = await Scalar("SELECT count(DISTINCT \"LocationZip\") FROM \"Artifacts\""),
            ["different owners"] = await Scalar("SELECT count(DISTINCT \"OwnerParticipantId\") FROM \"Artifacts\""),
            ["listings with two entities"] = await Scalar("SELECT count(*) FROM (SELECT 1 FROM \"SubjectEntities\" GROUP BY \"ArtifactId\" HAVING count(*) = 2) s"),
            ["listings with no value"] = await Scalar("SELECT count(*) FROM \"Artifacts\" a WHERE NOT EXISTS (SELECT 1 FROM \"ArtifactValues\" v WHERE v.\"ArtifactId\" = a.\"Id\")"),
            ["listings with a value in USD"] = await Scalar("SELECT count(DISTINCT \"ArtifactId\") FROM \"ArtifactValues\" WHERE \"Currency\" = 'USD'"),
            ["listings with two values"] = await Scalar("SELECT count(*) FROM (SELECT 1 FROM \"ArtifactValues\" GROUP BY \"ArtifactId\" HAVING count(*) = 2) s"),
            ["listings with a time period"] = await Scalar("SELECT count(DISTINCT \"ArtifactId\") FROM \"TimePeriods\""),
            ["listings older than a year"] = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"CreatedAt\" < @t", ("t", ProofDataSpec.YearAgo)),
            ["listings in step (mark equals version)"] = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"SearchTextVersion\" = \"Version\""),
            ["values from 10 to 500 USD"] = await Scalar("SELECT count(*) FROM \"ArtifactValues\" WHERE \"Currency\" = 'USD' AND \"Amount\" BETWEEN 10 AND 500"),
        };
        var active = statuses.GetValueOrDefault("Active");
        await log.WriteLineAsync($"Active listings: {active:N0}");

        // N9's candidates: the three-letter starts of the intents, the class words and the most common
        // ordinary words, each one that PostgreSQL does not ignore.
        var startCandidates = ProofDataSpec.Intents.Select(i => i.Intent)
            .Concat(words[ProofWords.Share10]).Concat(words[ProofWords.Share5])
            .Concat(words.Background.Take(StartCandidatesFromCommonWords))
            .Where(w => w.Length >= 3)
            .Select(w => w[..3])
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var ignored = await IgnoredAsync(connection, startCandidates, cancellationToken);
        startCandidates = startCandidates.Where(s => !ignored.Contains(s)).ToList();

        // One pass over the Active listings: every placed word, sell, the starts, and "the" alone.
        var targets = new List<(string Group, string Word, string Config)>();
        foreach (var (group, _) in ProofWords.Groups)
            targets.AddRange(words[group].Select(w => (group, w, "english")));
        targets.Add(("share-50", ProofWords.Share50Word, "english"));
        targets.AddRange(startCandidates.Select(s => ("start", s, "english")));
        targets.Add(("the-alone", "the", "simple"));
        var counts = await CountWordsAsync(connection, targets, cancellationToken);
        await log.WriteLineAsync($"Counted {targets.Count} words in one pass.");

        var shareOf = ProofDataSpec.Classes.ToDictionary(c => c.Group, c => c.Share);
        var wordCounts = targets.Where(t => t.Group is not "start" and not "the-alone")
            .Select((t, _) => new WordCount(t.Group, t.Word, counts[(t.Group, t.Word)], active == 0 ? 0 : (double)counts[(t.Group, t.Word)] / active))
            .ToList();
        var bestStart = startCandidates.OrderByDescending(s => counts[("start", s)]).ThenBy(s => s, StringComparer.Ordinal).First();

        var oldOnNew = 0L;
        foreach (var word in words[ProofWords.OldOnly])
        {
            oldOnNew += await Scalar(
                $"SELECT count(*) FROM \"Artifacts\" WHERE \"CreatedAt\" >= @t AND \"SearchWords\" @@ to_tsquery('english', @w || ':*')",
                ("t", ProofDataSpec.YearAgo), ("w", word));
        }

        var underVoid = 0L;
        foreach (var word in words[ProofWords.Share10])
        {
            underVoid += await Scalar(
                $"SELECT count(*) FROM \"Artifacts\" WHERE {ListingSearchRules.ActiveCondition} AND \"OwnerParticipantId\" <> @c "
                + "AND \"LocationState\" = @s AND \"Category\" = @k AND \"SearchWords\" @@ to_tsquery('english', @w || ':*')",
                ("c", made.CallerSub), ("s", ProofDataSpec.VoidState), ("k", ProofDataSpec.VoidCategory), ("w", word));
        }

        var fewUnderFilter = new List<FewUnderFilterCount>();
        foreach (var f in made.FewUnderFilter)
        {
            var held = await Grouped(
                "SELECT CASE WHEN \"CreatedAt\" < @t THEN 'old' ELSE 'new' END, count(*) FROM \"Artifacts\" "
                + "WHERE \"SearchWords\" @@ to_tsquery('english', @w || ':*') GROUP BY 1",
                ("t", ProofDataSpec.YearAgo), ("w", f.Word));
            var shown = await Scalar(
                $"SELECT count(*) FROM \"Artifacts\" WHERE {ListingSearchRules.ActiveCondition} AND \"OwnerParticipantId\" <> @c "
                + "AND \"Category\" = @k AND \"LocationState\" = @s AND lower(\"LocationCity\") = lower(@city) AND \"SearchWords\" @@ to_tsquery('english', @w || ':*')",
                ("c", made.CallerSub), ("k", f.Category), ("s", f.State), ("city", f.City), ("w", f.Word));
            var old = held.GetValueOrDefault("old");
            var young = held.GetValueOrDefault("new");
            fewUnderFilter.Add(new FewUnderFilterCount(f.Word, f.Category, f.State, f.City,
                rows["Artifacts"] == 0 ? 0 : (double)(old + young) / rows["Artifacts"], old, young, f.Shown, shown));
        }

        var callerListings = await Scalar("SELECT count(*) FROM \"Artifacts\" WHERE \"OwnerParticipantId\" = @c", ("c", made.CallerSub));
        var every10 = string.Join(" AND ", words[ProofWords.Share10].Select((_, k) => $"\"SearchWords\" @@ to_tsquery('english', @w{k} || ':*')"));
        var callerWith10 = await Scalar(
            $"SELECT count(*) FROM \"Artifacts\" WHERE \"OwnerParticipantId\" = @c AND {ListingSearchRules.ActiveCondition} AND {every10}",
            [("c", made.CallerSub), .. words[ProofWords.Share10].Select((w, k) => ($"w{k}", (object)w))]);

        var sizes = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["Artifacts (table)"] = await Scalar("SELECT pg_relation_size('\"Artifacts\"')"),
            ["Artifacts (table, with its large values and indexes)"] = await Scalar("SELECT pg_total_relation_size('\"Artifacts\"')"),
        };
        foreach (var index in ListingSearchRules.Indexes)
            sizes[$"index {index.Number}: {index.Name}"] = await Scalar("SELECT pg_relation_size(@i::regclass)", ("i", $"\"{index.Name}\""));
        sizes["database"] = await Scalar("SELECT pg_database_size(current_database())");

        var result = new CountResult
        {
            Rows = rows,
            ListingsOutOfCreationOrder = outOfOrder,
            CreationOrderCorrelation = correlation,
            Statuses = statuses,
            Categories = categories,
            Intents = intents,
            Shapes = shapes,
            ActiveListings = active,
            Words = wordCounts,
            MostMatchedStart = bestStart,
            MostMatchedStartMatches = counts[("start", bestStart)],
            TheAloneMatches = counts[("the-alone", "the")],
            OldOnlyWordsOnNewListings = oldOnNew,
            Share10UnderVoid = underVoid,
            FewUnderFilter = fewUnderFilter,
            CallerListings = callerListings,
            CallerListingsActiveWithEvery10Word = callerWith10,
            Sizes = sizes
        };
        await files.WriteAsync(ProofFiles.Counts, result);
        return result;
    }

    /// <summary>The words PostgreSQL's English rules ignore (statement 1 of spec §9.5, asked directly).</summary>
    public static async Task<HashSet<string>> IgnoredAsync(NpgsqlConnection connection, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var rows = await ProofDatabase.RowsAsync(connection,
            "SELECT w FROM unnest(@w::text[]) AS t(w) WHERE numnode(phraseto_tsquery('english', w)) = 0",
            cancellationToken, ("w", words.ToArray()));
        return rows.Select(r => (string)r[0]!).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>For each target, the Active listings whose word list holds a word that starts with it, in one pass.</summary>
    private static async Task<Dictionary<(string, string), long>> CountWordsAsync(
        NpgsqlConnection connection, IReadOnlyList<(string Group, string Word, string Config)> targets, CancellationToken cancellationToken)
    {
        var sql = new StringBuilder("SELECT ");
        await using var command = new NpgsqlCommand { Connection = connection, CommandTimeout = 0 };
        for (var k = 0; k < targets.Count; k++)
        {
            if (k > 0)
                sql.Append(", ");
            sql.Append($"count(*) FILTER (WHERE a.\"SearchWords\" @@ to_tsquery('{targets[k].Config}', @w{k} || ':*'))");
            command.Parameters.Add(new NpgsqlParameter($"w{k}", targets[k].Word));
        }

        sql.Append($" FROM \"Artifacts\" AS a WHERE {ListingSearchRules.ActiveCondition}");
        command.CommandText = sql.ToString();
        var result = new Dictionary<(string, string), long>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        for (var k = 0; k < targets.Count; k++)
            result[(targets[k].Group, targets[k].Word)] = reader.GetInt64(k);
        return result;
    }
}
