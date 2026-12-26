using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (E1.8, PRD decision 88, task document 2.4): TypeSafe AI's decision engine, Jev. One call with
/// one Choice question for each text: the question's key is the text's position, and the state holds
/// the texts under the same keys. The options are "fits", "contact-details" and "wrong-kind"; the
/// last two are a deny. Each answer has its own confidence, and below <see cref="SureFrom"/> it is
/// not sure. An answer that says it comes from another version of Jev than the one asked is not used.
/// </summary>
public sealed class JevFieldCheck : IFieldCheckProvider, IDisposable
{
    /// <summary>The one address the texts are sent to.</summary>
    public static readonly Uri Address = new("https://api.typesafe.ai/v1/systemone");

    public const string DefaultModel = "jev-1.14.0";

    /// <summary>The least confidence of an allow or a deny.</summary>
    public const double SureFrom = 0.80;

    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly HttpClient _http;
    private readonly string _model;

    public JevFieldCheck(string key, string model, FieldCheckTransport transport)
    {
        _model = model;
        _http = new HttpClient(new FieldCheckGuard(Address.Host, key, [], transport.NewHandler()))
        {
            // The engine's own limit is the only one.
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public string Name => FieldCheckAdapters.Jev;

    public async Task<ProviderAnswer> AskAsync(IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        using var request = new HttpRequestMessage(HttpMethod.Post, Address)
        {
            Content = FieldCheckGuard.JsonBody(Body(_model, texts, askAboutContactDetails))
        };
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw FieldCheckProviderException.OfStatus((int)response.StatusCode);
        return Read(await response.Content.ReadAsByteArrayAsync(cancellationToken), texts, askAboutContactDetails);
    }

    /// <summary>The body of a call. The accuracy test measures it to say what a run can cost.</summary>
    public static byte[] Body(string model, IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Plain))
        {
            json.WriteStartObject();
            json.WriteString("model", model);

            json.WriteStartObject("state");
            foreach (var text in texts)
                json.WriteString(KeyOf(text), text.Text);
            json.WriteEndObject();

            json.WriteStartObject("questions");
            foreach (var text in texts)
            {
                json.WriteStartObject(KeyOf(text));
                json.WriteString("type", "choice");
                json.WriteString("instructions", FieldCheckQuestions.JevInstructions(KeyOf(text), text.Kind));
                json.WriteStartObject("criteria");
                foreach (var (option, meaning) in FieldCheckQuestions.JevOptions(askAboutContactDetails))
                    json.WriteString(option, meaning);
                json.WriteEndObject();
                json.WriteEndObject();
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private ProviderAnswer Read(byte[] body, IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var model = root.GetProperty("model").GetString();
            if (!string.Equals(model, _model, StringComparison.Ordinal))
                throw new FieldCheckProviderException("other-model:" + ServiceNames.Safe(model));

            var answers = root.GetProperty("answers");
            if (answers.ValueKind != JsonValueKind.Object)
                throw new FieldCheckProviderException(FieldCheckProviderException.NotReadable);

            var usage = root.GetProperty("usage");
            return new ProviderAnswer(
                texts.Select(t => Finding(answers, KeyOf(t), askAboutContactDetails)).ToList(),
                _model,
                usage.GetProperty("input_tokens").GetInt64(),
                usage.GetProperty("output_tokens").GetInt64());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new FieldCheckProviderException(FieldCheckProviderException.NotReadable, ex);
        }
    }

    /// <summary>One text's answer; a missing answer, or an option that was not given, makes that text not sure and no other.</summary>
    private static FieldFinding Finding(JsonElement answers, string key, bool askAboutContactDetails)
    {
        if (!answers.TryGetProperty(key, out var answer)
            || answer.ValueKind != JsonValueKind.Object
            || !answer.TryGetProperty("choice", out var choice) || choice.ValueKind != JsonValueKind.String
            || !answer.TryGetProperty("confidence", out var stated) || stated.ValueKind != JsonValueKind.Number
            || !stated.TryGetDouble(out var confidence) || confidence is not (>= 0 and <= 1))
        {
            return FieldFinding.NotSure(FieldCheckReasons.Error);
        }

        FieldFinding? finding = choice.GetString() switch
        {
            FieldCheckQuestions.Fits => FieldFinding.Allow(FieldCheckReasons.Fits),
            FieldCheckQuestions.ContactDetails when askAboutContactDetails => FieldFinding.Deny(FieldCheckReasons.ContactDetails),
            FieldCheckQuestions.WrongKind => FieldFinding.Deny(FieldCheckReasons.WrongKind),
            _ => null
        };
        return finding is null
            ? FieldFinding.NotSure(FieldCheckReasons.Error)
            : confidence < SureFrom ? FieldFinding.NotSure(FieldCheckReasons.LowConfidence) : finding.Value;
    }

    private static string KeyOf(OutsideFieldText text) => text.Position.ToString(CultureInfo.InvariantCulture);

    public void Dispose() => _http.Dispose();
}
