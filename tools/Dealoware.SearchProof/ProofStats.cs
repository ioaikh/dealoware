namespace Dealoware.SearchProof;

/// <summary>The summary of one timed search over its calls (spec §13.8, item 3).</summary>
public sealed record SearchSummary
{
    public required string Id { get; init; }
    public required string Description { get; init; }
    public required bool Judged { get; init; }
    public required string Sort { get; init; }
    public required string ExampleParameters { get; init; }
    public required int Calls { get; init; }
    public required double FirstMs { get; init; }
    public required double MedianMs { get; init; }
    public required double P95Ms { get; init; }
    public required double SlowestMs { get; init; }
    public required int FailedCalls { get; init; }
    public required int TimeLimitRefusals { get; init; }

    /// <summary>True or false for a judged search; null for B4 to B6, which are recorded and not judged.</summary>
    public bool? Pass { get; init; }
}

/// <summary>The time limit as confirmed against the slowest newest-first call (spec §10.2, §13.6 rule 8).</summary>
public sealed record TimeLimitCheck(double SlowestNewestMs, string SlowestNewestSearch, int LimitMs, bool Raised, bool GoesToOwner);

/// <summary>The pass mark of spec §13.6 and the time limit of §10.2, as plain arithmetic.</summary>
public static class ProofStats
{
    /// <summary>The pass mark: each judged search's 95th percentile at or below 500 ms (spec §13.6, rule 4).</summary>
    public const double PassMarkMs = 500;

    /// <summary>The time limit to start with, and its ceiling (spec §10.2).</summary>
    public const int StartingLimitMs = 2_000;
    public const int CeilingMs = 5_000;
    public const int LimitStepMs = 500;

    /// <summary>
    /// The 95th percentile by nearest rank: the value at place ceil(0.95 n) in ascending order.
    /// For 200 calls that is the 190th, with ten slower above it (spec §13.6, rule 3).
    /// </summary>
    public static double Percentile95(IReadOnlyCollection<double> values)
    {
        if (values.Count == 0)
            throw new ArgumentException("No values.", nameof(values));
        var sorted = values.Order().ToList();
        var rank = (int)Math.Ceiling(0.95 * sorted.Count);
        return sorted[rank - 1];
    }

    public static double Median(IReadOnlyCollection<double> values)
    {
        if (values.Count == 0)
            throw new ArgumentException("No values.", nameof(values));
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>
    /// A judged search passes when its 95th percentile over all its calls, the cold first call
    /// among them, is at or below the pass mark, and every call had the right answer: a 422 or
    /// any wrong answer is a failed call (spec §13.6, rules 4 and 6). A fast search cannot make
    /// up for a slow one, so each is judged alone. Not judged: null.
    /// </summary>
    public static bool? Pass(bool judged, double p95Ms, int failedCalls)
        => judged ? p95Ms <= PassMarkMs && failedCalls == 0 : null;

    /// <summary>
    /// The time limit against the slowest single newest-first call (spec §10.2): it stays
    /// 2,000 ms if that is at least twice the slowest call; otherwise twice the call, rounded up
    /// to the next 500 ms. Above 5,000 ms the value goes to the owner.
    /// </summary>
    public static TimeLimitCheck TimeLimit(double slowestNewestMs, string search)
    {
        var twice = 2 * slowestNewestMs;
        if (StartingLimitMs >= twice)
            return new TimeLimitCheck(slowestNewestMs, search, StartingLimitMs, Raised: false, GoesToOwner: false);
        var raised = (int)Math.Ceiling(twice / LimitStepMs) * LimitStepMs;
        return new TimeLimitCheck(slowestNewestMs, search, raised, Raised: true, GoesToOwner: raised > CeilingMs);
    }

    /// <summary>The summary of one search from its calls, the first call being the cold one.</summary>
    public static SearchSummary Summarize(ProofSearch search, string example, IReadOnlyList<CallResult> calls)
    {
        var times = calls.Select(c => c.Milliseconds).ToList();
        var failed = calls.Count(c => !c.Right);
        var p95 = Percentile95(times);
        return new SearchSummary
        {
            Id = search.Id,
            Description = search.Description,
            Judged = search.Judged,
            Sort = search.Sort,
            ExampleParameters = example,
            Calls = calls.Count,
            FirstMs = calls.OrderBy(c => c.Sequence).First().Milliseconds,
            MedianMs = Median(times),
            P95Ms = p95,
            SlowestMs = times.Max(),
            FailedCalls = failed,
            TimeLimitRefusals = calls.Count(c => c.Status == 422),
            Pass = Pass(search.Judged, p95, failed)
        };
    }
}
