using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (task document 2.4): the way out to the two services. One handler for each service and copy.
/// No proxy and no cookies of the machine, no redirect followed, no trace header added, TLS 1.2 or
/// later with the machine's roots. The tests put a fake one in its place, so none ever leaves the machine.
/// </summary>
public class FieldCheckTransport
{
    public virtual HttpMessageHandler NewHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromMilliseconds(1_500),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
    };
}

/// <summary>
/// The last thing a request to a service passes before it leaves: it may go to that service's https
/// host only, with the headers the engine gives and no other (a client library can add its own, and
/// read some from environment variables), and its answer is read up to a limit.
/// </summary>
internal sealed class FieldCheckGuard : DelegatingHandler
{
    /// <summary>The most bytes of an answer that are read; an answer of the largest call has a few thousand.</summary>
    public const long MaxAnswerBytes = 256 * 1024;

    private readonly string _host;
    private readonly IReadOnlyList<(string Name, string Value)> _headers;

    public FieldCheckGuard(string host, string key, IReadOnlyList<(string Name, string Value)> headers, HttpMessageHandler inner)
        : base(inner)
    {
        _host = host;
        _headers = [("Authorization", "Bearer " + key), ("Accept", "application/json"), ("User-Agent", "field-check/1"), .. headers];
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { Scheme: "https", IsDefaultPort: true } address
            || !string.Equals(address.Host, _host, StringComparison.Ordinal)
            || address.UserInfo.Length > 0)
        {
            throw new FieldCheckProviderException("other-address");
        }

        request.Headers.Clear();
        foreach (var (name, value) in _headers)
            request.Headers.TryAddWithoutValidation(name, value);

        var response = await base.SendAsync(request, cancellationToken);
        try
        {
            await response.Content.LoadIntoBufferAsync(MaxAnswerBytes, cancellationToken);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>The body of a request, always JSON.</summary>
    public static ByteArrayContent JsonBody(byte[] body)
        => new(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
}
