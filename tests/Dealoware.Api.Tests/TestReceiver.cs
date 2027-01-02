using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>A request the test receiver got: its request line, headers, body and connection.</summary>
public sealed record ReceivedRequest(
    string Method,
    string Path,
    string Version,
    IReadOnlyDictionary<string, string> Headers,
    string Body,
    string Host,
    string Protocol,
    int Connection);

/// <summary>How the test receiver answers a request.</summary>
public abstract record ReceiverAnswer
{
    /// <summary>A status line and headers with an empty body; the connection stays open.</summary>
    public sealed record Status(int Code, IReadOnlyDictionary<string, string>? Headers = null) : ReceiverAnswer;

    /// <summary>No answer at all, until the receiver stops.</summary>
    public sealed record Hang : ReceiverAnswer;

    /// <summary>A 200 once <paramref name="Release"/> completes.</summary>
    public sealed record Wait(Task Release) : ReceiverAnswer;

    /// <summary>A 200 with a body far larger than any limit, of which only a little is ever sent.</summary>
    public sealed record EndlessBody : ReceiverAnswer;

    public static readonly ReceiverAnswer Ok = new Status(200);
}

/// <summary>
/// T17 (T17-22, T17-23, T17-18): a local HTTPS receiver for the outbound calls. It listens on
/// loopback with a certificate for <c>receiver.test</c> and every name under it, signed by a
/// root of its own; the engine reaches it only through the test hooks
/// (<see cref="PinnedHttpsSenderTestHooks"/>: that root, its port, loopback let through) and a
/// <see cref="TestHostResolver"/>, both put in by the test host. It offers HTTP/2 and HTTP/1.1
/// and records which one each connection took, every request, and every connection.
/// </summary>
public sealed class TestReceiver : IAsyncDisposable
{
    public const string Name = "receiver.test";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<ReceivedRequest> _requests = new();
    private readonly X509Certificate2 _serverCertificate;
    private readonly SslStreamCertificateContext _shown;
    private readonly Task _accepting;
    private int _connections;

    private TestReceiver(X509Certificate2 root, X509Certificate2 serverCertificate, X509Certificate2Collection? sentWithIt = null)
    {
        Root = root;
        _serverCertificate = serverCertificate;
        // Offline: the receiver itself fetches nothing for its chain.
        _shown = SslStreamCertificateContext.Create(serverCertificate, sentWithIt, offline: true);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    /// <summary>The root the receiver's certificate chains to; the engine trusts it only through the hooks.</summary>
    public X509Certificate2 Root { get; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections => Volatile.Read(ref _connections);

    public IReadOnlyList<ReceivedRequest> Requests => _requests.ToArray();

    /// <summary>The answer to each request; 200 by default.</summary>
    public Func<ReceivedRequest, ReceiverAnswer> Answer { get; set; } = _ => ReceiverAnswer.Ok;

    /// <summary>The hooks that let the engine reach this receiver and nothing else on loopback.</summary>
    public PinnedHttpsSenderTestHooks Hooks => new(Root, Port, [IPAddress.Loopback]);

    /// <summary>A receiver whose certificate names <see cref="Name"/>, every name under it, and <paramref name="extraNames"/>.</summary>
    public static TestReceiver Start(params string[] extraNames)
    {
        var (root, server) = Certificates([Name, "*." + Name, .. extraNames]);
        return new TestReceiver(root, server);
    }

    /// <summary>A receiver with certificates of the test's own, which it disposes; it sends <paramref name="sentWithIt"/> beside its own.</summary>
    public static TestReceiver StartWith(X509Certificate2 root, X509Certificate2 server, params X509Certificate2[] sentWithIt)
        => new(root, server, [.. sentWithIt]);

    /// <summary>
    /// A host of <paramref name="factory"/> (same database) whose outbound calls go through
    /// <paramref name="resolver"/> and, when given, may reach <paramref name="receiver"/>.
    /// </summary>
    /// <param name="platformUrl">The Platform's address for this host; null leaves it off.</param>
    public static WebApplicationFactory<Program> HostWith(
        WebApplicationFactory<Program> factory, TestHostResolver resolver, TestReceiver? receiver, string? platformUrl = null)
        => factory.WithWebHostBuilder(builder =>
        {
            if (platformUrl is not null)
                builder.UseSetting(Dealoware.Api.Events.EventDeliverySettings.PlatformUrlSetting, platformUrl);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IHostResolver>(resolver);
                if (receiver is not null)
                    services.AddSingleton(receiver.Hooks);
            });
        });

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException or OperationCanceledException)
        {
        }

        _stop.Dispose();
        _serverCertificate.Dispose();
        Root.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            var number = Interlocked.Increment(ref _connections);
            _ = Task.Run(() => ServeAsync(client, number));
        }
    }

    private async Task ServeAsync(TcpClient client, int connection)
    {
        using var _ = client;
        try
        {
            await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = _shown,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ApplicationProtocols = [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11],
                    ClientCertificateRequired = false
                },
                _stop.Token);
            var protocol = ssl.NegotiatedApplicationProtocol.ToString();
            var host = ssl.TargetHostName;

            while (!_stop.IsCancellationRequested)
            {
                var request = await ReadRequestAsync(ssl, host, protocol, connection, _stop.Token);
                if (request is null)
                    return;
                _requests.Enqueue(request);

                var answer = Answer(request);
                if (answer is ReceiverAnswer.Wait wait)
                {
                    await wait.Release.WaitAsync(_stop.Token);
                    answer = ReceiverAnswer.Ok;
                }

                switch (answer)
                {
                    case ReceiverAnswer.Hang:
                        await Task.Delay(Timeout.Infinite, _stop.Token);
                        return;
                    case ReceiverAnswer.EndlessBody:
                        await WriteAsync(ssl, "HTTP/1.1 200 OK\r\nContent-Length: 1073741824\r\nContent-Type: text/plain\r\n\r\n");
                        await ssl.WriteAsync(new byte[1024], _stop.Token);
                        await ssl.FlushAsync(_stop.Token);
                        await Task.Delay(Timeout.Infinite, _stop.Token);
                        return;
                    case ReceiverAnswer.Status status:
                        var head = new StringBuilder($"HTTP/1.1 {status.Code} Answer\r\nContent-Length: 0\r\n");
                        foreach (var (name, value) in status.Headers ?? new Dictionary<string, string>())
                            head.Append(name).Append(": ").Append(value).Append("\r\n");
                        head.Append("\r\n");
                        await WriteAsync(ssl, head.ToString());
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException
                                       or ObjectDisposedException or SocketException)
        {
            // The client went away, the handshake failed, or the receiver stopped.
        }

        async Task WriteAsync(SslStream stream, string text)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text), _stop.Token);
            await stream.FlushAsync(_stop.Token);
        }
    }

    private static async Task<ReceivedRequest?> ReadRequestAsync(
        Stream stream, string host, string protocol, int connection, CancellationToken cancellationToken)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 64 * 1024)
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0)
                return null;
            head.Add(one[0]);
            if (head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n')
                break;
        }

        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        var start = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
        {
            var colon = line.IndexOf(':');
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        var length = headers.TryGetValue("Content-Length", out var text) ? int.Parse(text) : 0;
        var body = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(body.AsMemory(read), cancellationToken);
            if (n == 0)
                return null;
            read += n;
        }

        return new ReceivedRequest(start[0], start[1], start[2], headers, Encoding.UTF8.GetString(body), host, protocol, connection);
    }

    private static (X509Certificate2 Root, X509Certificate2 Server) Certificates(IReadOnlyList<string> names)
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=Dealoware test receiver root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var rootWithKey = rootRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));

        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var serverRequest = new CertificateRequest("CN=" + names[0], serverKey, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
            san.AddDnsName(name);
        serverRequest.CertificateExtensions.Add(san.Build());
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var issued = serverRequest.Create(rootWithKey, now.AddMinutes(-5), now.AddDays(1), RandomNumberGenerator.GetBytes(8));
        using var serverWithKey = issued.CopyWithPrivateKey(serverKey);

        // Through PKCS#12, so the Windows TLS stack can use the private key.
        var server = X509CertificateLoader.LoadPkcs12(serverWithKey.Export(X509ContentType.Pkcs12), null);
        var root = X509CertificateLoader.LoadCertificate(rootWithKey.Export(X509ContentType.Cert));
        return (root, server);
    }
}

/// <summary>A name lookup the test sets: a name it was not given does not resolve.</summary>
public sealed class TestHostResolver : IHostResolver
{
    private readonly ConcurrentDictionary<string, IPAddress[]> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _lookups = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SocketError> _failing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task> _held = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A resolver where <see cref="TestReceiver.Name"/> and every name under it resolve to loopback.</summary>
    public static TestHostResolver ForReceiver()
    {
        var resolver = new TestHostResolver();
        resolver.Set(TestReceiver.Name, IPAddress.Loopback);
        return resolver;
    }

    public void Set(string name, params IPAddress[] addresses) => _names[name] = addresses;

    public void Forget(string name) => _names.TryRemove(name, out _);

    /// <summary>The name's lookups fail with <paramref name="error"/> (a server fault, not "no such name").</summary>
    public void Fail(string name, SocketError error) => _failing[name] = error;

    /// <summary>The name's lookups wait for <paramref name="release"/> before they answer.</summary>
    public void Hold(string name, Task release) => _held[name] = release;

    public int LookupsOf(string name) => _lookups.TryGetValue(name, out var n) ? n : 0;

    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        _lookups.AddOrUpdate(host, 1, (_, n) => n + 1);
        if (_held.TryGetValue(host, out var release))
            await release.WaitAsync(cancellationToken);
        if (_failing.TryGetValue(host, out var error))
            throw new SocketException((int)error);
        if (_names.TryGetValue(host, out var exact))
            return exact;

        // A name under one that was set resolves as that one, unless set itself.
        foreach (var (name, addresses) in _names)
        {
            if (host.EndsWith("." + name, StringComparison.OrdinalIgnoreCase))
                return addresses;
        }

        throw new SocketException((int)SocketError.HostNotFound);
    }
}
