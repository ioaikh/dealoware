using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.ExitRun;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19 (T19-01, T19-05): the receiver's documented read API (task document 2.3, 5.4) over the T17
/// test receiver. The engine posts to <c>https://receiver.test/in/{write secret}/{run ID}/{role}</c>
/// through <see cref="TestReceiver"/>; the tool reads <c>GET /read/{run ID}/{role}</c> with the
/// read secret. Event delivery is off in the test process, so every read first runs the engine's
/// delivery pass until it has nothing more to send: the tool reads whenever it waits for messages.
/// </summary>
internal sealed class InProcessReceiverHandler(
    TestReceiver receiver,
    WebApplicationFactory<Program> host,
    string writeSecret,
    string readSecret) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<ReceivedRequest, DateTimeOffset> _arrivals = new(ReferenceEqualityComparer.Instance);

    public int Reads { get; private set; }

    public int Passes { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var segments = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        if (request.Method != HttpMethod.Get || segments.Length != 3 || segments[0] != "read")
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (request.Headers.Authorization is not { Scheme: "Bearer" } auth || auth.Parameter != readSecret)
            return new HttpResponseMessage(HttpStatusCode.NotFound);

        Reads++;
        for (var i = 0; i < 20; i++)
        {
            var pass = await DeliveryTestSupport.PassAsync(host);
            Passes++;
            if (pass.Expanded == 0 && pass.Sent == 0)
                break;
        }

        var path = $"/in/{writeSecret}/{segments[1]}/{segments[2]}";
        var messages = new List<object>();
        var stamp = DateTimeOffset.UtcNow;
        foreach (var received in receiver.Requests.Where(r => r.Method == "POST" && r.Path == path))
        {
            stamp = stamp.AddTicks(1);
            var at = _arrivals.GetOrAdd(received, stamp);
            messages.Add(new
            {
                receivedAt = at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", System.Globalization.CultureInfo.InvariantCulture),
                headers = received.Headers
                    .Where(h => h.Key.StartsWith("Dealoware-", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(h => h.Key, h => h.Value),
                body = Convert.ToBase64String(Encoding.UTF8.GetBytes(received.Body)),
            });
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { messages }), Encoding.UTF8, "application/json"),
        };
    }
}

/// <summary>A handler that keeps every request's Authorization header and body before passing it on.</summary>
internal sealed class WatchingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private readonly ConcurrentQueue<(string Method, string Path, string? Authorization, string? RequestKey, string? Body)> _requests = new();

    public IReadOnlyList<(string Method, string Path, string? Authorization, string? RequestKey, string? Body)> Requests => _requests.ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        _requests.Enqueue((request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.Parameter,
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? string.Join(",", keys) : null, body));
        return await base.SendAsync(request, cancellationToken);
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
    public static async Task<InProcessRun> RunAsync(IsolatedWebApplicationFactory factory)
    {
        await using var env = CallbackEnvironment.Start(factory);
        await DeliveryTestSupport.QuietAsync(env.Host);
        var writeSecret = NewSecret();
        var readSecret = NewSecret();
        var folder = Path.Combine(Path.GetTempPath(), "t19-exit-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var engine = new WatchingHandler(env.Host.Server.CreateHandler());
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
                CancellationToken.None);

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
                JsonDocument.Parse(json).RootElement.Clone());
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
