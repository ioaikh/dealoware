using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>
/// What the engine finds with no outside service: its contact rules, the intents table and the term
/// lists as they start, empty. It has no pass mark; it shows what is left for a service to find.
/// </summary>
internal sealed class EngineRules : IFieldCheckProvider
{
    private readonly FieldTextMatcher _matcher = new([]);

    public string Name => FieldCheckAdapters.Terms;

    public Task<ProviderAnswer> AskAsync(IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails, CancellationToken cancellationToken)
        => Task.FromResult(new ProviderAnswer(
            texts.Select(t => askAboutContactDetails && ListingContactRules.Finds(t.Text)
                ? FieldFinding.Deny(FieldCheckReasons.ContactDetails)
                : t.Kind == FieldKinds.Intent && IntentComplement.IsInTable(t.Text)
                    ? FieldFinding.Allow(FieldCheckReasons.AcceptedWord)
                    : _matcher.Find(t.Kind, t.Text)).ToList(),
            "none", 0, 0));
}

/// <summary>
/// The two services without the network: every request of the engine's adapters is answered here, in
/// the form the service documents, with the set's own right answers. It proves the adapters' requests
/// and the tool's counting, and says nothing about a service.
/// </summary>
internal sealed class OfflineServices(ExampleSet set) : FieldCheckTransport
{
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Dictionary<string, SetText> _known = set.Texts
        .GroupBy(t => t.Text.Text, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>The answer to one text: allow, deny and its reason, or not sure. The right one unless a test says otherwise.</summary>
    public Func<SetText, FieldFinding> Answer { get; init; } = t => new FieldFinding(t.RightAnswer, t.RightReason);

    /// <summary>The status of the next call, for a test of a service that fails; 200 unless a test says otherwise.</summary>
    public Func<HttpStatusCode> Status { get; init; } = () => HttpStatusCode.OK;

    public override HttpMessageHandler NewHandler() => new Handler(this);

    private object Jev(JsonElement request) => new
    {
        model = request.GetProperty("model").GetString(),
        answers = request.GetProperty("state").EnumerateObject().ToDictionary(p => p.Name, p =>
        {
            var finding = Answer(_known[p.Value.GetString()!]);
            var sure = finding.Answer != FieldAnswer.NotSure;
            return new { type = "choice", choice = sure ? finding.Reason : FieldCheckReasons.Fits, confidence = sure ? 0.99 : 0.4 };
        }),
        usage = new { input_tokens = 0, output_tokens = 0 }
    };

    private object Model(JsonElement request)
    {
        var texts = JsonDocument.Parse(request.GetProperty("messages")[0].GetProperty("content").GetString()!).RootElement;
        var answers = texts.EnumerateArray().Select(t =>
        {
            var finding = Answer(_known[t.GetProperty("text").GetString()!]);
            var answer = finding.Answer switch { FieldAnswer.Allow => "allow", FieldAnswer.Deny => "deny", _ => "not-sure" };
            return new { key = t.GetProperty("key").GetString(), answer, reason = finding.Answer == FieldAnswer.NotSure ? "not-sure" : finding.Reason };
        });
        return new
        {
            id = "msg_offline",
            type = "message",
            role = "assistant",
            model = request.GetProperty("model").GetString(),
            content = new[] { new { type = "text", text = JsonSerializer.Serialize(new { answers, proposals = Array.Empty<object>() }, Plain) } },
            stop_reason = "end_turn",
            stop_sequence = (string?)null,
            usage = new { input_tokens = 0, output_tokens = 0 }
        };
    }

    private sealed class Handler(OfflineServices services) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            var answer = request.RequestUri!.Host == JevFieldCheck.Address.Host ? services.Jev(body) : services.Model(body);
            return new HttpResponseMessage(services.Status())
            {
                RequestMessage = request,
                Content = new StringContent(JsonSerializer.Serialize(answer, Plain), Encoding.UTF8, "application/json")
            };
        }
    }
}

/// <summary>
/// What a call can cost: the prices the two companies published in December 2026, in US dollars for a
/// million tokens. A model with another name has no price here, and the tool says so.
/// </summary>
internal static class Prices
{
    public static (decimal Input, decimal Output)? Of(string model) => model switch
    {
        JevFieldCheck.DefaultModel or "jev-1.16.0" => (0.042m, 0m),
        ModelFieldCheck.DefaultModel => (0.10m, 0.50m),
        _ => null
    };

    public static decimal? Cost(string model, long inputTokens, long outputTokens)
        => Of(model) is { } price ? (inputTokens * price.Input + outputTokens * price.Output) / 1_000_000m : null;

    /// <summary>
    /// The most tokens one sending of the set can use: a token is at least one byte of the request, and
    /// the model's answer has a limit of its own. The real numbers are some four times smaller.
    /// </summary>
    public static (long Input, long Output) MostTokens(ExampleSet set, string adapter, string model)
    {
        long input = 0;
        foreach (var call in set.Calls)
        {
            var texts = call.Texts.Select(t => t.Text).ToList();
            input += adapter == FieldCheckAdapters.Jev
                ? JevFieldCheck.Body(model, texts, askAboutContactDetails: true).Length
                : Encoding.UTF8.GetByteCount(FieldCheckQuestions.ModelInstructions(true))
                  + JsonSerializer.SerializeToUtf8Bytes(ModelFieldCheck.Schema(true)).Length
                  + Encoding.UTF8.GetByteCount(ModelFieldCheck.TextsAsJson(texts));
        }

        return (input, adapter == FieldCheckAdapters.Jev ? 0 : (long)set.Calls.Count * ModelFieldCheck.MaxTokens);
    }
}
