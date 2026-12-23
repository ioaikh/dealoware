using System.Globalization;
using System.Text;

namespace Dealoware.SearchProof;

/// <summary>Everything the record is made from: the output of each mode.</summary>
public sealed record ProofInputs(
    MakeResult Make,
    CountResult Counts,
    CursorsResult? Cursors,
    RunResult? Run,
    PlansResult? Plans,
    WritesResult? Writes,
    MachineResult? Machine);

/// <summary>
/// <c>report</c> (spec §13.8): the part of the verification record the proof gives, as Markdown
/// tables to copy into it. It holds every item of §13.8 that the modes measured, and nothing
/// private: no key, no participant's ID, no connection string, no host or user name. Before it
/// is written it is searched for each private value the tool knows; one found stops the report.
/// </summary>
public static class ProofRecord
{
    public const string LocalProofStatement =
        "This is a local proof, for one caller at a time, on one machine. The hosted check at this size joins the load test of "
        + "the growth step that reaches it (HLS X6); the peak with many callers at once is the load test's.";

    private static string Ms(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static string Pct(double share) => (share * 100).ToString("0.000", CultureInfo.InvariantCulture) + "%";

    public static string Build(ProofInputs inputs)
    {
        var (make, counts, cursors, run, plans, writes, machine) = inputs;
        var md = new StringBuilder();
        void Line(string text = "") => md.Append(text).Append('\n');

        Line("# T11 speed proof: the tool's output");
        Line();
        Line(LocalProofStatement);
        Line();

        // 1. The data.
        Line("## 1. The data (spec §13.3, T11-47)");
        Line();
        Line("| What | Value |");
        Line("|------|-------|");
        Line($"| Tool commit | {machine?.ToolCommit ?? "(machine mode not run)"} |");
        Line($"| Seed | {make.Seed} |");
        Line($"| Word lists (SHA-256) | {make.WordsFingerprint} |");
        Line($"| Listings asked for | {N(make.Listings)} |");
        Line("| Rows written | In the order of their creation times, one stream a table |");
        Line($"| Order on disk: correlation of creation time with the rows' place (1 is the same order) | {counts.CreationOrderCorrelation.ToString("0.0000", CultureInfo.InvariantCulture)} |");
        Line($"| Rows that PostgreSQL put after a newer one (free space of an earlier page) | {N(counts.ListingsOutOfCreationOrder)} |");
        Line($"| Catalog after the fill matches the migration | {(make.CatalogMatchesMigration ? "yes" : "**no**")} |");
        Line();
        Line("| Table | Rows |");
        Line("|-------|------|");
        foreach (var (table, rows) in counts.Rows)
            Line($"| {table} | {N(rows)} |");
        Line();
        var listings = counts.Rows.GetValueOrDefault("Artifacts");
        Line("| Status | Listings | Share |");
        Line("|--------|----------|-------|");
        foreach (var (status, n) in counts.Statuses.OrderByDescending(s => s.Value))
            Line($"| {status} | {N(n)} | {Pct(listings == 0 ? 0 : (double)n / listings)} |");
        Line();
        Line("| Category | Listings | Share |");
        Line("|----------|----------|-------|");
        foreach (var (category, n) in counts.Categories.OrderByDescending(s => s.Value))
            Line($"| {category} | {N(n)} | {Pct(listings == 0 ? 0 : (double)n / listings)} |");
        Line();
        Line("| Intent | Listings | Share |");
        Line("|--------|----------|-------|");
        foreach (var (intent, n) in counts.Intents.OrderByDescending(s => s.Value))
            Line($"| {intent} | {N(n)} | {Pct(listings == 0 ? 0 : (double)n / listings)} |");
        Line();
        Line("| Shape | Count |");
        Line("|-------|-------|");
        foreach (var (shape, n) in counts.Shapes)
            Line($"| {shape} | {N(n)} |");
        Line($"| Active listings | {N(counts.ActiveListings)} |");
        Line($"| The caller's listings / Active and holding every 10% word | {N(counts.CallerListings)} / {N(counts.CallerListingsActiveWithEvery10Word)} |");
        Line($"| N9: the three-letter start with the most matches / its Active matches | {counts.MostMatchedStart} / {N(counts.MostMatchedStartMatches)} |");
        Line($"| N16: `the` alone, as a start of a word / its Active matches | {N(counts.TheAloneMatches)} |");
        Line($"| Old-only words held by a listing of the last year (must be 0) | {N(counts.OldOnlyWordsOnNewListings)} |");
        Line($"| 10% words under N18's state and category, shown (must be 0) | {N(counts.Share10UnderVoid)} |");
        foreach (var f in counts.FewUnderFilter)
            Line($"| N19: `{f.Word}`, share of all listings / held older and newer than a year / shown under category {f.Category}, state {f.State}, city {f.City} (placed; 1 to 50) | {Pct(f.ShareOfAll)} / {N(f.OlderThanAYear)} and {N(f.Newer)} / {N(f.ShownUnderFilter)} ({f.Placed}) |");
        Line();
        Line("Every class word, with the Active listings it matches typed as the last word (a start of a word):");
        Line();
        Line("| Group | Word | Active matches | Share of Active |");
        Line("|-------|------|----------------|-----------------|");
        foreach (var w in counts.Words)
            Line($"| {w.Group} | {w.Word} | {N(w.ActiveMatches)} | {Pct(w.ShareOfActive)} |");
        Line();

        // 2. The machine.
        Line("## 2. The machine (spec §13.4)");
        Line();
        if (machine is null)
        {
            Line("(machine mode not run)");
        }
        else
        {
            Line("| What | Value |");
            Line("|------|-------|");
            Line($"| Processor | {machine.Processor}, {machine.LogicalProcessors} logical processors |");
            Line($"| Memory | {N(machine.MemoryBytes / (1024 * 1024))} MB |");
            Line($"| Operating system | {machine.OperatingSystem} |");
            Line($"| Disk | {machine.Disk} |");
            Line($"| Disk read after the cache was emptied (a direct read of the listing table's first file) | {machine.DiskRead} |");
            foreach (var (name, value) in machine.Container)
                Line($"| Container: {name} | {value} |");
            Line($"| Shared memory in the container | {machine.SharedMemory} |");
            Line($"| How the cache was emptied | {machine.CacheEmptied} |");
            Line($"| Engine commit | {machine.EngineCommit} |");
            Line($"| The engine's search settings (spec §10.2) | {machine.EngineSearchSettings} |");
            Line($"| PostgreSQL | {machine.PostgresVersion} |");
            Line();
            Line("| PostgreSQL setting | Value |");
            Line("|--------------------|-------|");
            foreach (var (name, value) in machine.PostgresSettings)
                Line($"| {name} | {value} |");
        }

        Line();

        // 3. The timed searches.
        Line("## 3. The timed searches (spec §13.5, §13.6, T11-48)");
        Line();
        if (run is null)
        {
            Line("(run mode not run)");
        }
        else
        {
            Line($"{run.Rounds} rounds, interleaved in one fixed mixed order, no warm-up; each call timed whole at the client, signed in with a key. "
                 + $"Run time {run.RunMinutes.ToString("0.0", CultureInfo.InvariantCulture)} minutes. Wrong answers: {N(run.WrongAnswers)}.");
            Line();
            Line($"The order of every round: {string.Join(", ", run.Order)}.");
            if (run.Priming is { } priming)
                Line($"Before round 1, one signed-in call refused before the database (`GET {SearchRunner.PrimePath}` with no `q`) took the engine process's first-request work: {priming.Status} in {Ms(priming.Milliseconds)} ms; it is in no search's times.");
            if (run.BeforeRun is { Length: > 0 } before)
                Line($"The engine's own start-up work (its search warm-up and refill pass): {before}");
            Line();
            Line("| # | Search | Parameters (first call) | Cold first call ms | Median ms | 95th percentile ms | Slowest ms | Failed calls | Refused at the time limit | Pass |");
            Line("|---|--------|-------------------------|-------------------:|----------:|-------------------:|-----------:|-------------:|--------------------------:|------|");
            foreach (var s in run.Searches)
            {
                var pass = s.Pass switch { true => "pass", false => "**FAIL**", null => "not judged" };
                Line($"| {s.Id} | {s.Description} | `{s.ExampleParameters}` | {Ms(s.FirstMs)} | {Ms(s.MedianMs)} | {Ms(s.P95Ms)} | {Ms(s.SlowestMs)} | {s.FailedCalls} | {s.TimeLimitRefusals} | {pass} |");
            }

            Line();
            var judged = run.Searches.Where(s => s.Judged).ToList();
            Line($"Judged searches passed: {judged.Count(s => s.Pass == true)} of {judged.Count}.");
            var faults = run.Calls.Where(c => !c.Right).Take(20).ToList();
            if (faults.Count > 0)
            {
                Line();
                Line("The first failed calls:");
                Line();
                foreach (var c in faults)
                    Line($"- {c.Search}, round {c.Round + 1}: {c.Fault ?? c.Error ?? "failed"}");
            }

            Line();
            Line("## 6. The time limit (spec §10.2, §13.6 rule 8)");
            Line();
            var t = run.TimeLimit;
            Line($"The slowest single newest-first call, cold calls included: {Ms(t.SlowestNewestMs)} ms ({t.SlowestNewestSearch}). "
                 + (t.Raised
                     ? $"2,000 ms is less than twice that call: the limit would be raised to {N(t.LimitMs)} ms" + (t.GoesToOwner ? ", above the ceiling of 5,000 ms, so the value goes to the owner." : ", by a change to the spec and the named number.")
                     : "2,000 ms is at least twice that call: the time limit stays 2,000 ms."));
        }

        if (cursors is not null && cursors.Cursors.Count > 0)
        {
            Line();
            Line("Pages timed with a cursor read before the run: "
                 + string.Join(", ", cursors.Cursors.GroupBy(c => c.Search).Select(g => $"{g.Key} page {string.Join("/", g.Select(c => c.Page).Distinct())}")) + ".");
            var refused = cursors.Cursors.Sum(c => c.Retries);
            if (refused > 0)
                Line($"Reading those cursors (not timed), {refused} page(s) were refused by the time limit and asked for again: "
                     + string.Join(", ", cursors.Cursors.Where(c => c.Retries > 0).GroupBy(c => c.Search).Select(g => $"{g.Key} {g.Sum(c => c.Retries)}")) + ". The cold step came after.");
        }

        Line();

        // 4. The plans.
        Line("## 4. The plans of statement 2 (spec §13.8 item 4)");
        Line();
        if (plans is null)
        {
            Line("(plans mode not run)");
        }
        else
        {
            foreach (var p in plans.Plans)
            {
                Line($"**{p.Search}** `{p.Parameters}`: {p.Statements} statement(s) sent; statement 2 ran in {Ms(p.ExecutionMs)} ms under EXPLAIN.");
                Line();
                Line("```");
                foreach (var l in p.Plan)
                    Line(l);
                Line("```");
                Line();
            }
        }

        // 5. Sizes and build times.
        Line("## 5. Sizes and build times (spec §13.8 item 5)");
        Line();
        Line("| What | Bytes |");
        Line("|------|------:|");
        foreach (var (name, bytes) in counts.Sizes)
            Line($"| {name} | {N(bytes)} |");
        Line();
        Line("| Step of the fill | Time |");
        Line("|------------------|-----:|");
        foreach (var step in make.Steps)
            Line($"| {step.Name} | {Duration(step.Milliseconds)} |");
        Line($"| The whole make | {Duration(make.FillMilliseconds)} |");
        Line();

        // 7. The writes.
        Line("## 7. The writes on the filled table (spec §13.8 item 7; no pass mark)");
        Line();
        if (writes is null)
        {
            Line("(writes mode not run)");
        }
        else
        {
            Line("| Write | Calls | Failed | First ms | Median ms | 95th percentile ms | Slowest ms |");
            Line("|-------|------:|-------:|---------:|----------:|-------------------:|-----------:|");
            foreach (var w in writes.Writes)
                Line($"| {w.Write} | {w.Calls} | {w.Failed} | {Ms(w.FirstMs)} | {Ms(w.MedianMs)} | {Ms(w.P95Ms)} | {Ms(w.SlowestMs)} |");
            Line();
            Line("The listing at the caps: " + string.Join("; ", writes.CapListingTexts.Select(p => $"{p.Key} {N(p.Value)}")) + ".");
        }

        Line();
        Line("## Notes on what was measured");
        Line();
        Line("- The indexes were built once by `CREATE INDEX` on the filled table, so they are packed, and the word index's list of pending entries is empty. A live table's indexes carry the slack and the pending entries of years of writes; the times here do not include them.");
        Line("- The engine runs its own search warm-up and refill pass when it starts (spec §9.4, §10.2); they are part of the engine, not of the proof. The tool makes no warm-up call of its own beyond the one call refused before the database (section 3).");
        Line("- The plans of section 4 were read after the timed run, so on a warm cache: their times and reads show the plan's shape, not a cold call.");
        Line("- A call refused at the time limit (422) is timed at about the limit: its time is a lower bound of what the search would have taken.");
        Line("- The refill's time is the whole pass for one stale listing: its round reads and its end counts as well as the listing's write.");
        Line();
        Line("## 8. What this proof is");
        Line();
        Line(LocalProofStatement);
        return md.ToString();
    }

    private static string Duration(long ms)
        => ms < 60_000 ? $"{ms.ToString("N0", CultureInfo.InvariantCulture)} ms" : TimeSpan.FromMilliseconds(ms).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);

    /// <summary>The private values of <paramref name="needles"/> that <paramref name="text"/> holds, ignoring case; none must be.</summary>
    public static IReadOnlyList<string> FindPrivate(string text, IEnumerable<string?> needles)
        => needles.Where(n => !string.IsNullOrWhiteSpace(n) && n!.Length >= 3)
            .Where(n => text.Contains(n!, StringComparison.OrdinalIgnoreCase))
            .Select(n => n!)
            .ToList();

    /// <summary>The values the record must never hold: the caller's key and ID, the connection's parts, the host and user names.</summary>
    public static IEnumerable<string?> PrivateValues(MakeResult make, string? rawKey, string? connectionString)
    {
        yield return rawKey;
        // Each part of the key between underscores, of 8 characters or more, alone.
        foreach (var part in (rawKey ?? "").Split('_').Where(p => p.Length >= 8))
            yield return part;
        yield return make.CallerSub;
        yield return make.CallerSub.Replace("participant:", "", StringComparison.Ordinal);
        yield return Environment.MachineName;
        yield return Environment.UserName;
        yield return "Password=";
        yield return "Username=";
        yield return "Host=";
        if (connectionString is not null)
        {
            var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
            yield return builder.Password;
            yield return builder.Host is "localhost" or "127.0.0.1" ? null : builder.Host;
            yield return builder.RootCertificate;
        }
    }

    /// <summary>Builds the record and writes it, unless it holds a private value.</summary>
    public static async Task<string> WriteAsync(ProofInputs inputs, ProofFiles files, string? connectionString)
    {
        var text = Build(inputs);
        var rawKey = files.Exists(ProofFiles.CallerKey) ? (await File.ReadAllTextAsync(files.PathOf(ProofFiles.CallerKey))).Trim() : null;
        var found = FindPrivate(text, PrivateValues(inputs.Make, rawKey, connectionString));
        if (found.Count > 0)
            throw new ProofException($"The record would hold {found.Count} private value(s); it was not written.");
        await File.WriteAllTextAsync(files.PathOf(ProofFiles.Record), text, new UTF8Encoding(false));
        return text;
    }
}
