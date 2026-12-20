using System.Net;
using System.Net.Sockets;
using Dealoware.Domain.Events;

namespace Dealoware.Infrastructure.Events;

/// <summary>
/// T17 (S2): GET or POST with redirects off, connected only to the address
/// passed in. The name is not looked up again here.
/// </summary>
public sealed class CallbackProbe : ICallbackProbe
{
    private static readonly AsyncLocal<IPAddress?> Pin = new();

    private readonly HttpClient _http;

    public CallbackProbe(HttpClient http)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(5);
    }

    public Task<string?> GetAsync(Uri url, IPAddress address, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Get, url, address, null, null, null, cancellationToken);

    public async Task<int?> PostAsync(
        Uri url, IPAddress address, string body, string signature, string keyId, CancellationToken cancellationToken = default)
    {
        var text = await SendAsync(HttpMethod.Post, url, address, body, signature, keyId, cancellationToken);
        return int.TryParse(text, out var code) ? code : null;
    }

    private async Task<string?> SendAsync(
        HttpMethod method, Uri url, IPAddress address, string? body, string? signature, string? keyId, CancellationToken cancellationToken)
    {
        Pin.Value = address;
        try
        {
            using var request = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("X-Dealoware-Signature", signature);
                request.Headers.TryAddWithoutValidation("X-Dealoware-Key-Id", keyId);
            }

            using var response = await _http.SendAsync(request, cancellationToken);
            if (method == HttpMethod.Post)
                return ((int)response.StatusCode).ToString();
            if (!response.IsSuccessStatusCode)
                return null;
            return (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        finally
        {
            Pin.Value = null;
        }
    }

    public static SocketsHttpHandler Handler()
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) };
        handler.ConnectCallback = async (context, cancellationToken) =>
        {
            var address = Pin.Value ?? throw new InvalidOperationException("No pinned address.");
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        };
        return handler;
    }
}
