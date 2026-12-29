using System.Net;
using System.Text.Json;
using Dealoware.Api.Platform;
using Dealoware.Domain.Artifacts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T28-21 (P1.2): version 2 of the Platform's signature, which covers <c>Content-Type</c> and
/// <c>If-Match</c> too, and the nonces of the accepted calls, of both versions, which each copy of
/// the engine keeps while the call's time would still be accepted. Its bytes are also checked by the
/// contract's examples (<see cref="PlatformContractTests"/>). CI runs it on both databases by its name.
/// </summary>
public class PlatformSignatureV2Tests
{
    private const string Json = "application/json";

    /// <summary>A copy of the engine that may hold only so many nonces.</summary>
    private sealed class SmallMemoryHost(int capacity) : PlatformTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton(s => new PlatformNonces(s.GetRequiredService<TimeProvider>(), capacity)));
        }
    }

    /// <summary>A seller with a listing and a pass, and the listing's edit as version 2 signs it.</summary>
    private static async Task<(Guid Listing, string Authorization, string Target, string Body)> ListingAsync(PlatformTestHost host)
    {
        var seller = await PlatformPartyAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var pass = await IssuePassAsync(host, seller.Sub, NewSession());
        return (listing, $"Bearer {pass}", $"/artifacts/{listing}", ListingTestHarness.Body("A new name"));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(PlatformSignature.Challenge, response.Headers.WwwAuthenticate.ToString());
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static async Task<uint> VersionAsync(PlatformTestHost host, Guid listing) => (await ListingTestHarness.ListingAsync(host, listing)).Version;

    // ---- The signature ----

    [Fact]
    public void T28_21_TheTwoTexts_AndTheTwoHeaders_AreTheirOwn()
    {
        Assert.Equal("v1\n1\nn\nPUT\n/x\nh\nBearer p\nkey", PlatformSignature.SignedText("1", "n", "put", "/x", "h", "Bearer p", "key"));
        Assert.Equal(
            "v2\n1\nn\nPUT\n/x\nh\nBearer p\nkey\napplication/json; charset=utf-8\n\"3\"",
            PlatformSignature.SignedTextV2("1", "n", "put", "/x", "h", "Bearer p", "key", "application/json; charset=utf-8", "\"3\""));
        Assert.Equal("v2\n1\nn\nGET\n/x\nh\n\n\n\n", PlatformSignature.SignedTextV2("1", "n", "GET", "/x", "h", null, null, null, null));

        var secret = PlatformTestHost.NewSecret();
        Assert.StartsWith("kid=k1,t=0,n=n,sig=", PlatformSignature.Header("k1", secret, DateTimeOffset.UnixEpoch, "n", "GET", "/x", [], null, null));
        Assert.StartsWith("v=2,kid=k1,t=0,n=n,sig=", PlatformSignature.HeaderV2("k1", secret, DateTimeOffset.UnixEpoch, "n", "GET", "/x", [], null, null, null, null));
    }

    [Fact]
    public async Task T28_21_AnEditWithIfMatch_IsMade_InVersion2_AndRefused_InVersion1()
    {
        await using var host = new PlatformTestHost();
        var (listing, authorization, target, body) = await ListingAsync(host);
        var version = await VersionAsync(host, listing);
        var etag = ListingTestHarness.Tag(version);

        using (var inVersion1 = await SendAsync(host, Sign(host, HttpMethod.Put, target, Bytes(body), authorization) with { IfMatch = etag }))
            await AssertRefusedAsync(inVersion1);
        Assert.Equal(version, await VersionAsync(host, listing));

        using var made = await SendAsync(host, SignV2(host, HttpMethod.Put, target, Bytes(body), authorization, contentType: Json, ifMatch: etag));
        await JsonOf(made, HttpStatusCode.OK);
        Assert.NotEqual(version, await VersionAsync(host, listing));

        // The engine's own answer to an old version, not the signature's.
        using var old = await SendAsync(host, SignV2(host, HttpMethod.Put, target, Bytes(body), authorization, contentType: Json, ifMatch: etag));
        Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);
    }

    public static TheoryData<string> Changes => new()
    {
        "if-match", "if-match-dropped", "if-match-added", "content-type", "content-type-dropped", "content-type-added",
        "two-if-match", "two-content-type", "as-version-1", "v-1", "v-3", "v-twice",
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task T28_21_EachChange_OfAVersion2Call_Is401_WithNothingDone(string change)
    {
        await using var host = new PlatformTestHost();
        var (listing, authorization, target, body) = await ListingAsync(host);
        var version = await VersionAsync(host, listing);
        var etag = ListingTestHarness.Tag(version);
        var good = SignV2(
            host, HttpMethod.Put, target, Bytes(body), authorization,
            contentType: change == "content-type-added" ? null : Json,
            ifMatch: change == "if-match-added" ? null : etag);

        var call = change switch
        {
            "if-match" => good with { IfMatch = ListingTestHarness.Tag(version + 1) },
            "if-match-dropped" => good with { IfMatch = null },
            "if-match-added" => good with { IfMatch = etag },
            "content-type" => good with { ContentType = Json + "; charset=utf-8" },
            "content-type-dropped" => good with { ContentType = null },
            "content-type-added" => good with { ContentType = Json },
            "as-version-1" => good with { Header = good.Header.Replace("v=2,", string.Empty, StringComparison.Ordinal) },
            "v-1" => good with { Header = good.Header.Replace("v=2,", "v=1,", StringComparison.Ordinal) },
            "v-3" => good with { Header = good.Header.Replace("v=2,", "v=3,", StringComparison.Ordinal) },
            "v-twice" => good with { Header = good.Header + ",v=2" },
            _ => good
        };
        using var request = call.ToRequest();
        if (change == "two-if-match")
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        if (change == "two-content-type")
            request.Content!.Headers.TryAddWithoutValidation("Content-Type", Json);

        using var client = host.ClientFrom();
        using var response = await client.SendAsync(request);

        await AssertRefusedAsync(response);
        Assert.Equal(version, await VersionAsync(host, listing));
    }

    /// <summary>Two values of one header, as the server gives them, are refused in both versions before the signature is looked at.</summary>
    [Theory]
    [InlineData(1, "Content-Type")]
    [InlineData(2, "Content-Type")]
    [InlineData(2, "If-Match")]
    public async Task T28_21_TwoOfOneHeader_AreAFaultOfForm(int version, string header)
    {
        var secret = PlatformTestHost.NewSecret();
        var settings = PlatformSettings.Read(
            name => name == PlatformSettings.KeysSetting ? PlatformTestHost.SettingOf([("k1", secret)]) : name == PlatformSettings.OpenSignUpSetting ? "off" : null,
            isDevelopment: true);
        var now = DateTimeOffset.UtcNow;
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/x";
        context.Request.Headers[PlatformSignature.HeaderName] = version == 1
            ? PlatformSignature.Header("k1", secret, now, PlatformSignature.NewNonce(), "GET", "/x", [], null, null)
            : PlatformSignature.HeaderV2("k1", secret, now, PlatformSignature.NewNonce(), "GET", "/x", [], null, null, null, null);
        Assert.Equal(version, (await PlatformSignature.VerifyAsync(context, settings, now, CancellationToken.None)).Call?.Version);

        context.Request.Headers[header] = new Microsoft.Extensions.Primitives.StringValues(["a", "a"]);

        Assert.Equal((null, PlatformSignature.Form), await PlatformSignature.VerifyAsync(context, settings, now, CancellationToken.None));
    }

    // ---- The nonces of accepted calls ----

    /// <summary>
    /// A read with a pass, which no row of <c>PlatformUses</c> guards: the second is 401 on this copy, in either
    /// version, and one nonce is one call whichever version it is sent with. A second copy of the
    /// engine has its own memory.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task T28_21_TheSameCallTwice_Is401TheSecondTime(int version)
    {
        await using var host = new PlatformTestHost();
        var (listing, authorization, target, _) = await ListingAsync(host);
        var nonce = PlatformSignature.NewNonce();
        var call = version == 1
            ? Sign(host, HttpMethod.Get, target, authorization: authorization, nonce: nonce)
            : SignV2(host, HttpMethod.Get, target, authorization: authorization, nonce: nonce);

        using (var first = await SendAsync(host, call))
            Assert.Equal(listing, (await JsonOf(first, HttpStatusCode.OK)).GetProperty("id").GetGuid());
        using (var second = await SendAsync(host, call))
            await AssertRefusedAsync(second);
        var other = version == 1
            ? SignV2(host, HttpMethod.Get, target, authorization: authorization, nonce: nonce)
            : Sign(host, HttpMethod.Get, target, authorization: authorization, nonce: nonce);
        using (var inTheOther = await SendAsync(host, other))
            await AssertRefusedAsync(inTheOther);
        Assert.Contains(host.LogCollector.Lines, l => l.Contains("Reason=replay", StringComparison.Ordinal));

        await using var copy = new PlatformTestHost(host);
        using (var there = await SendAsync(copy, call))
            Assert.Equal(HttpStatusCode.OK, there.StatusCode);
        using (var again = await SendAsync(host, call with { Header = Resigned() }))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        string Resigned() => (version == 1
            ? Sign(host, HttpMethod.Get, target, authorization: authorization)
            : SignV2(host, HttpMethod.Get, target, authorization: authorization)).Header;
    }

    /// <summary>A call sent many times at once is made once.</summary>
    [Fact]
    public async Task T28_21_TheSameCallAtTheSameTime_IsTakenOnce()
    {
        await using var host = new PlatformTestHost();
        var (_, authorization, target, _) = await ListingAsync(host);
        var call = SignV2(host, HttpMethod.Get, target, authorization: authorization);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var response = await SendAsync(host, call);
            return response.StatusCode;
        }));

        Assert.Single(answers, HttpStatusCode.OK);
        Assert.Equal(7, answers.Count(s => s == HttpStatusCode.Unauthorized));
    }

    /// <summary>A header the engine refuses uses up no nonce: the good call after it is taken.</summary>
    [Fact]
    public async Task T28_21_ARefusedCall_UsesUpNoNonce()
    {
        await using var host = new PlatformTestHost();
        var (_, authorization, target, _) = await ListingAsync(host);
        var call = SignV2(host, HttpMethod.Get, target, authorization: authorization);

        using (var refused = await SendAsync(host, call with { Target = target + "?x=1" }))
            await AssertRefusedAsync(refused);
        using var taken = await SendAsync(host, call);
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
    }

    /// <summary>
    /// A copy that holds as many nonces as it may drops none of them: a new call of version 2 is
    /// 503, with nothing done, one of version 1 goes on, a repeat is still 401, and one line a
    /// minute says so. Once the held calls are out of the window it takes calls again.
    /// </summary>
    [Fact]
    public async Task T28_21_AFullCopy_Answers503ToVersion2_DropsNone_AndVersion1GoesOn()
    {
        // The five calls of the arrangement (participant, bot, pass) are three of them signed; one more fits.
        await using var host = new SmallMemoryHost(capacity: 4);
        var (listing, authorization, target, body) = await ListingAsync(host);
        var nonces = host.Services.GetRequiredService<PlatformNonces>();
        Assert.Equal(3, nonces.Count);
        var version = await VersionAsync(host, listing);
        SignedCall Edit() => SignV2(host, HttpMethod.Put, target, Bytes(body), authorization, contentType: Json, ifMatch: ListingTestHarness.Tag(version));

        var last = SignV2(host, HttpMethod.Get, target, authorization: authorization);
        using (var taken = await SendAsync(host, last))
            Assert.Equal(HttpStatusCode.OK, taken.StatusCode);

        for (var i = 0; i < 2; i++)
        {
            using var full = await SendAsync(host, Edit());
            var answer = await JsonOf(full, HttpStatusCode.ServiceUnavailable);
            Assert.Equal("Try again shortly.", answer.GetProperty("error").GetString());
            Assert.Equal(TimeSpan.FromSeconds(5), full.Headers.RetryAfter?.Delta);
        }

        Assert.Equal((4, version), (nonces.Count, await VersionAsync(host, listing)));
        using (var repeated = await SendAsync(host, last))
            await AssertRefusedAsync(repeated);
        using (var inVersion1 = await SendAsync(host, Sign(host, HttpMethod.Get, target, authorization: authorization)))
            Assert.Equal(HttpStatusCode.OK, inVersion1.StatusCode);
        var line = Assert.Single(host.LogCollector.Lines, l => l.Contains("holds the most nonces", StringComparison.Ordinal));
        Assert.DoesNotContain(SignaturePart(last, "n"), line);

        host.Clock.Move(TimeSpan.FromSeconds(62));
        using var later = await SendAsync(host, Edit());
        await JsonOf(later, HttpStatusCode.OK);
        Assert.Equal(1, nonces.Count);

        static string SignaturePart(SignedCall call, string name) => PlatformSignatureTests.Part(call.Header, name);
    }

    // ---- The copy's memory alone ----

    private static PlatformCall CallAt(DateTimeOffset at, string keyId = "k1", string? nonce = null, int version = 2)
        => new(keyId, nonce ?? PlatformSignature.NewNonce(), at.ToUnixTimeSeconds(), version);

    [Fact]
    public void T28_21_ANonce_IsKept_WhileItsCallWouldBeAccepted_AndNoLonger()
    {
        var clock = new StillClock();
        var nonces = new PlatformNonces(clock);
        // Signed by a clock a minute ahead: accepted for two minutes from now.
        var ahead = CallAt(clock.Now.AddSeconds(60));
        var behind = CallAt(clock.Now.AddSeconds(-60));
        Assert.Equal(PlatformNonceUse.First, nonces.Use(ahead));
        Assert.Equal(PlatformNonceUse.First, nonces.Use(behind));
        Assert.True(nonces.IsUsed(ahead) && nonces.IsUsed(behind));

        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(PlatformNonceUse.TooLate, nonces.Use(behind));
        Assert.Equal(1, nonces.Count);
        clock.Now = clock.Now.AddSeconds(119);
        Assert.Equal(PlatformNonceUse.Used, nonces.Use(ahead));
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(PlatformNonceUse.TooLate, nonces.Use(ahead));
        Assert.Equal(0, nonces.Count);
    }

    [Fact]
    public void T28_21_ANonce_IsItsKeyIdsOwn_InEitherVersion()
    {
        var clock = new StillClock();
        var nonces = new PlatformNonces(clock);
        var nonce = PlatformSignature.NewNonce();

        Assert.Equal(PlatformNonceUse.First, nonces.Use(CallAt(clock.Now, nonce: nonce, version: 1)));
        Assert.Equal(PlatformNonceUse.Used, nonces.Use(CallAt(clock.Now, nonce: nonce, version: 2)));
        Assert.Equal(PlatformNonceUse.Used, nonces.Use(CallAt(clock.Now.AddSeconds(5), nonce: nonce)));
        Assert.Equal(PlatformNonceUse.First, nonces.Use(CallAt(clock.Now, "k2", nonce)));
    }

    /// <summary>Two minutes at the Platform's limit of calls a minute: 60,000 are held and not one is dropped for another.</summary>
    [Fact]
    public void T28_21_With60000Held_NoOtherIsTaken_AndNoneIsDropped()
    {
        var clock = new StillClock();
        var nonces = new PlatformNonces(clock);
        Assert.Equal(60_000, nonces.Capacity);
        var calls = Enumerable.Range(0, nonces.Capacity).Select(i => CallAt(clock.Now.AddSeconds(i % 60))).ToList();
        Assert.All(calls, c => Assert.Equal(PlatformNonceUse.First, nonces.Use(c)));

        Assert.Equal(PlatformNonceUse.Full, nonces.Use(CallAt(clock.Now)));
        Assert.Equal(60_000, nonces.Count);
        Assert.All(calls, c => Assert.Equal(PlatformNonceUse.Used, nonces.Use(c)));

        // A second past the oldest ones' minute their places are free, and only theirs.
        clock.Now = clock.Now.AddSeconds(61);
        Assert.Equal(PlatformNonceUse.First, nonces.Use(CallAt(clock.Now)));
        Assert.Equal(60_000 - 1_000 + 1, nonces.Count);
    }

    [Fact]
    public void T28_21_TheWarningOfAFullCopy_IsOneLineAMinute()
    {
        var clock = new StillClock();
        var nonces = new PlatformNonces(clock, capacity: 0);
        var log = new CountingLogger();

        nonces.WarnFull(log);
        nonces.WarnFull(log);
        Assert.Equal(1, log.Lines);
        clock.Now = clock.Now.AddMinutes(1);
        nonces.WarnFull(log);
        Assert.Equal(2, log.Lines);
    }

    private sealed class StillClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CountingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public int Lines { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, logLevel);
            Lines++;
        }
    }
}
