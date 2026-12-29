using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Platform;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20: a test host with a Platform identity (one or two key IDs with their secrets, open sign-up
/// off), and the Platform's signed calls. Without keys it is an engine with no Platform identity
/// (open sign-up as given).
/// </summary>
public class PlatformTestHost : SpeedWebApplicationFactory
{
    public const string KeyId = "k1";
    public const string SecondKeyId = "k2";

    public PlatformTestHost(
        IReadOnlyList<(string KeyId, byte[] Secret)>? keys = null,
        string? openSignUp = null,
        IReadOnlyDictionary<string, string?>? more = null)
        : base(SettingsOf(keys ??= [(KeyId, NewSecret())], openSignUp, more))
    {
        Keys = keys;
    }

    /// <summary>Another copy of the engine on the same database, with the same Platform keys.</summary>
    public PlatformTestHost(PlatformTestHost sameStore)
        : base(sameStore)
    {
        Keys = sameStore.Keys;
    }

    /// <summary>An engine with no Platform identity.</summary>
    public static PlatformTestHost WithoutIdentity(string? openSignUp = null) => new([], openSignUp);

    public IReadOnlyList<(string KeyId, byte[] Secret)> Keys { get; }

    public byte[] Secret => Keys[0].Secret;

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(32);

    public static string SettingOf(IEnumerable<(string KeyId, byte[] Secret)> keys)
        => string.Join(';', keys.Select(k => $"{k.KeyId}:{Base64Url.EncodeToString(k.Secret)}"));

    private static Dictionary<string, string?> SettingsOf(
        IReadOnlyList<(string KeyId, byte[] Secret)> keys,
        string? openSignUp,
        IReadOnlyDictionary<string, string?>? more)
    {
        var settings = new Dictionary<string, string?>
        {
            [PlatformSettings.KeysSetting] = SettingOf(keys),
            [PlatformSettings.OpenSignUpSetting] = openSignUp ?? (keys.Count > 0 ? "off" : "on")
        };
        foreach (var (key, value) in more ?? new Dictionary<string, string?>())
            settings[key] = value;
        return settings;
    }
}

/// <summary>
/// One signed call, kept whole so the same header can be sent again (a replay). T28: a call of
/// version 2 sends its <see cref="ContentType"/> exactly as given, or none; one of version 1 with a
/// body sends <c>application/json</c>.
/// </summary>
public sealed record SignedCall(HttpMethod Method, string Target, byte[] Body, string Header, string? Authorization, string? IdempotencyKey)
{
    public int Version { get; init; } = 1;

    public string? ContentType { get; init; }

    public string? IfMatch { get; init; }

    public HttpRequestMessage ToRequest(string? peer = null)
    {
        var request = new HttpRequestMessage(Method, Target);
        request.Headers.TryAddWithoutValidation(PlatformSignature.HeaderName, Header);
        if (Authorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", Authorization);
        if (IdempotencyKey is not null)
            request.Headers.TryAddWithoutValidation(PlatformSignature.IdempotencyKeyHeader, IdempotencyKey);
        if (peer is not null)
            request.Headers.TryAddWithoutValidation(SpeedWebApplicationFactory.PeerHeader, peer);
        if (IfMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", IfMatch);
        if (Body.Length > 0 || Method != HttpMethod.Get)
        {
            request.Content = new ByteArrayContent(Body);
            if (Version == 1)
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            else if (ContentType is not null)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", ContentType);
        }

        return request;
    }
}

/// <summary>Signs every request as the Platform does for a participant's pass: the signature covers the <c>Authorization</c> value and the key.</summary>
internal sealed class PassSigner(PlatformTestHost host, string pass) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var key = request.Headers.TryGetValues(PlatformSignature.IdempotencyKeyHeader, out var keys) ? keys.Single() : null;
        var call = PlatformTestSupport.Sign(host, request.Method, request.RequestUri!.PathAndQuery, body, $"Bearer {pass}", key);
        request.Headers.TryAddWithoutValidation(PlatformSignature.HeaderName, call.Header);
        request.Headers.TryAddWithoutValidation("Authorization", call.Authorization);
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// T22h: one side that has an assistant key and no other: its participant, its assistant key's client,
/// the owner's client, which acts through the Platform's pass alone, and every identifying value it has.
/// </summary>
internal sealed record PassSide(string Sub, HttpClient Assistant, HttpClient Owner, Guid BotId, IReadOnlyList<string> Identifying)
{
    /// <summary>
    /// A participant through <c>POST /platform/participants</c>, its one bot, an <c>assistant</c>,
    /// through <c>POST /platform/participants/{sub}/bots</c>, and a pass through
    /// <c>POST /platform/passes</c>, every call signed by the Platform.
    /// </summary>
    public static async Task<PassSide> MakeAsync(PlatformTestHost host, string role)
    {
        var displayName = $"{role} {TestIds.Letters(10)}";
        var email = PlatformTestSupport.NewEmail();
        var platformRef = PlatformTestSupport.NewRef();
        var (sub, _) = await PlatformTestSupport.CreateParticipantAsync(host, platformRef, email, displayName);
        var botName = $"Helper of {displayName}";
        var botRef = PlatformTestSupport.NewRef("bot");
        var bot = await PlatformTestSupport.CreateBotAsync(host, sub, "assistant", botRef, botName);
        var pass = await PlatformTestSupport.IssuePassAsync(host, sub, PlatformTestSupport.NewSession());

        var participant = await ListingTestHarness.ReadAsync(host, db => db.Participants.AsNoTracking().Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());
        var bots = await ListingTestHarness.ReadAsync(host, db => db.Bots.AsNoTracking()
            .Where(b => b.ParticipantId == participant).Select(b => b.Scope).ToListAsync());
        Assert.Equal(["assistant"], bots);

        IReadOnlyList<string> identifying = [sub, platformRef, displayName, email, email.Split('@')[0], bot.ApiKey, bot.BotId.ToString("D"), botName, botRef, pass];
        return new PassSide(sub, PlatformTestSupport.KeyClient(host, bot.ApiKey), host.CreateDefaultClient(new PassSigner(host, pass)), bot.BotId, identifying);
    }
}

internal static class PlatformTestSupport
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static byte[] Json(object? body) => body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body, Web);

    /// <summary>A call signed with the host's first key (or the one given), at the host's clock (or the time given).</summary>
    public static SignedCall Sign(
        PlatformTestHost host,
        HttpMethod method,
        string target,
        object? body = null,
        string? authorization = null,
        string? idempotencyKey = null,
        string? keyId = null,
        byte[]? secret = null,
        DateTimeOffset? at = null,
        string? nonce = null)
    {
        var bytes = body as byte[] ?? Json(body);
        var kid = keyId ?? host.Keys[0].KeyId;
        var key = secret ?? host.Keys.FirstOrDefault(k => k.KeyId == kid).Secret ?? host.Secret;
        var header = PlatformSignature.Header(
            kid, key, at ?? host.Clock.GetUtcNow(), nonce ?? PlatformSignature.NewNonce(),
            method.Method, target, bytes, authorization, idempotencyKey);
        return new SignedCall(method, target, bytes, header, authorization, idempotencyKey);
    }

    /// <summary>T28: a call signed with version 2, by the host's first key at the host's clock (or the time given).</summary>
    public static SignedCall SignV2(
        PlatformTestHost host,
        HttpMethod method,
        string target,
        object? body = null,
        string? authorization = null,
        string? idempotencyKey = null,
        string? contentType = null,
        string? ifMatch = null,
        DateTimeOffset? at = null,
        string? nonce = null)
    {
        var bytes = body as byte[] ?? Json(body);
        var header = PlatformSignature.HeaderV2(
            host.Keys[0].KeyId, host.Secret, at ?? host.Clock.GetUtcNow(), nonce ?? PlatformSignature.NewNonce(),
            method.Method, target, bytes, authorization, idempotencyKey, contentType, ifMatch);
        return new SignedCall(method, target, bytes, header, authorization, idempotencyKey) { Version = 2, ContentType = contentType, IfMatch = ifMatch };
    }

    public static async Task<HttpResponseMessage> SendAsync(PlatformTestHost host, SignedCall call, string? peer = null)
    {
        using var client = host.ClientFrom();
        using var request = call.ToRequest(peer);
        return await client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> SignedAsync(
        PlatformTestHost host, HttpMethod method, string target, object? body = null, string? authorization = null, string? idempotencyKey = null, string? peer = null)
        => SendAsync(host, Sign(host, method, target, body, authorization, idempotencyKey), peer);

    public static async Task<JsonElement> JsonOf(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static string NewRef(string kind = "acct") => $"{kind}-{TestIds.Letters(12)}";

    public static string NewEmail() => $"user.{TestIds.Letters(10).ToLowerInvariant()}@example.com";

    public static string NewSession() => "session-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));

    /// <summary>A participant made by the Platform: its sub and ID.</summary>
    public static async Task<(string Sub, Guid Id)> CreateParticipantAsync(PlatformTestHost host, string? platformRef = null, string? email = null, string? displayName = "Seller")
    {
        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/participants",
            new { platformRef = platformRef ?? NewRef(), contactEmail = email ?? NewEmail(), displayName });
        var body = await JsonOf(response, HttpStatusCode.Created);
        var sub = body.GetProperty("participant").GetString()!;
        var id = await host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());
        return (sub, id);
    }

    public sealed record MadeBot(Guid BotId, string ApiKey, string Prefix);

    public static async Task<MadeBot> CreateBotAsync(PlatformTestHost host, string sub, string scope = "full", string? platformRef = null, string name = "Price watcher")
    {
        using var response = await SignedAsync(host, HttpMethod.Post, $"/platform/participants/{sub}/bots",
            new { platformRef = platformRef ?? NewRef("bot"), name, scope });
        var body = await JsonOf(response, HttpStatusCode.Created);
        return new MadeBot(body.GetProperty("botId").GetGuid(), body.GetProperty("apiKey").GetString()!, body.GetProperty("apiKeyPrefix").GetString()!);
    }

    public static async Task<string> IssuePassAsync(PlatformTestHost host, string sub, string session)
    {
        using var response = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session });
        var body = await JsonOf(response, HttpStatusCode.Created);
        return body.GetProperty("pass").GetString()!;
    }

    /// <summary>A request made with a pass, signed by the Platform (the signature covers the <c>Authorization</c> value).</summary>
    public static Task<HttpResponseMessage> WithPassAsync(PlatformTestHost host, string pass, HttpMethod method, string target, object? body = null, string? peer = null)
        => SignedAsync(host, method, target, body, authorization: $"Bearer {pass}", peer: peer);

    /// <summary>A client signed in with a key (the <c>ApiKey</c> scheme), as register's clients are.</summary>
    public static HttpClient KeyClient(PlatformTestHost host, string apiKey, string? peer = null)
    {
        var client = host.ClientFrom(peer);
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {apiKey}");
        return client;
    }

    /// <summary>Marks a participant's contact email verified, as the Platform's contact set does, directly in the store.</summary>
    public static Task MarkVerifiedAsync(SpeedWebApplicationFactory host, string sub, string? email = null)
        => host.ReadAsync(db =>
        {
            DateTimeOffset? now = DateTimeOffset.UtcNow;
            var mail = email ?? NewEmail();
            return db.Participants.Where(p => p.Sub == sub).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.ContactEmail, mail)
                .SetProperty(p => p.ContactEmailVerifiedAt, now));
        });

    /// <summary>A participant made by the Platform, with a <c>full</c> bot whose key signs its client in.</summary>
    public static async Task<ListingParty> PlatformPartyAsync(PlatformTestHost host, string? email = null)
    {
        var (sub, _) = await CreateParticipantAsync(host, email: email);
        var bot = await CreateBotAsync(host, sub);
        return new ListingParty(KeyClient(host, bot.ApiKey), sub, bot.ApiKey);
    }

    /// <summary>
    /// A participant with a participant key and no mark, as open sign-up made them before the rule
    /// (on a host with sign-up off, written straight to the store).
    /// </summary>
    public static async Task<ListingParty> UnmarkedPartyAsync(SpeedWebApplicationFactory host, string? email = null)
    {
        var participant = Dealoware.Domain.Participants.Participant.Create("Before the rule");
        participant.UpdateContactEmail(email ?? NewEmail());
        var (credential, key) = Dealoware.Domain.Participants.ApiKeyCredential.Create(participant.Id);
        await host.ReadAsync(db =>
        {
            db.Participants.Add(participant);
            db.ApiKeyCredentials.Add(credential);
            return db.SaveChangesAsync();
        });
        var client = host.ClientFrom();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");
        return new ListingParty(client, participant.Sub, key);
    }

    /// <summary>A bot written straight to the store for a participant (an engine with no Platform cannot make one).</summary>
    public static Task<string> StoredBotKeyAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string sub, string scope)
        => ListingTestHarness.ReadAsync(host, async db =>
        {
            var id = await db.Participants.Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync();
            var bot = Dealoware.Domain.Participants.Bot.Create(id, NewRef("bot"), "Stored bot", scope, DateTimeOffset.UtcNow);
            var (credential, key) = Dealoware.Domain.Participants.ApiKeyCredential.CreateForBot(bot);
            db.Bots.Add(bot);
            db.ApiKeyCredentials.Add(credential);
            await db.SaveChangesAsync();
            return key;
        });

    public static Task<int> UsesAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(db => db.PlatformUses.CountAsync());

    public static Task<List<Dealoware.Domain.Platform.PlatformUse>> UseRowsAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(db => db.PlatformUses.AsNoTracking().ToListAsync());

    public static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
