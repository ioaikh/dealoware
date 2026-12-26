using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (E1.8, PRD decisions 29, 37 and 88, task document 2.4): Anthropic's AI model, Claude Haiku
/// 5.5, through the official C# client: thinking off, low effort, at most <see cref="MaxTokens"/>
/// output tokens, no second try. The texts go as a JSON list in the message, apart from the
/// instructions. The answer is held to a schema: a list with a key, an answer and a reason for each
/// text; a text missing from it, listed twice, or given a pair of answer and reason there is not, is
/// not sure. Any stop reason but the end of the turn makes every text not sure. It may propose one
/// word for a list (2.7).
/// <para>
/// The address and the key are given to the client here, so no default and no environment variable of
/// the client's is used, and <see cref="FieldCheckGuard"/> holds the request to them.
/// </para>
/// </summary>
public sealed class ModelFieldCheck : IFieldCheckProvider, IDisposable
{
    /// <summary>The one address the texts are sent to.</summary>
    public const string Address = "https://api.anthropic.com";

    public const string DefaultModel = "claude-haiku-5-5";

    /// <summary>The version of the service's interface the engine is written for.</summary>
    public const string ServiceVersion = "2026-10-21";

    public const int MaxTokens = 1_000;

    private const string Allow = "allow";
    private const string Deny = "deny";
    private const string NotSure = "not-sure";

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly IReadOnlyDictionary<string, JsonElement> FullSchema = Schema(askAboutContactDetails: true);
    private static readonly IReadOnlyDictionary<string, JsonElement> ShortSchema = Schema(askAboutContactDetails: false);

    private readonly HttpClient _http;
    private readonly AnthropicClient _client;
    private readonly string _model;

    public ModelFieldCheck(string key, string model, FieldCheckTransport transport)
    {
        _model = model;
        _http = new HttpClient(new FieldCheckGuard(new Uri(Address).Host, key, [("anthropic-version", ServiceVersion)], transport.NewHandler()))
        {
            // The engine's own limit is the only one.
            Timeout = Timeout.InfiniteTimeSpan
        };
        _client = new AnthropicClient(new ClientOptions
        {
            ApiKey = key,
            BaseUrl = Address,
            HttpClient = _http,
            MaxRetries = 0,
            Timeout = TimeSpan.FromMinutes(1),
            OpenTelemetry = false
        });
    }

    public string Name => FieldCheckAdapters.Model;

    public async Task<ProviderAnswer> AskAsync(IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        try
        {
            var message = await _client.Messages.Create(
                new MessageCreateParams
                {
                    Model = _model,
                    MaxTokens = MaxTokens,
                    System = FieldCheckQuestions.ModelInstructions(askAboutContactDetails),
                    Thinking = new ThinkingConfigDisabled(),
                    OutputConfig = new OutputConfig
                    {
                        Effort = Effort.Low,
                        Format = new JsonOutputFormat { Schema = askAboutContactDetails ? FullSchema : ShortSchema }
                    },
                    Messages = [new UserMessageParam { Content = TextsAsJson(texts) }]
                },
                cancellationToken);
            return Read(message, texts, askAboutContactDetails);
        }
        catch (AnthropicApiException ex)
        {
            throw FieldCheckProviderException.OfStatus((int)ex.StatusCode);
        }
        catch (Exception ex) when (ex is AnthropicInvalidDataException or JsonException)
        {
            throw new FieldCheckProviderException(FieldCheckProviderException.NotReadable, ex);
        }
    }

    /// <summary>The message of a call: the texts as data, each with its key and the kind of its field.</summary>
    public static string TextsAsJson(IReadOnlyList<OutsideFieldText> texts)
        => JsonSerializer.Serialize(texts.Select(t => new { key = KeyOf(t), kind = t.Kind, text = t.Text }), Plain);

    /// <summary>The form the answer is held to.</summary>
    public static IReadOnlyDictionary<string, JsonElement> Schema(bool askAboutContactDetails)
    {
        string[] reasons = askAboutContactDetails
            ? [FieldCheckQuestions.Fits, FieldCheckQuestions.ContactDetails, FieldCheckQuestions.WrongKind, NotSure]
            : [FieldCheckQuestions.Fits, FieldCheckQuestions.WrongKind, NotSure];
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "answers", "proposals" }),
            ["properties"] = JsonSerializer.SerializeToElement(new
            {
                answers = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        additionalProperties = false,
                        required = new[] { "key", "answer", "reason" },
                        properties = new
                        {
                            key = new { type = "string" },
                            answer = new { type = "string", @enum = new[] { Allow, Deny, NotSure } },
                            reason = new { type = "string", @enum = reasons }
                        }
                    }
                },
                proposals = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        additionalProperties = false,
                        required = new[] { "key", "list", "word" },
                        properties = new
                        {
                            key = new { type = "string" },
                            list = new { type = "string", @enum = new[] { FieldTermLists.Accept, FieldTermLists.Refuse } },
                            word = new { type = "string" }
                        }
                    }
                }
            })
        };
    }

    private static ProviderAnswer Read(Message message, IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails)
    {
        var model = ServiceNames.Safe(message.Model.Raw());
        var (input, output) = (message.Usage.InputTokens, message.Usage.OutputTokens);
        var stop = message.StopReason?.Raw();
        if (stop != "end_turn")
        {
            return new ProviderAnswer(
                texts.Select(_ => FieldFinding.NotSure(FieldCheckReasons.Error)).ToList(),
                model, input, output, "stopped:" + ServiceNames.Safe(stop));
        }

        var written = new StringBuilder();
        foreach (var block in message.Content)
        {
            if (block.TryPickText(out var text))
                written.Append(text.Text);
        }

        using var document = JsonDocument.Parse(written.ToString());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Array)
        {
            throw new FieldCheckProviderException(FieldCheckProviderException.NotReadable);
        }

        var byKey = answers.EnumerateArray().ToLookup(a => StringOf(a, "key"), StringComparer.Ordinal);
        return new ProviderAnswer(
            texts.Select(t => Finding(byKey[KeyOf(t)].ToList(), askAboutContactDetails)).ToList(),
            model, input, output,
            Proposal: ProposalOf(root, texts));
    }

    /// <summary>One text's answer from the list; not sure unless it stands there once with a pair of answer and reason there is.</summary>
    private static FieldFinding Finding(List<JsonElement> answers, bool askAboutContactDetails)
        => answers.Count != 1
            ? FieldFinding.NotSure(FieldCheckReasons.Error)
            : (StringOf(answers[0], "answer"), StringOf(answers[0], "reason")) switch
            {
                (Allow, FieldCheckQuestions.Fits) => FieldFinding.Allow(FieldCheckReasons.Fits),
                (Deny, FieldCheckQuestions.ContactDetails) when askAboutContactDetails => FieldFinding.Deny(FieldCheckReasons.ContactDetails),
                (Deny, FieldCheckQuestions.WrongKind) => FieldFinding.Deny(FieldCheckReasons.WrongKind),
                (NotSure, _) => FieldFinding.NotSure(FieldCheckReasons.LowConfidence),
                _ => FieldFinding.NotSure(FieldCheckReasons.Error)
            };

    /// <summary>The first proposed word, when it names a text of the call.</summary>
    private static ProposedWord? ProposalOf(JsonElement root, IReadOnlyList<OutsideFieldText> texts)
    {
        if (!root.TryGetProperty("proposals", out var proposals) || proposals.ValueKind != JsonValueKind.Array || proposals.GetArrayLength() == 0)
            return null;
        var first = proposals[0];
        var key = StringOf(first, "key");
        var text = texts.FirstOrDefault(t => KeyOf(t) == key);
        return text is not null && StringOf(first, "list") is { } list && StringOf(first, "word") is { } word
            ? new ProposedWord(text.Position, list, word)
            : null;
    }

    private static string? StringOf(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string KeyOf(OutsideFieldText text) => text.Position.ToString(CultureInfo.InvariantCulture);

    public void Dispose()
    {
        (_client as IDisposable)?.Dispose();
        _http.Dispose();
    }
}
