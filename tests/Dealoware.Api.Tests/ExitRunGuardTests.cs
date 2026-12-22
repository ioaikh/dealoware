using System.Text.Json;
using Dealoware.ExitRun;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19-04 (task document 2.1, 4): the live guard. For an engine that is not a local one, no
/// <c>--owner-ok</c> and nothing is sent at all; a version other than expected (or a health answer
/// that is not 200) and nothing is sent after the health read. The engines here are stubs: no
/// address is ever reached.
/// </summary>
public sealed class ExitRunGuardTests : IDisposable
{
    private const string Remote = "https://engine.example.com";

    private readonly StubEngine _engine = new();
    private readonly StubEngine _receiver = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "t19-guard-" + Guid.NewGuid().ToString("N"));
    private readonly StringWriter _output = new();

    private static readonly Dictionary<string, string> Secrets = new()
    {
        [RunOptions.WriteSecretVariable] = "write-secret-0123456789abcdef",
        [RunOptions.ReadSecretVariable] = "read-secret-0123456789abcdef",
    };

    private Task<int> RunAsync(string engine, string version, string? ownerOk, IReadOnlyDictionary<string, string>? environment = null)
    {
        var args = new List<string> { "--engine", engine, "--expect-version", version, "--receiver", "https://receiver.example.com", "--record", _folder };
        if (ownerOk is not null)
            args.AddRange(["--owner-ok", ownerOk]);
        var env = environment ?? Secrets;
        return ExitRunCommand.RunAsync(args, name => env.GetValueOrDefault(name), _engine, _receiver, _output, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234");
    }

    private static HttpResponseMessage Health(string version, int status = 200)
        => StubEngine.Status(status, body: JsonSerializer.Serialize(new { status = status == 200 ? "ok" : "unavailable", version }));

    [Fact]
    public async Task ARemoteEngineWithoutTheOwnersOk_SendsNothing()
    {
        Assert.Equal(ExitRunCommand.Refused, await RunAsync(Remote, "abc1234", ownerOk: null));
        Assert.Empty(_engine.Sent);
        Assert.Empty(_receiver.Sent);
        Assert.Contains("owner's recorded OK", _output.ToString());
        Assert.False(Directory.Exists(_folder));
    }

    [Theory]
    [InlineData("http://engine.example.com", "abc1234")]
    [InlineData(Remote, "dev")]
    [InlineData(Remote, "abc12345")]
    [InlineData(Remote, "ABC1234")]
    public async Task ARemoteEngine_OverHttp_OrWithoutAShortHash_SendsNothing(string engine, string version)
    {
        Assert.Equal(ExitRunCommand.Refused, await RunAsync(engine, version, ownerOk: "test OK"));
        Assert.Empty(_engine.Sent);
        Assert.Empty(_receiver.Sent);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("short", "read-secret-0123456789abcdef")]
    [InlineData("write-secret-0123456789abcdef", "write-secret-0123456789abcdef")]
    public async Task WithoutTheReceiversSecrets_NothingIsSent(string? write, string? read)
    {
        var env = new Dictionary<string, string>();
        if (write is not null)
            env[RunOptions.WriteSecretVariable] = write;
        if (read is not null)
            env[RunOptions.ReadSecretVariable] = read;
        Assert.Equal(ExitRunCommand.Refused, await RunAsync("http://localhost", "dev", null, env));
        Assert.Empty(_engine.Sent);
    }

    [Theory]
    [InlineData(Remote, "abc1234", "def5678", 200)]
    [InlineData(Remote, "abc1234", "abc1234", 503)]
    [InlineData("http://localhost:5000", "dev", "abc1234", 200)]
    [InlineData("http://127.0.0.1:5000", "abc1234", "dev", 200)]
    public async Task AnotherVersion_OrAHealthAnswerThatIsNot200_AndNothingIsSentAfterTheHealthRead(string engine, string expected, string answered, int status)
    {
        _engine.Answers.Enqueue(_ => Health(answered, status));
        _engine.Answers.Enqueue(_ => Health(answered, status));
        _engine.Answers.Enqueue(_ => Health(answered, status));
        _engine.Answers.Enqueue(_ => Health(answered, status));

        Assert.Equal(ExitRunCommand.Failed, await RunAsync(engine, expected, ownerOk: "test OK"));

        Assert.All(_engine.Sent, s => Assert.Equal("/health/ready", s.Path));
        Assert.Empty(_receiver.Sent);
        var record = Record();
        var c01 = record.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "C01");
        Assert.Equal("failed", c01.GetProperty("result").GetString());
        Assert.Equal("failed", record.GetProperty("outcome").GetString());
        Assert.Equal("test OK", record.GetProperty("ownerOk").GetString());
        Assert.Contains("Nothing was written", c01.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ARedirectOfTheHealthRead_IsNotFollowed_AndStopsTheRun()
    {
        _engine.Answers.Enqueue(_ =>
        {
            var moved = StubEngine.Status(302);
            moved.Headers.Location = new Uri("https://elsewhere.example.com/health/ready");
            return moved;
        });

        Assert.Equal(ExitRunCommand.Failed, await RunAsync(Remote, "abc1234", ownerOk: "test OK"));
        Assert.Single(_engine.Sent);
        Assert.Empty(_receiver.Sent);
    }

    [Fact]
    public async Task WithTheOwnersOkAndTheExpectedVersion_TheRunGoesOnToItsReads()
    {
        _engine.Answers.Enqueue(_ => Health("abc1234"));

        // The stub has nothing more to answer: the run stops in step 1, before any write.
        Assert.Equal(ExitRunCommand.Failed, await RunAsync(Remote, "abc1234", ownerOk: "OK given in the session of 21 December"));

        Assert.Equal(["/health/ready", "/events/keys"], _engine.Sent.Select(s => s.Path));
        Assert.All(_engine.Sent, s => Assert.Equal("GET", s.Method));
        Assert.Equal("abc1234", Record().GetProperty("engineVersion").GetString());
    }

    private static string KeySet()
    {
        using var signing = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var p = signing.ExportParameters(false);
        return JsonSerializer.Serialize(new { keys = new[] { new { kty = "EC", crv = "P-256", alg = "ES256", use = "sig", kid = "k1", x = EventKeys.Base64Url(p.Q.X!), y = EventKeys.Base64Url(p.Q.Y!) } } });
    }

    private void AssertNothingWritten(string reasonPart)
    {
        Assert.All(_engine.Sent, s => Assert.Equal("GET", s.Method));
        Assert.All(_receiver.Sent, s => Assert.Equal("GET", s.Method));
        Assert.DoesNotContain(_engine.Sent, s => s.Path.StartsWith("/auth/", StringComparison.Ordinal));
        var c01 = Record().GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "C01");
        Assert.Equal("failed", c01.GetProperty("result").GetString());
        Assert.Contains("Nothing was written", c01.GetProperty("reason").GetString());
        Assert.Contains(reasonPart, c01.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task NoES256KeyAtTheKeySet_StopsTheRunBeforeAnyWrite()
    {
        _engine.Otherwise = request => request.RequestUri!.AbsolutePath switch
        {
            "/health/ready" => Health("abc1234"),
            "/events/keys" => StubEngine.Status(200, body: """{"keys":[]}"""),
            _ => StubEngine.Status(500),
        };
        _receiver.Otherwise = _ => StubEngine.Status(200, body: """{"messages":[]}""");

        Assert.Equal(ExitRunCommand.Failed, await RunAsync(Remote, "abc1234", ownerOk: "test OK"));
        AssertNothingWritten("ES256");
        Assert.Empty(_receiver.Sent);
    }

    [Fact]
    public async Task AReceiverThatAnswersWithoutTheReadSecret_StopsTheRunBeforeAnyWrite()
    {
        var keys = KeySet();
        _engine.Otherwise = request => request.RequestUri!.AbsolutePath switch
        {
            "/health/ready" => Health("abc1234"),
            "/events/keys" => StubEngine.Status(200, body: keys),
            _ => StubEngine.Status(500),
        };
        // A receiver that gives the run's messages to anyone.
        _receiver.Otherwise = _ => StubEngine.Status(200, body: """{"messages":[],"next":null}""");

        Assert.Equal(ExitRunCommand.Failed, await RunAsync(Remote, "abc1234", ownerOk: "test OK"));
        AssertNothingWritten("not 404");
        Assert.Equal(2, _receiver.Sent.Count);
    }

    [Fact]
    public async Task AReceiverThatAlreadyHoldsMessagesForTheRun_StopsTheRunBeforeAnyWrite()
    {
        var keys = KeySet();
        _engine.Otherwise = request => request.RequestUri!.AbsolutePath switch
        {
            "/health/ready" => Health("abc1234"),
            "/events/keys" => StubEngine.Status(200, body: keys),
            _ => StubEngine.Status(500),
        };
        const string held = """{"runId":"abcd1234","messages":[{"id":"1766311200000-0000000000000001","role":"seller","receivedAt":"2026-12-21T10:00:00.000Z","receivedAtMs":1766311200000,"headers":{"Dealoware-Message-Id":null,"Dealoware-Key-Id":null,"Dealoware-Signature":null},"contentType":"application/json","size":2,"bodyBase64":"e30="}],"next":null}""";
        _receiver.Otherwise = request => request.Headers.Authorization is null
            ? StubEngine.Status(404, body: """{"error":"not_found"}""")
            : StubEngine.Status(200, body: held);

        Assert.Equal(ExitRunCommand.Failed, await RunAsync(Remote, "abc1234", ownerOk: "test OK"));
        AssertNothingWritten("already holds messages");
    }

    [Fact]
    public async Task ALocalEngineThatAnswersAReleasedVersion_NeedsTheOwnersOk()
    {
        _engine.Otherwise = _ => Health("abc1234");
        Assert.Equal(ExitRunCommand.Failed, await RunAsync("http://localhost:5000", "abc1234", ownerOk: null));
        Assert.Equal(["/health/ready"], _engine.Sent.Select(s => s.Path));
        Assert.Empty(_receiver.Sent);
        AssertNothingWritten("owner's recorded OK");
    }

    [Theory]
    [InlineData("https://engine.example.com", Remote)]
    [InlineData("https://hooks.dealoware.com", Remote)]
    [InlineData("https://dealoware.com", Remote)]
    [InlineData("https://localhost:7000", "http://localhost:5000")]
    public async Task AReceiverAtTheEnginesHostOrUnderDealowareCom_IsRefused(string receiver, string engine)
    {
        var args = new List<string> { "--engine", engine, "--expect-version", engine == Remote ? "abc1234" : "dev", "--receiver", receiver, "--record", _folder, "--owner-ok", "test OK" };
        Assert.Equal(ExitRunCommand.Refused, await ExitRunCommand.RunAsync(args, name => Secrets.GetValueOrDefault(name), _engine, _receiver, _output, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234"));
        Assert.Empty(_engine.Sent);
        Assert.Empty(_receiver.Sent);
    }

    [Fact]
    public async Task AnUnknownArgument_IsNotEchoed()
    {
        var args = new List<string> { "--engine", "http://localhost", "--expect-version", "dev", "--receiver", "https://receiver.example.com", "--record", _folder, "--secret-abc123xyz", "x" };
        Assert.Equal(ExitRunCommand.Refused, await ExitRunCommand.RunAsync(args, name => Secrets.GetValueOrDefault(name), _engine, _receiver, _output, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234"));
        Assert.DoesNotContain("abc123xyz", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("unknown argument", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARecordFolderInsideAGitWorkTree_IsRefused_AndNothingIsSent()
    {
        var tree = Path.Combine(Path.GetTempPath(), "t19-tree-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tree, ".git"));
        try
        {
            var inside = Path.Combine(tree, "exit-run-records");
            var args = new List<string> { "--engine", "http://localhost", "--expect-version", "dev", "--receiver", "https://receiver.example.com", "--record", inside };
            Assert.Equal(ExitRunCommand.Refused, await ExitRunCommand.RunAsync(args, name => Secrets.GetValueOrDefault(name), _engine, _receiver, _output, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234"));
            Assert.Empty(_engine.Sent);
            Assert.False(Directory.Exists(inside));
            Assert.Contains("git work tree", _output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tree, recursive: true);
        }
    }

    [Fact]
    public async Task ARecordFolderReachedThroughALinkIntoAGitWorkTree_IsRefused()
    {
        var root = Path.Combine(Path.GetTempPath(), "t19-link-" + Guid.NewGuid().ToString("N"));
        var tree = Path.Combine(root, "tree");
        Directory.CreateDirectory(Path.Combine(tree, ".git"));
        Directory.CreateDirectory(Path.Combine(tree, "inner"));
        var link = Path.Combine(root, "outside");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(link, Path.Combine(tree, "inner"));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                // Symbolic links need a privilege on Windows; CI's Linux runner has it.
                return;
            }

            // The path as written passes no .git folder; followed through the link, it is in the tree.
            var through = Path.Combine(link, "exit-run-records");
            Assert.Equal(Path.Combine(tree, "inner", "exit-run-records"), ExitRunCommand.Resolved(Path.GetFullPath(through)));
            var args = new List<string> { "--engine", "http://localhost", "--expect-version", "dev", "--receiver", "https://receiver.example.com", "--record", through };
            Assert.Equal(ExitRunCommand.Refused, await ExitRunCommand.RunAsync(args, name => Secrets.GetValueOrDefault(name), _engine, _receiver, _output, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234"));
            Assert.Empty(_engine.Sent);
            Assert.Contains("git work tree", _output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ARecordFolderThatCannotBeMade_IsRefused_AndNothingIsSent()
    {
        var file = Path.Combine(Path.GetTempPath(), "t19-file-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, "not a folder");
        try
        {
            var args = new List<string> { "--engine", "http://localhost", "--expect-version", "dev", "--receiver", "https://receiver.example.com", "--record", file };
            Assert.Equal(ExitRunCommand.Refused, await ExitRunCommand.RunAsync(args, name => Secrets.GetValueOrDefault(name), _engine, _receiver, _output, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234"));
            Assert.Empty(_engine.Sent);
            Assert.Contains("cannot be made", _output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("http://localhost", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("http://[::1]:8080", true)]
    [InlineData("https://api.example.com", false)]
    [InlineData("https://localhost.example.com", false)]
    [InlineData("https://10.0.0.1", false)]
    public void WhatIsLocal(string engine, bool local)
        => Assert.Equal(local, LiveGuard.IsLocal(new Uri(engine)));

    private JsonElement Record()
        => JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(_folder, "exit-run-*.json").Single())).RootElement.Clone();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
