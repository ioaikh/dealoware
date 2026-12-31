using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dealoware.Domain.Events;

namespace Dealoware.Infrastructure.Events;

/// <summary>A name lookup (DNS by default; tests put their own in).</summary>
public interface IHostResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

public sealed class DnsHostResolver : IHostResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        => Dns.GetHostAddressesAsync(host, cancellationToken);
}

/// <summary>One outbound POST: the address, the exact body, the headers sent with it.</summary>
/// <param name="OwnHost">True for the Platform, one of Dealoware's own hosts: its names and their
/// addresses are not refused (task document 2.4).</param>
public sealed record OutboundCall(string Url, string Body, IReadOnlyDictionary<string, string> Headers, bool OwnHost = false);

public enum OutboundOutcome
{
    Delivered,
    Failed,
    Refused,
    Timeout
}

/// <summary>What a call came to: the outcome, and the HTTP status when an answer came.</summary>
public sealed record OutboundResult(OutboundOutcome Outcome, int? StatusCode = null)
{
    public bool Delivered => Outcome == OutboundOutcome.Delivered;
}

/// <summary>The engine's outbound calls (T17: deliveries and challenges).</summary>
public interface IOutboundSender
{
    Task<OutboundResult> PostAsync(OutboundCall call, CancellationToken cancellationToken);

    /// <summary>The form and a fresh lookup, with no call: the add's check (task document 2.7).</summary>
    Task<AddressRule.Verdict> CheckAsync(string url, CancellationToken cancellationToken);
}

/// <summary>
/// Test-only settings, put in by a test host through dependency injection, never read from
/// configuration: a root the test receiver's certificate chains to, the port to connect to in
/// place of 443, and loopback addresses the range check lets through.
/// </summary>
public sealed record PinnedHttpsSenderTestHooks(
    X509Certificate2? TrustedRoot = null,
    int? ConnectPort = null,
    IReadOnlyCollection<IPAddress>? AllowedAddresses = null);

/// <summary>
/// T17 (S2, task document 2.10): every outbound call. The form is checked first. The name is
/// looked up inside the connection callback of a new handler per call, with a 5-second limit;
/// every address returned must pass the ranges and must not be one of Dealoware's own; the
/// socket's remote address is checked again before the callback returns. HTTP/1.1 with the
/// exact-version policy, no proxy, no cookies, no redirects, no reused connection; TLS 1.2 or
/// later, checked against the name, and nothing a certificate names is downloaded; 5 seconds to
/// connect, 10 for the whole call; at most 16 KB of answer headers, and the body is never read,
/// not even drained. It logs nothing: callers log the host only.
/// <para>
/// Dealoware's own names are looked up in parallel and kept for <see cref="OwnNamesKeptFor"/>.
/// One that does not exist has no address to refuse; one whose lookup fails (a time-out, a
/// server fault) fails the call closed: refused, as a refused name is (review C1).
/// </para>
/// </summary>
public sealed class PinnedHttpsSender : IOutboundSender
{
    public static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(10);
    public const int MaxAnswerHeadersKb = 16;

    /// <summary>How long the addresses of Dealoware's own names are kept between lookups.</summary>
    public static readonly TimeSpan OwnNamesKeptFor = TimeSpan.FromMinutes(1);

    private readonly IHostResolver _resolver;
    private readonly IReadOnlyList<string> _refusedHosts;
    private readonly PinnedHttpsSenderTestHooks _hooks;
    private OwnAddresses? _own;

    public PinnedHttpsSender(IHostResolver resolver, AddressRuleSettings settings, PinnedHttpsSenderTestHooks? hooks = null)
    {
        _resolver = resolver;
        _refusedHosts = settings.RefusedHosts;
        _hooks = hooks ?? new PinnedHttpsSenderTestHooks();
    }

    /// <summary>The add's check: the form and the lookups, within <see cref="CallLimit"/> in all (review C1).</summary>
    public async Task<AddressRule.Verdict> CheckAsync(string url, CancellationToken cancellationToken)
    {
        var form = AddressRule.CheckForm(url, _refusedHosts);
        if (!form.IsAllowed)
            return form.Verdict;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CallLimit);
        try
        {
            await AllowedAddressesAsync(form.Host!, ownHost: false, limit.Token);
            return AddressRule.Verdict.Allowed;
        }
        catch (AddressRefusedException)
        {
            return AddressRule.Verdict.RefusedName;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AddressRule.Verdict.RefusedName;
        }
    }

    public async Task<OutboundResult> PostAsync(OutboundCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var form = AddressRule.CheckForm(call.Url, _refusedHosts, ownNamesAllowed: call.OwnHost);
        if (!form.IsAllowed)
            return new OutboundResult(OutboundOutcome.Refused);

        using var handler = NewHandler(form.Host!, call.OwnHost);
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Post, form.Url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(call.Body))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        foreach (var (name, value) in call.Headers)
            request.Headers.TryAddWithoutValidation(name, value);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CallLimit);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            return new OutboundResult(status is >= 200 and < 300 ? OutboundOutcome.Delivered : OutboundOutcome.Failed, status);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new OutboundResult(OutboundOutcome.Timeout);
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            return new OutboundResult(OutboundOutcome.Refused);
        }
        catch (Exception ex) when (ex is HttpRequestException or AuthenticationException or IOException or SocketException)
        {
            return new OutboundResult(IsTimeout(ex) ? OutboundOutcome.Timeout : OutboundOutcome.Failed);
        }
    }

    private SocketsHttpHandler NewHandler(string host, bool ownHost)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            Proxy = null,
            UseCookies = false,
            AllowAutoRedirect = false,
            // The callback's own limits apply inside: 5 seconds to look up, then 5 to connect.
            ConnectTimeout = LookupLimit + ConnectLimit,
            MaxResponseHeadersLength = MaxAnswerHeadersKb,
            // Review C4: nothing of an answer's body is read, not even to reuse the connection.
            MaxResponseDrainSize = 0,
            MaxConnectionsPerServer = 1,
            PooledConnectionLifetime = TimeSpan.Zero,
            PooledConnectionIdleTimeout = TimeSpan.Zero,
            AutomaticDecompression = DecompressionMethods.None,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
                // The certificate is checked with what came with it and what the machine has. Both
                // lines are needed: neither is the default of a policy.
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck
                },
                RemoteCertificateValidationCallback = _hooks.TrustedRoot is null ? null : ValidateWithTestRoot
            },
            ConnectCallback = (context, ct) => ConnectAsync(host, ownHost, context.DnsEndPoint.Port, ct)
        };
        return handler;
    }

    private async ValueTask<Stream> ConnectAsync(string host, bool ownHost, int port, CancellationToken cancellationToken)
    {
        var addresses = await AllowedAddressesAsync(host, ownHost, cancellationToken);
        var target = _hooks.ConnectPort ?? port;
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var connectLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectLimit.CancelAfter(ConnectLimit);
            try
            {
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, target), connectLimit.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("The connection was not made in time.");
                }

                // The address connected to is checked again before the stream is handed back.
                if (!RemoteIsAllowed(socket))
                    throw new AddressRefusedException();
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (AddressRefusedException)
            {
                socket.Dispose();
                throw;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or TimeoutException)
            {
                socket.Dispose();
                last = ex;
                if (ex is OperationCanceledException or TimeoutException)
                    throw;
            }
        }

        throw last ?? new AddressRefusedException();
    }

    /// <summary>
    /// The name's addresses, looked up once with a 5-second limit; every one must be allowed, and
    /// none one of Dealoware's own (unless <paramref name="ownHost"/>). Refused, or a name that
    /// does not resolve: <see cref="AddressRefusedException"/>.
    /// </summary>
    private async Task<IPAddress[]> AllowedAddressesAsync(string host, bool ownHost, CancellationToken cancellationToken)
    {
        var addresses = await LookUpAsync(host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(a => !IsAllowed(a)))
            throw new AddressRefusedException();

        if (!ownHost)
        {
            var own = await OwnAddressesAsync(cancellationToken);
            if (addresses.Any(a => own.Contains(Plain(a))))
                throw new AddressRefusedException();
        }

        return addresses;
    }

    /// <summary>
    /// The addresses of Dealoware's own names: looked up together, kept for
    /// <see cref="OwnNamesKeptFor"/>. A name that does not exist adds none; any other failed
    /// lookup refuses the call (<see cref="AddressRefusedException"/>), and nothing is kept.
    /// </summary>
    private async Task<HashSet<IPAddress>> OwnAddressesAsync(CancellationToken cancellationToken)
    {
        var kept = Volatile.Read(ref _own);
        if (kept is not null && kept.Until > DateTimeOffset.UtcNow)
            return kept.Addresses;

        var found = await Task.WhenAll(AddressRule.OwnNames.Select(name => LookUpOwnAsync(name, cancellationToken)));
        var addresses = new HashSet<IPAddress>(found.SelectMany(a => a));
        Volatile.Write(ref _own, new OwnAddresses(DateTimeOffset.UtcNow + OwnNamesKeptFor, addresses));
        return addresses;
    }

    private async Task<IPAddress[]> LookUpOwnAsync(string name, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(LookupLimit);
        try
        {
            return (await _resolver.ResolveAsync(name, limit.Token)).Select(Plain).ToArray();
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
        {
            return [];
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AddressRefusedException();
        }
    }

    private sealed record OwnAddresses(DateTimeOffset Until, HashSet<IPAddress> Addresses);

    private async Task<IPAddress[]> LookUpAsync(string host, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(LookupLimit);
        try
        {
            return (await _resolver.ResolveAsync(host, limit.Token)).Select(Plain).ToArray();
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AddressRefusedException();
        }
    }

    /// <summary>The check of the connected socket's remote address, the last before the stream is used.</summary>
    internal bool RemoteIsAllowed(Socket socket)
        => socket.RemoteEndPoint is IPEndPoint remote && IsAllowed(remote.Address);

    private bool IsAllowed(IPAddress address)
    {
        var plain = Plain(address);
        if (_hooks.AllowedAddresses is { } allowed && allowed.Any(a => Plain(a).Equals(plain)))
            return true;
        return !AddressRule.IsRefused(plain);
    }

    private static IPAddress Plain(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private bool ValidateWithTestRoot(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
                                || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return false;
        }

        using var own = new X509Chain();
        own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        own.ChainPolicy.CustomTrustStore.Add(_hooks.TrustedRoot!);
        own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        own.ChainPolicy.DisableCertificateDownloads = true;
        return own.Build(new X509Certificate2(certificate));
    }

    private static bool IsRefusal(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is AddressRefusedException)
                return true;
        }

        return false;
    }

    private static bool IsTimeout(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException || e is SocketException { SocketErrorCode: SocketError.TimedOut })
                return true;
        }

        return false;
    }

    /// <summary>The rule refused the name or an address it resolved to.</summary>
    public sealed class AddressRefusedException : Exception
    {
        public AddressRefusedException()
            : base(AddressRule.CannotBeUsed)
        {
        }
    }
}

/// <summary>The address rule's deployment settings: the extra refused names.</summary>
public sealed record AddressRuleSettings(IReadOnlyList<string> RefusedHosts)
{
    public static AddressRuleSettings From(Func<string, string?> read)
        => new(AddressRule.RefusedHostsFrom(read(AddressRule.RefusedHostsSetting)));
}
