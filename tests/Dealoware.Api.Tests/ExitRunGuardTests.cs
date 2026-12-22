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
