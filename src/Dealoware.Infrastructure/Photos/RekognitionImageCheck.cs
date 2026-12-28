using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Mail;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (E1.6, task document 3.6): the image check on Amazon Rekognition, over plain HTTP and the
/// engine's own signer, with no client library: <c>DetectText</c> with words of every score, and
/// <c>DetectModerationLabels</c>, both asked at once. The picture's bytes go in the request, with
/// nothing about the listing or a person. An answer with a part missing is a failure, so nothing is
/// taken for "nothing found" by mistake.
/// </summary>
public sealed class RekognitionImageCheck : IImageCheck
{
    /// <summary>
    /// The lowest label score asked for. Every rule on labels starts at 60, and this is the service's
    /// own default, named so that a change of it changes nothing here.
    /// </summary>
    internal const int MinLabelScore = 50;

    private const string Service = "rekognition";
    private const string ContentType = "application/x-amz-json-1.1";

    /// <summary>The most bytes of an answer that are read: 100 words with their lines and outlines have far fewer.</summary>
    private const int MaxAnswerBytes = 4 * 1024 * 1024;

    private readonly string _region;
    private readonly HttpClient _httpClient;
    private readonly IAwsCredentialSource _credentials;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _deadline;

    public RekognitionImageCheck(
        string region,
        HttpClient httpClient,
        IAwsCredentialSource credentials,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? deadline = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        _region = region;
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _deadline = deadline ?? AwsCall.Deadline;
    }

    public async Task<ImageCheckResult> CheckAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
    {
        // A failure of one stops the other: the check has no half answer.
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var lines = StoppingBoth(CallAsync("DetectText", jpeg, WriteTextFilter, Lines, both.Token));
        var labels = StoppingBoth(CallAsync("DetectModerationLabels", jpeg, WriteLabelFilter, Labels, both.Token));
        try
        {
            await Task.WhenAll(lines, labels).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The one that failed first, not the one it stopped.
            var failed = new Task[] { lines, labels }.Select(t => t.Exception?.InnerException).OfType<ImageCheckException>().FirstOrDefault();
            if (failed is not null)
                throw failed;
            throw;
        }

        return new ImageCheckResult(await lines.ConfigureAwait(false), await labels.ConfigureAwait(false));

        async Task<T> StoppingBoth<T>(Task<T> call)
        {
            try
            {
                return await call.ConfigureAwait(false);
            }
            catch
            {
                await both.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    private Task<T> CallAsync<T>(
        string action,
        ReadOnlyMemory<byte> jpeg,
        Action<Utf8JsonWriter> writeFilter,
        Func<JsonElement, T> read,
        CancellationToken cancellationToken)
        => AwsCall.RunAsync(
            async limit =>
            {
                var body = Body(jpeg.Span, writeFilter);
                var credentials = await _credentials.GetCredentialsAsync(limit).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://rekognition." + _region + ".amazonaws.com/");
                request.Headers.TryAddWithoutValidation("X-Amz-Target", "RekognitionService." + action);
                request.Content = new ReadOnlyMemoryContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(ContentType);
                AwsSigV4Signer.Sign(request, body.Span, ContentType, credentials, _region, Service, _clock());

                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK)
                    throw await FaultAsync(response, limit).ConfigureAwait(false);

                var answer = await AwsCall.ReadAsync(response.Content, MaxAnswerBytes, limit).ConfigureAwait(false) ?? throw NotUnderstood();
                try
                {
                    using var document = JsonDocument.Parse(answer);
                    return read(document.RootElement);
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    // Never the exception itself: its text can hold a part of the answer.
                    throw NotUnderstood();
                }
            },
            _deadline,
            reason => new ImageCheckException(ImageCheckFault.Unavailable, reason),
            cancellationToken);

    private static ReadOnlyMemory<byte> Body(ReadOnlySpan<byte> jpeg, Action<Utf8JsonWriter> writeFilter)
    {
        var buffer = new ArrayBufferWriter<byte>(jpeg.Length / 3 * 4 + 256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartObject("Image");
            json.WriteBase64String("Bytes", jpeg);
            json.WriteEndObject();
            writeFilter(json);
            json.WriteEndObject();
        }

        return buffer.WrittenMemory;
    }

    /// <summary>Words of every score: left out, the service drops those under 80 and says nothing of them.</summary>
    private static void WriteTextFilter(Utf8JsonWriter json)
    {
        json.WriteStartObject("Filters");
        json.WriteStartObject("WordFilter");
        json.WriteNumber("MinConfidence", 0);
        json.WriteEndObject();
        json.WriteEndObject();
    }

    private static void WriteLabelFilter(Utf8JsonWriter json) => json.WriteNumber("MinConfidence", MinLabelScore);

    /// <summary>
    /// The lines in the service's order, each with its words. A word that names no line stands as a
    /// line of its own, and a line with no word is its own word, so no text is lost.
    /// </summary>
    private static IReadOnlyList<ImageLine> Lines(JsonElement answer)
    {
        List<(int? Id, string Text, double Score, List<ImageWord> Words)> lines = [];
        List<(int? LineId, ImageWord Word)> words = [];
        foreach (var found in answer.GetProperty("TextDetections").EnumerateArray())
        {
            var text = Text(found, "DetectedText");
            var score = found.GetProperty("Confidence").GetDouble();
            switch (Text(found, "Type"))
            {
                case "LINE":
                    lines.Add((Number(found, "Id"), text, score, []));
                    break;
                case "WORD":
                    words.Add((Number(found, "ParentId"), new ImageWord(text, score)));
                    break;
                default:
                    throw NotUnderstood();
            }
        }

        foreach (var (lineId, word) in words)
        {
            var line = lineId is null ? -1 : lines.FindIndex(l => l.Id == lineId);
            if (line >= 0)
                lines[line].Words.Add(word);
            else
                lines.Add((null, word.Text, word.Score, [word]));
        }

        return [.. lines.Select(l => new ImageLine(l.Text, l.Words.Count > 0 ? l.Words : [new ImageWord(l.Text, l.Score)]))];
    }

    private static IReadOnlyList<ImageLabel> Labels(JsonElement answer)
        =>
        [
            .. answer.GetProperty("ModerationLabels").EnumerateArray().Select(found => new ImageLabel(
                Text(found, "Name"),
                found.TryGetProperty("ParentName", out var parent) && parent.GetString() is { Length: > 0 } name ? name : null,
                found.GetProperty("Confidence").GetDouble()))
        ];

    private static string Text(JsonElement found, string name)
        => found.GetProperty(name).GetString() is { Length: > 0 } text ? text : throw NotUnderstood();

    private static int? Number(JsonElement found, string name)
        => found.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;

    private static ImageCheckException NotUnderstood() => new(ImageCheckFault.Unavailable, "bad-answer");

    /// <summary>
    /// The service names its refusal in <c>__type</c>, with a prefix or not. Only two mean that the
    /// picture itself cannot be read; the rest, a wrong permission included, may pass.
    /// </summary>
    private static async Task<ImageCheckException> FaultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var reason = "http-" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        if (response.StatusCode != HttpStatusCode.BadRequest)
            return new ImageCheckException(ImageCheckFault.Unavailable, reason);

        try
        {
            using var document = JsonDocument.Parse(await AwsCall.ReadFaultAsync(response.Content, cancellationToken).ConfigureAwait(false));
            var type = document.RootElement.GetProperty("__type").GetString()?.Split('#')[^1];
            return type switch
            {
                "InvalidImageFormatException" => new ImageCheckException(ImageCheckFault.Picture, "invalid-image-format"),
                "ImageTooLargeException" => new ImageCheckException(ImageCheckFault.Picture, "image-too-large"),
                "ProvisionedThroughputExceededException" or "ThrottlingException" => new ImageCheckException(ImageCheckFault.Unavailable, "over-rate"),
                "AccessDeniedException" => new ImageCheckException(ImageCheckFault.Unavailable, "access-denied"),
                _ => new ImageCheckException(ImageCheckFault.Unavailable, reason)
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new ImageCheckException(ImageCheckFault.Unavailable, reason);
        }
    }
}
