using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Dealoware.ExitRun;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19-04 (task document 2.1, 2.4 step 17): a run stopped by Ctrl+C, at any point, still cleans
/// up and ends its record "stopped" with exit code 1, never with an unhandled exception. And
/// (T19-03, T19-05) a record that cannot be written stops nothing: no request is sent again
/// because of it, and clean-up still runs.
/// </summary>
[Collection("WebAppTests")]
public sealed class ExitRunStopTests(IsolatedWebApplicationFactory factory, ITestOutputHelper output) : IDisposable
{
    private const string ReadSecret = "read-secret-0123456789abcdef";
    private const string WriteSecret = "write-secret-0123456789abcdef";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "t19-stop-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _keys = [];

    /// <summary>An engine whose run fails at step 2 (the profile update answers 500), after the three sign-ups.</summary>
    private StubEngine FailsAtStep2()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = signing.ExportParameters(false);
        var keySet = JsonSerializer.Serialize(new { keys = new[] { new { kty = "EC", crv = "P-256", alg = "ES256", use = "sig", kid = "k1", x = EventKeys.Base64Url(p.Q.X!), y = EventKeys.Base64Url(p.Q.Y!) } } });
        return new StubEngine
        {
            Otherwise = request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/health/ready") => StubEngine.Status(200, body: "{\"status\":\"ok\",\"version\":\"dev\"}"),
                ("GET", "/events/keys") => StubEngine.Status(200, body: keySet),
                ("POST", "/auth/register") => Registered(),
                ("PATCH", "/profile") => StubEngine.Status(500, body: "{}"),
                ("POST", "/auth/revoke") => StubEngine.Status(204, body: ""),
                ("GET", "/profile") => StubEngine.Status(401, body: ""),
                _ => StubEngine.Status(404, body: ""),
            },
        };
    }

    private HttpResponseMessage Registered()
    {
        var key = "dlw_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant() + "_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        lock (_keys)
            _keys.Add(key);
        return StubEngine.Status(201, body: JsonSerializer.Serialize(new { sub = "participant:" + Guid.NewGuid(), displayName = "x", apiKey = key }));
    }

    private static StubEngine Receiver() => new()
    {
        Otherwise = request => request.Headers.Authorization?.Parameter == ReadSecret
            ? StubEngine.Status(200, body: "{\"messages\":[],\"next\":null}")
            : new HttpResponseMessage(HttpStatusCode.NotFound),
    };

    private Task<int> RunAsync(StubEngine engine, IRunClock clock, StringWriter printed, CancellationToken cancellationToken, Action<ExitRunner>? setUp = null)
    {
        var env = new Dictionary<string, string> { [RunOptions.WriteSecretVariable] = WriteSecret, [RunOptions.ReadSecretVariable] = ReadSecret };
        return ExitRunCommand.RunAsync(
            ["--engine", "http://localhost", "--expect-version", "dev", "--receiver", "https://receiver.example.com", "--record", _folder],
            name => env.GetValueOrDefault(name), engine, Receiver(), printed, new RunSettings(), clock, cancellationToken, "abcd1234", setUp: setUp);
    }

    private JsonElement Record()
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "exit-run-abcd1234.json"))).RootElement.Clone();

    /// <summary>A clock whose waits are only counted, but whose wait in step 17 is where Ctrl+C is pressed.</summary>
    private sealed class StopInRevokeWait(CancellationTokenSource stop) : IRunClock
    {
        private readonly FakeClock _clock = new();

        public DateTimeOffset UtcNow => _clock.UtcNow;

        public Task DelayAsync(TimeSpan wait, CancellationToken cancellationToken)
        {
            if (wait == new RunSettings().RevokeWait)
            {
                stop.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return _clock.DelayAsync(wait, cancellationToken);
        }
    }

    [Fact]
    public async Task ACtrlCDuringStep17sWait_LeavesTheKeysRevoked_AndTheRecordEndsStopped()
    {
        using var stop = new CancellationTokenSource();
        var engine = FailsAtStep2();
        var printed = new StringWriter();

        var code = await RunAsync(engine, new StopInRevokeWait(stop), printed, stop.Token);

        Assert.Equal(ExitRunCommand.Failed, code);
        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(3, engine.Sent.Count(s => s.Method == "POST" && s.Path == "/auth/revoke"));
        Assert.DoesNotContain(engine.Sent, s => s.Method == "GET" && s.Path == "/profile");
        var record = Record();
        Assert.Equal("stopped", record.GetProperty("outcome").GetString());
        Assert.True(record.TryGetProperty("endedAt", out _));
        Assert.Contains(record.GetProperty("cleanup").EnumerateArray(), c => c.GetString()!.Contains("stopped during the wait", StringComparison.Ordinal));
        Assert.Contains("STOPPED", printed.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACtrlCDuringTheSignUps_StillRevokesEveryKeyMade_AndTheRecordEndsStopped()
    {
        using var stop = new CancellationTokenSource();
        var engine = FailsAtStep2();
        engine.OnSend = request =>
        {
            if (request.Method == HttpMethod.Patch)
                stop.Cancel();
        };

        var code = await RunAsync(engine, new FakeClock(), new StringWriter(), stop.Token);

        Assert.Equal(ExitRunCommand.Failed, code);
        Assert.Equal(3, _keys.Count);
        var revokes = engine.Sent.Where(s => s.Path == "/auth/revoke").ToList();
        Assert.Equal(3, revokes.Count);
        Assert.Equal(_keys.Order(), revokes.Select(r => JsonDocument.Parse(r.Body!).RootElement.GetProperty("apiKey").GetString()!).Order());
        var record = Record();
        Assert.Equal("stopped", record.GetProperty("outcome").GetString());
        var c02 = record.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "C02");
        Assert.Equal("failed", c02.GetProperty("result").GetString());
    }

    [Fact]
    public async Task ACtrlCInTheMainNegotiation_StillRemovesTheListingAndTheAddresses_AndRevokesTheKeys()
    {
        var run = await ExitRunInProcess.RunAsync(factory, stopWhen: r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/negotiations"
                                                                          && r.Headers.TryGetValues("Idempotency-Key", out var k) && k.Single().Contains("-9-", StringComparison.Ordinal));
        output.WriteLine(run.Output);

        Assert.Equal(ExitRunCommand.Failed, run.ExitCode);
        Assert.Equal("stopped", run.Record.GetProperty("outcome").GetString());
        var listing = run.Record.GetProperty("ids").GetProperty("listing").GetString();
        Assert.Contains(run.EngineRequests, r => r.Method == "DELETE" && r.Path == $"/artifacts/{listing}");
        Assert.Equal(3, run.EngineRequests.Count(r => r.Method == "DELETE" && r.Path.StartsWith("/callbacks/", StringComparison.Ordinal)));
        Assert.Equal(3, run.EngineRequests.Count(r => r.Method == "POST" && r.Path == "/auth/revoke"));
        Assert.Contains("STOPPED", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACtrlCJustAfterTheEngineMadeTheListing_CleanUpFindsItByName_RecordsAndRemovesIt()
    {
        var run = await ExitRunInProcess.RunAsync(factory, stopAfter: r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/artifacts");
        output.WriteLine(run.Output);

        Assert.Equal(ExitRunCommand.Failed, run.ExitCode);
        Assert.Equal("stopped", run.Record.GetProperty("outcome").GetString());
        var listing = run.Record.GetProperty("ids").GetProperty("listing").GetString();
        Assert.True(Guid.TryParse(listing, out _));
        Assert.Contains(run.EngineRequests, r => r.Method == "GET" && r.Path == "/artifacts");
        Assert.Contains(run.EngineRequests, r => r.Method == "DELETE" && r.Path == $"/artifacts/{listing}");
        Assert.Contains(run.Record.GetProperty("cleanup").EnumerateArray(), c => c.GetString()!.Contains("found by its name", StringComparison.Ordinal));
        Assert.Contains(run.Record.GetProperty("cleanup").EnumerateArray(), c => c.GetString()!.StartsWith("the listing's removal: 204", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACtrlCDuringASignUp_RecordsThatAnUnusedParticipantMayExist()
    {
        using var stop = new CancellationTokenSource();
        var engine = FailsAtStep2();
        engine.OnSend = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/auth/register")
                stop.Cancel();
        };

        var code = await RunAsync(engine, new FakeClock(), new StringWriter(), stop.Token);

        Assert.Equal(ExitRunCommand.Failed, code);
        Assert.Single(engine.Sent, s => s.Path == "/auth/register");
        var record = Record();
        Assert.Equal("stopped", record.GetProperty("outcome").GetString());
        Assert.Contains(record.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("TEST exit run abcd1234 seller", StringComparison.Ordinal)
                                                                          && n.GetString()!.Contains("may exist", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARecordThatCannotBeWrittenDuringTheSignUps_SendsNoSecondSignUp_AndCleanUpStillRuns()
    {
        var engine = FailsAtStep2();
        var failing = false;
        engine.OnSend = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/auth/register")
                failing = true;
            else if (request.Method == HttpMethod.Patch)
                failing = false;
        };
        var writes = 0;
        var printed = new StringWriter();

        var code = await RunAsync(engine, new FakeClock(), printed, CancellationToken.None, run => run.Record.Writer = (path, text) =>
        {
            if (failing)
                throw new IOException("The disk is full.");
            Interlocked.Increment(ref writes);
            File.WriteAllText(path, text);
        });

        Assert.Equal(ExitRunCommand.Failed, code);
        Assert.Equal(3, engine.Sent.Count(s => s.Path == "/auth/register"));
        Assert.Equal(3, engine.Sent.Count(s => s.Path == "/auth/revoke"));
        Assert.Single(printed.ToString().Split('\n'), line => line.Contains("record could not be written", StringComparison.Ordinal));
        Assert.True(writes > 0);
        var record = Record();
        Assert.Equal("failed", record.GetProperty("outcome").GetString());
        var c02 = record.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "C02");
        Assert.Equal(500, c02.GetProperty("status").GetInt32());
        Assert.DoesNotContain(record.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("may exist", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
