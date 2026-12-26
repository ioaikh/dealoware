using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.FieldChecks;
using static Dealoware.Api.Tests.FakeServices;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-19 (E1.8, PRD decision 88, task document 2.4): the adapter of TypeSafe AI's Jev, against a
/// fake service: the exact request, one question for each text, each option with its reason, one
/// text's low confidence, another model version, every failure as one code and with no second try,
/// no redirect followed, and the question about contact details left out with the switch off. Also
/// the way out itself, over the machine's own loopback: what a request carries, and nothing more.
/// </summary>
public sealed class JevAdapterTests : IDisposable
{
    private static readonly OutsideFieldText[] Two =
    [
        new(3, FieldKinds.Subject, "Line 6 amplifier"),
        new(0, FieldKinds.Description, "Works \"as new\", 5'6\" tall — <b>cash</b> only")
    ];

    private readonly FakeServices _services = new();
    private readonly JevFieldCheck _jev;

    public JevAdapterTests()
    {
        _jev = new JevFieldCheck(JevKey, JevFieldCheck.DefaultModel, _services);
    }

    public void Dispose() => _jev.Dispose();

    private Task<ProviderAnswer> AskAsync(bool contact = true, params OutsideFieldText[] texts)
        => _jev.AskAsync(texts.Length == 0 ? Two : texts, contact, CancellationToken.None);

    [Fact]
    public async Task T61_19_TheRequest_HasOneQuestionForEachText_AndNothingElse()
    {
        await AskAsync();

        var sent = Assert.Single(_services.Sent);
        Assert.Equal(("POST", "https://api.typesafe.ai/v1/systemone"), (sent.Method, sent.Address.AbsoluteUri));
        Assert.Equal(
            ["Accept: application/json", $"Authorization: Bearer {JevKey}", "Content-Type: application/json", "User-Agent: field-check/1"],
            sent.Headers.Where(h => h.Key != "Content-Length").Select(h => $"{h.Key}: {h.Value}").Order(StringComparer.Ordinal));

        var body = sent.Json;
        Assert.Equal(["model", "state", "questions"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal("jev-1.14.0", body.GetProperty("model").GetString());
        // The texts as they were written, each under its position.
        Assert.Equal(Two.Select(t => (t.Position.ToString(), t.Text)), body.GetProperty("state").EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)));
        var questions = body.GetProperty("questions").EnumerateObject().ToList();
        Assert.Equal(["3", "0"], questions.Select(q => q.Name));
        foreach (var (question, text) in questions.Zip(Two))
        {
            Assert.Equal(["type", "instructions", "criteria"], question.Value.EnumerateObject().Select(p => p.Name));
            Assert.Equal("choice", question.Value.GetProperty("type").GetString());
            // The model is never shown a question's key, so the words name the text's.
            var instructions = question.Value.GetProperty("instructions").GetString()!;
            Assert.Contains($"under the key \"{text.Position}\"", instructions, StringComparison.Ordinal);
            Assert.Contains(FieldCheckQuestions.Purposes[text.Kind], instructions, StringComparison.Ordinal);
            Assert.DoesNotContain(text.Text, instructions, StringComparison.Ordinal);
            Assert.Equal(["fits", "contact-details", "wrong-kind"], question.Value.GetProperty("criteria").EnumerateObject().Select(p => p.Name));
            Assert.All(question.Value.GetProperty("criteria").EnumerateObject(), c => Assert.True(c.Value.GetString()!.Length > 40, c.Name));
        }
    }

    [Fact]
    public async Task T61_19_WithTheContactCheckOff_TheContactQuestionIsLeftOut()
    {
        await AskAsync(contact: false);
        var body = Assert.Single(_services.Sent).Body;
        Assert.DoesNotContain("contact", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phone", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"criteria\":{\"fits\":", body, StringComparison.Ordinal);

        // An option that was not given is no answer.
        _services.Says = _ => "contact-details";
        Assert.All((await AskAsync(contact: false)).Findings, f => Assert.Equal(FieldFinding.NotSure(FieldCheckReasons.Error), f));
    }

    /// <summary>
    /// The accuracy test is of these words. Whoever changes one of them runs that test again, as for
    /// a new version of the model (task document 2.4, 5), and then these two hashes.
    /// </summary>
    [Fact]
    public void T61_19_TheWordsOfTheQuestions_AreTheOnesTheAccuracyTestIsRunWith()
    {
        var one = FieldKinds.All.Select((kind, i) => new OutsideFieldText(i, kind, "text")).ToList();
        string Hash(bool contact) => Convert.ToHexStringLower(SHA256.HashData(JevFieldCheck.Body(JevFieldCheck.DefaultModel, one, contact)));
        var (full, withoutContact) = (Hash(contact: true), Hash(contact: false));
        Assert.True(
            (full, withoutContact) == ("35baf31c62e619ce411c14645fc2a5b95f8d22ad00748317c39511f47ad77d61", "e7c6a05f88a0f8e1d2bc2f069d55fb359b50d6f64f8c0dfc994a8bf5c2c46b98"),
            $"The words are now {full} and, without the contact question, {withoutContact}.");
    }

    [Fact]
    public async Task T61_19_EachOption_HasItsReason_AndTheTokensAreTheServicesOwn()
    {
        _services.Says = text => text.StartsWith("Line", StringComparison.Ordinal) ? "contact-details" : "wrong-kind";
        var answer = await AskAsync();
        Assert.Equal([FieldFinding.Deny(FieldCheckReasons.ContactDetails), FieldFinding.Deny(FieldCheckReasons.WrongKind)], answer.Findings);
        Assert.Equal(("jev-1.14.0", 321L, 12L, ProviderAnswer.Answered, null), (answer.Model, answer.InputTokens, answer.OutputTokens, answer.Outcome, answer.Proposal));

        _services.Says = _ => "fits";
        Assert.All((await AskAsync()).Findings, f => Assert.Equal(FieldFinding.Allow(FieldCheckReasons.Fits), f));
    }

    [Fact]
    public async Task T61_19_ALowConfidence_OrAnAnswerThatIsNoAnswer_IsNotSure_ForThatTextOnly()
    {
        var texts = Enumerable.Range(0, 8).Select(i => new OutsideFieldText(i, FieldKinds.Subject, $"text {i}")).ToArray();
        _services.Answer = (_, _) => Task.FromResult(Raw("""
            { "model": "jev-1.14.0", "usage": { "input_tokens": 1, "output_tokens": 1 }, "answers": {
              "0": { "type": "choice", "choice": "fits", "confidence": 0.80 },
              "1": { "type": "choice", "choice": "fits", "confidence": 0.79 },
              "2": { "type": "choice", "choice": "contact-details", "confidence": 0.5 },
              "3": { "type": "choice", "choice": "something", "confidence": 0.99 },
              "4": { "type": "choice", "choice": "fits", "confidence": 1.5 },
              "5": { "type": "choice", "choice": "fits" },
              "6": "fits",
              "99": { "type": "choice", "choice": "wrong-kind", "confidence": 0.99 } } }
            """));
        var findings = (await AskAsync(true, texts)).Findings;
        Assert.Equal(
            [
                FieldFinding.Allow(FieldCheckReasons.Fits),
                FieldFinding.NotSure(FieldCheckReasons.LowConfidence),
                FieldFinding.NotSure(FieldCheckReasons.LowConfidence),
                .. Enumerable.Repeat(FieldFinding.NotSure(FieldCheckReasons.Error), 5)
            ],
            findings);
    }

    [Theory]
    [InlineData("jev-1.16.0", "other-model:jev-1.16.0")]
    [InlineData("jev-latest", "other-model:jev-latest")]
    [InlineData("a text\nof a user", "other-model:unreadable")]
    public async Task T61_19_AnotherVersionOfJev_IsNotUsed(string model, string failure)
    {
        _services.Answer = (sent, _) => Task.FromResult(Json(JevBody(sent.Texts.ToDictionary(t => t.Key, _ => ("fits", 0.99)), model)));
        Assert.Equal(failure, (await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync())).Failure);
        Assert.Single(_services.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData((HttpStatusCode)529)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task T61_19_AnyStatusBut200_IsAFailure_WithNoSecondTry(HttpStatusCode status)
    {
        _services.Answer = (_, _) => Task.FromResult(Raw("""{"detail":"Line 6 amplifier"}""", status));
        var failed = await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync());
        Assert.Equal($"http-{(int)status}", failed.Failure);
        Assert.DoesNotContain("amplifier", failed.ToString(), StringComparison.Ordinal);
        Assert.Single(_services.Sent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Line 6 amplifier")]
    [InlineData("[]")]
    [InlineData("""{ "model": "jev-1.14.0" }""")]
    [InlineData("""{ "model": "jev-1.14.0", "answers": [], "usage": { "input_tokens": 1, "output_tokens": 1 } }""")]
    [InlineData("""{ "model": 3, "answers": {}, "usage": { "input_tokens": 1, "output_tokens": 1 } }""")]
    [InlineData("""{ "model": "jev-1.14.0", "answers": {}, "usage": { "input_tokens": "many", "output_tokens": 1 } }""")]
    public async Task T61_19_AnAnswerThatCannotBeRead_IsAFailure(string body)
    {
        _services.Answer = (_, _) => Task.FromResult(Raw(body));
        Assert.Equal("not-readable", (await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync())).Failure);
    }

    [Fact]
    public async Task T61_19_AnAnswerThatIsTooLong_IsNotRead_AndASlowOneIsLeftAtTheLimit()
    {
        _services.Answer = (_, _) => Task.FromResult(Raw(new string(' ', 300_000)));
        await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync());

        _services.Answer = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _jev.AskAsync(Two, true, limit.Token));
    }

    [Fact]
    public async Task T61_19_ARedirectToAnotherHost_IsAFailure_AndMakesNoSecondRequest()
    {
        _services.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
        {
            Headers = { Location = new Uri("https://other.example.com/v1/systemone") }
        });
        Assert.Equal("http-307", (await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync())).Failure);
        Assert.Single(_services.Sent);
    }

    /// <summary>The engine's real way out, to a server on the machine's own loopback that answers a redirect to itself.</summary>
    [Fact]
    public async Task T61_19_TheWayOut_FollowsNoRedirect_UsesNoProxy_AndAddsNoHeader()
    {
        using var handler = Assert.IsType<SocketsHttpHandler>(new FieldCheckTransport().NewHandler());
        Assert.Equal((false, false, false, null), (handler.AllowAutoRedirect, handler.UseProxy, handler.UseCookies, handler.ActivityHeadersPropagator));

        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        using var activity = new System.Diagnostics.Activity("test").Start();
        using var client = new HttpMessageInvoker(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/first") { Content = FieldCheckGuard.JsonBody("{}"u8.ToArray()) };
        var answering = AnswerOnceAsync(server, port);
        using var response = await client.SendAsync(request, CancellationToken.None);
        var seen = await answering;

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.False(server.Pending());
        Assert.Equal(
            ["POST /first HTTP/1.1", "Content-Length: 2", "Content-Type: application/json", $"Host: 127.0.0.1:{port}"],
            seen.Take(1).Concat(seen.Skip(1).Order(StringComparer.Ordinal)));
    }

    private static async Task<List<string>> AnswerOnceAsync(TcpListener server, int port)
    {
        using var connection = await server.AcceptTcpClientAsync();
        await using var stream = connection.GetStream();
        var read = new StringBuilder();
        var buffer = new byte[4096];
        while (!read.ToString().Contains("\r\n\r\n{}", StringComparison.Ordinal))
            read.Append(Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer)));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://127.0.0.1:{port}/second\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        return read.ToString().Split("\r\n\r\n")[0].Split("\r\n").ToList();
    }

    [Theory]
    [InlineData("http://api.typesafe.ai/v1/systemone")]
    [InlineData("https://api.typesafe.ai:444/v1/systemone")]
    [InlineData("https://other.example.com/v1/systemone")]
    [InlineData("https://api.typesafe.ai.example.com/v1/systemone")]
    public async Task T61_19_TheGuard_LetsNoRequestOutToAnotherAddress(string address)
    {
        using var client = new HttpClient(new FieldCheckGuard("api.typesafe.ai", JevKey, [], _services.NewHandler()));
        await Assert.ThrowsAsync<FieldCheckProviderException>(() => client.GetAsync(address));
        Assert.Empty(_services.Sent);
    }
}
