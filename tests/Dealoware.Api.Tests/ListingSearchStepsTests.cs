using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11f: a database of its own, made by the real migrations, for the two steps of statement 2
/// newest first (spec §9.5, corrected after the speed proof). 1,200 listings, three at each
/// creation time so that a page and a first step may end inside a tie, every one holding the
/// words <c>theme</c> and <c>everyone</c>; half of them <c>half</c>; a few <c>seldom</c>; the oldest 120 alone
/// <c>bygone</c>; none <c>nowhere</c>. One in ten is not Active, one in twenty is removed, one
/// in twenty-five is the caller's own. A value in USD for one in three, a time period for one
/// in three. Every Active listing is in Texas or California, and no Texas listing is in the
/// category <c>vehicles</c>, so that a common word under those two filters has no match.
/// T24: the owners and the caller are participants, as every owner is in the engine's database, none
/// of them suspended or removed, among a thousand others of whom ten are.
/// <para>
/// The store's K (50,000) is more than this table holds. On so small a table PostgreSQL reads
/// the Active listings whole and sorts them in place of the walk, at most K rows either way;
/// measured on 15,000 and 60,000 listings it walks. So the plan shapes of the first step are
/// checked with <see cref="SmallK"/>, an eighth of the table, as K is a small share of the
/// listings at scale; what each step answers is checked with the store's K as well.
/// </para>
/// </summary>
public sealed class ListingSearchStepsDatabase : IAsyncLifetime
{
    public const string Name = "dealoware_ci_listing_search_steps";

    public const int Listings = 1200;

    /// <summary>The listings that alone hold <c>bygone</c>: the oldest.</summary>
    public const int Bygone = 120;

    public const string Caller = "participant:steps-caller";

    /// <summary>A K that is an eighth of the table's listings.</summary>
    public const int SmallK = Listings / 8;

    private ListingSearchDatabase? _database;

    private static readonly string[] SeedStatements =
    [
        "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Locations\", "
        + "\"Status\", \"Category\", \"LocationState\", \"LocationCity\", \"LocationZip\", "
        + "\"SearchNames\", \"SearchDescriptions\", \"SearchProperties\", \"SearchTextVersion\", \"Version\") "
        + "SELECT md5('t11f-steps-' || i)::uuid, "
        + "CASE WHEN i % 25 = 0 THEN '" + Caller + "' ELSE 'participant:steps-owner-' || (i % 40) END, "
        + "CASE WHEN i % 2 = 0 THEN 'sell' ELSE 'buy' END, "
        + "timestamptz '2025-01-01 00:00:00+00' + (i / 3) * interval '1 hour', NULL, CASE WHEN i % 20 = 7 THEN now() END, '[]', "
        + "CASE WHEN i % 10 = 1 THEN 1 ELSE 0 END, "
        + "(ARRAY['goods','vehicles','property','services','rentals','other'])[1 + i % 6], "
        + "(ARRAY['TX','CA'])[1 + i % 2], 'City ' || (i % 30), (10000 + i % 200)::text, "
        + "'Theme everyone' || CASE WHEN i % 2 = 0 THEN ' half' ELSE '' END || CASE WHEN i % 300 = 13 THEN ' seldom' ELSE '' END "
        + "|| CASE WHEN i <= " + Bygone + " THEN ' bygone' ELSE '' END, "
        + "'A description', 'color red', 0, 0 "
        + "FROM generate_series(1, " + Listings + ") AS g(i)",
        "INSERT INTO \"ArtifactValues\" (\"Id\", \"Amount\", \"Currency\", \"ArtifactId\") "
        + "SELECT md5('t11f-value-' || i)::uuid, i % 1000, 'USD', md5('t11f-steps-' || i)::uuid "
        + "FROM generate_series(1, " + Listings + ") AS g(i) WHERE i % 3 = 0",
        "INSERT INTO \"TimePeriods\" (\"Id\", \"Start\", \"End\", \"ArtifactId\") "
        + "SELECT md5('t11f-period-' || i)::uuid, timestamptz '2025-01-01 00:00:00+00' + (i / 3) * interval '1 hour', "
        + "timestamptz '2025-01-01 00:00:00+00' + (i / 3) * interval '1 hour' + interval '30 days', md5('t11f-steps-' || i)::uuid "
        + "FROM generate_series(1, " + Listings + ") AS g(i) WHERE i % 3 = 1",
        "VACUUM ANALYZE \"Artifacts\"",
        "ANALYZE \"ArtifactValues\"",
        "ANALYZE \"TimePeriods\"",
        "INSERT INTO \"Participants\" (\"Id\", \"Sub\", \"DisplayName\", \"CreatedAt\", \"IsActive\", \"DeletedAt\", \"Version\") "
        + "SELECT gen_random_uuid(), CASE WHEN i < 40 THEN 'participant:steps-owner-' || i WHEN i = 40 THEN '" + Caller + "' ELSE 'participant:steps-other-' || i END, "
        + "'Steps ' || i, now(), i % 200 <> 100, CASE WHEN i % 200 = 150 THEN now() END, 0 FROM generate_series(0, 1040) AS g(i)",
        "VACUUM ANALYZE \"Participants\"",
    ];

    public async Task InitializeAsync()
    {
        if (!ListingSearchDatabase.OnPostgres)
            return;

        _database = await ListingSearchDatabase.CreateAsync(Name);
        await using var connection = await OpenAsync();
        foreach (var sql in SeedStatements)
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

    public ListingSearchDatabase Database => _database ?? throw new InvalidOperationException("Not on PostgreSQL.");

    public static async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(Name));
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>The places a statement 2 returns, in its order.</summary>
    internal static async Task<IReadOnlyList<ListingSearchPlace>> RunAsync(ListingSearchStore.Statement statement)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(statement.Sql, connection);
        foreach (var (name, value) in statement.Parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
        var places = new List<ListingSearchPlace>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            places.Add(new ListingSearchPlace(0, reader.GetFieldValue<DateTimeOffset>(1), reader.GetGuid(0)));
        return places;
    }

    /// <summary>
    /// PostgreSQL's plan of a statement as JSON, its nodes flattened: with <paramref name="analyze"/>,
    /// as run, so that a node never run shows no loop. Planned with a full read switched off
    /// (spec §13.7, rule 4), as the plan harness plans.
    /// </summary>
    internal static async Task<IReadOnlyList<PlanNode>> PlanAsync(ListingSearchStore.Statement statement, bool analyze)
    {
        await using var connection = await OpenAsync();
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection))
            await off.ExecuteNonQueryAsync();
        var explain = analyze ? "EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF, SUMMARY OFF, FORMAT JSON) " : "EXPLAIN (COSTS OFF, FORMAT JSON) ";
        await using var command = new NpgsqlCommand(explain + statement.Sql, connection);
        foreach (var (name, value) in statement.Parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
        var json = (string)(await command.ExecuteScalarAsync())!;
        using var document = JsonDocument.Parse(json);
        var nodes = new List<PlanNode>();
        Flatten(document.RootElement[0].GetProperty("Plan"), [], nodes);
        return nodes;
    }

    private static void Flatten(JsonElement node, IReadOnlyList<string> within, List<PlanNode> nodes)
    {
        var subplan = node.TryGetProperty("Subplan Name", out var s) ? s.GetString() : null;
        var path = subplan is null ? within : within.Append(subplan).ToList();
        string? Text(string name) => node.TryGetProperty(name, out var v) ? v.ToString() : null;
        long? Number(string name) => node.TryGetProperty(name, out var v) ? v.GetInt64() : null;
        nodes.Add(new PlanNode(
            Text("Node Type")!, Text("Index Name"), Text("Index Cond") ?? Text("Recheck Cond"), Text("Filter"),
            Number("Actual Rows"), Number("Actual Loops"), nodes.Count, path));
        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
                Flatten(child, path, nodes);
        }
    }
}

/// <summary>
/// One node of a plan: its type, its index and its conditions, and, when run, its rows and
/// loops (0 loops: never run). <see cref="Within"/> names the common table expressions and
/// sub-plans it is part of, outermost first, for example <c>CTE Matched</c>.
/// </summary>
public sealed record PlanNode(
    string Type, string? Index, string? IndexCondition, string? Filter, long? Rows, long? Loops, int Position, IReadOnlyList<string> Within)
{
    public bool IsIn(string subplan) => Within.Contains(subplan);

    public override string ToString()
        => $"{string.Join('/', Within)}: {Type}{(Index is null ? "" : " on " + Index)}{(IndexCondition is null ? "" : " [" + IndexCondition + "]")} rows={Rows} loops={Loops}";
}

/// <summary>
/// T11-59 (spec §9.5 and §10.2, corrected after the speed proof): statement 2 newest first is,
/// on PostgreSQL, one statement in two steps. A word that the newest listings hold is answered
/// by the first step alone; a rare word, a word in no listing, a word held by old listings
/// only, and a common word under filters that leave no match are answered by the second step,
/// through the word index. Whatever the step, every page and every cursor is that of the
/// single statement of T11c and T11d, over whole walks, with ties. On SQLite nothing changes.
/// The PostgreSQL CI job runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchStepsTests : IClassFixture<ListingSearchStepsDatabase>
{
    private const string PostgresOnly = "Runs and plans the two steps of statement 2 on PostgreSQL; DB_HOST is not set.";

    private const string Recent = "CTE Recent";
    private const string Matched = "CTE Matched";

    private static readonly ListingSearchFilters NoMatch = new(State: "TX", Category: "vehicles");

    /// <summary>
    /// A time window whose matches lie just older than the newest <see cref="ListingSearchStepsDatabase.SmallK"/>
    /// listings: periods start at their listing's creation and last 30 days, so the window, which
    /// ends at the creation time of listing 990, meets every period of a listing created up to
    /// then, and none of the newest 210, which hold the newest 150 Active ones.
    /// </summary>
    private static readonly ListingSearchFilters JustOlderWindow =
        new(TimeFrom: new DateTimeOffset(2025, 1, 14, 0, 0, 0, TimeSpan.Zero), TimeTo: new DateTimeOffset(2025, 1, 14, 18, 0, 0, TimeSpan.Zero));

    private readonly ListingSearchStepsDatabase _steps;

    public ListingSearchStepsTests(ListingSearchStepsDatabase steps)
    {
        _steps = steps;
    }

    /// <summary>The searches walked: each kind of word search, and the common word under each filter.</summary>
    private static readonly (string Kind, string[] Words, ListingSearchLastWord LastWord, ListingSearchFilters? Filters)[] Searches =
    [
        ("a word every listing holds, as a start", ["everyone"], ListingSearchLastWord.Start, null),
        ("a word every listing holds, whole", ["everyone"], ListingSearchLastWord.Whole, null),
        ("a word half the listings hold", ["half"], ListingSearchLastWord.Start, null),
        ("two words", ["half", "everyone"], ListingSearchLastWord.Start, null),
        ("a rare word", ["seldom"], ListingSearchLastWord.Whole, null),
        ("a word held only by the oldest listings", ["bygone"], ListingSearchLastWord.Start, null),
        ("a word in no listing", ["nowhere"], ListingSearchLastWord.Start, null),
        ("an ignored word alone, as typed", ["the"], ListingSearchLastWord.StartAsTyped, null),
        ("a common word under filters with no match", ["everyone"], ListingSearchLastWord.Start, NoMatch),
        ("a common word, intent", ["everyone"], ListingSearchLastWord.Start, new ListingSearchFilters(Intent: "sell")),
        ("a common word, a state and a city", ["everyone"], ListingSearchLastWord.Start, new ListingSearchFilters(State: "CA", City: "city 5")),
        ("a common word, a ZIP", ["everyone"], ListingSearchLastWord.Start, new ListingSearchFilters(Zip: "10007")),
        ("a common word, a value range", ["everyone"], ListingSearchLastWord.Start, new ListingSearchFilters(ValueUnit: "USD", ValueMin: 10m, ValueMax: 500m)),
        ("a common word, a time window just older than the newest K", ["everyone"], ListingSearchLastWord.Start, JustOlderWindow),
        ("a rare word, a time window", ["seldom"], ListingSearchLastWord.Whole, JustOlderWindow),
        ("a common word, a value range and a time window", ["everyone"], ListingSearchLastWord.Start, JustOlderWindow with { ValueUnit = "USD", ValueMin = 10m }),
        ("a common word, a time window", ["everyone"], ListingSearchLastWord.Start,
            new ListingSearchFilters(TimeFrom: new DateTimeOffset(2025, 1, 20, 0, 0, 0, TimeSpan.Zero), TimeTo: new DateTimeOffset(2025, 1, 25, 0, 0, 0, TimeSpan.Zero))),
    ];

    private static ListingSearchPageQuery Query(string[] words, ListingSearchLastWord lastWord, ListingSearchFilters? filters, ListingSearchPlace? after = null, int take = 51)
        => new(ListingSearchStepsDatabase.Caller, words, ListingSearchOrder.Newest, after, take, lastWord, filters);

    // ---- (a) and (b): which step answers -------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_AWordTheNewestListingsHold_IsAnsweredByTheFirstStepAlone_TheSecondIsNeverRun()
    {
        foreach (var (words, lastWord) in new[] { (new[] { "everyone" }, ListingSearchLastWord.Start), (["half"], ListingSearchLastWord.Whole), (["the"], ListingSearchLastWord.StartAsTyped) })
        {
            var query = Query(words, lastWord, null);
            var single = await ListingSearchStepsDatabase.RunAsync(ListingSearchStore.BuildFind(query, postgres: true));

            // The statement the store sends, and one with a K that is a small share of the table.
            foreach (var statement in new[] { ListingSearchStore.BuildFindToSend(query, postgres: true), ListingSearchStore.BuildNewestFind(query, ListingSearchStepsDatabase.SmallK) })
            {
                var plan = await ListingSearchStepsDatabase.PlanAsync(statement, analyze: true);
                var text = $"{string.Join(' ', words)}:\n" + string.Join('\n', plan);

                // The second step is planned but never run; the first returned the whole page.
                Assert.True(plan.Any(n => n.IsIn(Matched)), text);
                Assert.True(plan.Where(n => n.IsIn(Matched)).All(n => n.Loops == 0), "The second step ran:\n" + text);
                Assert.Equal((long?)51, plan.First(n => n.IsIn(Recent)).Rows);
                Assert.Equal(single, await ListingSearchStepsDatabase.RunAsync(statement));
            }

            // With K a small share of the table, the first step walked index 2 and stopped at the page.
            var walked = await ListingSearchStepsDatabase.PlanAsync(ListingSearchStore.BuildNewestFind(query, ListingSearchStepsDatabase.SmallK), analyze: true);
            var walk = walked.Single(n => n.IsIn(Recent) && n.Index == ListingSearchRules.NewestIndex);
            Assert.Equal((long?)1, walk.Loops);
            Assert.True(walk.Rows < ListingSearchStepsDatabase.SmallK, string.Join('\n', walked));
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_ARareWord_AWordInNoListing_AnOldOnlyWord_AndACommonWordUnderFiltersWithNoMatch_AreAnsweredByTheSecondStep()
    {
        // Expected: how many listings each search finds. The oldest listings' word has more than
        // a page of matches, all old: the store's K, more than this table holds, reaches them, so
        // it is checked with the small K only, which does not.
        var both = new[] { ListingSearchStore.RecentListings, ListingSearchStepsDatabase.SmallK };
        var cases = new (string Kind, string[] Words, ListingSearchLastWord LastWord, ListingSearchFilters? Filters, int Expected, int[] Ks)[]
        {
            ("a rare word", ["seldom"], ListingSearchLastWord.Whole, null, 4, both),
            ("a word in no listing", ["nowhere"], ListingSearchLastWord.Start, null, 0, both),
            ("a word in no listing, whole", ["nowhere"], ListingSearchLastWord.Whole, null, 0, both),
            ("a word held only by the oldest listings", ["bygone"], ListingSearchLastWord.Start, null, 51, [ListingSearchStepsDatabase.SmallK]),
            ("a common word under filters with no match", ["everyone"], ListingSearchLastWord.Start, NoMatch, 0, both),
        };

        foreach (var (kind, words, lastWord, filters, expected, ks) in cases)
        {
            foreach (var recent in ks)
            {
                var query = Query(words, lastWord, filters);
                var statement = ListingSearchStore.BuildNewestFind(query, recent);
                var plan = await ListingSearchStepsDatabase.PlanAsync(statement, analyze: true);
                var text = $"{kind}, K={recent}:\n" + string.Join('\n', plan);

                // The first step did not fill its page, so the second ran, once.
                Assert.True(plan.First(n => n.IsIn(Recent)).Rows < 51, text);
                Assert.Equal((long?)1, plan.First(n => n.IsIn(Matched)).Loops);

                var single = await ListingSearchStepsDatabase.RunAsync(ListingSearchStore.BuildFind(query, postgres: true));
                var found = await ListingSearchStepsDatabase.RunAsync(statement);
                Assert.Equal(single, found);
                Assert.Equal(expected, found.Count);
            }
        }

        // The oldest listings' word: out of reach of a first step of an eighth of the table, which found none of it.
        var old = ListingSearchStore.BuildNewestFind(Query(["bygone"], ListingSearchLastWord.Start, null), ListingSearchStepsDatabase.SmallK);
        var oldPlan = await ListingSearchStepsDatabase.PlanAsync(old, analyze: true);
        Assert.Equal((long?)0, oldPlan.First(n => n.IsIn(Recent)).Rows);
        Assert.Equal(51, (await ListingSearchStepsDatabase.RunAsync(old)).Count);
    }

    // ---- (b): the same pages and cursors as the single statement, over whole walks ------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_EveryPageAndCursorOfAWholeWalk_IsThatOfTheSingleStatement_ForEachSearch_EachK_AndPageSize()
    {
        var walks = 0;
        var shapes = new HashSet<string>();
        foreach (var (kind, words, lastWord, filters) in Searches)
        {
            foreach (var limit in new[] { 7, 50 })
            {
                var take = limit + 1;
                var single = await WalkStatementAsync(after => ListingSearchStore.BuildFind(Query(words, lastWord, filters, after, take), postgres: true), limit);

                // K from the page's own size up: a first step that ends inside a tie of three, in
                // the middle of the data, and beyond all of it.
                foreach (var recent in new[] { take, take + 1, 64, 500, ListingSearchStore.RecentListings })
                {
                    var stepped = await WalkStatementAsync(after => ListingSearchStore.BuildNewestFind(Query(words, lastWord, filters, after, take), recent), limit);
                    Assert.True(single.SequenceEqual(stepped), $"{kind}, limit {limit}, K {recent}: the walks differ.");
                    walks++;
                }

                shapes.Add(single.Count > 1 ? "several pages" : "one page");
            }
        }

        // The walks are not vacuous: whole walks of several pages and of one. Page breaks inside
        // ties, and which step answers, are checked by the tests around this one.
        Assert.Equal(Searches.Length * 2 * 5, walks);
        Assert.Contains("several pages", shapes);
        Assert.Contains("one page", shapes);
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_TheStoreItself_WalksEachSearch_AsTheSingleStatementDoes()
    {
        foreach (var (kind, words, lastWord, filters) in Searches)
        {
            const int limit = 50;
            var single = await WalkStatementAsync(after => ListingSearchStore.BuildFind(Query(words, lastWord, filters, after, limit + 1), postgres: true), limit);
            var store = await WalkAsync(async after =>
            {
                await using var db = _steps.Database.Context();
                return await new ListingSearchStore(db).FindPageAsync(Query(words, lastWord, filters, after, limit + 1), CancellationToken.None);
            }, limit);
            Assert.True(single.SequenceEqual(store), $"{kind}: the store's walk differs from the single statement's.");
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_TheWalkOfACommonWord_HasPageBreaksInsideTies_AndTheOwnListingsAreNeverShown()
    {
        var pages = await WalkStatementAsync(after => ListingSearchStore.BuildNewestFind(Query(["everyone"], ListingSearchLastWord.Start, null, after, 8), 8), 7);
        var all = pages.SelectMany(p => p.Places).ToList();

        // Three listings at each time: some page ends inside a tie, and the next page goes on in it.
        Assert.Contains(pages.Zip(pages.Skip(1)), p => p.First.Places[^1].CreatedAt == p.Second.Places[0].CreatedAt);
        Assert.Equal(all.Count, all.Select(p => p.Id).Distinct().Count());

        // Every Active, not removed listing not of the caller, once, in newest order.
        await using var connection = await ListingSearchStepsDatabase.OpenAsync();
        await using var count = new NpgsqlCommand(
            $"SELECT count(*) FROM \"Artifacts\" WHERE {ListingSearchRules.ActiveCondition} AND \"OwnerParticipantId\" <> '{ListingSearchStepsDatabase.Caller}'", connection);
        Assert.Equal((long)(await count.ExecuteScalarAsync())!, all.Count);
        Assert.Equal(all.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id, GuidAsPostgresOrders.Instance).ToList(), all);
    }

    // ---- (c): the plans ---------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_TheFirstStep_WalksTheNewestIndexWithARowBound_FromTheCursorsPlace()
    {
        var place = new ListingSearchPlace(0, new DateTimeOffset(2025, 1, 10, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));
        foreach (var after in new[] { null, place })
        {
            // Planned with K a small share of the table, as the store's K is at scale: a row bound over the walk of index 2.
            var plan = await ListingSearchStepsDatabase.PlanAsync(ListingSearchStore.BuildNewestFind(Query(["nowhere"], ListingSearchLastWord.Start, null, after), ListingSearchStepsDatabase.SmallK), analyze: false);
            var text = string.Join('\n', plan);
            var walk = plan.Single(n => n.IsIn(Recent) && n.Index == ListingSearchRules.NewestIndex);
            Assert.Equal("Index Scan", walk.Type);
            // Directly above the walk, the row bound K, inside the first step.
            var bound = plan.Last(n => n.IsIn(Recent) && n.Position < walk.Position && n.Type == "Limit");
            Assert.True(plan.Where(n => n.Position > bound.Position && n.Position < walk.Position).All(n => n.Type == "Limit"), text);
            if (after is not null)
                Assert.Contains("CreatedAt", walk.IndexCondition, StringComparison.Ordinal);
            // The first step reads no other index of the listings.
            Assert.DoesNotContain(plan, n => n.IsIn(Recent) && n.Index is { } i && i.StartsWith("IX_Artifacts_", StringComparison.Ordinal) && i != ListingSearchRules.NewestIndex);
        }

        // Run with a small K: the walk returns at most K rows, whatever the word.
        foreach (var recent in new[] { 51, ListingSearchStepsDatabase.SmallK })
        {
            var run = await ListingSearchStepsDatabase.PlanAsync(ListingSearchStore.BuildNewestFind(Query(["nowhere"], ListingSearchLastWord.Start, null), recent), analyze: true);
            var walk = run.Single(n => n.IsIn(Recent) && n.Index == ListingSearchRules.NewestIndex);
            Assert.Equal((long?)recent, walk.Rows);
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_TheSecondStep_FindsTheMatchesThroughTheWordIndex_AndNeverWalksTheNewestOrder()
    {
        foreach (var (words, lastWord) in new[]
                 {
                     (new[] { "seldom" }, ListingSearchLastWord.Whole), (["nowhere"], ListingSearchLastWord.Start),
                     (["bygone"], ListingSearchLastWord.Start), (["half", "seldom"], ListingSearchLastWord.Start),
                 })
        {
            var place = new ListingSearchPlace(0, new DateTimeOffset(2025, 1, 10, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));
            foreach (var after in new[] { null, place })
            {
                var plan = await ListingSearchStepsDatabase.PlanAsync(ListingSearchStore.BuildNewestFind(Query(words, lastWord, null, after), ListingSearchStepsDatabase.SmallK), analyze: false);
                var text = $"{string.Join(' ', words)}:\n" + string.Join('\n', plan);
                var second = plan.Where(n => n.IsIn(Matched)).ToList();
                Assert.Contains(second, n => n.Type == "Bitmap Index Scan" && n.Index == ListingSearchRules.WordsIndex
                                             && n.IndexCondition!.Contains($"\"{ListingSearchRules.WordListColumn}\" @@", StringComparison.Ordinal));
                Assert.DoesNotContain(second, n => n.Index == ListingSearchRules.NewestIndex && n.Type != "Bitmap Index Scan");
                Assert.DoesNotContain(second, n => n.Type == "Limit");
                Assert.DoesNotContain(plan, n => n.Type == "Seq Scan");
                Assert.True(second.Count > 0, text);
            }
        }
    }

    // ---- A filter set that no index narrows: the single statement ---------------------------------

    [Fact]
    public void T11f_AValueRangeOrATimeWindowAlone_IsSentAsTheSingleStatement_AnyIndexedFilterAsTheTwoSteps()
    {
        var value = new ListingSearchFilters(ValueUnit: "USD", ValueMin: 10m, ValueMax: 500m);
        foreach (var filters in new[] { value, JustOlderWindow, new ListingSearchFilters(TimeTo: JustOlderWindow.TimeTo), JustOlderWindow with { ValueUnit = "USD" } })
        {
            Assert.True(ListingSearchStore.NoIndexNarrowsTheFilters(filters));
            var query = Query(["everyone"], ListingSearchLastWord.Start, filters);
            Assert.Equal(ListingSearchStore.BuildFind(query, postgres: true), ListingSearchStore.BuildFindToSend(query, postgres: true), StatementComparer.Instance);
        }

        // No filter, or any filter that an index of §9.6 narrows, with or without a value or a time: two steps.
        foreach (var filters in new ListingSearchFilters?[]
                 {
                     null, new(), new(Intent: "sell"), new(Category: "goods"), new(State: "TX"), new(State: "TX", City: "x"), new(Zip: "10007"),
                     value with { Intent = "sell" }, JustOlderWindow with { Category = "goods" }, JustOlderWindow with { Zip = "10007" },
                 })
        {
            Assert.False(ListingSearchStore.NoIndexNarrowsTheFilters(filters));
            var query = Query(["everyone"], ListingSearchLastWord.Start, filters);
            Assert.Equal(ListingSearchStore.BuildNewestFind(query), ListingSearchStore.BuildFindToSend(query, postgres: true), StatementComparer.Instance);
        }
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11f_ACommonWordWithAWindowJustOlderThanTheNewestK_IsSentAsTheSingleStatement_AndNoTableIsReadInFull()
    {
        var query = Query(["everyone"], ListingSearchLastWord.Start, JustOlderWindow);
        var sent = ListingSearchStore.BuildFindToSend(query, postgres: true);
        Assert.Equal(ListingSearchStore.BuildFind(query, postgres: true), sent, StatementComparer.Instance);
        var plan = await ListingSearchStepsDatabase.PlanAsync(sent, analyze: true);
        var text = string.Join('\n', plan);

        // No steps; the listings reached through index 2 or index 1 with its condition, never
        // read in full; each period found by its listing, never the periods read in full. On so
        // small a table PostgreSQL takes the word's matches and sorts them; at scale it walks
        // index 2 under the page's row limit (the proof's plan of F9; the review's 2 million).
        Assert.DoesNotContain(plan, n => n.Within.Any(w => w.StartsWith("CTE", StringComparison.Ordinal)));
        Assert.Contains(plan, n => n.Index == ListingSearchRules.NewestIndex || (n.Index == ListingSearchRules.WordsIndex && n.IndexCondition is not null));
        Assert.DoesNotContain(plan, n => n.Type == "Seq Scan" || n.Type == "Hash Join" || n.Type == "Hash Semi Join" || n.Type == "Hash Right Semi Join");
        Assert.Contains(plan, n => n.Index == "IX_TimePeriods_ArtifactId" && n.IndexCondition!.Contains("ArtifactId", StringComparison.Ordinal));
        Assert.True(plan[0].Rows == 51, text);

        // The matches lie just past the newest K: two steps would miss in step 1 and read all in step 2.
        var stepped = await ListingSearchStepsDatabase.PlanAsync(ListingSearchStore.BuildNewestFind(query, ListingSearchStepsDatabase.SmallK), analyze: true);
        Assert.Equal((long?)0, stepped.First(n => n.IsIn(Recent)).Rows);
        Assert.Equal(await ListingSearchStepsDatabase.RunAsync(sent), await ListingSearchStepsDatabase.RunAsync(ListingSearchStore.BuildNewestFind(query, ListingSearchStepsDatabase.SmallK)));
    }

    // ---- SQLite and best match: the single statement, as before --------------------------------------

    [Fact]
    public void T11f_OnSqlite_AndForBestMatch_TheSingleStatementIsSent_AndNewestFirstOnPostgres_TheTwoSteps()
    {
        var newest = Query(["lamp"], ListingSearchLastWord.Start, NoMatch);
        Assert.Equal(ListingSearchStore.BuildFind(newest, postgres: false), ListingSearchStore.BuildFindToSend(newest, postgres: false), StatementComparer.Instance);
        var best = newest with { Order = ListingSearchOrder.Best };
        Assert.Equal(ListingSearchStore.BuildFind(best, postgres: false), ListingSearchStore.BuildFindToSend(best, postgres: false), StatementComparer.Instance);
        Assert.Equal(ListingSearchStore.BuildFind(best, postgres: true), ListingSearchStore.BuildFindToSend(best, postgres: true), StatementComparer.Instance);

        var sent = ListingSearchStore.BuildFindToSend(newest, postgres: true);
        Assert.Equal(ListingSearchStore.BuildNewestFind(newest), sent, StatementComparer.Instance);
        Assert.Contains("\"Matched\" AS MATERIALIZED", sent.Sql, StringComparison.Ordinal);
        Assert.Contains(sent.Parameters, p => p.Key == "recent" && (int)p.Value == ListingSearchStore.RecentListings);

        // The page's size is a bound K can always fill; best match has no first step.
        Assert.Throws<ArgumentOutOfRangeException>(() => ListingSearchStore.BuildNewestFind(newest, recent: newest.Take - 1));
        Assert.Throws<ArgumentException>(() => ListingSearchStore.BuildNewestFind(best));
    }

    [Fact]
    public void T11f_TheTwoSteps_HoldNoTypedValue_EveryValueIsAParameter_AndTheyOnlyRead()
    {
        var markers = new ListingSearchFilters("intent-marker", "category-marker", "TX", "city-marker", "99999", "UNIT-MARKER", 12.5m, 99.5m,
            new DateTimeOffset(2031, 2, 3, 4, 5, 6, TimeSpan.Zero), new DateTimeOffset(2032, 2, 3, 4, 5, 6, TimeSpan.Zero));
        var place = new ListingSearchPlace(0, new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero), Guid.Parse("0d0d0d0d-1111-4222-8333-444455556666"));
        var statement = ListingSearchStore.BuildNewestFind(
            new ListingSearchPageQuery("participant:caller-marker", ["wordmarker", "secondmarker"], ListingSearchOrder.Newest, place, 51, ListingSearchLastWord.Start, markers));

        foreach (var marker in new[] { "caller-marker", "wordmarker", "secondmarker", "intent-marker", "category-marker", "city-marker", "99999", "UNIT-MARKER", "12.5", "99.5", "2031", "2032", "2030", "0d0d0d0d" })
            Assert.DoesNotContain(marker, statement.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("SELECT ", statement.Sql, StringComparison.Ordinal);
        foreach (var write in new[] { "INSERT ", "UPDATE ", "DELETE ", "BEGIN" })
            Assert.DoesNotContain(write, statement.Sql, StringComparison.Ordinal);
        // The page's size is the only LIMIT @take, three times, as the search's checks find statement 2 by it.
        Assert.Contains("LIMIT @take", statement.Sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT @recent", statement.Sql, StringComparison.Ordinal);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    /// <summary>One page of a walk: its places and the cursor that follows it, if any.</summary>
    private sealed record Page(IReadOnlyList<ListingSearchPlace> Places, ListingSearchPlace? Cursor)
    {
        public bool Equals(Page? other) => other is not null && Places.SequenceEqual(other.Places) && Cursor == other.Cursor;

        public override int GetHashCode() => Places.Count;
    }

    private static Task<IReadOnlyList<Page>> WalkStatementAsync(Func<ListingSearchPlace?, ListingSearchStore.Statement> statement, int limit)
        => WalkAsync(after => ListingSearchStepsDatabase.RunAsync(statement(after)), limit);

    /// <summary>
    /// A whole walk, as the search function makes it (spec §8.2): each find asks one more than
    /// the page; the page is the first <paramref name="limit"/>; when there was one more, the
    /// cursor is the page's last place and the next page starts after it.
    /// </summary>
    private static async Task<IReadOnlyList<Page>> WalkAsync(Func<ListingSearchPlace?, Task<IReadOnlyList<ListingSearchPlace>>> find, int limit)
    {
        var pages = new List<Page>();
        ListingSearchPlace? after = null;
        for (var n = 0; n < 2000; n++)
        {
            var found = await find(after);
            var page = found.Take(limit).ToList();
            var cursor = found.Count > limit ? page[^1] : null;
            pages.Add(new Page(page, cursor));
            if (cursor is null)
                return pages;
            after = cursor;
        }

        throw new InvalidOperationException("The walk did not end.");
    }

    private sealed class StatementComparer : IEqualityComparer<ListingSearchStore.Statement>
    {
        public static readonly StatementComparer Instance = new();

        public bool Equals(ListingSearchStore.Statement? x, ListingSearchStore.Statement? y)
            => x is not null && y is not null && x.Sql == y.Sql && x.Parameters.SequenceEqual(y.Parameters);

        public int GetHashCode(ListingSearchStore.Statement obj) => obj.Sql.GetHashCode(StringComparison.Ordinal);
    }

    /// <summary>The order PostgreSQL gives uuids: their sixteen bytes as written, first to last.</summary>
    private sealed class GuidAsPostgresOrders : IComparer<Guid>
    {
        public static readonly GuidAsPostgresOrders Instance = new();

        public int Compare(Guid x, Guid y) => string.CompareOrdinal(x.ToString("N"), y.ToString("N"));
    }
}
