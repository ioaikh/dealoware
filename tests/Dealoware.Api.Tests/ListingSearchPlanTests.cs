using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// The plan harness of T11 spec §13.7, on PostgreSQL: a database of its own made by the real
/// migrations, a few thousand listings, and planning with full reads switched off (rule 4), so
/// that a full read that still appears means no index fitted. T11c and T11d add their own
/// methods to <see cref="ListingSearchPlanTests"/> (plan §2); this fixture is what they share.
/// </summary>
public class ListingSearchPlanDatabase : IAsyncLifetime
{
    /// <summary>The database's name, of this harness alone.</summary>
    public const string Name = "dealoware_ci_listing_search_plan";

    /// <summary>How many listings the harness writes.</summary>
    public const int Listings = 4000;

    /// <summary>The words of the listings' names: listing i holds "word{i % 100}" and "item{i}".</summary>
    public const int WordKinds = 100;

    /// <summary>The caller of the searches planned, who owns none of the listings.</summary>
    public const string Caller = "participant:plan-caller";

    private ListingSearchDatabase? _database;

    /// <summary>The database of a harness that adds rows of its own (T24): another one than <see cref="Name"/>.</summary>
    protected virtual string DatabaseName => Name;

    /// <summary>What such a harness writes after the listings.</summary>
    protected virtual IReadOnlyList<string> MoreStatements => [];

    public async Task InitializeAsync()
    {
        if (!ListingSearchDatabase.OnPostgres)
            return;

        _database = await ListingSearchDatabase.CreateAsync(DatabaseName);
        await using var connection = Open();
        foreach (var sql in SeedStatements.Concat(MoreStatements))
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.CommandTimeout = 120;
            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
            await _database.DisposeAsync();
    }

    /// <summary>
    /// The listings: every status and removal, one in ten not Active and one in twenty removed;
    /// fifty owners; every category; four states, forty cities, three hundred ZIPs; one hour apart;
    /// the texts in step with the version. A value in USD for two in three, a time period for one
    /// in three. Then the planner's statistics, and the word index's list of rows not yet merged
    /// into it emptied (T11c): rows written after a GIN index is made wait in that list, and the
    /// planner counts it as a cost, as a live table's routine cleaning would not leave it.
    /// </summary>
    private static readonly string[] SeedStatements =
    [
        "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Locations\", "
        + "\"Status\", \"Category\", \"LocationState\", \"LocationCity\", \"LocationZip\", "
        + "\"SearchNames\", \"SearchDescriptions\", \"SearchProperties\", \"SearchTextVersion\", \"Version\") "
        + "SELECT gen_random_uuid(), 'participant:plan-owner-' || (i % 50), CASE WHEN i % 2 = 0 THEN 'sell' ELSE 'buy' END, "
        + "timestamptz '2025-01-01 00:00:00+00' + i * interval '1 hour', NULL, CASE WHEN i % 20 = 0 THEN now() END, '[]', "
        + "CASE WHEN i % 10 = 1 THEN 1 WHEN i % 10 = 2 THEN 2 ELSE 0 END, "
        + "(ARRAY['goods','vehicles','property','services','rentals','other'])[1 + i % 6], "
        + "(ARRAY['TX','CA','NY','WA'])[1 + i % 4], 'City ' || (i % 40), (10000 + i % 300)::text, "
        + "'Item item' || i || ' word' || (i % " + WordKinds + "), 'A description ' || (i % 7), 'color red', 0, 0 "
        + "FROM generate_series(1, " + Listings + ") AS g(i)",
        "INSERT INTO \"ArtifactValues\" (\"Id\", \"Amount\", \"Currency\", \"ArtifactId\") "
        + "SELECT gen_random_uuid(), (row_number() OVER (ORDER BY \"Id\")) % 1000, 'USD', \"Id\" FROM \"Artifacts\" "
        + "WHERE get_byte(uuid_send(\"Id\"), 0) % 3 <> 0",
        "INSERT INTO \"TimePeriods\" (\"Id\", \"Start\", \"End\", \"ArtifactId\") "
        + "SELECT gen_random_uuid(), \"CreatedAt\", \"CreatedAt\" + interval '30 days', \"Id\" FROM \"Artifacts\" "
        + "WHERE get_byte(uuid_send(\"Id\"), 1) % 3 = 0",
        "VACUUM ANALYZE \"Artifacts\"",
        "ANALYZE \"ArtifactValues\"",
        "ANALYZE \"TimePeriods\"",
    ];

    protected NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(DatabaseName));
        connection.Open();
        return connection;
    }

    /// <summary>
    /// PostgreSQL's plan of <paramref name="sql"/> with its parameters, one line a row, planned
    /// with full reads switched off for the planning only (§13.7, rule 4).
    /// </summary>
    public async Task<IReadOnlyList<string>> PlanAsync(string sql, IEnumerable<KeyValuePair<string, object>> parameters)
    {
        await using var connection = Open();
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection))
            await off.ExecuteNonQueryAsync();

        await using var explain = new NpgsqlCommand("EXPLAIN " + sql, connection);
        foreach (var (name, value) in parameters)
            explain.Parameters.Add(new NpgsqlParameter(name, value));
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(0));
        }

        return plan;
    }

    /// <summary>A count read from the harness's database.</summary>
    public async Task<long> CountAsync(string sql)
    {
        await using var connection = Open();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>The plan of the search's own statement 2 for <paramref name="query"/>, as the store builds it.</summary>
    public Task<IReadOnlyList<string>> PlanFindAsync(ListingSearchPageQuery query)
    {
        var statement = ListingSearchStore.BuildFind(query, postgres: true);
        return PlanAsync(statement.Sql, statement.Parameters);
    }

    /// <summary>
    /// No table that a search reads is read from end to end (§13.7, rule 2): no full read of
    /// the table, and no read of a whole index in its place. Every index scan must have an index
    /// condition that holds more than the Active clause, which a partial index already holds.
    /// The one exception is a walk of index 2 in its own order (an index scan, not a bitmap),
    /// with or without its place as a condition, as the statement stops at one page.
    /// <para>
    /// T24 (task document 3.3): <c>IX_Participants_NotShown</c> holds the suspended and the removed
    /// participants and no other row, and PostgreSQL looks an owner up in it or reads that list,
    /// whichever costs less; so it is let through here. That a long list is never read again for each
    /// listing is T24-11's own check. The participants' table itself is never read in full.
    /// </para>
    /// </summary>
    public static void AssertNoFullRead(IReadOnlyList<string> plan)
    {
        var text = string.Join('\n', plan);
        foreach (var table in new[] { "Artifacts", "ArtifactValues", "TimePeriods", "Participants" })
            Assert.False(plan.Any(l => l.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal)), $"A full read of {table}:\n{text}");

        for (var i = 0; i < plan.Count; i++)
        {
            var node = NodeText(plan[i], out var column);
            if (!node.Contains("Index Scan", StringComparison.Ordinal) && !node.Contains("Index Only Scan", StringComparison.Ordinal))
                continue;
            if (node.StartsWith($"Index Scan using \"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal)
                || node.StartsWith($"Index Scan Backward using \"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal))
                continue;
            if (node.Contains($"\"{ParticipantEntityConfiguration.NotShownIndex}\"", StringComparison.Ordinal))
                continue;

            // The node's own detail lines: those after it, indented past it, until the next node.
            var condition = plan.Skip(i + 1)
                .TakeWhile(l => !l.TrimStart().StartsWith("->", StringComparison.Ordinal) && Indent(l) > column)
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith("Index Cond:", StringComparison.Ordinal));
            Assert.True(condition is not null, $"An index read whole, with no condition: {node}\n{text}");
            var rest = condition!["Index Cond:".Length..]
                .Replace("\"DeletedAt\" IS NULL", string.Empty, StringComparison.Ordinal)
                .Replace("\"Status\" = 0", string.Empty, StringComparison.Ordinal)
                .Replace("AND", string.Empty, StringComparison.Ordinal);
            Assert.True(rest.Any(char.IsLetterOrDigit), $"An index read with the Active clause alone: {node}\n{text}");
        }
    }

    /// <summary>A plan line's node text, without its arrow, and the column it starts at.</summary>
    private static string NodeText(string line, out int column)
    {
        var arrow = line.IndexOf("->", StringComparison.Ordinal);
        var start = arrow >= 0 && line[..arrow].Trim().Length == 0 ? arrow + 2 : 0;
        while (start < line.Length && line[start] == ' ')
            start++;
        column = start;
        return line[start..];
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;
}

/// <summary>
/// T11-42 (spec §13.7), on PostgreSQL in CI: the plans of the search's statements use the
/// indexes made for them. T11b's method: a later page, newest first, walks index 2 by its place.
/// T11c adds the word searches and best match; T11d each filter (at the end of the class).
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchPlanTests : IClassFixture<ListingSearchPlanDatabase>
{
    private const string PostgresOnly = "Reads PostgreSQL's plans of the search's statements; DB_HOST is not set.";

    private readonly ListingSearchPlanDatabase _plans;

    public ListingSearchPlanTests(ListingSearchPlanDatabase plans)
    {
        _plans = plans;
    }

    /// <summary>
    /// A word every listing of the harness holds. Since T11c matches words in the word list, a
    /// rarer word is found through the word index (index 1) and sorted; a word that every listing
    /// holds is the search for which walking index 2 is the plan.
    /// </summary>
    private const string EveryListingsWord = "item";

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_ALaterPageNewestFirst_WalksIndex2_FromItsPlace_AndReadsNoTableInFull()
    {
        var place = new ListingSearchPlace(0, new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));
        var plan = await _plans.PlanFindAsync(new ListingSearchPageQuery(
            ListingSearchPlanDatabase.Caller, [EveryListingsWord], ListingSearchOrder.Newest, place, Take: 51));

        var text = string.Join('\n', plan);
        Assert.Contains(plan, l => l.Contains($"Index Scan using \"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal));
        // The place is the index's own condition: the walk starts at the cursor, not at the newest row.
        Assert.Contains(plan, l => l.Contains("Index Cond:", StringComparison.Ordinal) && l.Contains("\"CreatedAt\"", StringComparison.Ordinal));
        ListingSearchPlanDatabase.AssertNoFullRead(plan);
        Assert.DoesNotContain("Sort", text, StringComparison.Ordinal);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_TheHarness_HasItsListingsInStep_AndAFirstPageNewestFirst_ReadsNoTableInFull()
    {
        var plan = await _plans.PlanFindAsync(new ListingSearchPageQuery(
            ListingSearchPlanDatabase.Caller, [EveryListingsWord], ListingSearchOrder.Newest, After: null, Take: 51));
        Assert.Contains(plan, l => l.Contains(ListingSearchRules.NewestIndex, StringComparison.Ordinal));
        ListingSearchPlanDatabase.AssertNoFullRead(plan);

        Assert.Equal(ListingSearchPlanDatabase.Listings, await _plans.CountAsync("SELECT count(*) FROM \"Artifacts\""));
        Assert.Equal(0, await _plans.CountAsync("SELECT count(*) FROM \"Artifacts\" WHERE " + ListingSearchRules.StaleCondition));
    }

    // ---- T11c: the word searches (§13.7, rules 2 and 3) ---------------------------------------

    /// <summary>A later page's place, about half way through the harness's listings.</summary>
    private static readonly ListingSearchPlace LaterPlace =
        new(0, new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));

    /// <summary>The kinds of word search, as the search function sends them: the words, and how the last is matched.</summary>
    private static readonly (string Kind, string[] Words, ListingSearchLastWord LastWord)[] WordSearches =
    [
        ("one word, the last, as a start", ["word7"], ListingSearchLastWord.Start),
        ("one word, whole", ["word7"], ListingSearchLastWord.Whole),
        ("one rare word, as a start", ["item17"], ListingSearchLastWord.Start),
        ("a word in every listing, as a start", ["item"], ListingSearchLastWord.Start),
        ("several words, the last as a start", ["red", "color", "word7"], ListingSearchLastWord.Start),
        ("several words, all whole", ["word7", "item"], ListingSearchLastWord.Whole),
        ("an ignored word alone, as typed", ["the"], ListingSearchLastWord.StartAsTyped),
    ];

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_Rule2_NewestFirst_EachKindOfWordSearch_OnAFirstAndALaterPage_ReadsNoTableInFull()
    {
        foreach (var (kind, words, lastWord) in WordSearches)
        {
            foreach (var after in new[] { null, LaterPlace })
            {
                var plan = await _plans.PlanFindAsync(new ListingSearchPageQuery(
                    ListingSearchPlanDatabase.Caller, words, ListingSearchOrder.Newest, after, Take: 51, lastWord));
                var where = $"{kind}, {(after is null ? "first" : "later")} page:\n{string.Join('\n', plan)}";

                ListingSearchPlanDatabase.AssertNoFullRead(plan);
                // The plan reads an index made for search, the words' (index 1) or the newest
                // order's (index 2), and checks the words.
                Assert.True(
                    plan.Any(l => l.Contains(ListingSearchRules.WordsIndex, StringComparison.Ordinal) || l.Contains(ListingSearchRules.NewestIndex, StringComparison.Ordinal)),
                    where);
                Assert.True(plan.Any(l => l.Contains($"\"{ListingSearchRules.WordListColumn}\" @@", StringComparison.Ordinal)), where);
            }
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_Rule3_BestMatch_OnAWordThatFewListingsHold_NamesIndex1()
    {
        foreach (var lastWord in new[] { ListingSearchLastWord.Start, ListingSearchLastWord.Whole })
        {
            var plan = await _plans.PlanFindAsync(new ListingSearchPageQuery(
                ListingSearchPlanDatabase.Caller, ["item17"], ListingSearchOrder.Best, After: null, Take: 51, lastWord));

            Assert.Contains(plan, l => l.Contains($"Bitmap Index Scan on \"{ListingSearchRules.WordsIndex}\"", StringComparison.Ordinal));
            Assert.Contains(plan, l => l.Contains("Index Cond:", StringComparison.Ordinal) && l.Contains($"\"{ListingSearchRules.WordListColumn}\" @@", StringComparison.Ordinal));
            ListingSearchPlanDatabase.AssertNoFullRead(plan);
        }

        // On a later page too: the place is checked on the scored rows, the words still by index 1.
        var later = await _plans.PlanFindAsync(new ListingSearchPageQuery(
            ListingSearchPlanDatabase.Caller, ["item17"], ListingSearchOrder.Best, new ListingSearchPlace(5, LaterPlace.CreatedAt, LaterPlace.Id), Take: 51, ListingSearchLastWord.Start));
        Assert.Contains(later, l => l.Contains($"Bitmap Index Scan on \"{ListingSearchRules.WordsIndex}\"", StringComparison.Ordinal));
        ListingSearchPlanDatabase.AssertNoFullRead(later);
    }

    /// <summary>
    /// The check of a full read refuses a whole index read in place of the table, as PostgreSQL
    /// chose once for a word search, when the word index's pending list was full, and lets a walk
    /// of index 2 through. Plans as PostgreSQL 16 writes them.
    /// </summary>
    [Fact]
    public void T11_42_TheFullReadCheck_RefusesAWholeIndexRead_AndLetsAWalkOfIndex2Through()
    {
        var wholeZipIndex = new[]
        {
            "Limit  (cost=325.22..325.30 rows=30 width=24)",
            "  ->  Sort  (cost=325.22..325.30 rows=30 width=24)",
            "        Sort Key: \"CreatedAt\" DESC, \"Id\" DESC",
            "        ->  Bitmap Heap Scan on \"Artifacts\" a  (cost=111.29..324.49 rows=30 width=24)",
            "              Recheck Cond: ((\"DeletedAt\" IS NULL) AND (\"Status\" = 0))",
            "              Filter: ((\"SearchWords\" @@ '''word7'''::tsquery))",
            "              ->  Bitmap Index Scan on \"IX_Artifacts_Search_Zip\"  (cost=0.00..111.28 rows=3040 width=0)",
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ListingSearchPlanDatabase.AssertNoFullRead(wholeZipIndex));

        var activeClauseOnly = wholeZipIndex.Append("                    Index Cond: ((\"DeletedAt\" IS NULL) AND (\"Status\" = 0))").ToArray();
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ListingSearchPlanDatabase.AssertNoFullRead(activeClauseOnly));

        var byWords = new[]
        {
            "Limit  (cost=91.02..91.09 rows=30 width=24)",
            "  ->  Sort  (cost=91.02..91.09 rows=30 width=24)",
            "        ->  Bitmap Heap Scan on \"Artifacts\" a  (cost=12.97..90.28 rows=30 width=24)",
            "              Recheck Cond: ((\"SearchWords\" @@ '''word7'''::tsquery) AND (\"DeletedAt\" IS NULL) AND (\"Status\" = 0))",
            "              ->  Bitmap Index Scan on \"IX_Artifacts_Search_Words\"  (cost=0.00..12.96 rows=30 width=0)",
            "                    Index Cond: (\"SearchWords\" @@ '''word7'''::tsquery)",
        };
        ListingSearchPlanDatabase.AssertNoFullRead(byWords);

        var walk = new[]
        {
            "Limit  (cost=0.28..20.11 rows=51 width=24)",
            "  ->  Index Scan using \"IX_Artifacts_Search_Newest\" on \"Artifacts\" a  (cost=0.28..1180.42 rows=3036 width=24)",
            "        Filter: (((\"OwnerParticipantId\")::text <> 'participant:plan-caller'::text) AND (\"SearchWords\" @@ '''item'':*'::tsquery))",
        };
        ListingSearchPlanDatabase.AssertNoFullRead(walk);

        // T24: the list of the owners not shown may be read by its own index; their whole table may not,
        // nor any other index of it.
        string[] WithOwners(string read) => ["Nested Loop Anti Join  (cost=0.43..60.49 rows=51 width=24)", .. walk.Skip(1), read];
        ListingSearchPlanDatabase.AssertNoFullRead(WithOwners("  ->  Bitmap Index Scan on \"IX_Participants_NotShown\"  (cost=0.00..8.16 rows=6 width=0)"));
        foreach (var read in new[]
                 {
                     "  ->  Seq Scan on \"Participants\" p  (cost=0.00..150.10 rows=6 width=27)",
                     "  ->  Index Scan using \"IX_Participants_Sub\" on \"Participants\" p  (cost=0.28..300.10 rows=6 width=27)",
                 })
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ListingSearchPlanDatabase.AssertNoFullRead(WithOwners(read)));
    }

    // ---- T11d: T11-42 rule 2 for each filter (spec §13.7), F1 to F9 and M1 and M2 in kind ----------

    private static readonly DateTimeOffset WindowFrom = new(2025, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowTo = new(2025, 4, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The filtered searches of spec §13.5, in kind, on the harness's data: each filter alone
    /// (F1 to F9; the harness's four states are of one size, so the largest and the smallest
    /// are two of them), and the two mixes (M1, M2). Where §9.6 made an index for the filter
    /// (indexes 3 to 6), the plan names it with the filter as its condition; the others walk
    /// index 2, newest first, as rule 2 allows, and look up the values or periods of each row.
    /// </summary>
    public static readonly IReadOnlyList<(string Name, ListingSearchFilters Filters, string? Index)> FilteredSearches =
    [
        ("F1 intent", new ListingSearchFilters(Intent: "sell"), ListingSearchRules.IntentIndex),
        ("F2 category goods", new ListingSearchFilters(Category: "goods"), null),
        ("F3 category property", new ListingSearchFilters(Category: "property"), null),
        ("F4 the largest state", new ListingSearchFilters(State: "TX"), null),
        ("F5 the smallest state", new ListingSearchFilters(State: "WA"), null),
        ("F6 a state and a city", new ListingSearchFilters(State: "TX", City: "city 0"), ListingSearchRules.CityIndex),
        ("F7 a ZIP", new ListingSearchFilters(Zip: "10007"), ListingSearchRules.ZipIndex),
        ("F8 a value range", new ListingSearchFilters(ValueUnit: "USD", ValueMin: 10m, ValueMax: 500m), null),
        ("F9 a time window", new ListingSearchFilters(TimeFrom: WindowFrom, TimeTo: WindowTo), null),
        ("F8 a lower bound alone", new ListingSearchFilters(ValueUnit: "USD", ValueMin: 10m), null),
        ("F9 an upper bound alone", new ListingSearchFilters(TimeTo: WindowTo), null),
        ("M1", new ListingSearchFilters(Category: "goods", State: "TX", ValueUnit: "USD", ValueMin: 10m, ValueMax: 500m, TimeFrom: WindowFrom, TimeTo: WindowTo), ListingSearchRules.StateCategoryIndex),
        ("M2", new ListingSearchFilters(Category: "services", State: "CA", ValueUnit: "USD", ValueMin: 10m, ValueMax: 500m, TimeFrom: WindowFrom, TimeTo: WindowTo), ListingSearchRules.StateCategoryIndex),
    ];

    /// <summary>
    /// The listing table is reached through one of the search's indexes of §9.6 (1 to 6), and
    /// each table that a filter reads is reached by a condition on an index, never from end to end.
    /// </summary>
    private static void AssertFilteredPlan(string name, IReadOnlyList<string> plan)
    {
        var text = $"{name}:\n" + string.Join('\n', plan);

        // T11c's check: no full read, and no index read whole or with the Active clause alone,
        // but a walk of index 2.
        ListingSearchPlanDatabase.AssertNoFullRead(plan);

        var searchIndexes = ListingSearchRules.Indexes.Where(i => i.Number <= 6).Select(i => i.Name).ToList();
        Assert.True(plan.Any(l => l.Contains("Scan", StringComparison.Ordinal) && searchIndexes.Any(i => l.Contains($"\"{i}\"", StringComparison.Ordinal))), "No index of §9.6: " + text);

        // And each index scan but a walk of index 2 has a condition, which for an index of §9.6
        // is on its first column. T24: and but a read of the owners not shown, by their own index
        // (AssertNoFullRead says why).
        for (var i = 0; i < plan.Count; i++)
        {
            var line = plan[i];
            var indexScan = line.Contains("Index", StringComparison.Ordinal) && line.Contains(" using \"", StringComparison.Ordinal);
            var bitmapScan = line.Contains("Bitmap Index Scan on \"", StringComparison.Ordinal);
            if (!(indexScan || bitmapScan)
                || (indexScan && line.Contains($"\"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal))
                || line.Contains($"\"{ParticipantEntityConfiguration.NotShownIndex}\"", StringComparison.Ordinal))
            {
                continue;
            }

            var depth = line.Length - line.TrimStart().Length;
            var details = plan.Skip(i + 1).TakeWhile(l => !l.TrimStart().StartsWith("->", StringComparison.Ordinal) && l.Length - l.TrimStart().Length > depth);
            var condition = details.FirstOrDefault(l => l.Contains("Index Cond:", StringComparison.Ordinal));
            Assert.True(condition is not null, $"An index read from end to end at line {i}: " + text);

            // An index of §9.6 has a condition on its first column, as §13.7 rule 1 asks.
            var own = ListingSearchRules.Indexes.FirstOrDefault(x => x.FirstColumn is not null && line.Contains($"\"{x.Name}\"", StringComparison.Ordinal));
            if (own is not null)
                Assert.True(condition!.Contains(own.FirstColumn!, StringComparison.Ordinal), $"{own.Name}'s condition is not on {own.FirstColumn} at line {i}: " + text);
        }
    }

    /// <summary>
    /// The plan of statement 2 for <paramref name="query"/>, planned as the harness plans (§13.7,
    /// rule 4) and, for the planning only, with hash and merge joins switched off as well. On a
    /// table of a few thousand rows PostgreSQL may join a filter's table whole, read from end to
    /// end through an index: a full read by another road, which switching off the plain full read
    /// does not prevent. At scale, with a page of 51, it walks the listings and looks each one up.
    /// Where no index fits, a read with no condition still shows, which the checks above refuse.
    /// The searches use a word every listing holds, so that the filter, not the word, has to
    /// narrow them.
    /// </summary>
    private static async Task<IReadOnlyList<string>> PlanFilteredAsync(ListingSearchPageQuery query, bool twoSteps = false)
    {
        var statement = twoSteps ? ListingSearchStore.BuildNewestFind(query, TwoStepsK) : ListingSearchStore.BuildFind(query, postgres: true);
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(ListingSearchPlanDatabase.Name));
        await connection.OpenAsync();
        foreach (var setting in new[] { "SET enable_seqscan = off", "SET enable_hashjoin = off", "SET enable_mergejoin = off" })
        {
            await using var set = new NpgsqlCommand(setting, connection);
            await set.ExecuteNonQueryAsync();
        }

        await using var explain = new NpgsqlCommand("EXPLAIN " + statement.Sql, connection);
        foreach (var (name, value) in statement.Parameters)
            explain.Parameters.Add(new NpgsqlParameter(name, value));
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(0));
        }

        return plan;
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_EachFilteredSearchNewestFirst_FirstAndLaterPage_UsesTheIndexes_AndReadsNoTableInFull()
    {
        var later = new ListingSearchPlace(0, new DateTimeOffset(2025, 3, 15, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));
        foreach (var (name, filters, index) in FilteredSearches)
        {
            foreach (var (page, after) in new[] { ("first page", (ListingSearchPlace?)null), ("later page", later) })
            {
                var plan = await PlanFilteredAsync(new ListingSearchPageQuery(
                    ListingSearchPlanDatabase.Caller, [EveryListingsWord], ListingSearchOrder.Newest, after, Take: 51, Filters: filters));
                AssertFilteredPlan($"{name}, {page}", plan);

                // With a word that few listings hold, the word index may serve instead; still no full read.
                AssertFilteredPlan($"{name}, {page}, a rare word", await PlanFilteredAsync(new ListingSearchPageQuery(
                    ListingSearchPlanDatabase.Caller, ["word7"], ListingSearchOrder.Newest, after, Take: 51, Filters: filters)));

                if (index is not null)
                {
                    var at = plan.ToList().FindIndex(l => l.Contains($"Index Scan using \"{index}\"", StringComparison.Ordinal)
                                                          || l.Contains($"Bitmap Index Scan on \"{index}\"", StringComparison.Ordinal));
                    Assert.True(at >= 0, $"{name}, {page}: not on {index}:\n" + string.Join('\n', plan));
                    Assert.Contains("Index Cond:", plan[at + 1], StringComparison.Ordinal);
                    Assert.Contains(ListingSearchRules.Indexes.Single(x => x.Name == index).FirstColumn!, plan[at + 1], StringComparison.Ordinal);
                }
            }
        }
    }

    // ---- T11f: the two steps newest first, under the same checks ---------------------------------

    /// <summary>
    /// K for the harness: a twentieth of its listings. The store's K (50,000) is more than the
    /// harness holds, and on so small a table PostgreSQL reads the Active listings whole and
    /// sorts them in place of the walk (at most K rows either way; on 15,000 listings and more
    /// it walks, T11f). At scale K is a small share of the listings, as here.
    /// </summary>
    private const int TwoStepsK = ListingSearchPlanDatabase.Listings / 20;

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_T11_42_TheTwoStepsNewestFirst_EachKindOfWordSearch_OnAFirstAndALaterPage_ReadNoTableInFull()
    {
        foreach (var (kind, words, lastWord) in WordSearches)
        {
            foreach (var after in new[] { null, LaterPlace })
            {
                var query = new ListingSearchPageQuery(ListingSearchPlanDatabase.Caller, words, ListingSearchOrder.Newest, after, Take: 51, lastWord);
                var statement = ListingSearchStore.BuildNewestFind(query, TwoStepsK);
                var plan = await _plans.PlanAsync(statement.Sql, statement.Parameters);
                var where = $"{kind}, {(after is null ? "first" : "later")} page:\n{string.Join('\n', plan)}";

                ListingSearchPlanDatabase.AssertNoFullRead(plan);
                // The first step walks index 2 under its row bound, once; the second finds the
                // matches through index 1 or, on a later page, a bitmap of index 2 after the
                // place, and walks nothing; both check the words.
                Assert.Equal(1, plan.Count(l => l.Contains($"Index Scan using \"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal)
                                                || l.Contains($"Index Scan Backward using \"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal)));
                Assert.True(
                    plan.Any(l => l.Contains($"Bitmap Index Scan on \"{ListingSearchRules.WordsIndex}\"", StringComparison.Ordinal))
                    || (after is not null && plan.Any(l => l.Contains($"Bitmap Index Scan on \"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal))),
                    where);
                Assert.Equal(2, plan.Count(l => l.TrimStart().StartsWith("->  Limit", StringComparison.Ordinal)));
                Assert.True(plan.Count(l => l.Contains($"\"{ListingSearchRules.WordListColumn}\" @@", StringComparison.Ordinal)) >= 2, where);
            }
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_T11_42_NewestFirstAsSent_EachFilteredSearch_FirstAndLaterPage_UsesTheIndexes_AndReadsNoTableInFull()
    {
        var later = new ListingSearchPlace(0, new DateTimeOffset(2025, 3, 15, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));
        foreach (var (name, filters, index) in FilteredSearches)
        {
            // A value range or a time window alone is narrowed by no index (§9.6): the store sends
            // the single statement for it, which walks index 2 under its row limit. Every other
            // filter set is sent in the two steps.
            var twoSteps = !ListingSearchStore.NoIndexNarrowsTheFilters(filters);
            foreach (var (page, after) in new[] { ("first page", (ListingSearchPlace?)null), ("later page", later) })
            {
                foreach (var word in new[] { EveryListingsWord, "word7" })
                {
                    var plan = await PlanFilteredAsync(new ListingSearchPageQuery(
                        ListingSearchPlanDatabase.Caller, [word], ListingSearchOrder.Newest, after, Take: 51, Filters: filters), twoSteps);
                    var where = $"{name}, {page}, {word}, {(twoSteps ? "two steps" : "the single statement")}";

                    // No table read in full, every index read with its condition, for every filter
                    // set: §13.7 rule 2 with no exception.
                    AssertFilteredPlan(where, plan);

                    var head = plan.ToList().FindIndex(l => l.Trim() == "CTE Matched");
                    if (!twoSteps)
                    {
                        Assert.True(head < 0, $"{where}: sent in two steps:\n" + string.Join('\n', plan));
                        continue;
                    }

                    Assert.True(head >= 0, $"{where}: no second step:\n" + string.Join('\n', plan));
                    var depth = plan[head].Length - plan[head].TrimStart().Length;
                    var second = plan.Skip(head + 1).TakeWhile(l => l.Length - l.TrimStart().Length > depth).ToList();

                    // The second step never walks index 2 in its order and has no row bound. It
                    // reaches the listings through an index made for search, with its condition on
                    // the index's first column (checked above): the words' (index 1), one made for
                    // a filter (3 to 6), or, on a later page, index 2 read as a bitmap of the
                    // listings after the place.
                    Assert.DoesNotContain(second, l => l.Contains(ListingSearchRules.NewestIndex, StringComparison.Ordinal) && !l.Contains("Bitmap Index Scan", StringComparison.Ordinal));
                    Assert.DoesNotContain(second, l => l.TrimStart().StartsWith("->  Limit", StringComparison.Ordinal));
                    var allowed = ListingSearchRules.Indexes.Where(i => i.Number <= 6 && (i.Number != 2 || after is not null)).Select(i => i.Name).ToList();
                    Assert.True(second.Any(l => l.Contains("Scan", StringComparison.Ordinal) && allowed.Any(i => l.Contains($"\"{i}\"", StringComparison.Ordinal))),
                        $"{where}: the second step reads none of {string.Join(", ", allowed)}:\n" + string.Join('\n', plan));
                }
            }
        }

        // The filter sets of the harness include both kinds.
        Assert.Contains(FilteredSearches, f => ListingSearchStore.NoIndexNarrowsTheFilters(f.Filters));
        Assert.Contains(FilteredSearches, f => !ListingSearchStore.NoIndexNarrowsTheFilters(f.Filters));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_TheHarnessHoldsMatchesForEachFilteredSearch()
    {
        // So the plans are of searches that find something: each filter holds some listings.
        Assert.True(await _plans.CountAsync("SELECT count(*) FROM \"Artifacts\" WHERE lower(\"LocationCity\") = 'city 0' AND \"LocationState\" = 'TX'") > 0);
        Assert.True(await _plans.CountAsync("SELECT count(*) FROM \"Artifacts\" WHERE \"LocationZip\" = '10007'") > 0);
        Assert.True(await _plans.CountAsync("SELECT count(*) FROM \"ArtifactValues\" WHERE \"Amount\" BETWEEN 10 AND 500") > 0);
        Assert.True(await _plans.CountAsync("SELECT count(*) FROM \"TimePeriods\" WHERE \"Start\" <= '2025-04-01' AND \"End\" >= '2025-03-01'") > 0);
    }
}
