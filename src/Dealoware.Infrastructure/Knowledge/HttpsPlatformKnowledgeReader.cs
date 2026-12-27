using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Dealoware.Domain.Knowledge;

namespace Dealoware.Infrastructure.Knowledge;

/// <summary>
/// T47 (E9.7, task document 2.8): reads any store that answers the engine's own form:
/// <c>GET {address}/{participants|bots|listings}/{id}</c> with <c>Authorization: Bearer {key}</c>,
/// answered 200 <c>{"notes":[{"text","at","from"}]}</c> (<c>at</c> an ISO 8601 time with its
/// offset), or 404 for none.
/// <para>
/// One call, no retry; no redirect followed, no proxy, no cookies; <see cref="TimeLimit"/> from the
/// request to the answer's last byte; at most <see cref="MaxAnswerBytes"/> read. Every other answer
/// is the one <see cref="PlatformKnowledgeUnavailableException"/>. The address and the key reach no
/// log and no trace: the client is its own, without the factory's request log, and its handler
/// makes no trace span.
/// </para>
/// </summary>
public sealed class HttpsPlatformKnowledgeReader : IPlatformKnowledgeReader, IDisposable
{
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);
    public const int MaxAnswerBytes = 1024 * 1024;

    private readonly string _address;
    private readonly AuthenticationHeaderValue _authorization;
    private readonly TimeSpan _timeLimit;
    private readonly HttpClient _client;

    public HttpsPlatformKnowledgeReader(PlatformKnowledgeOptions options)
        : this(options, TimeLimit)
    {
    }

    /// <summary>With a time limit of the test's own.</summary>
    internal HttpsPlatformKnowledgeReader(PlatformKnowledgeOptions options, TimeSpan timeLimit)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Address is null || options.Key is null)
            throw new ArgumentException("The settings name no store.", nameof(options));
        _address = options.Address;
        _authorization = new AuthenticationHeaderValue("Bearer", options.Key);
        _timeLimit = timeLimit;
        _client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = 16,
            // Nothing more of an answer is read once it is refused, not even to keep the connection.
            MaxResponseDrainSize = 0,
            // The store's name is looked up again every few minutes.
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // No span, no diagnostic event and no trace header: each would carry the address.
            ActivityHeadersPropagator = null
        })
        {
            // One limit for the whole call, set per call: the client's own stops at the headers.
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<IReadOnlyList<PlatformKnowledgeNote>> ReadAsync(PlatformKnowledgeSubject subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_address}/{FolderOf(subject.Kind)}/{subject.Id:D}");
            request.Headers.Authorization = _authorization;
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => Notes(await BodyAsync(response.Content, limit.Token).ConfigureAwait(false)),
                HttpStatusCode.NotFound => [],
                _ => throw new PlatformKnowledgeUnavailableException()
            };
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception)
        {
            // Whatever it was, and with nothing of it kept: an HTTP fault's text names the host.
            throw new PlatformKnowledgeUnavailableException();
        }
    }

    public void Dispose() => _client.Dispose();

    public override string ToString() => nameof(HttpsPlatformKnowledgeReader);

    private static string FolderOf(string kind) => kind switch
    {
        KnowledgeSubjectKind.Participant => "participants",
        KnowledgeSubjectKind.Bot => "bots",
        KnowledgeSubjectKind.Listing => "listings",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a subject of knowledge.")
    };

    private static async Task<ReadOnlyMemory<byte>> BodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaxAnswerBytes)
            throw new PlatformKnowledgeUnavailableException();

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > MaxAnswerBytes)
                throw new PlatformKnowledgeUnavailableException();
            body.Write(buffer, 0, read);
        }

        return body.GetBuffer().AsMemory(0, (int)body.Length);
    }

    /// <summary>The answer's notes; an answer of another form throws, and the caller makes it the one fault.</summary>
    private static List<PlatformKnowledgeNote> Notes(ReadOnlyMemory<byte> body)
    {
        using var answer = JsonDocument.Parse(body);
        var notes = new List<PlatformKnowledgeNote>();
        foreach (var note in answer.RootElement.GetProperty("notes").EnumerateArray())
        {
            var at = note.GetProperty("at");
            // A time with no offset would be read in the machine's own time zone.
            if (at.GetDateTime().Kind == DateTimeKind.Unspecified)
                throw new FormatException("A note's time names no offset.");
            notes.Add(new PlatformKnowledgeNote(
                note.GetProperty("text").GetString() ?? throw new FormatException("A note has no text."),
                at.GetDateTimeOffset().ToUniversalTime(),
                note.GetProperty("from").GetString() ?? throw new FormatException("A note does not say where it came from.")));
        }

        return notes;
    }
}
