using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.Api.Tests;

/// <summary>One request as it reached the way out: every header, and the body as text.</summary>
public sealed record SentToService(string Method, Uri Address, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public bool IsJev => Address.Host == JevFieldCheck.Address.Host;

    public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();

    /// <summary>The texts of the request by their keys, as the service reads them.</summary>
    public IReadOnlyDictionary<string, string> Texts => IsJev
        ? Json.GetProperty("state").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
        : ModelItems(Json).ToDictionary(i => i.GetProperty("key").GetString()!, i => i.GetProperty("text").GetString()!);

    /// <summary>The list in the AI model's message.</summary>
    public static IReadOnlyList<JsonElement> ModelItems(JsonElement body)
    {
        var content = Assert.Single(body.GetProperty("messages").EnumerateArray()).GetProperty("content");
        return JsonDocument.Parse(content.GetString()!).RootElement.EnumerateArray().Select(i => i.Clone()).ToList();
    }
}

/// <summary>
/// T61: the two companies' services as the tests put them in the engine's way out
/// (<see cref="FieldCheckTransport"/>): every request is kept and answered here, so nothing leaves
/// the machine. A request to any other host fails the test. By default every text fits.
/// </summary>
public sealed class FakeServices : FieldCheckTransport
{
    /// <summary>Keys of the tests; no real one has this form.</summary>
    public const string JevKey = "test-jev-key-0001";
    public const string ModelKey = "test-model-key-0002";

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private int _handlers;

    public ConcurrentQueue<SentToService> Sent { get; } = new();

    /// <summary>The handlers made; 0 means no client of a service was ever made.</summary>
    public int Handlers => Volatile.Read(ref _handlers);

    /// <summary>What a text is answered: <c>fits</c>, <c>contact-details</c>, <c>wrong-kind</c> or, for the AI model, <c>not-sure</c>.</summary>
    public Func<string, string> Says { get; set; } = _ => "fits";

    /// <summary>The words the AI model proposes, as its JSON has them.</summary>
    public Func<SentToService, object[]> Proposes { get; set; } = _ => [];

    /// <summary>Answers in place of the two services' usual answers.</summary>
    public Func<SentToService, CancellationToken, Task<HttpResponseMessage>>? Answer { get; set; }

    public override HttpMessageHandler NewHandler()
    {
        Interlocked.Increment(ref _handlers);
        return new Handler(this);
    }

    /// <summary>As on a new host: nothing sent, every text fits.</summary>
    public void Reset()
    {
        Sent.Clear();
        Says = _ => "fits";
        Proposes = _ => [];
        Answer = null;
    }

    public HttpResponseMessage Usual(SentToService request) => request.IsJev
        ? Json(JevBody(request.Texts.ToDictionary(t => t.Key, t => (Says(t.Value), 0.97))))
        : Json(ModelBody(request.Texts.Select(t => Item(t.Key, Says(t.Value))), Proposes(request)));

    public static object Item(string key, string reason) => new
    {
        key,
        answer = reason switch { "fits" => "allow", "not-sure" => "not-sure", _ => "deny" },
        reason
    };

    /// <summary>Jev's answer, in the form its public reference gives.</summary>
    public static object JevBody(IReadOnlyDictionary<string, (string Choice, double Confidence)> answers, string model = JevFieldCheck.DefaultModel) => new
    {
        model,
        answers = answers.ToDictionary(a => a.Key, a => new
        {
            type = "choice",
            choice = a.Value.Choice,
            confidence = a.Value.Confidence,
            probabilities = new Dictionary<string, double> { [a.Value.Choice] = a.Value.Confidence }
        }),
        usage = new { input_tokens = 321, output_tokens = 12 }
    };

    /// <summary>The AI model's answer, in the form of Anthropic's Messages API.</summary>
    public static object ModelBody(IEnumerable<object> answers, object[]? proposals = null, string stop = "end_turn")
        => ModelMessage(JsonSerializer.Serialize(new { answers, proposals = proposals ?? [] }, Plain), stop);

    public static object ModelMessage(string text, string stop = "end_turn") => new
    {
        id = "msg_test",
        type = "message",
        role = "assistant",
        model = ModelFieldCheck.DefaultModel,
        content = new[] { new { type = "text", text } },
        stop_reason = stop,
        stop_sequence = (string?)null,
        usage = new { input_tokens = 654, output_tokens = 34 }
    };

    public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) => Raw(JsonSerializer.Serialize(body, Plain), status);

    public static HttpResponseMessage Raw(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(FakeServices services) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var sent = new SentToService(request.Method.Method, request.RequestUri!, headers, body);
            services.Sent.Enqueue(sent);
            Assert.Contains(sent.Address.Host, new[] { "api.typesafe.ai", "api.anthropic.com" });
            var response = services.Answer is { } answer ? await answer(sent, cancellationToken) : services.Usual(sent);
            response.RequestMessage = request;
            return response;
        }
    }
}
