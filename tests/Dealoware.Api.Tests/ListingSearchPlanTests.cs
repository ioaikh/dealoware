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
public sealed class ListingSearchPlanDatabase : IAsyncLifetime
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

    public async Task InitializeAsync()
    {
        if (!ListingSearchDatabase.OnPostgres)
            return;

        _database = await ListingSearchDatabase.CreateAsync(Name);
        await using var connection = Open();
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

    /// <summary>
    /// The listings: every status and removal, one in ten not Active and one in twenty removed;
    /// fifty owners; every category; four states, forty cities, three hundred ZIPs; one hour apart;
    /// the texts in step with the version. A value in USD for two in three, a time period for one
    /// in three. Then the planner's statistics.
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
        "ANALYZE \"Artifacts\"",
        "ANALYZE \"ArtifactValues\"",
        "ANALYZE \"TimePeriods\"",
    ];

    private static NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(Name));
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
    /// No table that a search reads is read from end to end (§13.7, rule 2). A plan may walk
    /// index 2 with no word condition on it, as the statement stops at one page.
    /// </summary>
    public static void AssertNoFullRead(IReadOnlyList<string> plan)
    {
        foreach (var table in new[] { "Artifacts", "ArtifactValues", "TimePeriods" })
            Assert.DoesNotContain(plan, l => l.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal));
    }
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

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_42_ALaterPageNewestFirst_WalksIndex2_FromItsPlace_AndReadsNoTableInFull()
    {
        var place = new ListingSearchPlace(0, new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));
        var plan = await _plans.PlanFindAsync(new ListingSearchPageQuery(
            ListingSearchPlanDatabase.Caller, ["word7"], ListingSearchOrder.Newest, place, Take: 51));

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
            ListingSearchPlanDatabase.Caller, ["word7"], ListingSearchOrder.Newest, After: null, Take: 51));
        Assert.Contains(plan, l => l.Contains(ListingSearchRules.NewestIndex, StringComparison.Ordinal));
        ListingSearchPlanDatabase.AssertNoFullRead(plan);

        Assert.Equal(ListingSearchPlanDatabase.Listings, await _plans.CountAsync("SELECT count(*) FROM \"Artifacts\""));
        Assert.Equal(0, await _plans.CountAsync("SELECT count(*) FROM \"Artifacts\" WHERE " + ListingSearchRules.StaleCondition));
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
        foreach (var table in new[] { "Artifacts", "ArtifactValues", "TimePeriods" })
            Assert.False(plan.Any(l => l.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal)), "A full read: " + text);

        var searchIndexes = ListingSearchRules.Indexes.Where(i => i.Number <= 6).Select(i => i.Name).ToList();
        Assert.True(plan.Any(l => l.Contains("Scan", StringComparison.Ordinal) && searchIndexes.Any(i => l.Contains($"\"{i}\"", StringComparison.Ordinal))), "No index of §9.6: " + text);

        // A scan of an index with no condition on it reads that index from end to end; only
        // index 2 may be walked so, as the statement stops at one page.
        for (var i = 0; i < plan.Count; i++)
        {
            var line = plan[i];
            var indexScan = line.Contains("Index", StringComparison.Ordinal) && line.Contains(" using \"", StringComparison.Ordinal);
            var bitmapScan = line.Contains("Bitmap Index Scan on \"", StringComparison.Ordinal);
            if (!(indexScan || bitmapScan) || (indexScan && line.Contains($"\"{ListingSearchRules.NewestIndex}\"", StringComparison.Ordinal)))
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
    /// rule 4) and, for the planning only, with bitmap scans and hash and merge joins switched off
    /// as well. On a table of a few thousand rows PostgreSQL may rightly read a whole index into a
    /// bitmap and sort it, or join a filter's table whole, read from end to end through an index:
    /// full reads by another road, which switching off the plain full read does not prevent. At
    /// scale, with a page of 51, it walks the listings and looks each one up. Where no index fits,
    /// a read with no condition still shows, which the check above refuses.
    /// </summary>
    private static async Task<IReadOnlyList<string>> PlanFilteredAsync(ListingSearchPageQuery query)
    {
        var statement = ListingSearchStore.BuildFind(query, postgres: true);
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(ListingSearchPlanDatabase.Name));
        await connection.OpenAsync();
        foreach (var setting in new[] { "SET enable_seqscan = off", "SET enable_bitmapscan = off", "SET enable_hashjoin = off", "SET enable_mergejoin = off" })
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
                    ListingSearchPlanDatabase.Caller, ["word7"], ListingSearchOrder.Newest, after, Take: 51, Filters: filters));
                AssertFilteredPlan($"{name}, {page}", plan);
                if (index is not null)
                {
                    var at = plan.ToList().FindIndex(l => l.Contains($"Index Scan using \"{index}\"", StringComparison.Ordinal));
                    Assert.True(at >= 0, $"{name}, {page}: not on {index}:\n" + string.Join('\n', plan));
                    Assert.Contains("Index Cond:", plan[at + 1], StringComparison.Ordinal);
                    Assert.Contains(ListingSearchRules.Indexes.Single(x => x.Name == index).FirstColumn!, plan[at + 1], StringComparison.Ordinal);
                }
            }
        }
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
