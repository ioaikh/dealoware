using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dealoware.Api.Platform;
using Dealoware.Domain.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-01, T20-02, T20-02a (task document 2.3, 2.9, 3.4): the Platform's signed calls, the
/// engine with no Platform identity, and no replay of a power call. Runs on SQLite and in CI's
/// PostgreSQL job.
/// </summary>
public class PlatformSignatureTests
{
    // ---- T20-01: a signed call passes; every failure is 401 with nothing done ----

    [Fact]
    public async Task T20_01_ASignedCall_Passes()
    {
        await using var host = new PlatformTestHost();
        var platformRef = NewRef();

        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants", new { platformRef, contactEmail = NewEmail() });

        await JsonOf(response, HttpStatusCode.Created);
        Assert.True(await host.ReadAsync(db => db.Participants.AnyAsync(p => p.PlatformRef == platformRef)));
    }

    public static TheoryData<string> Failures => new()
    {
        "unknown-key", "time-ahead", "time-behind", "body", "nonce", "method", "target",
        "idempotency-changed", "idempotency-added", "idempotency-dropped",
        "malformed", "part-twice", "header-twice", "two-authorization", "two-idempotency", "other-deployment"
    };

    /// <summary>
    /// The host started and its first request served, before a test reads the time it signs for: so
    /// the call is checked within a moment of that time, not after the host's start-up, which on a
    /// slow machine takes longer than the second a time outside or inside the window leaves.
    /// </summary>
    private static async Task WarmAsync(PlatformTestHost host)
    {
        using var client = host.ClientFrom();
        using var warm = await client.GetAsync("/health");
        Assert.True(warm.IsSuccessStatusCode, $"/health: {(int)warm.StatusCode}");
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task T20_01_EachFailure_Is401_WithNothingDone(string failure)
    {
        await using var host = new PlatformTestHost();
        await WarmAsync(host);
        var rows = await UsesSinceAsync(host);
        var platformRef = NewRef();
        var body = Json(new { platformRef, contactEmail = NewEmail() });
        var target = "/platform/participants";
        var now = host.Clock.GetUtcNow();
        var good = Sign(host, HttpMethod.Post, target, body, idempotencyKey: failure == "idempotency-dropped" || failure == "idempotency-changed" ? "key-0001" : null);

        var call = failure switch
        {
            "unknown-key" => Sign(host, HttpMethod.Post, target, body, keyId: "k9", secret: host.Secret),
            // The header carries whole seconds and the engine reads its clock a moment later: the
            // next whole second keeps the call 61 seconds ahead when it is checked.
            "time-ahead" => Sign(host, HttpMethod.Post, target, body, at: DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + 1).AddSeconds(61)),
            "time-behind" => Sign(host, HttpMethod.Post, target, body, at: now.AddSeconds(-61)),
            "body" => good with { Body = Json(new { platformRef, contactEmail = NewEmail() }) },
            "nonce" => good with { Header = ReplacePart(good.Header, "n", PlatformSignature.NewNonce()) },
            "method" => good with { Method = HttpMethod.Put },
            "target" => good with { Target = target + "?x=1" },
            "idempotency-changed" => good with { IdempotencyKey = "key-0002" },
            "idempotency-added" => good with { IdempotencyKey = "key-0003" },
            "idempotency-dropped" => good with { IdempotencyKey = null },
            "malformed" => good with { Header = "kid=k1;t=1;n=x;sig=y" },
            "part-twice" => good with { Header = good.Header + ",kid=" + PlatformTestHost.KeyId },
            "other-deployment" => Sign(host, HttpMethod.Post, target, body, secret: PlatformTestHost.NewSecret()),
            _ => good
        };

        using var request = call.ToRequest();
        switch (failure)
        {
            case "header-twice":
                request.Headers.TryAddWithoutValidation(PlatformSignature.HeaderName, call.Header);
                break;
            case "two-authorization":
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer a");
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer b");
                break;
            case "two-idempotency":
                request.Headers.TryAddWithoutValidation(PlatformSignature.IdempotencyKeyHeader, "key-1");
                request.Headers.TryAddWithoutValidation(PlatformSignature.IdempotencyKeyHeader, "key-2");
                break;
        }

        using var client = host.ClientFrom();
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(PlatformSignature.Challenge, response.Headers.WwwAuthenticate.ToString());
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        Assert.False(await host.ReadAsync(db => db.Participants.AnyAsync(p => p.PlatformRef == platformRef)));
        Assert.Equal(rows, await UsesSinceAsync(host));
    }

    [Theory]
    [InlineData(-59)]
    [InlineData(59)]
    public async Task T20_01_ACallWithin59Seconds_EitherWay_Passes(int seconds)
    {
        await using var host = new PlatformTestHost();
        await WarmAsync(host);
        var now = host.Clock.GetUtcNow();
        // Whole seconds toward the engine's clock, so the call stays inside the window when checked.
        var at = seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + seconds)
            : DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + 1 + seconds);
        var call = Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() }, at: at);

        using var response = await SendAsync(host, call);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task T20_01_ATimePastTheCalendarsEnd_Is401_NotAnError_AndIsCountedAgainstItsAddress()
    {
        // Review fix M1: 12 digits reach past what a date can hold; the time is compared in whole
        // seconds, so such a call is outside the window like any other (with a key ID the engine
        // knows, as with one it does not), never a 500.
        await using var host = new PlatformTestHost(more: SpeedTestSupport.Limits(address: 2));
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host);
        const string peer = "198.51.100.88";

        for (var i = 0; i < 2; i++)
        {
            var good = Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() });
            using var response = await SendAsync(host, good with { Header = ReplacePart(good.Header, "t", "999999999999") }, peer);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(PlatformSignature.Challenge, response.Headers.WwwAuthenticate.ToString());
        }

        var third = Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() });
        using var counted = await SendAsync(host, third with { Header = ReplacePart(third.Header, "t", "999999999999") }, peer);
        await SpeedTestSupport.AssertRateLimitedAsync(counted);
    }

    [Fact]
    public async Task T20_01_TwoAuthorizationHeaders_OnAPassCall_Are401_AtTheSignature()
    {
        // Review fix (test 7): on a route that takes a pass, so the refusal is the signature's,
        // not the /platform routes' refusal of any Authorization.
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var pass = await IssuePassAsync(host, sub, NewSession());
        var call = Sign(host, HttpMethod.Get, "/profile", authorization: $"Bearer {pass}");

        using (var single = await SendAsync(host, Sign(host, HttpMethod.Get, "/profile", authorization: $"Bearer {pass}")))
            Assert.Equal(HttpStatusCode.OK, single.StatusCode);

        using var request = call.ToRequest();
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {pass}");
        using var client = host.ClientFrom();
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(PlatformSignature.Challenge, response.Headers.WwwAuthenticate.ToString());
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T20_01_TheSignature_CoversTheAuthorizationValue()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var passA = await IssuePassAsync(host, sub, NewSession());
        var passB = await IssuePassAsync(host, sub, NewSession());

        using var ok = await SendAsync(host, Sign(host, HttpMethod.Get, "/profile", authorization: $"Bearer {passA}"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var signedForA = Sign(host, HttpMethod.Get, "/profile", authorization: $"Bearer {passA}");
        using var swapped = await SendAsync(host, signedForA with { Authorization = $"Bearer {passB}" });
        Assert.Equal(HttpStatusCode.Unauthorized, swapped.StatusCode);
    }

    [Fact]
    public async Task T20_01_AnAbsoluteFormTarget_IsRefused()
    {
        var secret = PlatformTestHost.NewSecret();
        var settings = PlatformSettings.Read(key => key switch
        {
            PlatformSettings.KeysSetting => PlatformTestHost.SettingOf([("k1", secret)]),
            PlatformSettings.OpenSignUpSetting => "off",
            _ => null
        });
        var now = DateTimeOffset.UtcNow;

        async Task<string?> RefusalOf(string rawTarget, string signedTarget)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/platform/participants";
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
            context.Request.Headers[PlatformSignature.HeaderName] = PlatformSignature.Header(
                "k1", secret, now, PlatformSignature.NewNonce(), "POST", signedTarget, [], null, null);
            context.Request.Body = new MemoryStream();
            return (await PlatformSignature.VerifyAsync(context, settings, now, CancellationToken.None)).Refusal;
        }

        Assert.Null(await RefusalOf("/platform/participants", "/platform/participants"));
        // The target is signed exactly as sent: percent-encoding and all, never decoded.
        Assert.Null(await RefusalOf("/platform/participants?q=a%20b%2Fc", "/platform/participants?q=a%20b%2Fc"));
        Assert.Equal(PlatformSignature.Signature, await RefusalOf("/platform/participants?q=a%20b%2Fc", "/platform/participants?q=a b/c"));
        Assert.Equal(PlatformSignature.Form, await RefusalOf("https://api.example.com/platform/participants", "https://api.example.com/platform/participants"));
    }

    [Fact]
    public async Task T20_01_AnOverLimitAddress_WithABadHeader_Gets429()
    {
        await using var host = new PlatformTestHost(more: SpeedTestSupport.Limits(address: 2));
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host);
        const string peer = "198.51.100.77";

        HttpStatusCode last = default;
        for (var i = 0; i < 3; i++)
        {
            var bad = Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() }, secret: PlatformTestHost.NewSecret());
            using var response = await SendAsync(host, bad, peer);
            last = response.StatusCode;
            if (i < 2)
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            else
                await SpeedTestSupport.AssertRateLimitedAsync(response);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task T20_01_BothOfTwoSecrets_Work_AndARemovedSecret_Fails()
    {
        var first = PlatformTestHost.NewSecret();
        var second = PlatformTestHost.NewSecret();
        await using var both = new PlatformTestHost([(PlatformTestHost.KeyId, first), (PlatformTestHost.SecondKeyId, second)]);

        foreach (var (kid, secret) in both.Keys)
        {
            using var response = await SendAsync(both, Sign(both, HttpMethod.Post, "/platform/participants",
                new { platformRef = NewRef(), contactEmail = NewEmail() }, keyId: kid, secret: secret));
            await JsonOf(response, HttpStatusCode.Created);
        }

        // The first removed: its key ID is unknown now.
        await using var after = new PlatformTestHost([(PlatformTestHost.SecondKeyId, second)]);
        using var removed = await SendAsync(after, Sign(after, HttpMethod.Post, "/platform/participants",
            new { platformRef = NewRef(), contactEmail = NewEmail() }, keyId: PlatformTestHost.KeyId, secret: first));
        Assert.Equal(HttpStatusCode.Unauthorized, removed.StatusCode);
    }

    // ---- T20-02: no Platform identity; no row and one Warning a minute for a bad call ----

    public static TheoryData<string, string> PlatformRoutes => new()
    {
        { "POST", "/platform/participants" },
        { "PUT", "/platform/participants/participant:x/contact" },
        { "POST", "/platform/participants/participant:x/bots" },
        { "POST", $"/platform/bots/{Guid.Empty}/key" },
        { "POST", $"/platform/bots/{Guid.Empty}/cancel" },
        { "POST", "/platform/passes" },
        { "POST", "/platform/sessions/end" },
        { "PUT", "/platform/participants/participant:x/rating" },
        { "PUT", $"/platform/bots/{Guid.Empty}/rating" },
        { "PUT", $"/platform/listings/{Guid.Empty}/rating" },
    };

    [Theory]
    [MemberData(nameof(PlatformRoutes))]
    public async Task T20_02_WithNoIdentity_EveryPlatformRoute_Is404_SignedOrNot(string method, string target)
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var signed = Sign(host, new HttpMethod(method), target, new { platformRef = NewRef(), contactEmail = NewEmail() }, keyId: "k1", secret: PlatformTestHost.NewSecret());

        using var withHeader = await SendAsync(host, signed);
        using var client = host.ClientFrom();
        using var withoutHeader = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), target) { Content = new ByteArrayContent(signed.Body) });

        Assert.Equal(HttpStatusCode.NotFound, withHeader.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, withoutHeader.StatusCode);
        Assert.Equal(string.Empty, await withHeader.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T20_02_WithNoIdentity_AHeaderOnAnotherRoute_IsIgnored()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var party = await SpeedTestSupport.RegisterAsync(host);

        using var plain = await party.Client.GetAsync("/profile");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/profile");
        request.Headers.TryAddWithoutValidation(PlatformSignature.HeaderName, "kid=k1,t=1,n=garbage,sig=garbage");
        using var withHeader = await party.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(plain.StatusCode, withHeader.StatusCode);
        Assert.Equal(await plain.Content.ReadAsStringAsync(), await withHeader.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T20_02_UnsignedOrWronglySigned_WritesNoRow_AndOneWarningAMinute_WithNoSecret()
    {
        await using var host = new PlatformTestHost();
        var rows = await UsesSinceAsync(host);
        host.LogCollector.Clear();
        var calls = new List<SignedCall>();
        for (var i = 0; i < 5; i++)
            calls.Add(Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() }, secret: PlatformTestHost.NewSecret()));

        foreach (var call in calls)
        {
            using var response = await SendAsync(host, call, peer: $"198.51.100.{calls.IndexOf(call) + 1}");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var client = host.ClientFrom();
        using var unsigned = await client.PostAsync("/platform/participants", new ByteArrayContent(Json(new { platformRef = NewRef(), contactEmail = NewEmail() })));
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        Assert.Equal(rows, await UsesSinceAsync(host));
        var warnings = host.LogCollector.Lines.Where(l => l.Contains("Platform signature was refused", StringComparison.Ordinal)).ToList();
        var line = Assert.Single(warnings);
        Assert.Contains("Reason=signature", line);
        Assert.Contains($"Address={Dealoware.Api.Speed.SpeedLimitMiddleware.MaskedAddress("198.51.100.1")}", line);
        Assert.DoesNotContain("Address=198.51.100.1,", line);
        Assert.Contains("RefusedSinceLastLine=1", line);
        foreach (var call in calls)
        {
            Assert.DoesNotContain(call.Header, line);
            Assert.DoesNotContain(Part(call.Header, "n"), line);
            Assert.DoesNotContain(Part(call.Header, "sig"), line);
        }

        Assert.DoesNotContain(PlatformTestHost.SettingOf(host.Keys).Split(':')[1], string.Join('\n', host.LogCollector.Lines));

        // A minute on: the next line, with the count since the last.
        host.Clock.Move(TimeSpan.FromSeconds(61));
        using var later = await SendAsync(host, Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() }, secret: PlatformTestHost.NewSecret()));
        var next = host.LogCollector.Lines.Where(l => l.Contains("Platform signature was refused", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, next.Count);
        // Four more wrong signatures and the unsigned call were counted, not written; then this one.
        Assert.Contains("RefusedSinceLastLine=6", next[1]);
        Assert.Contains("Reason=signature", next[1]);
    }

    [Fact]
    public async Task T20_02_ABadHeader_OnTheAdminHostAndHealth_IsIgnored()
    {
        await using var host = new PlatformTestHost();
        const string bad = "kid=k1,t=1,n=garbage,sig=garbage";

        using var client = host.ClientFrom();
        using var health = new HttpRequestMessage(HttpMethod.Get, "/health");
        health.Headers.TryAddWithoutValidation(PlatformSignature.HeaderName, bad);
        using var healthAnswer = await client.SendAsync(health);
        Assert.NotEqual(HttpStatusCode.Unauthorized, healthAnswer.StatusCode);
        Assert.True(healthAnswer.IsSuccessStatusCode, $"/health: {(int)healthAnswer.StatusCode}");

        var session = await SpeedTestSupport.AdminSessionAsync(host);
        using var plain = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, "/admin/api/platform-uses", session);
        using var withHeader = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, "/admin/api/platform-uses", session,
            headers: new Dictionary<string, string> { [PlatformSignature.HeaderName] = bad });
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withHeader.StatusCode);
    }

    // ---- T20-02a: no replay of a power call ----

    [Fact]
    public async Task T20_02a_EachPowerRoute_CalledTwiceWithOneHeader_TheSecondIs401_AndChangesNothing()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var other = await CreateBotAsync(host, sub);
        var session = NewSession();
        await IssuePassAsync(host, sub, session);

        var calls = new[]
        {
            Sign(host, HttpMethod.Post, "/platform/participants", new { platformRef = NewRef(), contactEmail = NewEmail() }),
            Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = NewEmail() }),
            Sign(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "Second", scope = "assistant" }),
            Sign(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key"),
            Sign(host, HttpMethod.Post, $"/platform/bots/{other.BotId}/cancel"),
            Sign(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session = NewSession() }),
            Sign(host, HttpMethod.Post, "/platform/sessions/end", new { session }),
        };

        foreach (var call in calls)
        {
            using var first = await SendAsync(host, call);
            Assert.True(first.IsSuccessStatusCode, $"{call.Target}: {(int)first.StatusCode}");
            var rows = await UsesSinceAsync(host);
            var snapshot = await SnapshotAsync(host);

            using var second = await SendAsync(host, call);

            Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
            Assert.Equal(string.Empty, await second.Content.ReadAsStringAsync());
            Assert.Equal(rows, await UsesSinceAsync(host));
            Assert.Equal(snapshot, await SnapshotAsync(host));
        }
    }

    [Fact]
    public async Task T20_02a_AReplay_AfterARefusalOrANotFound_IsAlso401()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        using (var cancel = await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/cancel"))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var refused = Sign(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");
        var notFound = Sign(host, HttpMethod.Post, $"/platform/bots/{Guid.NewGuid()}/key");

        using (var first = await SendAsync(host, refused))
            Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        using (var first = await SendAsync(host, notFound))
            Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        var rows = await UsesSinceAsync(host);

        using var again = await SendAsync(host, refused);
        using var again2 = await SendAsync(host, notFound);

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, again2.StatusCode);
        Assert.Equal(rows, await UsesSinceAsync(host));
    }

    [Fact]
    public async Task T20_02a_AReplayedKeyReplace_ReturnsNoKey_AndTheFirstsKeyStillWorks()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, sub);
        var replace = Sign(host, HttpMethod.Post, $"/platform/bots/{bot.BotId}/key");

        using var first = await SendAsync(host, replace);
        var newKey = (await JsonOf(first, HttpStatusCode.OK)).GetProperty("apiKey").GetString()!;
        using var replay = await SendAsync(host, replace);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.DoesNotContain("dlw_", await replay.Content.ReadAsStringAsync());
        using var client = KeyClient(host, newKey);
        using var profile = await client.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    [Fact]
    public async Task T20_02a_AReplayedContactSet_DoesNotPutBackTheOlderEmail()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var older = Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = "older@example.com" });
        using (var a = await SendAsync(host, older))
            Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        using (var b = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = "newer@example.com" }))
            Assert.Equal(HttpStatusCode.OK, b.StatusCode);

        using var replay = await SendAsync(host, older);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("newer@example.com", await host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).Select(p => p.ContactEmail).SingleAsync()));
    }

    [Fact]
    public async Task T20_02a_APowerCallWhoseTransactionFailed_CanBeSentAgain_SignedAgain()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var call = Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = "after@example.com" });

        await PlatformUseFailure.AddAsync(host);
        try
        {
            await FailsAsync(host, call);
        }
        finally
        {
            await PlatformUseFailure.RemoveAsync(host);
        }

        Assert.NotEqual("after@example.com", await host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).Select(p => p.ContactEmail).SingleAsync()));

        // T28: this copy of the engine accepted the call once, so the same header is refused here now;
        // nothing was written for it, so another copy still takes it, and a new signature works anywhere.
        using (var copied = await SendAsync(host, call))
            Assert.Equal(HttpStatusCode.Unauthorized, copied.StatusCode);
        await using (var copy = new PlatformTestHost(host))
        using (var again = await SendAsync(copy, call))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using (var signedAgain = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = "after@example.com" }))
            Assert.Equal(HttpStatusCode.OK, signedAgain.StatusCode);
        Assert.Equal("after@example.com", await host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).Select(p => p.ContactEmail).SingleAsync()));
    }

    // ---- helpers ----

    /// <summary>The call fails on the server: a 500, or the test server's rethrown error.</summary>
    internal static async Task FailsAsync(PlatformTestHost host, SignedCall call)
    {
        HttpStatusCode? status;
        try
        {
            using var failed = await SendAsync(host, call);
            status = failed.StatusCode;
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
        {
            status = null;
        }

        Assert.True(status is null or HttpStatusCode.InternalServerError, $"expected a failure, got {(int?)status}");
    }

    internal static Task<int> UsesSinceAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.At >= host.Started));

    private static Task<string> SnapshotAsync(PlatformTestHost host)
        => host.ReadAsync(async db =>
        {
            var participants = await db.Participants.AsNoTracking().Where(p => p.CreatedAt >= host.Started)
                .Select(p => p.Sub + "|" + p.ContactEmail + "|" + p.Version).ToListAsync();
            var bots = await db.Bots.AsNoTracking().Where(b => b.CreatedAt >= host.Started)
                .Select(b => b.Id + "|" + b.Version + "|" + (b.CancelledAt != null)).ToListAsync();
            var keys = await db.ApiKeyCredentials.AsNoTracking().Where(k => k.CreatedAt >= host.Started)
                .Select(k => k.Id + "|" + (k.RevokedAt != null)).ToListAsync();
            var passes = await db.PlatformPasses.AsNoTracking().Where(p => p.CreatedAt >= host.Started).Select(p => p.Jti).ToListAsync();
            var revoked = await db.RevokedTokens.AsNoTracking().Select(r => r.Jti).ToListAsync();
            return string.Join(";", participants.Order()) + "#" + string.Join(";", bots.Order()) + "#" + string.Join(";", keys.Order())
                   + "#" + string.Join(";", passes.Order()) + "#" + revoked.Count;
        });

    internal static string Part(string header, string name)
        => header.Split(',').Select(p => p.Split('=', 2)).First(p => p[0] == name)[1];

    private static string ReplacePart(string header, string name, string value)
        => string.Join(',', header.Split(',').Select(p => p.StartsWith(name + "=", StringComparison.Ordinal) ? $"{name}={value}" : p));
}

/// <summary>
/// T20-02a, T20-22: a failure forced at the insert of a <see cref="PlatformUse"/> row, by a trigger
/// added for the test and removed after it (SQLite: in the host's own store; PostgreSQL: the tests
/// run one at a time).
/// </summary>
internal static class PlatformUseFailure
{
    public static Task AddAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(async db =>
        {
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE OR REPLACE FUNCTION \"t20_test_fail_platform_use\"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'forced by the test'; END; $$;");
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TRIGGER \"t20_test_fail_platform_use\" BEFORE INSERT ON \"PlatformUses\" FOR EACH ROW EXECUTE FUNCTION \"t20_test_fail_platform_use\"();");
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TRIGGER t20_test_fail_platform_use BEFORE INSERT ON \"PlatformUses\" BEGIN SELECT RAISE(ABORT, 'forced by the test'); END;");
            }

            return 0;
        });

    public static Task RemoveAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(async db =>
        {
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS \"t20_test_fail_platform_use\" ON \"PlatformUses\";");
                await db.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS \"t20_test_fail_platform_use\"();");
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS t20_test_fail_platform_use;");
            }

            return 0;
        });
}
