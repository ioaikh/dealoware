using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Api.Events;
using Dealoware.Api.Platform;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Contracts;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using static Dealoware.Api.Tests.PlatformContractExamples;

namespace Dealoware.Api.Tests;

/// <summary>
/// T25-22, T25-23, T25-24 (T25e, the engine's side of the contract with the Platform): the
/// folder <c>contracts/platform/v1/</c> against the engine's own code.
/// <list type="bullet">
/// <item>Each signed call of <c>requests/</c> gives its <c>Dealoware-Platform</c> header byte for
/// byte (the HMAC is deterministic), the engine's verifier takes it, and refuses it with any part
/// changed.</item>
/// <item>Each event message of <c>messages/</c> is the body the engine's writer gives for the same
/// event, byte for byte; its signature (and the deal's) checks with the published key (ES256 is
/// not deterministic, so a signature is verified, never compared); one changed byte fails both.
/// The deal inside the <c>deal</c> example is the deal the engine writes on a real accept.</item>
/// <item>The largest deal message the engine can make stays within <c>maxMessageBytes</c>.</item>
/// <item>Outside Development the engine refuses the published test-only keys.</item>
/// </list>
/// A change to the signed text, a route's target, a body's shape or a message's format fails this
/// class. Runs on SQLite, and in CI's PostgreSQL job, which names it.
/// </summary>
public class PlatformContractTests
{
    /// <summary>The cap the T25 task document sets on <c>maxMessageBytes</c>: 16 MiB.</summary>
    private const long MostMessageBytes = 16L * 1024 * 1024;

    private readonly ITestOutputHelper _output;

    public PlatformContractTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public static TheoryData<string> RequestNames() => Data(PlatformContract.Names("requests"));

    public static TheoryData<string> MessageNames() => Data(PlatformContract.Names("messages"));

    public static TheoryData<string, string> RequestChanges()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in PlatformContract.Names("requests"))
        {
            foreach (var change in new[] { "method", "target", "body", "authorization", "idempotency-key", "time", "nonce", "signature", "key-id" })
                data.Add(name, change);
        }

        return data;
    }

    // ---- The folder ----

    [Fact]
    public void T25_22_TheFolder_HoldsAnExampleOfEverySignedCall_AndAMessageOfEveryEventType()
    {
        Assert.Equal(Requests.Select(r => r.Name), PlatformContract.Names("requests"));
        Assert.Equal(Messages.Select(m => m.Name), PlatformContract.Names("messages"));
        Assert.Equal(EngineEvent.Types.Order(StringComparer.Ordinal), Messages.Select(m => m.Type).Order(StringComparer.Ordinal));
        foreach (var spec in Messages)
            Assert.Equal(spec.Type, MessageExample.Read(spec.Name).Type);

        // The powers' routes, a pass, a request key and an encoded target are all among the calls.
        var requests = PlatformContract.Names("requests").Select(RequestExample.Read).ToList();
        foreach (var route in new[] { "/platform/participants", "/contact", "/bots", "/key", "/cancel", "/platform/passes", "/platform/sessions/end" })
            Assert.Contains(requests, r => r.Target.Contains(route, StringComparison.Ordinal));
        Assert.Contains(requests, r => r.Authorization is not null && r.IdempotencyKey is not null);
        Assert.Contains(requests, r => r.Target.Contains('%', StringComparison.Ordinal) && r.Target.Contains('?', StringComparison.Ordinal));
        Assert.Contains(requests, r => r.Body.Length == 0);
        Assert.Contains(requests, r => r.BodyBytes.Length != r.Body.Length);
    }

    [Fact]
    public void T25_22_TheMaximum_IsAtMost16MiB()
    {
        var max = PlatformContract.MaxMessageBytes;

        Assert.InRange(max, 1, MostMessageBytes);
    }

    // ---- Signed calls (T20's signature) ----

    [Theory]
    [MemberData(nameof(RequestNames))]
    public async Task T25_22_EachRequestExample_GivesItsHeaderByteForByte_AndTheVerifierTakesIt(string name)
    {
        var keys = PlatformContract.Keys;
        var example = RequestExample.Read(name);

        Assert.Equal(keys.PlatformKeyId, example.KeyId);
        Assert.Equal(PlatformSignature.BodyHash(example.BodyBytes), example.BodySha256);
        var signedText = PlatformSignature.SignedText(
            example.Time.ToString(System.Globalization.CultureInfo.InvariantCulture), example.Nonce, example.Method, example.Target,
            example.BodySha256, example.Authorization, example.IdempotencyKey);
        Assert.Equal(example.SignedText, signedText);
        var header = PlatformSignature.Header(
            example.KeyId, keys.PlatformSecret, example.At, example.Nonce, example.Method, example.Target,
            example.BodyBytes, example.Authorization, example.IdempotencyKey);
        Assert.Equal(Encoding.UTF8.GetBytes(example.Header), Encoding.UTF8.GetBytes(header));

        var (call, refusal) = await VerifyAsync(example);

        Assert.Null(refusal);
        Assert.Equal(example.KeyId, call!.KeyId);
        Assert.Equal(example.Nonce, call.Nonce);
    }

    [Theory]
    [MemberData(nameof(RequestChanges))]
    public async Task T25_22_EachRequestExample_WithAPartChanged_IsRefused(string name, string change)
    {
        var example = RequestExample.Read(name);
        var parts = example.Header.Split(',');
        string WithPart(string part, string value) => string.Join(',', parts.Select(p => p.StartsWith(part + "=", StringComparison.Ordinal) ? $"{part}={value}" : p));

        var changed = change switch
        {
            "method" => example with { Method = example.Method == "GET" ? "POST" : "GET" },
            "target" => example with { Target = example.Target + "x" },
            "body" => example with { Body = example.Body + " " },
            "authorization" => example with { Authorization = example.Authorization is null ? Pass : example.Authorization + "x" },
            "idempotency-key" => example with { IdempotencyKey = example.IdempotencyKey is null ? "key-0001" : null },
            "time" => example with { Header = WithPart("t", (example.Time + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)) },
            "nonce" => example with { Header = WithPart("n", Nonce("another")) },
            "signature" => example with { Header = WithPart("sig", FlipFirst(example.Header.Split("sig=")[1])) },
            "key-id" => example with { Header = WithPart("kid", "contract-other") },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };

        var (call, refusal) = await VerifyAsync(changed);

        Assert.Null(call);
        Assert.Equal(change == "key-id" ? PlatformSignature.UnknownKey : PlatformSignature.Signature, refusal);
    }

    // ---- Event messages (T17's writer and signature) ----

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void T25_22_EachMessageExample_IsTheWritersBody_ByteForByte_WithItsHeaders(string name)
    {
        var keys = PlatformContract.Keys;
        var example = MessageExample.Read(name);
        var spec = Assert.Single(Messages, m => m.Name == name);

        var body = spec.Body(example.Deal);

        Assert.Equal(Encoding.UTF8.GetBytes(body), example.BodyBytes);
        Assert.Equal(EventHeaders.Of(spec.MessageId, keys.EventKeyId, example.Headers[EventHeaders.Signature]), example.Headers);
        Assert.Equal(EventMessages.Kind, example.Json.GetProperty("kind").GetString());
        Assert.Equal(spec.MessageId, example.Json.GetProperty("id").GetGuid());
        Assert.Equal(spec.EventId, example.Json.GetProperty("eventId").GetGuid());
        Assert.Equal(EngineEvent.CurrentFormatVersion, example.Json.GetProperty("formatVersion").GetInt32());
        Assert.InRange(example.BodyBytes.Length, 1, PlatformContract.MaxMessageBytes);
    }

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void T25_22_EachMessageExample_ChecksWithThePublishedKey(string name)
    {
        var keys = PlatformContract.Keys;
        var example = MessageExample.Read(name);

        Assert.Equal(keys.EventKeyId, example.Headers[EventHeaders.KeyId]);
        Assert.True(EventSigner.Verify(example.BodyBytes, example.Headers[EventHeaders.Signature], keys.EventPublicKey));
        if (example.Deal is { } deal)
        {
            Assert.Equal(keys.EventKeyId, deal.KeyId);
            Assert.True(EventSigner.Verify(Encoding.UTF8.GetBytes(deal.Body), deal.Signature, keys.EventPublicKey));
        }
    }

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void T25_22_EachMessageExample_WithOneByteChanged_FailsItsSignature_AndTheWriter(string name)
    {
        var keys = PlatformContract.Keys;
        var example = MessageExample.Read(name);
        var spec = Assert.Single(Messages, m => m.Name == name);
        // One character of the body's recipient, which every message has.
        var recipient = example.Json.GetProperty("recipient").GetString()!;
        var changed = example.Body.Replace(recipient, recipient[..^1] + (recipient[^1] == '0' ? '1' : '0'), StringComparison.Ordinal);
        Assert.Equal(example.Body.Length, changed.Length);
        Assert.NotEqual(example.Body, changed);

        Assert.False(EventSigner.Verify(Encoding.UTF8.GetBytes(changed), example.Headers[EventHeaders.Signature], keys.EventPublicKey));
        Assert.NotEqual(spec.Body(example.Deal), changed);
        if (example.Deal is { } deal)
        {
            var changedDeal = deal.Body.Replace("\"kind\"", "\"kinD\"", StringComparison.Ordinal);
            Assert.NotEqual(deal.Body, changedDeal);
            Assert.False(EventSigner.Verify(Encoding.UTF8.GetBytes(changedDeal), deal.Signature, keys.EventPublicKey));
        }
    }

    [Fact]
    public void T25_22_ThePublishedKeySet_IsWhatTheEnginePublishesForTheTestKey()
    {
        var keys = PlatformContract.Keys;
        using var signer = keys.Signer();

        var published = JsonNode.Parse(JsonSerializer.Serialize(signer.KeySet(), new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        Assert.True(JsonNode.DeepEquals(published, JsonNode.Parse(keys.KeySet.GetRawText())), published!.ToJsonString());
        // The private key's public point is the published one.
        using var key = ECDsa.Create(keys.EventKey);
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        Assert.Equal(keys.EventKey.Q.X, point.X);
        Assert.Equal(keys.EventKey.Q.Y, point.Y);
    }

    /// <summary>
    /// The <c>deal</c> example carries the deal the engine writes: the example listing made
    /// through the real create call by a participant the Platform made, started, offered and
    /// accepted, with this run's IDs, subs and time replaced by the example's. Byte for byte, so
    /// a change to the deal's shape fails here.
    /// </summary>
    [Fact]
    public async Task T25_22_TheDealExample_IsTheDealTheEngineWrites()
    {
        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, ListingJson, SellerEmail, BuyerEmail, DealOfferBody);
        var example = MessageExample.Read(Messages.Single(m => m.Type == EngineEvent.Deal).Name).Deal!;

        Assert.Equal(example.Body, real.AsExample());
        // The real deal's own messages have the example's shape: the same members in the same order.
        var shape = MembersOf(JsonDocument.Parse(MessageExample.Read(Messages.Single(m => m.Type == EngineEvent.Deal).Name).Body).RootElement);
        Assert.All(real.Messages(), m => Assert.Equal(shape, MembersOf(JsonDocument.Parse(m).RootElement)));
    }

    // ---- The largest deal message (T25-22; the task document's 2.7) ----

    /// <summary>
    /// The largest deal message a participant can make: a listing whose create body is full
    /// (1,048,576 bytes), every text at its cap as far as it goes, of the character that escapes
    /// to the most bytes, both contact emails at their cap of 256 characters, terms at their cap
    /// of 2,000. It is at most half of <c>maxMessageBytes</c>.
    /// </summary>
    [Fact]
    public async Task T25_22_TheLargestDealMessage_AParticipantCanMake_IsAtMostHalfOfTheMaximum()
    {
        var request = LargestListing.ForParticipant();
        var requestBytes = Encoding.UTF8.GetByteCount(request);
        Assert.InRange(requestBytes, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes - 8, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);

        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, request, Email('a'), Email('b'), LargestOffer());

        var largest = real.Messages().Max(m => Encoding.UTF8.GetByteCount(m));
        _output.WriteLine($"Create body {requestBytes:N0} bytes; deal {Encoding.UTF8.GetByteCount(real.Body):N0} bytes; largest deal message {largest:N0} bytes; maxMessageBytes {PlatformContract.MaxMessageBytes:N0}.");

        // Every byte of the body's text is 7 in the message: the deal escapes '<' to 6 bytes and
        // the message escapes the deal's backslash once more.
        Assert.True(largest > 7L * (requestBytes - 64 * 1024), $"The largest message ({largest:N0} bytes) is not the full listing's.");
        Assert.True(2L * largest <= PlatformContract.MaxMessageBytes, $"Twice the largest deal message ({largest:N0} bytes) is over maxMessageBytes.");
    }

    /// <summary>
    /// The largest deal message the engine can make at all: the operator's edit (E3, E4) sets a
    /// subject entity's name and description, each up to 4,096 characters, on a listing whose
    /// create body is already full, which no create body has room for. With all 50 entities so
    /// edited the message is over half of 16 MiB, so, as the T25 task document provides, the
    /// factor drops to 1.5: the message is at most two thirds of <c>maxMessageBytes</c>.
    /// </summary>
    [Fact]
    public async Task T25_22_TheLargestDealMessage_WithTheOperatorsEdits_IsAtMostTwoThirdsOfTheMaximum()
    {
        var request = LargestListing.ForOperatorEdits();
        var requestBytes = Encoding.UTF8.GetByteCount(request);
        Assert.InRange(requestBytes, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes - 8, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);

        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, request, Email('a'), Email('b'), LargestOffer(), async listing =>
        {
            var entities = (await ListingTestHarness.ListingWithContentAsync(host, listing)).Entities.Select(e => e.Id).ToList();
            Assert.Equal(Dealoware.Application.Artifacts.Validation.ArtifactValidator.MaxEntities, entities.Count);
            var text = LargestListing.Text(Dealoware.Domain.Artifacts.SubjectEntity.MaxTextLength);

            // The first entity through the operator's edit, which takes both texts at their cap;
            // the other 49 written to the store as that edit writes them (fifty edits through
            // the console, each reading the whole listing back, take over a minute).
            var session = await ListingTestHarness.AdminSessionAsync(host);
            using (var edit = await ListingTestHarness.AdminSendAsync(
                       host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
                       LargestListing.Json(new { name = text, description = text, entityId = entities[0] }),
                       await ListingTestHarness.AdminETagAsync(host, session, listing)))
            {
                Assert.True(edit.StatusCode == HttpStatusCode.OK, $"edit: {(int)edit.StatusCode} {await edit.Content.ReadAsStringAsync()}");
            }

            var rest = entities.Skip(1).ToList();
            Assert.Equal(rest.Count, await ListingTestHarness.ReadAsync(host, db => db.SubjectEntities
                .Where(e => rest.Contains(e.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Name, text).SetProperty(e => e.Description, text))));
            var edited = await ListingTestHarness.ListingWithContentAsync(host, listing);
            Assert.All(edited.Entities, e => Assert.Equal((text, text), (e.Name, e.Description)));
        });

        var largest = real.Messages().Max(m => Encoding.UTF8.GetByteCount(m));
        _output.WriteLine($"Create body {requestBytes:N0} bytes, then 50 entities' names and descriptions at their cap; deal {Encoding.UTF8.GetByteCount(real.Body):N0} bytes; largest deal message {largest:N0} bytes; maxMessageBytes {PlatformContract.MaxMessageBytes:N0}.");

        Assert.True(3L * largest <= 2L * PlatformContract.MaxMessageBytes, $"One and a half times the largest deal message ({largest:N0} bytes) is over maxMessageBytes.");
    }

    // ---- The published test-only keys (T25-23) ----

    [Fact]
    public void T25_23_TheEnginesFingerprints_AreTheKeysOfTheFolder()
    {
        var keys = PlatformContract.Keys;

        Assert.Equal(
            new[] { Convert.ToHexString(SHA256.HashData(keys.PlatformSecret)).ToLowerInvariant() },
            PublishedTestKeys.PlatformSecretFingerprints);
        Assert.Equal(
            new[] { (EventSigner.Base64Url(keys.EventKey.Q.X!), EventSigner.Base64Url(keys.EventKey.Q.Y!)) },
            PublishedTestKeys.EventKeyPoints);
        Assert.True(PublishedTestKeys.IsPlatformSecret(keys.PlatformSecret));
        Assert.True(PublishedTestKeys.IsEventKey(keys.EventKey));
        Assert.True(PublishedTestKeys.IsEventKey(keys.EventPublicKey));
        Assert.False(PublishedTestKeys.IsPlatformSecret(RandomNumberGenerator.GetBytes(32)));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(PublishedTestKeys.IsEventKey(other.ExportParameters(includePrivateParameters: false)));
    }

    [Fact]
    public void T25_23_ThePublishedPlatformKey_IsRefusedOutsideDevelopment_AndTakenInIt()
    {
        var keys = PlatformContract.Keys;
        // As the only key, beside a key of the operator's own, and under another key ID.
        var settings = new[]
        {
            keys.PlatformSetting,
            $"own-1:{Base64Url(RandomNumberGenerator.GetBytes(32))};{keys.PlatformSetting}",
            $"renamed:{keys.PlatformSecretText}"
        };

        foreach (var keysSetting in settings)
        {
            string? Read(string name) => name switch
            {
                PlatformSettings.KeysSetting => keysSetting,
                PlatformSettings.OpenSignUpSetting => "off",
                _ => null
            };

            var refused = Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(Read));
            Assert.Contains(PlatformSettings.KeysSetting, refused.Message);
            Assert.Contains("published test-only key", refused.Message);
            Assert.DoesNotContain(keys.PlatformSecretText, refused.Message);
            Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(Read, isDevelopment: false));

            Assert.True(PlatformSettings.Read(Read, isDevelopment: true).IdentitySet);
        }
    }

    [Fact]
    public void T25_23_ThePublishedEventKey_IsRefusedOutsideDevelopment_AsTheCurrentKeyOrARetiredOne_AndTakenInIt()
    {
        var keys = PlatformContract.Keys;
        var publicPem = EventSigningKeys.PublicKeyPemOf(keys.EventKeyPem);
        Func<string, string?> AsCurrent() => name => name switch
        {
            EventSigningKeys.KeySetting => keys.EventKeyPem,
            EventSigningKeys.KeyIdSetting => "2026-12",
            _ => null
        };
        var ownKey = EventSigningKeys.NewPrivateKeyPem();
        Func<string, string?> AsRetired() => name => name switch
        {
            EventSigningKeys.KeySetting => ownKey,
            EventSigningKeys.KeyIdSetting => "2027-01",
            EventSigningKeys.RetiredKeysSetting => EventSigningKeys.RetiredKeysJson(("2026-12", publicPem)),
            _ => null
        };

        var current = Assert.Throws<InvalidOperationException>(() => EventSigningKeyValidator.Load(AsCurrent(), isDevelopment: false));
        Assert.StartsWith(EventSigningKeys.KeySetting + " ", current.Message);
        Assert.Contains("published test-only key", current.Message);
        var retired = Assert.Throws<InvalidOperationException>(() => EventSigningKeyValidator.Load(AsRetired(), isDevelopment: false));
        Assert.StartsWith(EventSigningKeys.RetiredKeysSetting + " ", retired.Message);
        Assert.Contains("published test-only key", retired.Message);
        foreach (var message in new[] { current.Message, retired.Message })
        {
            Assert.DoesNotContain("PRIVATE KEY", message);
            Assert.DoesNotContain(EventSigner.Base64Url(keys.EventKey.D!), message);
        }

        Assert.Equal("2026-12", EventSigningKeyValidator.Load(AsCurrent(), isDevelopment: true).CurrentKeyId);
        Assert.Equal(2, EventSigningKeyValidator.Load(AsRetired(), isDevelopment: true).Published.Count);
    }

    // ---- CI (T25-24, the engine's side) ----

    [Fact]
    public void T25_24_CI_RunsThisClass_OnSqliteAndOnPostgreSql()
    {
        var ci = File.ReadAllText(Path.Combine(PlatformContract.RepoRoot(), ".github", "workflows", "ci.yml"));
        var filters = System.Text.RegularExpressions.Regex.Matches(ci, "--filter \"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();

        Assert.Contains(filters, f => f.Split('|').Contains($"FullyQualifiedName~{nameof(PlatformContractTests)}"));
        // The main job's only filter leaves out the PostgreSQL-only audit class, nothing of this one.
        Assert.Contains("FullyQualifiedName!~AdminAuditPostgres", filters);
        Assert.DoesNotContain(filters, f => f.Contains("!~", StringComparison.Ordinal) && f.Contains("PlatformContract", StringComparison.Ordinal));
    }

    // ---- The writer of the examples ----

    /// <summary>
    /// Writes <c>requests/</c> and <c>messages/</c> from <see cref="PlatformContractExamples"/>
    /// and the published keys (the deal from a real accept, as the check above makes it). Runs
    /// only with <c>DEALOWARE_CONTRACT_WRITE=1</c>; a new writing changes every ES256 signature,
    /// which the Platform verifies and never compares.
    /// </summary>
    [ContractWriteFact]
    public async Task WriteTheExamples()
    {
        var keys = PlatformContract.Keys;
        foreach (var spec in Requests)
        {
            var nonce = Nonce(spec.Name);
            var body = Encoding.UTF8.GetBytes(spec.Body);
            var seconds = At.ToUnixTimeSeconds();
            var bodyHash = PlatformSignature.BodyHash(body);
            PlatformContract.Write($"requests/{spec.Name}.json", json =>
            {
                json.WriteStartObject();
                json.WriteString("description", spec.Description);
                json.WriteString("keyId", keys.PlatformKeyId);
                json.WriteNumber("time", seconds);
                json.WriteString("nonce", nonce);
                json.WriteString("method", spec.Method);
                json.WriteString("target", spec.Target);
                json.WriteString("body", spec.Body);
                WriteStringOrNull(json, "authorization", spec.Authorization);
                WriteStringOrNull(json, "idempotencyKey", spec.IdempotencyKey);
                json.WriteString("bodySha256", bodyHash);
                json.WriteString("signedText", PlatformSignature.SignedText(
                    seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), nonce, spec.Method, spec.Target, bodyHash, spec.Authorization, spec.IdempotencyKey));
                json.WriteString("header", PlatformSignature.Header(
                    keys.PlatformKeyId, keys.PlatformSecret, At, nonce, spec.Method, spec.Target, body, spec.Authorization, spec.IdempotencyKey));
                json.WriteEndObject();
            });
        }

        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, ListingJson, SellerEmail, BuyerEmail, DealOfferBody);
        using var signer = keys.Signer();
        var dealBody = real.AsExample();
        var deal = new EventMessages.SignedDealText(dealBody, signer.Sign(dealBody), signer.KeyId);

        foreach (var spec in Messages)
        {
            var body = spec.Body(spec.Type == EngineEvent.Deal ? deal : null);
            var headers = EventHeaders.Of(spec.MessageId, signer.KeyId, signer.Sign(body));
            PlatformContract.Write($"messages/{spec.Name}.json", json =>
            {
                json.WriteStartObject();
                json.WriteString("description", spec.Description);
                json.WriteString("type", spec.Type);
                json.WriteStartObject("headers");
                foreach (var name in new[] { EventHeaders.MessageId, EventHeaders.KeyId, EventHeaders.Signature })
                    json.WriteString(name, headers[name]);
                json.WriteEndObject();
                json.WriteString("body", body);
                json.WriteEndObject();
            });
        }
    }

    // ---- Shared steps ----

    private static TheoryData<string> Data(IEnumerable<string> names)
    {
        var data = new TheoryData<string>();
        foreach (var name in names)
            data.Add(name);
        return data;
    }

    /// <summary>The engine's verifier on the example as a request, at the example's time, with the published key (Development).</summary>
    private static async Task<(PlatformCall? Call, string? Refusal)> VerifyAsync(RequestExample example)
    {
        var keys = PlatformContract.Keys;
        var settings = PlatformSettings.Read(
            name => name switch
            {
                PlatformSettings.KeysSetting => keys.PlatformSetting,
                PlatformSettings.OpenSignUpSetting => "off",
                _ => null
            },
            isDevelopment: true);
        var context = new DefaultHttpContext();
        context.Request.Method = example.Method;
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = example.Target;
        context.Request.Headers[PlatformSignature.HeaderName] = example.Header;
        if (example.Authorization is not null)
            context.Request.Headers.Authorization = example.Authorization;
        if (example.IdempotencyKey is not null)
            context.Request.Headers[PlatformSignature.IdempotencyKeyHeader] = example.IdempotencyKey;
        context.Request.Body = new MemoryStream(example.BodyBytes);
        return await PlatformSignature.VerifyAsync(context, settings, example.At, CancellationToken.None);
    }

    private static void WriteStringOrNull(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
            json.WriteNull(name);
        else
            json.WriteString(name, value);
    }

    /// <summary>Every member's path, in document order; an array by its first item.</summary>
    private static List<string> MembersOf(JsonElement element, string path = "")
    {
        var members = new List<string>();
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    members.Add($"{path}.{property.Name}:{property.Value.ValueKind}");
                    members.AddRange(MembersOf(property.Value, $"{path}.{property.Name}"));
                }

                break;
            case JsonValueKind.Array:
                if (element.GetArrayLength() > 0)
                    members.AddRange(MembersOf(element[0], path + "[0]"));
                break;
        }

        return members;
    }

    private static string FlipFirst(string text) => (text[0] == 'A' ? 'B' : 'A') + text[1..];

    private static string Base64Url(byte[] bytes) => EventSigner.Base64Url(bytes);

    /// <summary>A contact email at its cap of 256 characters, of the character that escapes most, with its one '@'.</summary>
    private static string Email(char tag)
        => LargestListing.Text(126) + tag + "@" + LargestListing.Text(Dealoware.Domain.Participants.Participant.ContactEmailMax - 128);

    /// <summary>An offer at its caps: terms of 2,000 escaping characters, a currency of three.</summary>
    private static object LargestOffer()
        => new { amount = 99_999_999.99m, currency = "<<<", terms = LargestListing.Text(Dealoware.Domain.Negotiations.OfferTerms.MaxLength) };
}
