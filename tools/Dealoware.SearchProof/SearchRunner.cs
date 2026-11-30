using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Dealoware.SearchProof;

/// <summary>One timed call and its verdict.</summary>
public sealed class CallResult
{
    public required string Search { get; init; }
    public required int Round { get; init; }

    /// <summary>The call's place in the whole run, from 0: the first call of each search is its cold one.</summary>
    public required int Sequence { get; init; }

    public required int Status { get; init; }

    /// <summary>The whole call at the client: from sending the request to the last byte of the answer.</summary>
    public required double Milliseconds { get; init; }

    public required int Results { get; init; }
    public required bool HasNextCursor { get; init; }
    public required List<Guid> Ids { get; init; }
    public string? Error { get; init; }
    public int? Expected { get; set; }
    public bool Right { get; set; }
    public string? Fault { get; set; }
}

/// <summary>What <c>run</c> wrote: every call, and the summary of each search.</summary>
public sealed record RunResult
{
    public required int Rounds { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required double RunMinutes { get; init; }
    public required List<string> Order { get; init; }
    public required List<SearchSummary> Searches { get; init; }
    public required TimeLimitCheck TimeLimit { get; init; }
    public required int WrongAnswers { get; init; }
    public required List<CallResult> Calls { get; init; }

    /// <summary>The one call made before round 1, not timed into any search (see <see cref="SearchRunner.PrimePath"/>).</summary>
    public PrimingCall? Priming { get; init; }

    /// <summary>What the script says of the engine before round 1: how long it waited for the engine's own start-up work.</summary>
    public string? BeforeRun { get; init; }
}

/// <summary>The call before round 1: its answer's status and its time.</summary>
public sealed record PrimingCall(int Status, double Milliseconds);

/// <summary>
/// The timed searches over HTTP (spec §13.5, §13.6): every call is a real call to the engine,
/// signed in with the caller's key, and timed whole at the client. <c>cursors</c> reads the
/// cursors of N14 and B3 once, before the run; <c>run</c> makes the interleaved rounds, with no
/// warm-up, then checks every answer.
/// </summary>
public sealed class SearchRunner : IDisposable
{
    /// <summary>How long one call may take at the client before it counts as failed.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(120);

    private readonly HttpClient _http;

    public SearchRunner(Uri engine, string rawKey)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
            MaxConnectionsPerServer = 1,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false
        };
        _http = new HttpClient(handler) { BaseAddress = engine, Timeout = CallTimeout };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", rawKey);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public void Dispose() => _http.Dispose();

    /// <summary>One call, timed from sending the request to the last byte of the answer.</summary>
    public async Task<(int Status, double Ms, byte[] Body, string? Error)> CallAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            watch.Stop();
            return ((int)response.StatusCode, watch.Elapsed.TotalMilliseconds, body, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            return (0, watch.Elapsed.TotalMilliseconds, [], ex.GetType().Name);
        }
    }

    /// <summary>The answer's results (their IDs) and whether it named a next page.</summary>
    public static (List<Guid> Ids, string? NextCursor) Read(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var ids = json.RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
        var next = json.RootElement.GetProperty("nextCursor");
        return (ids, next.ValueKind == JsonValueKind.String ? next.GetString() : null);
    }

    /// <summary>How many times a cursor page refused by the time limit is asked for again.</summary>
    private const int MostCursorRetries = 20;

    /// <summary>
    /// <c>cursors</c>: for N14 each 10% word walked to its 99th page newest first, for B3 each 0.4%
    /// word to its 19th page under best match; the cursor that page hands back asks for the page
    /// timed. Read before the database is stopped and its cache emptied. On a small data set a
    /// walk can end sooner; the cursor of the last page it reached is then used (none for a word
    /// with a single page), and the record names that page.
    /// </summary>
    public async Task<CursorsResult> ReadCursorsAsync(ProofSearches searches, TextWriter log, CancellationToken cancellationToken)
    {
        var cursors = new List<ProofCursor>();
        foreach (var (search, word, sort, page) in searches.CursorNeeds())
        {
            string? cursor = null;
            var pagesRead = 0;
            var retries = 0;
            for (var p = 1; p < page; p++)
            {
                var query = $"/search/artifacts?q={Uri.EscapeDataString(word)}" + (sort == "best" ? "&sort=best" : "")
                            + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
                // Reading a cursor is not timed. A page refused by the time limit (422) is asked for
                // again: each try leaves more of its rows in the cache, and the cache is emptied
                // before the run anyway (the cold step). The retries are written to the log.
                var (status, _, body, error) = await CallAsync(query, cancellationToken);
                for (var retry = 1; status == 422 && retry <= MostCursorRetries; retry++)
                {
                    retries++;
                    await log.WriteLineAsync($"{search}: page {p} refused by the time limit; asked again ({retry}).");
                    (status, _, body, error) = await CallAsync(query, cancellationToken);
                }
                if (status != 200)
                    throw new ProofException($"Reading the cursor of {search} failed: {(error ?? "status " + status)}.");
                var (_, next) = Read(body);
                if (next is null)
                    break;
                cursor = next;
                pagesRead = p;
            }

            // A word with a single page (only on a small data set): its first page is timed, with no cursor.
            cursors.Add(new ProofCursor(search, word, cursor ?? string.Empty, pagesRead + 1, pagesRead * ProofSearches.DefaultLimit, retries));
            await log.WriteLineAsync($"{search}: cursor of page {pagesRead + 1} read.");
        }

        return new CursorsResult(cursors);
    }

    /// <summary>
    /// The call made once before round 1: signed in, and refused before the database is asked,
    /// because <c>q</c> is left out (400). It takes on the engine process's own first-request work
    /// (the route, the sign-in path, the serializer), which would otherwise fall on the first timed
    /// call and could set the time limit; it reads no listing, so it warms no page of the data.
    /// </summary>
    public const string PrimePath = "/search/artifacts";

    /// <summary>Makes the call of <see cref="PrimePath"/>; it must answer 400.</summary>
    public async Task<PrimingCall> PrimeAsync(CancellationToken cancellationToken)
    {
        var (status, ms, _, _) = await CallAsync(PrimePath, cancellationToken);
        if (status != 400)
            throw new ProofException($"The call before round 1 answered {status}, not 400.");
        return new PrimingCall(status, Math.Round(ms, 3));
    }

    /// <summary>
    /// <c>run</c>: <paramref name="rounds"/> rounds; in each, every search once, in the fixed mixed
    /// order. No warm-up: the first call of each search is a cold one.
    /// </summary>
    public async Task<List<CallResult>> RunAsync(ProofSearches searches, int rounds, TextWriter log, CancellationToken cancellationToken)
    {
        var order = ProofSearches.RoundOrder();
        var calls = new List<CallResult>(rounds * order.Count);
        var sequence = 0;
        for (var round = 0; round < rounds; round++)
        {
            foreach (var id in order)
            {
                var call = searches.CallFor(id, round);
                var (status, ms, body, error) = await CallAsync(call.PathAndQuery(), cancellationToken);
                List<Guid> ids = [];
                var hasNext = false;
                if (status == 200)
                {
                    var (read, next) = Read(body);
                    ids = read;
                    hasNext = next is not null;
                }

                calls.Add(new CallResult
                {
                    Search = id,
                    Round = round,
                    Sequence = sequence++,
                    Status = status,
                    Milliseconds = Math.Round(ms, 3),
                    Results = ids.Count,
                    HasNextCursor = hasNext,
                    Ids = ids,
                    Error = error
                });
            }

            if ((round + 1) % 10 == 0 || round == 0)
                await log.WriteLineAsync($"Round {round + 1} of {rounds} done.");
        }

        return calls;
    }
}
