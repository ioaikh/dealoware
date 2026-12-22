using System.Net;
using System.Text;
using Dealoware.ExitRun;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19-03 (task document 2.6, 4): the tool's retries, against a stub engine. A 429 or a 503 waits
/// <c>Retry-After</c> (5 seconds when it is missing) and is sent again, at most three times, with
/// the same request key on a deal action; a <c>Retry-After</c> over 120 seconds fails the step
/// without waiting; each keyed request has its own key; no answer on a deal action sends the same
/// key again; no answer on another write reads back first; a lost sign-up is sent again only with
/// the possible unused participant recorded.
/// </summary>
public sealed class ExitRunRetryTests
{
    private readonly StubEngine _engine = new();
    private readonly FakeClock _clock = new();
    private readonly RunRecord _record = new(null, "abcd1234", new Withheld(), DateTimeOffset.UtcNow);

    private EngineClient Client(RunSettings? settings = null)
        => new(_engine, new Uri("http://localhost"), settings ?? new RunSettings(), _clock, _record);

    private static Call Deal(string key = "t19-abcd1234-7-1")
        => new(7, "C07", new Actor("buyer", "n", "c@example.com", "l@example.com") { Key = "dlw_test_key" }, "CreateNegotiation", HttpMethod.Post, "/negotiations")
        {
            Json = "{}",
            Kind = CallKind.DealAction,
            RequestKey = key,
        };

    [Fact]
    public async Task A429_WaitsItsRetryAfter_AndSendsAgainWithTheSameKey()
    {
        _engine.Answers.Enqueue(_ => StubEngine.Status(429, retryAfter: 7));
        _engine.Answers.Enqueue(_ => StubEngine.Status(201));
        using var client = Client();

        var answer = await client.SendAsync(Deal(), CancellationToken.None);

        Assert.Equal(201, answer.Status);
        Assert.Equal([TimeSpan.FromSeconds(7)], _clock.Waits);
        Assert.Equal(2, _engine.Sent.Count);
        Assert.All(_engine.Sent, s => Assert.Equal("t19-abcd1234-7-1", s.Key));
    }

    [Theory]
    [InlineData(503)]
    [InlineData(429)]
    public async Task WithoutRetryAfter_ItWaitsFiveSeconds(int status)
    {
        _engine.Answers.Enqueue(_ => StubEngine.Status(status));
        _engine.Answers.Enqueue(_ => StubEngine.Status(201));
        using var client = Client();

        Assert.Equal(201, (await client.SendAsync(Deal(), CancellationToken.None)).Status);
        Assert.Equal([TimeSpan.FromSeconds(5)], _clock.Waits);
    }

    [Fact]
    public async Task AtMostThreeResends_ThenTheStepFails()
    {
        for (var i = 0; i < 5; i++)
            _engine.Answers.Enqueue(_ => StubEngine.Status(503, retryAfter: 1));
        using var client = Client();

        var failure = await Assert.ThrowsAsync<StepFailure>(() => client.SendAsync(Deal(), CancellationToken.None));

        Assert.Equal("C07", failure.Check);
        Assert.Equal(503, failure.Status);
        Assert.Equal(4, _engine.Sent.Count);
        Assert.Equal(3, _clock.Waits.Count);
    }

    [Theory]
    [InlineData(121)]
    [InlineData(3600)]
    [InlineData(86400)]
    public async Task ARetryAfterOver120Seconds_FailsTheStepWithoutWaiting(int seconds)
    {
        // T17's hourly limits and T18's start limit name such waits.
        _engine.Answers.Enqueue(_ => StubEngine.Status(429, retryAfter: seconds,
            body: "{\"error\":\"start_limit\",\"message\":\"m\",\"retryAfterSeconds\":" + seconds + "}"));
        using var client = Client();

        var failure = await Assert.ThrowsAsync<StepFailure>(() => client.SendAsync(Deal(), CancellationToken.None));

        Assert.Contains("longer than the 120 s", failure.Reason);
        Assert.Single(_engine.Sent);
        Assert.Empty(_clock.Waits);
    }

    [Fact]
    public async Task ARetryAfterOfExactly120Seconds_IsWaited()
    {
        _engine.Answers.Enqueue(_ => StubEngine.Status(429, retryAfter: 120));
        _engine.Answers.Enqueue(_ => StubEngine.Status(200));
        using var client = Client();

        Assert.Equal(200, (await client.SendAsync(Deal(), CancellationToken.None)).Status);
        Assert.Equal([TimeSpan.FromSeconds(120)], _clock.Waits);
    }

    [Fact]
    public void EachKeyedRequestHasAKeyOfItsOwn()
    {
        using var run = NewRunner();
        Assert.Equal("t19-abcd1234-7-1", run.NewKey(7));
        Assert.Equal("t19-abcd1234-7-2", run.NewKey(7));
        Assert.Equal("t19-abcd1234-9-1", run.NewKey(9));
        Assert.Equal("t19-abcd1234-7-3", run.NewKey(7));
    }

    [Fact]
    public async Task NoAnswerOnADealAction_SendsTheSameKeyAgain_WithoutAWait()
    {
        _engine.Answers.Enqueue(_ => throw new HttpRequestException("lost"));
        _engine.Answers.Enqueue(_ => StubEngine.Status(201));
        using var client = Client();

        Assert.Equal(201, (await client.SendAsync(Deal(), CancellationToken.None)).Status);
        Assert.Equal(2, _engine.Sent.Count);
        Assert.All(_engine.Sent, s => Assert.Equal("t19-abcd1234-7-1", s.Key));
        Assert.Empty(_clock.Waits);
    }

    [Fact]
    public async Task ATimeOut_IsNoAnswer()
    {
        _engine.Answers.Enqueue(_ => throw new TaskCanceledException("time-out"));
        _engine.Answers.Enqueue(_ => StubEngine.Status(201));
        using var client = Client();

        Assert.Equal(201, (await client.SendAsync(Deal(), CancellationToken.None)).Status);
        Assert.Equal(2, _engine.Sent.Count);
    }

    [Fact]
    public async Task NoAnswerOnAnotherWrite_ReadsBackFirst_AndDoesNotSendAgainWhenItTookEffect()
    {
        _engine.Answers.Enqueue(_ => throw new HttpRequestException("lost"));
        using var client = Client();
        var readBacks = 0;
        var call = Write(_ =>
        {
            readBacks++;
            return Task.FromResult<Answer?>(new Answer(4, "seller", "CreateArtifact", 201, "{}", new Dictionary<string, string>(), null, fromReadBack: true));
        });

        var answer = await client.SendAsync(call, CancellationToken.None);

        Assert.True(answer.FromReadBack);
        Assert.Equal(1, readBacks);
        Assert.Single(_engine.Sent);
        Assert.Contains(_record.Notes, n => n.Contains("took effect", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoAnswerOnAnotherWrite_ThatDidNotTakeEffect_IsSentAgainAfterTheRead()
    {
        _engine.Answers.Enqueue(_ => throw new HttpRequestException("lost"));
        _engine.Answers.Enqueue(_ => StubEngine.Status(201));
        using var client = Client();
        var order = new List<string>();
        _engine.OnSend = _ => order.Add("send");
        var call = Write(_ =>
        {
            order.Add("read back");
            return Task.FromResult<Answer?>(null);
        });

        Assert.Equal(201, (await client.SendAsync(call, CancellationToken.None)).Status);
        Assert.Equal(["send", "read back", "send"], order);
    }

    [Fact]
    public async Task NoAnswerOnAWriteThatCannotBeReadBack_FailsWithoutSendingAgain()
    {
        _engine.Answers.Enqueue(_ => throw new HttpRequestException("lost"));
        _engine.Answers.Enqueue(_ => StubEngine.Status(200));
        using var client = Client();
        var call = Write(null);

        await Assert.ThrowsAsync<StepFailure>(() => client.SendAsync(call, CancellationToken.None));
        Assert.Single(_engine.Sent);
    }

    [Fact]
    public async Task ALostSignUp_IsSentAgain_OnlyWithThePossibleUnusedParticipantRecorded()
    {
        _engine.Answers.Enqueue(_ =>
        {
            Assert.Empty(_record.Notes);
            throw new HttpRequestException("lost");
        });
        _engine.Answers.Enqueue(_ =>
        {
            Assert.Contains(_record.Notes, n => n.Contains("TEST exit run abcd1234 seller", StringComparison.Ordinal) && n.Contains("may exist", StringComparison.Ordinal));
            return StubEngine.Status(201);
        });
        using var client = Client();
        var call = new Call(2, "C02", new Actor("seller", "TEST exit run abcd1234 seller", "c@example.com", "l@example.com"), "Register", HttpMethod.Post, "/auth/register")
        {
            Json = ExitRunner.Body(("displayName", "TEST exit run abcd1234 seller")),
            Kind = CallKind.SignUp,
        };

        Assert.Equal(201, (await client.SendAsync(call, CancellationToken.None)).Status);
        Assert.Equal(2, _engine.Sent.Count);
    }

    [Fact]
    public async Task NoAnswerOnARead_IsReadAgain_AtMostThreeTimes()
    {
        for (var i = 0; i < 5; i++)
            _engine.Answers.Enqueue(_ => throw new HttpRequestException("lost"));
        using var client = Client();
        var call = new Call(1, "C01", null, "HealthReady", HttpMethod.Get, "/health/ready") { Anonymous = true };

        await Assert.ThrowsAsync<StepFailure>(() => client.SendAsync(call, CancellationToken.None));
        Assert.Equal(4, _engine.Sent.Count);
    }

    [Fact]
    public async Task ARedirect_IsAnAnswer_NotFollowed()
    {
        _engine.Answers.Enqueue(_ =>
        {
            var moved = StubEngine.Status(302);
            moved.Headers.Location = new Uri("https://elsewhere.example.com/health/ready");
            return moved;
        });
        using var client = Client();
        var answer = await client.SendAsync(new Call(1, "C01", null, "HealthReady", HttpMethod.Get, "/health/ready") { Anonymous = true }, CancellationToken.None);
        Assert.Equal(302, answer.Status);
        Assert.Single(_engine.Sent);
        Assert.False(((SocketsHttpHandler)EngineClient.LiveHandler()).AllowAutoRedirect);
    }

    private static Call Write(Func<CancellationToken, Task<Answer?>>? readBack)
        => new(4, "C04", new Actor("seller", "n", "c@example.com", "l@example.com") { Key = "dlw_test_key" }, "CreateArtifact", HttpMethod.Post, "/artifacts")
        {
            Json = "{}",
            Kind = CallKind.Write,
            ReadBack = readBack,
        };

    [Fact]
    public async Task AnAnswerOverTwoMegabytes_FailsTheStep_AndIsNotSentAgain()
    {
        _engine.Answers.Enqueue(_ => StubEngine.Status(200, body: "\"" + new string('a', EngineClient.MaxAnswerBytes) + "\""));
        using var client = Client();

        var failure = await Assert.ThrowsAsync<StepFailure>(() => client.SendAsync(Deal(), CancellationToken.None));

        Assert.Contains("larger than 2 MB", failure.Reason, StringComparison.Ordinal);
        Assert.Single(_engine.Sent);
    }

    [Fact]
    public void TheLiveHandler_UsesNoProxy()
    {
        using var handler = (System.Net.Http.SocketsHttpHandler)EngineClient.LiveHandler();
        Assert.False(handler.UseProxy);
    }

    internal static ExitRunner NewRunner()
    {
        var options = new RunOptions(new Uri("http://localhost"), "dev", new Uri("https://receiver.example.com"), null, Path.GetTempPath(),
            "write-secret-0123456789", "read-secret-0123456789");
        return new ExitRunner(options, new RunSettings(), new FakeClock(), new StubEngine(), new StubEngine(), TextWriter.Null, "abcd1234", "zqabcdefghij");
    }
}

/// <summary>A scripted engine: each request takes the next answer; every request is kept.</summary>
internal sealed class StubEngine : HttpMessageHandler
{
    public Queue<Func<HttpRequestMessage, HttpResponseMessage>> Answers { get; } = new();

    public List<(string Method, string Path, string? Key, string? Body)> Sent { get; } = [];

    public Action<HttpRequestMessage>? OnSend { get; set; }

    /// <summary>The answer once the queue is empty; none: the stub throws.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage>? Otherwise { get; set; }

    public static HttpResponseMessage Status(int status, int? retryAfter = null, string body = "{}")
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (retryAfter is { } seconds)
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Add((request.Method.Method, request.RequestUri!.PathAndQuery, key, body));
        OnSend?.Invoke(request);
        if (Answers.Count > 0)
            return Answers.Dequeue()(request);
        if (Otherwise is not null)
            return Otherwise(request);
        throw new InvalidOperationException("The stub engine has no answer left for " + request.RequestUri);
    }
}

/// <summary>A clock whose waits are only counted: each moves the time on.</summary>
internal sealed class FakeClock : IRunClock
{
    public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    public List<TimeSpan> Waits { get; } = [];

    public Task DelayAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        Waits.Add(wait);
        UtcNow += wait;
        return Task.CompletedTask;
    }

    public void Move(TimeSpan by) => UtcNow += by;
}
