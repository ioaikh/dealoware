using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Dealoware.ExitRun;

/// <summary>One participant of the run: its own key, and only what its own answers returned (2.1).</summary>
internal sealed class Actor(string role, string displayName, string contactEmail, string loginEmail)
{
    /// <summary>seller, buyer or buyer2, as in the emails (2.2).</summary>
    public string Role { get; } = role;

    public string DisplayName { get; } = displayName;

    public string ContactEmail { get; } = contactEmail;

    public string LoginEmail { get; } = loginEmail;

    /// <summary>The key, from the sign-up's answer; never printed or recorded.</summary>
    public string? Key { get; set; }

    /// <summary>The participant's public ID, from the sign-up's answer.</summary>
    public string? Sub { get; set; }

    /// <summary>Its callback address on the receiver (holds the write secret: never printed or recorded).</summary>
    public string? Address { get; set; }

    public Guid? CallbackId { get; set; }

    /// <summary>Set once the key is revoked: no request is sent with it after that, but C21's last read.</summary>
    public bool Revoked { get; set; }

    /// <summary>Every answer this participant received, in order.</summary>
    public List<Answer> Answers { get; } = [];

    /// <summary>What this participant's own answers told it.</summary>
    public Dictionary<string, Guid> Known { get; } = new(StringComparer.Ordinal);
}

/// <summary>An answer of the engine (or, from a read-back, what the reads found).</summary>
internal sealed class Answer(int step, string actor, string route, int status, string body, IReadOnlyDictionary<string, string> headers, TimeSpan? retryAfter, bool fromReadBack = false)
{
    private JsonElement? _json;
    private bool _parsed;

    public int Step { get; } = step;

    public string Actor { get; } = actor;

    public string Route { get; } = route;

    public int Status { get; } = status;

    public string Body { get; } = body;

    public IReadOnlyDictionary<string, string> Headers { get; } = headers;

    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>True when no answer came and the reads found the request took effect (2.6).</summary>
    public bool FromReadBack { get; } = fromReadBack;

    /// <summary>The body as JSON, or null when it is empty or not JSON.</summary>
    public JsonElement? Json
    {
        get
        {
            if (_parsed)
                return _json;
            _parsed = true;
            if (string.IsNullOrWhiteSpace(Body))
                return null;
            try
            {
                using var document = JsonDocument.Parse(Body);
                _json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                _json = null;
            }

            return _json;
        }
    }
}

internal enum CallKind
{
    /// <summary>Changes nothing: sent again after no answer.</summary>
    Read,

    /// <summary>Start, place, counter, accept, decline, close: sent again with the same request key.</summary>
    DealAction,

    /// <summary>Any other write: never sent again blindly; read back first (2.6).</summary>
    Write,

    /// <summary>The sign-up: cannot be read back; sent again, and the possible unused participant recorded.</summary>
    SignUp,
}

/// <summary>One request of the run.</summary>
internal sealed record Call(int Step, string Check, Actor? By, string Route, HttpMethod Method, string Path)
{
    public string? Json { get; init; }

    public CallKind Kind { get; init; } = CallKind.Read;

    /// <summary>T16's <c>Idempotency-Key</c>, on a deal action.</summary>
    public string? RequestKey { get; init; }

    /// <summary>For a <see cref="CallKind.Write"/>: what the reads say after no answer; null when it did not take effect.</summary>
    public Func<CancellationToken, Task<Answer?>>? ReadBack { get; init; }

    /// <summary>Sent without the participant's key (the health and key reads).</summary>
    public bool Anonymous { get; init; }
}

/// <summary>A step that cannot go on: the check it fails and why. Clean-up then runs (2.4).</summary>
internal sealed class StepFailure(string check, int step, string reason, string? route = null, int? status = null) : Exception(reason)
{
    public string Check { get; } = check;

    public int Step { get; } = step;

    public string Reason { get; } = reason;

    public string? Route { get; } = route;

    public int? Status { get; } = status;
}

/// <summary>
/// T19 (task document 2.1, 2.6): every request to the engine. A request has 30 seconds; no
/// redirect is followed. A 429 or a 503 is sent again after <c>Retry-After</c> (5 seconds when it
/// is missing), at most three times; a wait over 120 seconds is not waited for: the step fails.
/// With no answer, a deal action is sent again with the same request key; any other write is read
/// back first and sent again only when the reads say it did not take effect; a lost sign-up is sent
/// again and the possible unused participant recorded.
/// </summary>
internal sealed class EngineClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly RunSettings _settings;
    private readonly IRunClock _clock;
    private readonly RunRecord _record;
    private readonly object _gate = new();
    private readonly List<Answer> _all = [];

    public EngineClient(HttpMessageHandler handler, Uri engine, RunSettings settings, IRunClock clock, RunRecord record)
    {
        _http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _base = engine.ToString().TrimEnd('/');
        _settings = settings;
        _clock = clock;
        _record = record;
    }

    /// <summary>Every answer of the run (C20 scans their member names).</summary>
    public IReadOnlyList<Answer> All
    {
        get
        {
            lock (_gate)
                return _all.ToList();
        }
    }

    /// <summary>The handler of a live run: no redirect is followed, no cookie kept.</summary>
    public static HttpMessageHandler LiveHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
    };

    public async Task<Answer> SendAsync(Call call, CancellationToken cancellationToken)
    {
        var resends = 0;
        while (true)
        {
            Answer? answer;
            try
            {
                answer = await SendOnceAsync(call, cancellationToken);
            }
            catch (OperationCanceledException) when (call.Kind == CallKind.SignUp && cancellationToken.IsCancellationRequested)
            {
                // A sign-up stopped by a cancel may have been made: the record says so before the run stops.
                _record.Note(UnusedParticipantNote(call));
                throw;
            }
            catch (Exception ex) when (IsNoAnswer(ex, cancellationToken))
            {
                answer = null;
            }

            // Recorded outside the try above, so a fault in the record can never pass for a lost
            // answer and cause a resend (the record's saves do not throw anyway).
            if (answer is not null)
                _record.Request(new RequestLine(call.Step, answer.Actor, call.Route, answer.Status, _clock.UtcNow));

            if (answer is null)
            {
                _record.Request(new RequestLine(call.Step, ActorName(call), call.Route, null, _clock.UtcNow, "no answer"));
                switch (call.Kind)
                {
                    case CallKind.Write when call.ReadBack is null:
                        throw new StepFailure(call.Check, call.Step, "No answer, and this request is not sent again blindly.", call.Route);
                    case CallKind.Write:
                        var back = await call.ReadBack(cancellationToken);
                        if (back is not null)
                        {
                            _record.Note($"Step {call.Step}, {call.Route}: no answer; the reads show it took effect.");
                            return back;
                        }

                        _record.Note($"Step {call.Step}, {call.Route}: no answer; the reads show it did not take effect, so it is sent again.");
                        break;
                    case CallKind.SignUp:
                        _record.Note(UnusedParticipantNote(call));
                        break;
                }

                if (resends >= _settings.MostResends)
                    throw new StepFailure(call.Check, call.Step, $"No answer after {resends + 1} sends.", call.Route);
                resends++;
                continue;
            }

            if (answer.Status is 429 or 503)
            {
                var wait = answer.RetryAfter ?? _settings.DefaultRetryWait;
                if (wait > _settings.MaxRetryWait)
                {
                    throw new StepFailure(call.Check, call.Step,
                        $"{answer.Status} with Retry-After {(int)wait.TotalSeconds} s, longer than the {(int)_settings.MaxRetryWait.TotalSeconds} s the run waits.",
                        call.Route, answer.Status);
                }

                if (resends >= _settings.MostResends)
                    throw new StepFailure(call.Check, call.Step, $"{answer.Status} after {resends} resends.", call.Route, answer.Status);
                await _clock.DelayAsync(wait, cancellationToken);
                resends++;
                continue;
            }

            return answer;
        }
    }

    private async Task<Answer> SendOnceAsync(Call call, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(call.Method, _base + call.Path);
        if (!call.Anonymous && call.By?.Key is { } key)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (call.RequestKey is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", call.RequestKey);
        if (call.Json is not null)
            request.Content = new StringContent(call.Json, Encoding.UTF8, "application/json");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_settings.RequestTimeout);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        var body = await ReadLimitedAsync(response.Content, limit.Token)
                   ?? throw new StepFailure(call.Check, call.Step, $"The answer is larger than {MaxAnswerBytes / (1024 * 1024)} MB.", call.Route, (int)response.StatusCode);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
            headers[name] = string.Join(",", values);

        TimeSpan? retryAfter = null;
        if (response.Headers.RetryAfter is { } ra)
        {
            if (ra.Delta is { } delta)
                retryAfter = delta;
            else if (ra.Date is { } date)
                retryAfter = date - _clock.UtcNow < TimeSpan.Zero ? TimeSpan.Zero : date - _clock.UtcNow;
        }

        var answer = new Answer(call.Step, ActorName(call), call.Route, (int)response.StatusCode, body, headers, retryAfter);
        lock (_gate)
            _all.Add(answer);
        call.By?.Answers.Add(answer);
        return answer;
    }

    /// <summary>The largest answer the tool reads, from the engine or the receiver; a larger one fails the step.</summary>
    public const int MaxAnswerBytes = 2 * 1024 * 1024;

    /// <summary>An answer's text, or null when it is larger than <see cref="MaxAnswerBytes"/>.</summary>
    internal static async Task<string?> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > MaxAnswerBytes)
            return null;
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
                break;
            if (buffer.Length + read > MaxAnswerBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string UnusedParticipantNote(Call call)
        => $"Step {call.Step}: a sign-up had no answer. One unused test participant named \"{SignUpName(call)}\" may exist; its key was never seen, so it can do nothing.";

    private static string ActorName(Call call) => call.Anonymous || call.By is null ? "checker" : call.By.Role;

    private static string SignUpName(Call call)
    {
        try
        {
            using var document = JsonDocument.Parse(call.Json ?? "{}");
            return document.RootElement.TryGetProperty("displayName", out var name) ? name.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>A time-out, a lost connection or a refused one: no answer. A cancel of the run is not.</summary>
    internal static bool IsNoAnswer(Exception ex, CancellationToken cancellationToken)
        => ex switch
        {
            OperationCanceledException => !cancellationToken.IsCancellationRequested,
            HttpRequestException or IOException => true,
            _ => false,
        };

    public void Dispose() => _http.Dispose();
}
