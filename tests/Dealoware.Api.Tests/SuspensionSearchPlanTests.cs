using System.Globalization;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-11's harness: T11-42's listings in a database of its own, with their fifty owners as
/// participants, five of them suspended (one listing in ten), one removed, and other participants
/// around them.
/// </summary>
public class SuspensionPlanDatabase : ListingSearchPlanDatabase
{
    protected override string DatabaseName => "dealoware_ci_suspension_plan";

    /// <summary>Participants as the engine's rows are, one statement for each kind.</summary>
    protected static string Participants(string subs, string active, string deletedAt, int first, int last)
        => "INSERT INTO \"Participants\" (\"Id\", \"Sub\", \"DisplayName\", \"CreatedAt\", \"IsActive\", \"DeletedAt\", \"SuspensionReason\", \"SuspendedAt\", \"Version\") "
           + $"SELECT gen_random_uuid(), {subs}, 'Plan ' || i, now(), {active}, {deletedAt}, "
           + $"CASE WHEN {active} THEN NULL ELSE 'TEST reason' END, CASE WHEN {active} THEN NULL ELSE now() END, 0 "
           + string.Create(CultureInfo.InvariantCulture, $"FROM generate_series({first}, {last}) AS g(i)");

    protected override IReadOnlyList<string> MoreStatements =>
    [
        Participants("'participant:plan-owner-' || i", "i >= 5", "CASE WHEN i = 7 THEN now() END", 0, 49),
        Participants("'participant:plan-other-' || i", "TRUE", "NULL", 1, 5000),
        "VACUUM ANALYZE \"Participants\"",
    ];

    /// <summary>
    /// The statement run, as the engine runs it, with the planner's own choice of plan: the plan with
    /// how often each step ran (<c>EXPLAIN ANALYZE</c>).
    /// </summary>
    public async Task<IReadOnlyList<string>> AnalyzeAsync(string sql, IEnumerable<KeyValuePair<string, object>> parameters)
    {
        await using var connection = Open();
        await using var explain = new NpgsqlCommand("EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF, SUMMARY OFF) " + sql, connection);
        foreach (var (name, value) in parameters)
            explain.Parameters.Add(new NpgsqlParameter(name, value));
        var plan = new List<string>();
        await using var reader = await explain.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            plan.Add(reader.GetString(0));
        return plan;
    }
}

/// <summary>The same, with 200,000 more participants, half of them suspended and half removed.</summary>
public sealed class SuspensionManyNotShownPlanDatabase : SuspensionPlanDatabase
{
    public const int NotShown = 200_000;

    protected override string DatabaseName => "dealoware_ci_suspension_plan_many";

    protected override IReadOnlyList<string> MoreStatements =>
    [
        .. base.MoreStatements,
        Participants("'participant:plan-gone-' || i", "i % 2 = 0", "CASE WHEN i % 2 = 0 THEN now() END", 1, NotShown),
        "VACUUM ANALYZE \"Participants\"",
    ];
}

/// <summary>
/// T24-11 (E2.1, E6.7, task document 3.3), on PostgreSQL in CI: with owners who are not shown, every
/// kind of search still finds its listings through the listing indexes (T11-42's rule), and with
/// 200,000 suspended and removed participants no plan reads their list again and again: an owner is
/// looked up by its sub, or the list is read once.
/// </summary>
[Collection("WebAppTests")]
public sealed partial class SuspensionSearchPlanTests : IClassFixture<SuspensionPlanDatabase>, IClassFixture<SuspensionManyNotShownPlanDatabase>
{
    private const string PostgresOnly = "Reads PostgreSQL's plans of the search's statements; DB_HOST is not set.";

    private readonly SuspensionPlanDatabase _some;
    private readonly SuspensionManyNotShownPlanDatabase _many;

    public SuspensionSearchPlanTests(SuspensionPlanDatabase some, SuspensionManyNotShownPlanDatabase many)
    {
        _some = some;
        _many = many;
    }

    private static readonly ListingSearchPlace LaterPlace =
        new(0, new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero), Guid.Parse("80000000-0000-4000-8000-000000000000"));

    /// <summary>A word that every listing has, one that a hundredth have and one that one listing has; both orders, a first and a later page; with and without a filter.</summary>
    private static IEnumerable<(string Kind, ListingSearchPageQuery Query)> Searches()
    {
        foreach (var word in new[] { "item", "word7", "item17" })
            foreach (var order in new[] { ListingSearchOrder.Newest, ListingSearchOrder.Best })
                foreach (var after in new[] { null, LaterPlace })
                    foreach (var filters in new[] { null, new ListingSearchFilters { Category = "goods" } })
                        yield return (
                            $"{word}, {order}, {(after is null ? "first" : "later")} page{(filters is null ? string.Empty : ", a category")}",
                            new ListingSearchPageQuery(ListingSearchPlanDatabase.Caller, [word], order, after, Take: 51, ListingSearchLastWord.Start, filters));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T24_11_WithSuspendedAndRemovedOwners_EverySearchStillUsesTheListingIndexes_AndTheIndexOfThoseNotShown()
    {
        foreach (var (kind, query) in Searches())
        {
            var plan = await _some.PlanFindAsync(query);
            var text = $"{kind}:\n{string.Join('\n', plan)}";
            ListingSearchPlanDatabase.AssertNoFullRead(plan);
            Assert.True(plan.Any(l => l.Contains("IX_Artifacts_Search_", StringComparison.Ordinal)), text);
            // The owners not shown, by the index made for them.
            Assert.True(plan.Any(l => l.Contains("IX_Participants_NotShown", StringComparison.Ordinal)), text);
        }

        // The statement holds the rule: the listings of the six owners are not found.
        var find = ListingSearchStore.BuildFind(new ListingSearchPageQuery(
            ListingSearchPlanDatabase.Caller, ["item"], ListingSearchOrder.Newest, After: null, Take: 10_000), postgres: true);
        var rows = (await _some.AnalyzeAsync(find.Sql, find.Parameters)).Select(l => Rows().Match(l)).First(m => m.Success);
        Assert.Equal(
            await _some.CountAsync(
                "SELECT count(*) FROM \"Artifacts\" WHERE \"DeletedAt\" IS NULL AND \"Status\" = 0 AND substring(\"OwnerParticipantId\" FROM '[0-9]+$')::int NOT IN (0, 1, 2, 3, 4, 7)"),
            long.Parse(rows.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T24_11_With200000NotShown_NoPlanReadsTheirListAgainAndAgain()
    {
        Assert.Equal(
            SuspensionManyNotShownPlanDatabase.NotShown + 6,
            await _many.CountAsync("SELECT count(*) FROM \"Participants\" WHERE NOT \"IsActive\" OR \"DeletedAt\" IS NOT NULL"));

        foreach (var (kind, query) in Searches())
        {
            // As it is sent (T11f's two steps for newest first), and the single statement.
            foreach (var statement in new[] { ListingSearchStore.BuildFindToSend(query, postgres: true), ListingSearchStore.BuildFind(query, postgres: true) })
            {
                var plan = await _many.AnalyzeAsync(statement.Sql, statement.Parameters);
                AssertListNotReadAgain(kind, plan);
            }

            var planned = await _many.PlanFindAsync(query);
            ListingSearchPlanDatabase.AssertNoFullRead(planned);
            Assert.True(planned.Any(l => l.Contains("IX_Artifacts_Search_", StringComparison.Ordinal)), $"{kind}:\n{string.Join('\n', planned)}");
        }
    }

    /// <summary>
    /// Every read of the participants that ran more than once looked one owner up by its sub; a read
    /// of the whole list ran once, with nothing above it that goes over it again.
    /// </summary>
    private static void AssertListNotReadAgain(string kind, IReadOnlyList<string> plan)
    {
        var text = $"{kind}:\n{string.Join('\n', plan)}";
        Assert.DoesNotContain("Materialize", text, StringComparison.Ordinal);
        var reads = 0;
        for (var i = 0; i < plan.Count; i++)
        {
            if (!plan[i].Contains("on \"Participants\"", StringComparison.Ordinal))
                continue;
            reads++;
            if (plan[i].Contains("(never executed)", StringComparison.Ordinal))
                continue;
            var loops = Loops().Match(plan[i]);
            Assert.True(loops.Success, text);
            if (loops.Groups[1].Value == "1")
                continue;
            var condition = plan.Skip(i + 1).TakeWhile(l => !l.Contains("->", StringComparison.Ordinal)).FirstOrDefault(l => l.Contains("Index Cond:", StringComparison.Ordinal));
            Assert.True(condition?.Contains("\"Sub\"", StringComparison.Ordinal) == true, text);
        }

        Assert.True(reads > 0, text);
    }

    [GeneratedRegex(@"actual rows=([0-9]+)")]
    private static partial Regex Rows();

    [GeneratedRegex(@"loops=([0-9]+)")]
    private static partial Regex Loops();
}
