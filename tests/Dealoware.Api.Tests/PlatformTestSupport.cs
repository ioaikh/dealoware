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

/// <summary>One signed call, kept whole so the same header can be sent again (a replay).</summary>
public sealed record SignedCall(HttpMethod Method, string Target, byte[] Body, string Header, string? Authorization, string? IdempotencyKey)
{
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
        if (Body.Length > 0 || Method != HttpMethod.Get)
        {
            request.Content = new ByteArrayContent(Body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        return request;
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
            db.ParticipantBudgets.Add(Dealoware.Domain.Budget.ParticipantBudget.Create(participant.Sub, 1000));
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
