using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Dealoware.ExitRun;

/// <summary>
/// One request the receiver kept: the exact body bytes, the three headers, the address it came
/// to (by role) and when it arrived (task document 2.3).
/// </summary>
internal sealed class ReceivedMessage
{
    public const string MessageIdHeader = "Dealoware-Message-Id";
    public const string KeyIdHeader = "Dealoware-Key-Id";
    public const string SignatureHeader = "Dealoware-Signature";

    public ReceivedMessage(string address, DateTimeOffset receivedAt, byte[] body, IReadOnlyDictionary<string, string> headers)
    {
        Address = address;
        ReceivedAt = receivedAt;
        Body = body;
        Headers = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        Text = Encoding.UTF8.GetString(body);
        try
        {
            using var document = JsonDocument.Parse(body);
            Json = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            Json = null;
        }
    }

    /// <summary>The role whose address it came to.</summary>
    public string Address { get; }

    public DateTimeOffset ReceivedAt { get; }

    public byte[] Body { get; }

    public string Text { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public JsonElement? Json { get; }

    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    public string? Member(string name)
        => Json is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public string? Kind => Member("kind");

    public string? Id => Member("id");

    public string? Type => Member("type");

    public string? By => Member("by");

    public string? NegotiationId => Member("negotiationId");

    public string? ListingId => Member("listingId");

    public decimal? Amount
        => Json is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("amount", out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : null;
}

/// <summary>What one read of the receiver gave.</summary>
internal sealed record ReceiverRead(int Status, IReadOnlyList<ReceivedMessage> Messages);

/// <summary>
/// T19 (task document 2.3, 5.4): the tool's side of the receiver. The engine posts each message to
/// <c>{receiver}/in/{write secret}/{run ID}/{role}</c>; the tool reads what one address kept with
/// <c>GET {receiver}/read/{run ID}/{role}?since={time}</c> and <c>Authorization: Bearer {read
/// secret}</c>. The answer is 200 with <c>{"messages":[{"receivedAt", "headers", "body"}]}</c>,
/// oldest first, the body as base64 of the exact bytes; a missing or wrong read secret is 404.
/// </summary>
internal sealed class ReceiverClient : IDisposable
{
    public const string ReadRoute = "ReceiverRead";

    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string _writeSecret;
    private readonly string _readSecret;
    private readonly RunSettings _settings;
    private readonly IRunClock _clock;
    private readonly RunRecord _record;

    public ReceiverClient(HttpMessageHandler handler, Uri receiver, string writeSecret, string readSecret, RunSettings settings, IRunClock clock, RunRecord record)
    {
        _http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _base = receiver.ToString().TrimEnd('/');
        _writeSecret = writeSecret;
        _readSecret = readSecret;
        _settings = settings;
        _clock = clock;
        _record = record;
    }

    /// <summary>The callback address of one participant of one run.</summary>
    public string AddressOf(string runId, string role) => $"{_base}/in/{_writeSecret}/{runId}/{role}";

    /// <summary>The read path of one participant's address (holds no secret).</summary>
    public static string ReadPath(string runId, string role, DateTimeOffset? since)
        => $"/read/{runId}/{role}" + (since is { } s ? "?since=" + Uri.EscapeDataString(RunRecord.Time(s)) : "");

    /// <summary>
    /// One read of one address. With <paramref name="withSecret"/> false it is C01's control: the
    /// receiver must refuse it (404). A 429 or 503 is read again after <c>Retry-After</c>, and no
    /// answer is read again, at most three times; then the step fails.
    /// </summary>
    public async Task<ReceiverRead> ReadAsync(int step, string check, string runId, string role, DateTimeOffset? since, bool withSecret, CancellationToken cancellationToken)
    {
        var resends = 0;
        while (true)
        {
            int status;
            string body;
            TimeSpan? retryAfter = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, _base + ReadPath(runId, role, since));
                if (withSecret)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _readSecret);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(_settings.RequestTimeout);
                using var response = await _http.SendAsync(request, limit.Token);
                status = (int)response.StatusCode;
                body = await response.Content.ReadAsStringAsync(limit.Token);
                retryAfter = response.Headers.RetryAfter?.Delta;
            }
            catch (Exception ex) when (EngineClient.IsNoAnswer(ex, cancellationToken))
            {
                _record.Request(new RequestLine(step, "checker", ReadRoute, null, _clock.UtcNow, "no answer"));
                if (resends >= _settings.MostResends)
                    throw new StepFailure(check, step, $"The receiver did not answer after {resends + 1} reads.", ReadRoute);
                resends++;
                continue;
            }

            _record.Request(new RequestLine(step, "checker", ReadRoute, status, _clock.UtcNow));
            if (status is 429 or 503)
            {
                var wait = retryAfter ?? _settings.DefaultRetryWait;
                if (wait > _settings.MaxRetryWait || resends >= _settings.MostResends)
                    throw new StepFailure(check, step, $"The receiver answered {status}.", ReadRoute, status);
                await _clock.DelayAsync(wait, cancellationToken);
                resends++;
                continue;
            }

            if (status != 200)
                return new ReceiverRead(status, []);
            return new ReceiverRead(status, Parse(body, role, step, check));
        }
    }

    /// <summary>The read's answer; a shape other than the documented one fails the step.</summary>
    internal static IReadOnlyList<ReceivedMessage> Parse(string body, string role, int step, string check)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var list = new List<ReceivedMessage>();
            foreach (var item in document.RootElement.GetProperty("messages").EnumerateArray())
            {
                var receivedAt = DateTimeOffset.Parse(item.GetProperty("receivedAt").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (item.TryGetProperty("headers", out var given) && given.ValueKind == JsonValueKind.Object)
                {
                    foreach (var header in given.EnumerateObject())
                    {
                        if (header.Value.ValueKind == JsonValueKind.String)
                            headers[header.Name] = header.Value.GetString()!;
                    }
                }

                var bytes = Convert.FromBase64String(item.GetProperty("body").GetString()!);
                list.Add(new ReceivedMessage(role, receivedAt, bytes, headers));
            }

            return list;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            throw new StepFailure(check, step, "The receiver's read answer is not in the documented form.", ReadRoute, 200);
        }
    }

    public void Dispose() => _http.Dispose();
}
