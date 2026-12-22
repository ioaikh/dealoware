using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.ExitRun;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19 (T19-01, T19-05): a stand-in for the exit-run receiver over the T17 test receiver, with the
/// receiver's read API (task document 2.3; the receiver's runbook). The engine posts to
/// <c>https://receiver.test/in/{write secret}/{run ID}/{role}</c> through <see cref="TestReceiver"/>;
/// each arrival becomes an item with the receiver's <c>id</c> (<c>{13-digit ms}-{16 hex}</c>), and
/// the tool reads <c>GET /out/{run ID}?since=&amp;after=&amp;limit=</c> with the read secret, every
/// role together, in pages. Pages here hold at most <see cref="PageSize"/> items, fewer than the
/// tool asks for, as the real receiver's may (DynamoDB's 1 MB page), so the tool's paging is
/// exercised. Event delivery is off in the test process, so a first page first runs the engine's
/// delivery pass until it has nothing more to send: the tool reads whenever it waits for messages.
/// </summary>
internal sealed partial class InProcessReceiverHandler(
    TestReceiver receiver,
    WebApplicationFactory<Program> host,
    string writeSecret,
    string readSecret) : HttpMessageHandler
{
    public const int PageSize = 7;

    private static readonly string[] KeptHeaders = ["Dealoware-Message-Id", "Dealoware-Key-Id", "Dealoware-Signature"];

    private readonly HashSet<ReceivedRequest> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly List<Item> _items = [];
    private readonly Lock _gate = new();
    private long _lastMs;
    private long _counter;

    public int Reads { get; private set; }

    public int Pages { get; private set; }

    public int Passes { get; private set; }

    private sealed record Item(string Id, string RunId, string Role, long Ms, Dictionary<string, string?> Headers, byte[] Body);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var segments = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        if (request.Method != HttpMethod.Get || segments.Length != 2 || segments[0] != "out" || !RunIdForm().IsMatch(segments[1]))
            return NotFound();
        if (request.Headers.Authorization is not { Scheme: "Bearer" } auth || auth.Parameter != readSecret)
            return NotFound();

        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var since = query["since"] ?? "0";
        var limitText = query["limit"] ?? "50";
        var after = query["after"];
        if (!SinceForm().IsMatch(since) || !LimitForm().IsMatch(limitText) || (after is not null && !ItemIdForm().IsMatch(after)))
            return BadQuery();
        var limit = int.Parse(limitText, System.Globalization.CultureInfo.InvariantCulture);
        if (limit is < 1 or > 50)
            return BadQuery();

        Pages++;
        if (after is null)
        {
            Reads++;
            for (var i = 0; i < 20; i++)
            {
                var pass = await DeliveryTestSupport.PassAsync(host);
                Passes++;
                if (pass.Expanded == 0 && pass.Sent == 0)
                    break;
            }
        }

        List<Item> page;
        string? next;
        lock (_gate)
        {
            Take();
            var from = after ?? long.Parse(since, System.Globalization.CultureInfo.InvariantCulture).ToString("D13", System.Globalization.CultureInfo.InvariantCulture);
            var size = Math.Min(limit, PageSize);
            page = _items
                .Where(it => it.RunId == segments[1] && string.CompareOrdinal(it.Id, from) > 0)
                .OrderBy(it => it.Id, StringComparer.Ordinal)
                .Take(size)
                .ToList();
            // As DynamoDB: a full page names its last item, even when nothing more follows.
            next = page.Count == size ? page[^1].Id : null;
        }

        var answer = new
        {
            runId = segments[1],
            messages = page.Select(it => new
            {
                id = it.Id,
                role = it.Role,
                receivedAt = DateTimeOffset.FromUnixTimeMilliseconds(it.Ms).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
                receivedAtMs = it.Ms,
                headers = it.Headers,
                contentType = "application/json; charset=utf-8",
                size = it.Body.Length,
                bodyBase64 = Convert.ToBase64String(it.Body),
            }),
            next,
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(answer), Encoding.UTF8, "application/json"),
        };
    }

    /// <summary>Each new arrival at a write path with the write secret becomes an item, in arrival order.</summary>
    private void Take()
    {
        foreach (var received in receiver.Requests)
        {
            if (!_seen.Add(received))
                continue;
            var parts = received.Path.Trim('/').Split('/');
            if (received.Method != "POST" || parts.Length != 4 || parts[0] != "in" || parts[1] != writeSecret
                || !RunIdForm().IsMatch(parts[2]) || !RoleForm().IsMatch(parts[3]))
            {
                continue;
            }

            var ms = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _lastMs);
            _lastMs = ms;
            var id = ms.ToString("D13", System.Globalization.CultureInfo.InvariantCulture) + "-" + (++_counter).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
            var headers = KeptHeaders.ToDictionary(
                name => name,
                name => (string?)received.Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value);
            _items.Add(new Item(id, parts[2], parts[3], ms, headers, Encoding.UTF8.GetBytes(received.Body)));
        }
    }

    private static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, """{"error":"not_found"}""");

    private static HttpResponseMessage BadQuery() => Json(HttpStatusCode.BadRequest, """{"error":"bad_query"}""");

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9a-f]{8,32}$")]
    private static partial System.Text.RegularExpressions.Regex RunIdForm();

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")]
    private static partial System.Text.RegularExpressions.Regex RoleForm();

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9]{13}-[0-9a-f]{16}$")]
    private static partial System.Text.RegularExpressions.Regex ItemIdForm();

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9]{1,13}$")]
    private static partial System.Text.RegularExpressions.Regex SinceForm();

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9]{1,2}$")]
    private static partial System.Text.RegularExpressions.Regex LimitForm();
}

/// <summary>A handler that keeps every request's Authorization header and body before passing it on.</summary>
internal sealed class WatchingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private readonly ConcurrentQueue<(string Method, string Path, string? Authorization, string? RequestKey, string? Body)> _requests = new();

    public IReadOnlyList<(string Method, string Path, string? Authorization, string? RequestKey, string? Body)> Requests => _requests.ToArray();

    /// <summary>Called before each request goes on (the stop tests cancel the run here).</summary>
    public Action<HttpRequestMessage>? OnSend { get; set; }

    /// <summary>When it gives an answer, the engine is not asked: that answer is the engine's (a search that never finds, say).</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Instead { get; set; }

    /// <summary>Called after the engine answered; true throws the cancel, as a Ctrl+C that lands just after the engine committed.</summary>
    public Func<HttpRequestMessage, bool>? StopAfter { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        OnSend?.Invoke(request);
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(CancellationToken.None);
        _requests.Enqueue((request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.Parameter,
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? string.Join(",", keys) : null, body));
        if (Instead?.Invoke(request) is { } instead)
            return instead;
        var response = await base.SendAsync(request, cancellationToken);
        if (StopAfter?.Invoke(request) == true)
        {
            response.Dispose();
            throw new OperationCanceledException("Stopped just after the engine answered.");
        }

        return response;
    }
}

/// <summary>The result of one run of the tool in process.</summary>
internal sealed record InProcessRun(
    int ExitCode,
    string Output,
    string RecordJson,
    string RecordText,
    string WriteSecret,
    string ReadSecret,
    IReadOnlyList<string> Keys,
    IReadOnlyList<string> Codes,
    IReadOnlyList<string> Addresses,
    IReadOnlyList<(string Method, string Path, string? Authorization, string? RequestKey)> EngineRequests,
    int ReceiverReads,
    int ReceiverPages,
    JsonElement Record);

internal static class ExitRunInProcess
{
    /// <summary>The live run's waits, made short; the run's own limits (resends, the longest wait) as they are.</summary>
    public static readonly RunSettings Settings = new()
    {
        SearchEvery = TimeSpan.FromMilliseconds(100),
        SearchFor = TimeSpan.FromSeconds(20),
        ReceiverEvery = TimeSpan.FromMilliseconds(100),
        ChallengeWait = TimeSpan.FromSeconds(20),
        MessageWait = TimeSpan.FromSeconds(30),
        RevokeWait = TimeSpan.FromMilliseconds(200),
    };

    public static string NewSecret() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>The whole tool, as the command line runs it, against the engine in process and the local receiver.</summary>
    /// <param name="stopWhen">When given, the run is cancelled (as by Ctrl+C) just before the first engine request it matches.</param>
    /// <param name="stopAfter">When given, the run is cancelled just after the engine answered the first request it matches, and that answer is lost.</param>
    /// <param name="instead">When given, an answer that stands in for the engine's.</param>
    public static async Task<InProcessRun> RunAsync(
        IsolatedWebApplicationFactory factory,
        Func<HttpRequestMessage, bool>? stopWhen = null,
        Func<HttpRequestMessage, bool>? stopAfter = null,
        Func<HttpRequestMessage, HttpResponseMessage?>? instead = null)
    {
        using var stop = new CancellationTokenSource();
        await using var env = CallbackEnvironment.Start(factory);
        await DeliveryTestSupport.QuietAsync(env.Host);
        var writeSecret = NewSecret();
        var readSecret = NewSecret();
        var folder = Path.Combine(Path.GetTempPath(), "t19-exit-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var engine = new WatchingHandler(env.Host.Server.CreateHandler());
            if (stopWhen is not null)
            {
                engine.OnSend = request =>
                {
                    if (!stop.IsCancellationRequested && stopWhen(request))
                        stop.Cancel();
                };
            }

            if (stopAfter is not null)
            {
                engine.StopAfter = request =>
                {
                    if (stop.IsCancellationRequested || !stopAfter(request))
                        return false;
                    stop.Cancel();
                    return true;
                };
            }

            engine.Instead = instead;

            using var receiver = new InProcessReceiverHandler(env.Receiver, env.Host, writeSecret, readSecret);
            var version = Dealoware.Api.ReleaseVersion.Short;
            var output = new StringWriter();
            var environment = new Dictionary<string, string>
            {
                [RunOptions.WriteSecretVariable] = writeSecret,
                [RunOptions.ReadSecretVariable] = readSecret,
            };
            var code = await ExitRunCommand.RunAsync(
                ["--engine", "http://localhost", "--expect-version", version, "--receiver", "https://" + TestReceiver.Name,
                 "--owner-ok", "offline test T19-01", "--record", folder],
                name => environment.GetValueOrDefault(name),
                engine,
                receiver,
                output,
                Settings,
                SystemRunClock.Instance,
                stop.Token);

            var jsonPath = Directory.GetFiles(folder, "exit-run-*.json").Single();
            var json = await File.ReadAllTextAsync(jsonPath);
            var text = await File.ReadAllTextAsync(Path.ChangeExtension(jsonPath, ".txt"));
            var keys = engine.Requests.Select(r => r.Authorization).OfType<string>().Distinct().ToList();
            var codes = env.Receiver.Requests
                .Select(r => JsonDocument.Parse(r.Body).RootElement)
                .Where(b => b.TryGetProperty("code", out _))
                .Select(b => b.GetProperty("code").GetString()!)
                .ToList();
            var addresses = env.Receiver.Requests.Select(r => "https://" + TestReceiver.Name + r.Path).Distinct().ToList();
            return new InProcessRun(code, output.ToString(), json, text, writeSecret, readSecret, keys, codes, addresses,
                engine.Requests.Select(r => (r.Method, r.Path, r.Authorization, r.RequestKey)).ToList(),
                receiver.Reads,
                receiver.Pages,
                JsonDocument.Parse(json).RootElement.Clone());
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
