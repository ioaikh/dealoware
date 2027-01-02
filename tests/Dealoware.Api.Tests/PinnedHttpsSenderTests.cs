using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-22 and T17-23 (task document 2.10): the outbound call. A local test receiver stands for
/// a receiver; the sender reaches it only through the hooks and the resolver the test puts in.
/// That the full address is never logged is checked with the challenge, the one caller that
/// logs (<see cref="CallbackAddressTests"/>); the sender itself logs nothing.
/// </summary>
[Collection("WebAppTests")]
public class PinnedHttpsSenderTests
{
    private const string Body = """{"kind":"dealoware.event","id":"test"}""";

    private static readonly IReadOnlyDictionary<string, string> Headers =
        EventHeaders.Of(Guid.Parse("00000000-0000-0000-0000-000000000017"), "test-run", "c2lnbmF0dXJl");

    private static readonly AddressRuleSettings NoExtra = new([]);

    private static OutboundCall Call(string url, bool ownHost = false) => new(url, Body, Headers, ownHost);

    [Fact]
    public async Task T17_23_ACall_IsHttp11_WithTheExactBodyAndHeaders_AndNoCookie()
    {
        await using var receiver = TestReceiver.Start();
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        var result = await sender.PostAsync(Call("https://receiver.test/hooks/one?x=1"), CancellationToken.None);

        Assert.Equal(new OutboundResult(OutboundOutcome.Delivered, 200), result);
        var request = Assert.Single(receiver.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/hooks/one?x=1", request.Path);
        Assert.Equal("HTTP/1.1", request.Version);
        // The receiver offers HTTP/2 first; the sender never takes it (with HTTP/1.1 only it
        // offers no other protocol, so the receiver picks none or HTTP/1.1).
        Assert.Contains(request.Protocol, new[] { string.Empty, "http/1.1" });
        Assert.Equal(TestReceiver.Name, request.Host);
        Assert.Equal(Body, request.Body);
        Assert.StartsWith("application/json", request.Headers["Content-Type"], StringComparison.Ordinal);
        foreach (var (name, value) in Headers)
            Assert.Equal(value, request.Headers[name]);
        Assert.False(request.Headers.ContainsKey("Cookie"));
        Assert.False(request.Headers.ContainsKey("Proxy-Connection"));
    }

    [Fact]
    public async Task T17_23_EachCall_OpensItsOwnConnection_AndLooksTheNameUpAgain()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);

        for (var i = 0; i < 3; i++)
            Assert.True((await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Delivered);

        Assert.Equal(3, receiver.Connections);
        Assert.Equal([1, 2, 3], receiver.Requests.Select(r => r.Connection).Order());
        Assert.Equal(3, resolver.LookupsOf(TestReceiver.Name));
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task T17_23_ARedirect_IsNotFollowed(int status)
    {
        await using var receiver = TestReceiver.Start();
        receiver.Answer = r => r.Path == "/hook"
            ? new ReceiverAnswer.Status(status, new Dictionary<string, string> { ["Location"] = "https://receiver.test/elsewhere" })
            : ReceiverAnswer.Ok;
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        var result = await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(new OutboundResult(OutboundOutcome.Failed, status), result);
        Assert.Equal(["/hook"], receiver.Requests.Select(r => r.Path));
    }

    [Theory]
    [InlineData(200, OutboundOutcome.Delivered)]
    [InlineData(202, OutboundOutcome.Delivered)]
    [InlineData(204, OutboundOutcome.Delivered)]
    [InlineData(400, OutboundOutcome.Failed)]
    [InlineData(404, OutboundOutcome.Failed)]
    [InlineData(500, OutboundOutcome.Failed)]
    [InlineData(503, OutboundOutcome.Failed)]
    public async Task T17_23_Any2xx_IsDelivered_AndAnythingElseFailed(int status, OutboundOutcome outcome)
    {
        await using var receiver = TestReceiver.Start();
        receiver.Answer = _ => new ReceiverAnswer.Status(status);
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        Assert.Equal(new OutboundResult(outcome, status), await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None));
    }

    [Fact]
    public async Task T17_23_TheAnswersBody_IsNeverRead()
    {
        await using var receiver = TestReceiver.Start();
        receiver.Answer = _ => new ReceiverAnswer.EndlessBody();
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        var clock = Stopwatch.StartNew();
        var result = await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(new OutboundResult(OutboundOutcome.Delivered, 200), result);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    public async Task T17_23_ACallWithNoAnswer_TimesOutAfter10Seconds()
    {
        await using var receiver = TestReceiver.Start();
        receiver.Answer = _ => new ReceiverAnswer.Hang();
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        var clock = Stopwatch.StartNew();
        var result = await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(new OutboundResult(OutboundOutcome.Timeout), result);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(9.5), TimeSpan.FromSeconds(20));
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task T17_23_ALookupThatDoesNotAnswer_IsRefusedAfter5Seconds()
    {
        await using var receiver = TestReceiver.Start();
        var sender = new PinnedHttpsSender(new SilentResolver(), NoExtra, receiver.Hooks);

        var clock = Stopwatch.StartNew();
        var result = await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(OutboundOutcome.Refused, result.Outcome);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(9));
        Assert.Equal(0, receiver.Connections);
    }

    [Fact]
    public async Task T17_23_NoProxy_IsUsed_EvenWhenTheProcessHasOne()
    {
        await using var receiver = TestReceiver.Start();
        var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var proxied = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await proxy.AcceptTcpClientAsync();
                Interlocked.Increment(ref proxied);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
            }
        });

        var before = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy($"http://127.0.0.1:{((IPEndPoint)proxy.LocalEndpoint).Port}", false);
        try
        {
            var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);
            Assert.True((await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Delivered);
        }
        finally
        {
            HttpClient.DefaultProxy = before;
            proxy.Stop();
        }

        Assert.Equal(0, Volatile.Read(ref proxied));
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task T17_23_TheCertificate_IsCheckedAgainstTheName_AndAgainstTheUsualTrust()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        resolver.Set("other-name.example", IPAddress.Loopback);

        // A name the certificate does not hold.
        var trusting = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);
        Assert.Equal(OutboundOutcome.Failed, (await trusting.PostAsync(Call("https://other-name.example/hook"), CancellationToken.None)).Outcome);

        // The right name, without the test root: the machine's usual trust refuses it.
        var usual = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks with { TrustedRoot = null });
        Assert.Equal(OutboundOutcome.Failed, (await usual.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Outcome);

        Assert.Empty(receiver.Requests);
    }

    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("127.0.0.2")]
    [InlineData("169.254.169.254")]
    [InlineData("192.168.1.10")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::ffff:10.1.2.3")]
    public async Task T17_22_ANameResolvingToARefusedAddress_IsRefused_AtTheCheckAndTheCall(string address)
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        resolver.Set("bad.receiver.test", IPAddress.Parse(address));
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);

        Assert.Equal(AddressRule.Verdict.RefusedName, await sender.CheckAsync("https://bad.receiver.test/hook", CancellationToken.None));
        Assert.Equal(new OutboundResult(OutboundOutcome.Refused), await sender.PostAsync(Call("https://bad.receiver.test/hook"), CancellationToken.None));
        Assert.Equal(0, receiver.Connections);
    }

    [Fact]
    public async Task T17_22_OneRefusedAddressAmongSeveral_RefusesTheCall()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        resolver.Set("mixed.receiver.test", IPAddress.Loopback, IPAddress.Parse("10.0.0.5"));
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);

        Assert.Equal(AddressRule.Verdict.RefusedName, await sender.CheckAsync("https://mixed.receiver.test/hook", CancellationToken.None));
        Assert.Equal(OutboundOutcome.Refused, (await sender.PostAsync(Call("https://mixed.receiver.test/hook"), CancellationToken.None)).Outcome);
        Assert.Equal(0, receiver.Connections);
    }

    [Fact]
    public async Task T17_22_ANameThatDoesNotResolve_IsRefused()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = new TestHostResolver();
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);

        Assert.Equal(AddressRule.Verdict.RefusedName, await sender.CheckAsync("https://receiver.test/hook", CancellationToken.None));
        Assert.Equal(OutboundOutcome.Refused, (await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task T17_22_ANameThatChangesToARefusedAddress_IsRefusedOnTheNextCall()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);
        Assert.True((await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Delivered);

        resolver.Set(TestReceiver.Name, IPAddress.Parse("169.254.169.254"));

        Assert.Equal(OutboundOutcome.Refused, (await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Outcome);
        Assert.Equal(1, receiver.Connections);
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task T17_22_TheAddressesOfDealowaresOwnNames_AreRefused_ExceptForThePlatform()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        resolver.Set("api.core.dealoware.com", IPAddress.Loopback);
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);

        Assert.Equal(AddressRule.Verdict.RefusedName, await sender.CheckAsync("https://receiver.test/hook", CancellationToken.None));
        Assert.Equal(OutboundOutcome.Refused, (await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Outcome);
        Assert.Equal(0, receiver.Connections);

        // The Platform is one of Dealoware's own hosts: its call goes through.
        Assert.True((await sender.PostAsync(Call("https://receiver.test/hook", ownHost: true), CancellationToken.None)).Delivered);
    }

    [Fact]
    public async Task T17_22_DealowaresOwnNames_AreLookedUpTogether_KeptForAWhile_AndAFailedLookupRefusesTheCall()
    {
        await using var receiver = TestReceiver.Start();
        var resolver = TestHostResolver.ForReceiver();
        var sender = new PinnedHttpsSender(resolver, NoExtra, receiver.Hooks);

        // Names that do not exist have no address to refuse; looked up once, then kept.
        Assert.Equal(AddressRule.Verdict.Allowed, await sender.CheckAsync("https://receiver.test/hook", CancellationToken.None));
        Assert.True((await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Delivered);
        Assert.All(AddressRule.OwnNames, name => Assert.Equal(1, resolver.LookupsOf(name)));
        Assert.Equal(TimeSpan.FromMinutes(1), PinnedHttpsSender.OwnNamesKeptFor);

        // A lookup that fails (not "no such name") fails the call closed (review C1).
        var failing = TestHostResolver.ForReceiver();
        failing.Fail("admin.core.dealoware.com", SocketError.TryAgain);
        var closed = new PinnedHttpsSender(failing, NoExtra, receiver.Hooks);
        Assert.Equal(AddressRule.Verdict.RefusedName, await closed.CheckAsync("https://receiver.test/hook", CancellationToken.None));
        Assert.Equal(OutboundOutcome.Refused, (await closed.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Outcome);
        Assert.Single(receiver.Requests);

        // The Platform, one of Dealoware's own hosts, does not look them up.
        Assert.True((await closed.PostAsync(Call("https://receiver.test/hook", ownHost: true), CancellationToken.None)).Delivered);
    }

    [Fact]
    public async Task T17_22_TheAddsCheck_HasOneTimeLimitInAll()
    {
        var resolver = new HangingResolver();
        var sender = new PinnedHttpsSender(resolver, NoExtra);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var clock = Stopwatch.StartNew();

        Assert.Equal(AddressRule.Verdict.RefusedName, await sender.CheckAsync("https://receiver.test/hook", stop.Token));

        // One lookup at most 5 seconds, then the own names together at most 5: never past 10 in all.
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4), PinnedHttpsSender.CallLimit + TimeSpan.FromSeconds(2));
    }

    /// <summary>Answers its first name after 4.5 seconds, and never answers the others.</summary>
    private sealed class HangingResolver : IHostResolver
    {
        private int _calls;

        public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(4.5), cancellationToken);
                return [IPAddress.Parse("93.184.216.34")];
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }
    }

    [Fact]
    public async Task T17_22_TheFormIsChecked_BeforeAnyLookup()
    {
        var resolver = TestHostResolver.ForReceiver();
        var sender = new PinnedHttpsSender(resolver, new AddressRuleSettings(["receiver.test"]));

        Assert.Equal(AddressRule.Verdict.WrongForm, await sender.CheckAsync("http://receiver.test/hook", CancellationToken.None));
        Assert.Equal(AddressRule.Verdict.RefusedName, await sender.CheckAsync("https://receiver.test/hook", CancellationToken.None));
        Assert.Equal(OutboundOutcome.Refused, (await sender.PostAsync(Call("https://127.0.0.1/hook"), CancellationToken.None)).Outcome);
        Assert.Equal(OutboundOutcome.Refused, (await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None)).Outcome);
        Assert.Equal(0, resolver.LookupsOf(TestReceiver.Name));
    }

    [Fact]
    public async Task T17_22_TheSocketsRemoteAddress_IsChecked()
    {
        await using var receiver = TestReceiver.Start();
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, receiver.Port));

        // Loopback is refused unless a test host lets it through.
        Assert.False(new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra).RemoteIsAllowed(socket));
        Assert.True(new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks).RemoteIsAllowed(socket));

        using var unconnected = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Assert.False(new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks).RemoteIsAllowed(unconnected));
    }

    /// <summary>
    /// The sender does not download anything a certificate names: its one connection is the call's own. A
    /// receiver whose certificate cannot be checked with what the machine has is not called.
    /// </summary>
    [Fact]
    public async Task T17_22_TheSender_DownloadsNothing_ThatACertificateNames()
    {
        using var stop = new CancellationTokenSource();
        using var named = new TcpListener(IPAddress.Loopback, 0);
        named.Start();
        var downloads = 0;
        var counting = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await named.AcceptTcpClientAsync(stop.Token);
                Interlocked.Increment(ref downloads);
                await client.GetStream().WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
            }
        });

        using var certificate = CertificateThatNames($"http://127.0.0.1:{((IPEndPoint)named.LocalEndpoint).Port}/issuer.cer");
        using var receiver = new TcpListener(IPAddress.Loopback, 0);
        receiver.Start();
        var handshake = Task.Run(async () =>
        {
            using var client = await receiver.AcceptTcpClientAsync(stop.Token);
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions { ServerCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true) }, stop.Token);
            // The sender hangs up without a byte of its call.
            return await tls.ReadAsync(new byte[1], stop.Token);
        });

        // No root of the test's own: the certificate is checked as in production.
        var hooks = new PinnedHttpsSenderTestHooks(ConnectPort: ((IPEndPoint)receiver.LocalEndpoint).Port, AllowedAddresses: [IPAddress.Loopback]);
        var result = await new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, hooks).PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(new OutboundResult(OutboundOutcome.Failed), result);
        try
        {
            Assert.Equal(0, await handshake.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException)
        {
            // Hung up before the handshake was done on this side: the call was not sent either.
        }

        Assert.Equal(0, Volatile.Read(ref downloads));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => counting);
    }

    /// <summary>
    /// A receiver sends its full chain: with its intermediate certificate it is called, and without it, it is
    /// not. The root is trusted in both.
    /// </summary>
    [IntermediateTheory]
    [InlineData(true, OutboundOutcome.Delivered)]
    [InlineData(false, OutboundOutcome.Failed)]
    public async Task T17_23_AReceiver_SendsItsIntermediateCertificate(bool sends, OutboundOutcome outcome)
    {
        using var root = Issuer("Dealoware test root");
        using var intermediate = Issuer("Dealoware test intermediate", root);
        await using var receiver = TestReceiver.StartWith(PublicPart(root), ForTheReceiver(intermediate), sends ? [intermediate] : []);
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        var result = await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(1, receiver.Connections);
        Assert.Equal(sends ? 1 : 0, receiver.Requests.Count);
    }

    /// <summary>A trusted certificate that names where its revocation can be looked up: the call goes out, and nobody is asked.</summary>
    [Fact]
    public async Task T17_22_TheSender_AsksNoRevocationAddress_ThatACertificateNames()
    {
        using var named = new TcpListener(IPAddress.Loopback, 0);
        named.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)named.LocalEndpoint).Port}/";
        using var root = Issuer("Dealoware test root");
        await using var receiver = TestReceiver.StartWith(PublicPart(root), ForTheReceiver(root,
            CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([address + "revoked.crl"]),
            new X509AuthorityInformationAccessExtension([address + "status"], null)));
        var sender = new PinnedHttpsSender(TestHostResolver.ForReceiver(), NoExtra, receiver.Hooks);

        var result = await sender.PostAsync(Call("https://receiver.test/hook"), CancellationToken.None);

        Assert.Equal(OutboundOutcome.Delivered, result.Outcome);
        Assert.False(named.Pending(), "An address that the certificate names was called.");
    }

    /// <summary>A certificate for the receiver's name whose issuer is not sent with it; it names where the issuer is.</summary>
    private static X509Certificate2 CertificateThatNames(string issuerAddress)
    {
        using var issuer = Issuer("Dealoware test issuer");
        return ForTheReceiver(issuer, new X509AuthorityInformationAccessExtension(null, [issuerAddress]));
    }

    /// <summary>A certificate that signs others, with its key: signed by <paramref name="by"/>, or by itself.</summary>
    private static X509Certificate2 Issuer(string name, X509Certificate2? by = null)
    {
        var now = DateTimeOffset.UtcNow;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        if (by is null)
            return request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
        using var issued = request.Create(by, by.NotBefore, by.NotAfter, RandomNumberGenerator.GetBytes(8));
        return issued.CopyWithPrivateKey(key);
    }

    /// <summary>A certificate for the receiver's name, with its key, signed by <paramref name="issuer"/>.</summary>
    private static X509Certificate2 ForTheReceiver(X509Certificate2 issuer, params X509Extension[] more)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + TestReceiver.Name, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(TestReceiver.Name);
        request.CertificateExtensions.Add(names.Build());
        foreach (var extension in more)
            request.CertificateExtensions.Add(extension);
        using var issued = request.Create(issuer, issuer.NotBefore, issuer.NotAfter, RandomNumberGenerator.GetBytes(8));
        using var withKey = issued.CopyWithPrivateKey(key);
        // Through PKCS#12, so the Windows TLS stack can use the private key.
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }

    private static X509Certificate2 PublicPart(X509Certificate2 certificate)
        => X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));

    /// <summary>Not on Windows, where a test server's intermediate certificate is put into the user's own certificate store to be sent.</summary>
    private sealed class IntermediateTheoryAttribute : TheoryAttribute
    {
        public IntermediateTheoryAttribute()
        {
            if (OperatingSystem.IsWindows())
                Skip = "On Windows a server sends its intermediate certificate from the certificate store; a test does not write there.";
        }
    }

    private sealed class SilentResolver : IHostResolver
    {
        public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }
    }
}
