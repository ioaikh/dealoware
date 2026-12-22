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

/// <summary>What one read of the receiver gave: every message of the run, all addresses together, in arrival order.</summary>
internal sealed record ReceiverRead(int Status, IReadOnlyList<ReceivedMessage> Messages)
{
    /// <summary>The messages that came to one participant's address, in arrival order.</summary>
    public IReadOnlyList<ReceivedMessage> Of(string role)
        => Messages.Where(m => string.Equals(m.Address, role, StringComparison.Ordinal)).ToList();
}

/// <summary>
/// T19 (task document 2.3): the tool's side of the receiver. The engine posts each message to
/// <c>{receiver}/in/{write secret}/{run ID}/{role}</c>; the tool reads what the run's addresses
/// kept with <c>GET {receiver}/out/{run ID}?since={ms}</c> (then <c>?after={next}</c>, page by
/// page, until <c>next</c> is null) and <c>Authorization: Bearer {read secret}</c>. Each page is
/// 200 with <c>{"runId", "messages":[{"id", "role", "receivedAtMs", "headers", "bodyBase64",
/// "size", ...}], "next"}</c>, in arrival order, every role together; the tool sorts them by role
/// itself. A missing or wrong read secret is 404.
/// </summary>
internal sealed class ReceiverClient : IDisposable
{
    public const string ReadRoute = "ReceiverRead";

    /// <summary>The receiver's largest page (its runbook: 1 to 50, default 50).</summary>
    public const int PageSize = 50;

    /// <summary>More pages than a run can fill (about 50 messages, and each resend its own item): a guard against a <c>next</c> that never ends.</summary>
    public const int MostPages = 40;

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

    /// <summary>The read path of one page (holds no secret): the first page from <paramref name="since"/>, the next ones after the last page's <c>next</c>.</summary>
    public static string ReadPath(string runId, DateTimeOffset? since, string? after)
    {
        var path = $"/out/{runId}?limit={PageSize}";
        if (after is not null)
            return path + "&after=" + Uri.EscapeDataString(after);
        if (since is { } s)
            path += "&since=" + Math.Max(0, s.ToUnixTimeMilliseconds()).ToString(CultureInfo.InvariantCulture);
        return path;
    }

    /// <summary>
    /// Every message of the run since <paramref name="since"/>, page by page. With
    /// <paramref name="withSecret"/> false it is C01's control: the receiver must refuse it (404),
    /// and only the first page is asked for. Any status but 200 ends the read with that status.
    /// </summary>
    public async Task<ReceiverRead> ReadAsync(int step, string check, string runId, DateTimeOffset? since, bool withSecret, CancellationToken cancellationToken)
    {
        var messages = new List<ReceivedMessage>();
        string? after = null;
        for (var page = 0; ; page++)
        {
            if (page >= MostPages)
                throw new StepFailure(check, step, $"The receiver's read did not end after {MostPages} pages.", ReadRoute, 200);
            var (status, body) = await PageAsync(step, check, ReadPath(runId, since, after), withSecret, cancellationToken);
            if (status != 200)
                return new ReceiverRead(status, []);
            var (items, next) = Parse(body, runId, step, check);
            messages.AddRange(items);
            if (next is null)
                return new ReceiverRead(200, messages);
            if (after is not null && string.CompareOrdinal(next, after) <= 0)
                throw new StepFailure(check, step, "The receiver's next page does not move on.", ReadRoute, 200);
            after = next;
        }
    }

    /// <summary>
    /// One page. A 429 or 503 is read again after <c>Retry-After</c> (5 seconds when missing), and
    /// no answer is read again, at most three times; then the step fails.
    /// </summary>
    private async Task<(int Status, string Body)> PageAsync(int step, string check, string path, bool withSecret, CancellationToken cancellationToken)
    {
        var resends = 0;
        while (true)
        {
            int status;
            string body;
            TimeSpan? retryAfter = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, _base + path);
                if (withSecret)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _readSecret);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(_settings.RequestTimeout);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                status = (int)response.StatusCode;
                body = await EngineClient.ReadLimitedAsync(response.Content, limit.Token)
                       ?? throw new StepFailure(check, step, $"The receiver's answer is larger than {EngineClient.MaxAnswerBytes / (1024 * 1024)} MB.", ReadRoute, status);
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

            return (status, body);
        }
    }

    /// <summary>One page's answer; a shape other than the receiver's fails the step.</summary>
    internal static (IReadOnlyList<ReceivedMessage> Messages, string? Next) Parse(string body, string runId, int step, string check)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("runId", out var run) && run.GetString() != runId)
                throw new StepFailure(check, step, "The receiver's read answered another run's messages.", ReadRoute, 200);
            var list = new List<ReceivedMessage>();
            foreach (var item in root.GetProperty("messages").EnumerateArray())
            {
                var role = item.GetProperty("role").GetString()!;
                var receivedAt = DateTimeOffset.FromUnixTimeMilliseconds(item.GetProperty("receivedAtMs").GetInt64());
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var given = item.GetProperty("headers");
                if (given.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("headers is not an object");
                foreach (var header in given.EnumerateObject())
                {
                    // A header that did not come is null.
                    if (header.Value.ValueKind == JsonValueKind.String)
                        headers[header.Name] = header.Value.GetString()!;
                    else if (header.Value.ValueKind != JsonValueKind.Null)
                        throw new InvalidOperationException("a header is neither text nor null");
                }

                var bytes = Convert.FromBase64String(item.GetProperty("bodyBase64").GetString()!);
                if (item.GetProperty("size").GetInt32() != bytes.Length)
                    throw new StepFailure(check, step, "A message the receiver gave back is not the size it says.", ReadRoute, 200);
                list.Add(new ReceivedMessage(role, receivedAt, bytes, headers));
            }

            string? next = null;
            if (root.TryGetProperty("next", out var n) && n.ValueKind != JsonValueKind.Null)
                next = n.GetString();
            return (list, next);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException or ArgumentOutOfRangeException)
        {
            throw new StepFailure(check, step, "The receiver's read answer is not in the documented form.", ReadRoute, 200);
        }
    }

    public void Dispose() => _http.Dispose();
}
