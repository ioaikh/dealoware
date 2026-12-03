using System.Data.Common;
using System.Globalization;
using Dealoware.Application.Search;
using Dealoware.Infrastructure;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Dealoware.SearchProof;

/// <summary>One search's plan (spec §13.8, item 4).</summary>
public sealed record SearchPlan
{
    public required string Search { get; init; }
    public required string Parameters { get; init; }
    public required int Statements { get; init; }
    public required string Statement2 { get; init; }
    public required List<string> Plan { get; init; }
    public required double ExecutionMs { get; init; }
}

/// <summary>What <c>plans</c> wrote.</summary>
public sealed record PlansResult(List<SearchPlan> Plans);

/// <summary>
/// <c>plans</c> (spec §13.8, item 4): for each timed search, PostgreSQL's plan of its statement 2
/// as run on the full data, with the time and the reads it reports. The statement is the one the
/// engine itself sends: the engine's one search function is called in this process, with the
/// parameters of the search's first call, and the statements it sends are caught on their way
/// to the database. Its statement 2 (the find: the one ordered by creation time) is then run
/// again under <c>EXPLAIN (ANALYZE, BUFFERS)</c> with the same parameters. So the tool depends on
/// the public search call and its parameters only, not on how the statement is built.
/// <para>
/// T11h: each <c>EXPLAIN</c> runs as the engine runs the statement, inside a transaction that
/// begins with the engine's own settings text, <see cref="ListingSearchStore.SearchSettingsSql"/>
/// at the <c>work_mem</c> the proof gives the engine (<c>--work-mem</c>, 32 by default): the
/// one source, so the plans recorded are the engine's (no JIT, no parallel workers).
/// </para>
/// </summary>
public static class PlanCapture
{
    /// <summary>The caller's ID is a made-up participant's, but the plans name it only as this.</summary>
    public const string CallerMark = "<caller>";

    /// <summary>The <c>work_mem</c>, in MB, proof.sh gives the engine it starts, unless told otherwise.</summary>
    public const int ProofWorkMemMegabytes = 32;

    public static async Task<PlansResult> CaptureAsync(
        ProofDatabase database, MakeResult made, ProofSearches searches, ProofFiles files, TextWriter log, CancellationToken cancellationToken,
        int workMemMegabytes = ProofWorkMemMegabytes)
    {
        var settings = ListingSearchStore.SearchSettingsSql(workMemMegabytes);
        var capture = new StatementCapture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(new ListingSearchOptions { Places = 1, WorkMemMegabytes = workMemMegabytes });
        services.AddInfrastructure(database.ConnectionString, _ => null, strictNonDevelopment: false);
        services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(capture));
        // Long enough for best match on a common word to finish: only its statements are wanted here.
        services.AddSingleton(new ListingSearchTimeLimit(TimeSpan.FromMinutes(10)));
        services.AddScoped<ListingSearch>();
        await using var provider = services.BuildServiceProvider();

        var plans = new List<SearchPlan>();
        foreach (var search in ProofSearches.All)
        {
            var call = searches.CallFor(search.Id, round: 0);
            capture.Clear();
            await using (var scope = provider.CreateAsyncScope())
            {
                var listingSearch = scope.ServiceProvider.GetRequiredService<ListingSearch>();
                await listingSearch.SearchAsync(made.CallerSub, RequestOf(call), cancellationToken);
            }

            var statements = capture.Statements;
            var find = statements.FirstOrDefault(s => s.Sql.Contains("\"CreatedAt\" DESC", StringComparison.Ordinal));
            if (find.Sql is null)
            {
                plans.Add(new SearchPlan
                {
                    Search = search.Id,
                    Parameters = Describe(call),
                    Statements = statements.Count,
                    Statement2 = "(none sent: the search has nothing to search by)",
                    Plan = [],
                    ExecutionMs = 0
                });
                continue;
            }

            List<string> lines;
            await using (var connection = await database.OpenAsync(cancellationToken))
                lines = await ExplainUnderSearchSettingsAsync(connection, settings, find.Sql, find.Parameters, cancellationToken);
            var execution = lines.Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Execution Time:", StringComparison.Ordinal));
            plans.Add(new SearchPlan
            {
                Search = search.Id,
                Parameters = Describe(call),
                Statements = statements.Count,
                Statement2 = find.Sql,
                Plan = lines.Select(l => l.Replace(made.CallerSub, CallerMark, StringComparison.Ordinal)).ToList(),
                ExecutionMs = execution is null
                    ? 0
                    : double.Parse(execution["Execution Time:".Length..].Replace("ms", "", StringComparison.Ordinal).Trim(), CultureInfo.InvariantCulture)
            });
            await log.WriteLineAsync($"{search.Id}: plan read ({execution ?? "no time"}).");
        }

        var result = new PlansResult(plans);
        await files.WriteAsync(ProofFiles.Plans, result);
        return result;
    }

    /// <summary>The parameters of a call as the record shows them: the cursor's value is left out.</summary>
    public static string Describe(SearchCall call)
        => string.Join("&", call.Parameters.Select(p => p.Key == "cursor" ? "cursor=(page " + (call.Offset / ProofSearches.DefaultLimit + 1) + ")" : p.Key + "=" + p.Value));

    public static ListingSearchRequest RequestOf(SearchCall call)
    {
        string? V(string name) => call.Has(name) ? call.Value(name) : null;
        return new ListingSearchRequest(
            Q: V("q"),
            Limit: call.Has("limit") ? int.Parse(call.Value("limit"), CultureInfo.InvariantCulture) : null,
            Sort: V("sort"),
            Cursor: V("cursor"),
            Intent: V("intent"),
            Category: V("category"),
            State: V("state"),
            City: V("city"),
            Zip: V("zip"),
            ValueUnit: V("valueUnit"),
            ValueMin: V("valueMin"),
            ValueMax: V("valueMax"),
            TimeFrom: V("timeFrom"),
            TimeTo: V("timeTo"));
    }

    /// <summary>
    /// <c>EXPLAIN (ANALYZE, BUFFERS)</c> of <paramref name="sql"/> as the engine runs it: in a
    /// transaction at read committed whose first command is <paramref name="settings"/>, the
    /// engine's settings text, ended by a rollback, so the connection keeps none of it.
    /// </summary>
    public static async Task<List<string>> ExplainUnderSearchSettingsAsync(
        NpgsqlConnection connection, string settings, string sql, IReadOnlyList<NpgsqlParameter> parameters, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        await using (var set = new NpgsqlCommand(settings, connection, transaction))
            await set.ExecuteNonQueryAsync(cancellationToken);
        await using var explain = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql, connection, transaction) { CommandTimeout = 0 };
        foreach (var p in parameters)
            explain.Parameters.Add(p.Clone());
        var lines = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                lines.Add(reader.GetString(0));
        }

        await transaction.RollbackAsync(cancellationToken);
        return lines;
    }

    /// <summary>Keeps the text and a copy of the parameters of every statement the search sends.</summary>
    private sealed class StatementCapture : DbCommandInterceptor
    {
        private readonly List<(string Sql, IReadOnlyList<NpgsqlParameter> Parameters)> _statements = [];

        public IReadOnlyList<(string Sql, IReadOnlyList<NpgsqlParameter> Parameters)> Statements
        {
            get { lock (_statements) return _statements.ToList(); }
        }

        public void Clear()
        {
            lock (_statements) _statements.Clear();
        }

        private void Keep(DbCommand command)
        {
            var parameters = command.Parameters.OfType<NpgsqlParameter>().Select(p => p.Clone()).ToList();
            lock (_statements) _statements.Add((command.CommandText, parameters));
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Keep(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Keep(command);
            return ValueTask.FromResult(result);
        }
    }
}
