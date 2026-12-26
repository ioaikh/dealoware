using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.FieldChecks;
using static Dealoware.Api.Tests.FakeServices;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-20 (E1.8, PRD decisions 29, 37 and 88, task document 2.4, 2.7): the adapter of Anthropic's AI
/// model through its official client, against a fake service: the exact request, with only texts,
/// positions and kinds of the listing in it; each answer with its reason; a text missing or twice in
/// the answer; each stop reason; every failure as one code and with no second try; nothing taken from
/// the client's own environment variables; and the word it may propose, with the engine's rules for it.
/// </summary>
public sealed class ModelAdapterTests : IDisposable
{
    private static readonly OutsideFieldText[] Two =
    [
        new(3, FieldKinds.Subject, "Line 6 amplifier"),
        new(0, FieldKinds.Description, "Works \"as new\", 5'6\" tall — <b>cash</b> only")
    ];

    private readonly FakeServices _services = new();
    private readonly ModelFieldCheck _model;

    public ModelAdapterTests()
    {
        _model = new ModelFieldCheck(ModelKey, ModelFieldCheck.DefaultModel, _services);
    }

    public void Dispose() => _model.Dispose();

    private Task<ProviderAnswer> AskAsync(bool contact = true, params OutsideFieldText[] texts)
        => _model.AskAsync(texts.Length == 0 ? Two : texts, contact, CancellationToken.None);

    private void Answers(params object[] items) => _services.Answer = (_, _) => Task.FromResult(Json(ModelBody(items)));

    [Fact]
    public async Task T61_20_TheRequest_HoldsTheTextsTheirPositionsAndKinds_AndNothingElseOfTheListing()
    {
        await AskAsync();

        var sent = Assert.Single(_services.Sent);
        Assert.Equal(("POST", "https://api.anthropic.com/v1/messages"), (sent.Method, sent.Address.AbsoluteUri));
        Assert.Equal(
            ["Accept: application/json", $"Authorization: Bearer {ModelKey}", "User-Agent: field-check/1", "anthropic-version: 2026-10-21"],
            sent.Headers.Where(h => !h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)).Select(h => $"{h.Key}: {h.Value}").Order(StringComparer.Ordinal));

        var body = sent.Json;
        Assert.Equal(
            ["max_tokens", "messages", "model", "output_config", "system", "thinking"],
            body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("claude-haiku-5-5", 1_000), (body.GetProperty("model").GetString(), body.GetProperty("max_tokens").GetInt32()));
        Assert.Equal("""{"type":"disabled"}""", body.GetProperty("thinking").GetRawText());
        var output = body.GetProperty("output_config");
        Assert.Equal(["effort", "format"], output.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("low", output.GetProperty("effort").GetString());
        Assert.Equal("json_schema", output.GetProperty("format").GetProperty("type").GetString());

        // The texts are data in the message, as they were written; the instructions hold none of them.
        var message = Assert.Single(body.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        var items = SentToService.ModelItems(body);
        Assert.All(items, i => Assert.Equal(["key", "kind", "text"], i.EnumerateObject().Select(p => p.Name)));
        Assert.Equal(
            Two.Select(t => (t.Position.ToString(), t.Kind, t.Text)),
            items.Select(i => (i.GetProperty("key").GetString()!, i.GetProperty("kind").GetString()!, i.GetProperty("text").GetString()!)));
        var system = body.GetProperty("system").GetString()!;
        Assert.Equal(FieldCheckQuestions.ModelInstructions(askAboutContactDetails: true), system);
        Assert.All(FieldKinds.All, kind => Assert.Contains($"- {kind}: {FieldCheckQuestions.Purposes[kind]}.", system, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T61_20_WithTheContactCheckOff_TheContactQuestionIsLeftOut()
    {
        await AskAsync(contact: false);
        var body = Assert.Single(_services.Sent).Json;
        var system = body.GetProperty("system").GetString()!;
        Assert.DoesNotContain("contact-details", system, StringComparison.Ordinal);
        Assert.DoesNotContain("phone", system, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contact-details", body.GetProperty("output_config").GetRawText(), StringComparison.Ordinal);

        _services.Says = _ => "contact-details";
        Assert.All((await AskAsync(contact: false)).Findings, f => Assert.Equal(FieldFinding.NotSure(FieldCheckReasons.Error), f));
    }

    /// <summary>
    /// The accuracy test is of these words. Whoever changes one of them runs that test again, as for
    /// a new version of the model (task document 2.4, 5), and then these two hashes.
    /// </summary>
    [Fact]
    public void T61_20_TheWordsOfTheInstructions_AreTheOnesTheAccuracyTestIsRunWith()
    {
        static string Hash(bool contact) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            FieldCheckQuestions.ModelInstructions(contact) + JsonSerializer.Serialize(ModelFieldCheck.Schema(contact)))));
        var (full, withoutContact) = (Hash(contact: true), Hash(contact: false));
        Assert.True(
            (full, withoutContact) == ("a5511f2080180ce147e6222715eeac3d44f0f77ddbf06cf7b7744d06b2cac915", "eb417712345860ce866e364e4a42903b54ef935b114743ec0e04037f6dd2e3bf"),
            $"The words are now {full} and, without the contact question, {withoutContact}.");
    }

    [Theory]
    [InlineData("allow", "fits", FieldAnswer.Allow, "fits")]
    [InlineData("deny", "contact-details", FieldAnswer.Deny, "contact-details")]
    [InlineData("deny", "wrong-kind", FieldAnswer.Deny, "wrong-kind")]
    [InlineData("not-sure", "not-sure", FieldAnswer.NotSure, "low-confidence")]
    [InlineData("not-sure", "wrong-kind", FieldAnswer.NotSure, "low-confidence")]
    [InlineData("allow", "contact-details", FieldAnswer.NotSure, "error")]
    [InlineData("deny", "fits", FieldAnswer.NotSure, "error")]
    [InlineData("deny", "not-sure", FieldAnswer.NotSure, "error")]
    [InlineData("yes", "fits", FieldAnswer.NotSure, "error")]
    public async Task T61_20_EachAnswer_WithItsReason_AndAPairThereIsNot_IsNotSure(string answer, string reason, FieldAnswer expected, string code)
    {
        Answers(new { key = "3", answer, reason }, Item("0", "fits"));
        var asked = await AskAsync();
        Assert.Equal([new FieldFinding(expected, code), FieldFinding.Allow(FieldCheckReasons.Fits)], asked.Findings);
        Assert.Equal(("claude-haiku-5-5", 654L, 34L, ProviderAnswer.Answered), (asked.Model, asked.InputTokens, asked.OutputTokens, asked.Outcome));
    }

    [Fact]
    public async Task T61_20_ATextMissingFromTheAnswer_OrInItTwice_IsNotSure_AndNoOtherIs()
    {
        Answers(Item("3", "fits"));
        Assert.Equal([FieldFinding.Allow(FieldCheckReasons.Fits), FieldFinding.NotSure(FieldCheckReasons.Error)], (await AskAsync()).Findings);

        Answers(Item("0", "fits"), Item("3", "wrong-kind"), Item("0", "fits"), Item("7", "contact-details"));
        Assert.Equal([FieldFinding.Deny(FieldCheckReasons.WrongKind), FieldFinding.NotSure(FieldCheckReasons.Error)], (await AskAsync()).Findings);
    }

    [Theory]
    [InlineData("max_tokens")]
    [InlineData("refusal")]
    [InlineData("stop_sequence")]
    [InlineData("tool_use")]
    [InlineData("pause_turn")]
    [InlineData("model_context_window_exceeded")]
    [InlineData("schema_enforcement_failed")]
    [InlineData("a_new_one")]
    public async Task T61_20_AnyStopReasonButTheEndOfTheTurn_MakesAllNotSure_AndIsNotTheServicesFailure(string stop)
    {
        _services.Answer = (_, _) => Task.FromResult(Json(ModelBody([Item("3", "fits"), Item("0", "fits")], [new { key = "0", list = "accept", word = "cash" }], stop)));
        var answer = await AskAsync();
        Assert.All(answer.Findings, f => Assert.Equal(FieldFinding.NotSure(FieldCheckReasons.Error), f));
        Assert.Equal(("stopped:" + stop, null), (answer.Outcome, answer.Proposal));
        Assert.Single(_services.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData((HttpStatusCode)529)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task T61_20_AnyFailureStatus_AndARedirect_IsAFailure_WithNoSecondTry(HttpStatusCode status)
    {
        _services.Answer = (_, _) =>
        {
            var response = Raw("""{"type":"error","error":{"type":"x","message":"Line 6 amplifier"}}""", status);
            response.Headers.Location = new Uri("https://other.example.com/v1/messages");
            return Task.FromResult(response);
        };
        var failed = await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync());
        Assert.Equal($"http-{(int)status}", failed.Failure);
        Assert.Single(_services.Sent);
    }

    [Theory]
    [InlineData("no JSON at all")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"answers":"fits"}""")]
    public async Task T61_20_AnAnswerThatCannotBeRead_IsAFailure(string text)
    {
        _services.Answer = (_, _) => Task.FromResult(Json(ModelMessage(text)));
        Assert.Equal("not-readable", (await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync())).Failure);
        _services.Answer = (_, _) => Task.FromResult(Raw(text));
        Assert.Equal("not-readable", (await Assert.ThrowsAsync<FieldCheckProviderException>(() => AskAsync())).Failure);
    }

    [Fact]
    public async Task T61_20_ASlowAnswer_IsLeftAtTheLimit()
    {
        _services.Answer = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _model.AskAsync(Two, true, limit.Token));
        Assert.Single(_services.Sent);
    }

    /// <summary>
    /// The client reads its address, its credentials and more headers from the environment when the
    /// engine gives none. The engine gives them, and the guard puts back its own headers.
    /// </summary>
    [Fact]
    public async Task T61_20_TheClientsOwnEnvironmentVariables_ChangeNothing()
    {
        var variables = new Dictionary<string, string>
        {
            ["ANTHROPIC_BASE_URL"] = "https://other.example.com",
            ["ANTHROPIC_API_KEY"] = "another-key",
            ["ANTHROPIC_AUTH_TOKEN"] = "another-token",
            ["ANTHROPIC_CUSTOM_HEADERS"] = "Authorization: Bearer another\nX-Extra: 1\nanthropic-version: 2023-06-01",
            ["ANTHROPIC_PROFILE"] = "another-profile"
        };
        var before = variables.Keys.ToDictionary(v => v, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (name, value) in variables)
                Environment.SetEnvironmentVariable(name, value);
            using var model = new ModelFieldCheck(ModelKey, ModelFieldCheck.DefaultModel, _services);
            await model.AskAsync(Two, true, CancellationToken.None);
        }
        finally
        {
            foreach (var (name, value) in before)
                Environment.SetEnvironmentVariable(name, value);
        }

        var sent = Assert.Single(_services.Sent);
        Assert.Equal("api.anthropic.com", sent.Address.Host);
        Assert.Equal($"Bearer {ModelKey}", sent.Headers["Authorization"]);

        // The headers' variable is read once in a process, so the guard is asked by itself too.
        using var client = new HttpClient(new FieldCheckGuard("api.anthropic.com", ModelKey, [("anthropic-version", "2026-10-21")], _services.NewHandler()));
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages") { Content = new StringContent("""{"messages":[{"content":"[]"}]}""") };
        request.Headers.Add("Authorization", "Bearer another");
        request.Headers.Add("X-Extra", "1");
        request.Headers.Add("anthropic-version", "2023-06-01");
        (await client.SendAsync(request)).Dispose();
        var guarded = _services.Sent.Last();
        Assert.Equal(($"Bearer {ModelKey}", "2026-10-21", false), (guarded.Headers["Authorization"], guarded.Headers["anthropic-version"], guarded.Headers.ContainsKey("X-Extra")));
    }

    // ---- The proposed word (2.7) --------------------------------------------------------------------

    [Fact]
    public async Task T61_20_TheFirstProposedWord_IsPassedOn_WhenItNamesATextOfTheCall()
    {
        async Task<ProposedWord?> Of(params object[] proposals)
        {
            _services.Proposes = _ => proposals;
            return (await AskAsync()).Proposal;
        }

        Assert.Equal(new ProposedWord(0, "refuse", "cash"), await Of(new { key = "0", list = "refuse", word = "cash" }, new { key = "3", list = "accept", word = "amplifier" }));
        Assert.Null(await Of());
        Assert.Null(await Of(new { key = "9", list = "refuse", word = "cash" }));
        Assert.Null(await Of(new { key = "0", list = "refuse" }));
        Assert.Null(await Of("cash"));
    }

    [Theory]
    [InlineData("steel frame", true)]
    [InlineData("STEEL-frame", true)]
    [InlineData("steel", true)]
    [InlineData("steel frame as new", false)]     // more than three words
    [InlineData("frame steel", false)]            // not as it stands in the text
    [InlineData("tee", false)]                    // a part of a word
    [InlineData("wood", false)]
    [InlineData("", false)]
    [InlineData("!!", false)]
    [InlineData(null, false)]
    [InlineData("frame 2", false)]                // a digit
    [InlineData("frame ²", false)]
    [InlineData("frame ٢", false)]
    [InlineData("five", false)]                   // a number in words
    [InlineData("call five", false)]
    [InlineData("fivefive", false)]
    [InlineData("cinco", false)]
    [InlineData("often", true)]                   // "ten" stands in it, and it is no number
    [InlineData("jane@example.com", false)]       // a contact detail
    [InlineData("www.example", false)]
    public void T61_20_TheRulesOfAProposedWord(string? word, bool kept)
    {
        const string text = "Steel frame, as new; frame 2 frame ² frame ٢; call five, fivefive, cinco; often; jane@example.com www.example";
        Assert.Equal(kept, ProposedWords.MayWait(word, text));
        if (kept)
            Assert.False(ProposedWords.MayWait(word, "Another text"));
    }

    [Fact]
    public void T61_20_AProposedWord_IsAtMost100CharactersLong()
    {
        Assert.True(ProposedWords.MayWait(new string('a', 100), new string('a', 100)));
        Assert.False(ProposedWords.MayWait(new string('a', 101), new string('a', 101)));
    }
}
