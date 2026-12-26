using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Net.Http.Headers;

namespace Dealoware.Api.Auth;

/// <summary>T20 (task document 2.10): what a checked credential is.</summary>
public enum CallerKind
{
    /// <summary>An API key.</summary>
    Key,

    /// <summary>A token from <c>POST /auth/token</c> (audience <c>dealoware-api</c>).</summary>
    Token,

    /// <summary>The Platform's pass for one participant (audience <c>dealoware-pass</c>), used only on a signed call.</summary>
    Pass,
}

/// <summary>
/// A caller whose credential was checked and is valid: the participant's sub and ID, the key's ID
/// (for a token, the key it was issued from, when it says so), and for a token or a pass its
/// <c>jti</c> and expiry. T20: what the credential is (<see cref="Kind"/>), the bot its key
/// belongs to (null for a participant key, and for a pass), and its scope (<c>full</c> or
/// <c>assistant</c>; a participant key, a token that names no key and a pass are <c>full</c>).
/// </summary>
public sealed record CheckedCaller(
    string Sub,
    Guid ParticipantId,
    Guid? KeyId,
    string? Jti,
    DateTimeOffset? TokenExpiresAt,
    bool IsApiKey,
    CallerKind Kind = CallerKind.Key,
    Guid? BotId = null,
    string Scope = Bot.ScopeFull)
{
    /// <summary>Whether the caller is a bot's key or a token from one.</summary>
    public bool IsBot => BotId is not null;

    /// <summary>Whether the caller's scope is <c>assistant</c> (the assistant doorway only).</summary>
    public bool IsAssistantScope => string.Equals(Scope, Bot.ScopeAssistant, StringComparison.Ordinal);

    /// <summary>Whether the caller is the Platform's pass.</summary>
    public bool IsPass => Kind == CallerKind.Pass;
}

/// <summary>
/// T18 (E6.6, task document §2.8): the checks of participants' credentials, each copy's one
/// instance (not a static class, so tests do not share it).
/// <list type="bullet">
/// <item>After a credential is checked in full, the result is kept under the SHA-256 of the
/// credential until <see cref="Keep"/> after the moment its check began (before any lookup), and
/// for a token no later than its own expiry. So a change committed at any time after the check read
/// the database is seen within 50 seconds.</item>
/// <item>Only valid results are kept. At most <see cref="Capacity"/> entries (<c>MemoryCache</c>
/// <c>SizeLimit</c>, each of size 1, never evicted early); when it is full a new result is not
/// kept, and that credential is checked in full on its next request too.</item>
/// <item>The full check of a token: signature, lifetime, its <c>jti</c> not revoked, the key in
/// <c>dlw_key</c> not revoked and the participant's, the participant active and not deleted. Of a
/// key: found, not revoked, the participant active and not deleted.</item>
/// <item>T24 (E6.7, T24 task document 3.2): whether the participant is active is looked at last, when
/// the rest of the check has passed. When it is the only failing point there is no caller, as
/// before, and the request gets a <see cref="SuspensionNotice"/> for its 401's body. A refused
/// check is never kept, so a reinstatement acts on the next call.</item>
/// <item>On the copy that made a change, the change acts at once: a cancelled key, a revoked
/// <c>jti</c> or a deactivated or deleted participant marks the moment, and an entry whose check
/// began before it is not used.</item>
/// </list>
/// The admin console's session check is not kept here: it reads the database on every request.
/// <para>
/// T20 (task document 2.6, 2.10): a key's full check reads its bot and scope from the key row it
/// already reads; a token's scope is that of the key named by <c>dlw_key</c>. A pass (a token of
/// audience <c>dealoware-pass</c>) is checked as a token of its own audience: signature,
/// lifetime, <c>jti</c> not revoked, participant active and not deleted, and the request signed by
/// the Platform. Its result is kept as a token's, but whether the request in hand is signed is
/// decided on every request (<see cref="Platform.PlatformSignature"/>), never kept: a pass, or a
/// kept result of kind pass, on a request that is not signed has no caller, and the request is
/// marked (<see cref="PassUnsignedItemKey"/>) for the counting step to answer 401.
/// </para>
/// </summary>
public sealed class CallerCheck : IDisposable
{
    /// <summary>The request item that holds this request's checked caller, or <see cref="NoCaller"/>.</summary>
    public const string ItemKey = "Dealoware.CheckedCaller";

    /// <summary>The claim a token carries with the ID of the key it was issued from.</summary>
    public const string KeyClaim = JwtService.KeyClaim;

    /// <summary>How long a valid result is kept, from the moment its check began.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(50);

    public const int DefaultCapacity = 100_000;

    /// <summary>Stored in <see cref="ItemKey"/> when the request's credential was checked and is not valid, or there is none.</summary>
    public static readonly object NoCaller = new();

    /// <summary>T20: set on a request that carries a pass but is not a signed call (answered 401).</summary>
    public const string PassUnsignedItemKey = "Dealoware.PassUnsigned";

    private const string BearerScheme = "Bearer";
    private const string ApiKeyScheme = "ApiKey";

    private readonly TimeProvider _clock;
    private readonly MemoryCache _cache;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _keysDropped = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _participantsDropped = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _tokensDropped = new(StringComparer.Ordinal);

    public CallerCheck(TimeProvider clock)
        : this(clock, DefaultCapacity)
    {
    }

    public CallerCheck(TimeProvider clock, int capacity)
    {
        _clock = clock;
        Capacity = capacity;
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = capacity });
    }

    public int Capacity { get; }

    /// <summary>Entries held now (tests).</summary>
    public int Count => _cache.Count;

    private sealed record Entry(CheckedCaller Caller, DateTimeOffset StartedAt, DateTimeOffset ExpiresAt);

    /// <summary>T24: a check's result: the caller, or why a working credential has none.</summary>
    private readonly record struct Result(CheckedCaller? Caller, SuspensionNotice? Suspension = null);

    /// <summary>
    /// T24: the last step of every full check: the caller, unless its participant is suspended; then
    /// no caller, and the notice for the answer.
    /// </summary>
    private static Result Decide(Participant participant, CheckedCaller caller, IServiceProvider services)
        => participant.IsActive
            ? new Result(caller)
            : new Result(null, SuspensionNotice.Of(participant, caller.IsAssistantScope, services.GetRequiredService<IFieldPolicy>()));

    /// <summary>The credential the request carries in its Authorization header, if any, and whether it is a key.</summary>
    public static (string Credential, bool IsApiKey)? CredentialOf(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue(HeaderNames.Authorization, out var header))
            return null;
        var value = header.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (value.StartsWith(BearerScheme + " ", StringComparison.OrdinalIgnoreCase))
        {
            var credential = value[(BearerScheme.Length + 1)..].Trim();
            if (credential.Length == 0)
                return null;
            return (credential, credential.StartsWith("dlw_", StringComparison.Ordinal));
        }

        if (value.StartsWith(ApiKeyScheme + " ", StringComparison.OrdinalIgnoreCase))
        {
            var key = value[(ApiKeyScheme.Length + 1)..].Trim();
            return key.Length == 0 ? null : (key, true);
        }

        return null;
    }

    /// <summary>
    /// The request's caller: the one already checked on this request if any, otherwise its
    /// credential checked (from the kept results unless <paramref name="fresh"/>) and stored on the
    /// request.
    /// </summary>
    public async Task<CheckedCaller?> CallerOfAsync(HttpContext context, bool fresh, CancellationToken cancellationToken, bool tokenWithoutKeyAllowed = false)
    {
        if (context.Items.TryGetValue(ItemKey, out var stored))
            return stored as CheckedCaller;

        CheckedCaller? caller = null;
        if (CredentialOf(context) is { } credential)
        {
            var signed = Platform.PlatformSignature.IsSigned(context);
            var isPass = !credential.IsApiKey && JwtService.LooksLikePass(credential.Credential);
            if (isPass && !signed)
                context.Items[PassUnsignedItemKey] = true;
            else
            {
                (caller, var suspension) = await CheckAsync(credential.Credential, credential.IsApiKey, fresh, context.RequestServices, cancellationToken, tokenWithoutKeyAllowed, signed);
                if (suspension is not null)
                    context.Items[SuspensionNotice.ItemKey] = suspension;
            }
        }

        context.Items[ItemKey] = (object?)caller ?? NoCaller;
        return caller;
    }

    /// <summary>
    /// One credential's check: a kept result if one may be used, otherwise the full check. T20: a
    /// pass (a token of audience <c>dealoware-pass</c>) is checked only when
    /// <paramref name="signed"/> (the request is a signed call of the Platform, decided on this
    /// request); a kept result of kind pass is not used otherwise.
    /// </summary>
    private async Task<Result> CheckAsync(string credential, bool isApiKey, bool fresh, IServiceProvider services, CancellationToken cancellationToken, bool tokenWithoutKeyAllowed, bool signed)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(credential)));
        var startedAt = _clock.GetUtcNow();
        if (!fresh && _cache.TryGetValue(hash, out Entry? entry) && entry is not null)
        {
            if (entry.Caller.IsPass && !signed)
                return default;
            if (startedAt < entry.ExpiresAt && !Dropped(entry))
                return new Result(entry.Caller);
            _cache.Remove(hash);
        }

        var isPass = !isApiKey && JwtService.LooksLikePass(credential);
        if (isPass && !signed)
            return default;

        var result = isApiKey
            ? await CheckKeyAsync(credential, services, cancellationToken)
            : isPass
                ? await CheckPassAsync(credential, startedAt, services, cancellationToken)
                : await CheckTokenAsync(credential, fresh && !tokenWithoutKeyAllowed, services, cancellationToken);
        if (result.Caller is not { } caller)
            return result;

        var expiresAt = startedAt + Keep;
        if (caller.TokenExpiresAt is { } tokenExpiry && tokenExpiry < expiresAt)
            expiresAt = tokenExpiry;
        var now = _clock.GetUtcNow();
        if (expiresAt > now)
        {
            _cache.Set(hash, new Entry(caller, startedAt, expiresAt), new MemoryCacheEntryOptions
            {
                Size = 1,
                Priority = CacheItemPriority.NeverRemove,
                AbsoluteExpirationRelativeToNow = expiresAt - now,
            });
        }

        return result;
    }

    /// <summary>A key was cancelled: its results (and its tokens') are not used again on this copy.</summary>
    public void DropKey(Guid keyId) => Mark(_keysDropped, keyId);

    /// <summary>A token was revoked: its result is not used again on this copy.</summary>
    public void DropToken(string jti) => Mark(_tokensDropped, jti);

    /// <summary>A participant was deactivated or deleted: none of its results is used again on this copy.</summary>
    public void DropParticipant(Guid participantId) => Mark(_participantsDropped, participantId);

    private void Mark<TKey>(ConcurrentDictionary<TKey, DateTimeOffset> marks, TKey key) where TKey : notnull
    {
        var now = _clock.GetUtcNow();
        marks[key] = now;
        // A mark older than the longest an entry is kept stops mattering.
        foreach (var old in marks.Where(kv => now - kv.Value > Keep + Keep).Select(kv => kv.Key).ToList())
            marks.TryRemove(old, out _);
    }

    private bool Dropped(Entry entry)
    {
        var caller = entry.Caller;
        return (caller.KeyId is { } key && _keysDropped.TryGetValue(key, out var keyMark) && keyMark >= entry.StartedAt)
               || (_participantsDropped.TryGetValue(caller.ParticipantId, out var participantMark) && participantMark >= entry.StartedAt)
               || (caller.Jti is { } jti && _tokensDropped.TryGetValue(jti, out var tokenMark) && tokenMark >= entry.StartedAt);
    }

    /// <summary>A route's check: whether it is fresh, and whether a token that names no key may pass it.</summary>
    public static (bool Fresh, bool TokenWithoutKeyAllowed) CheckOf(Endpoint? endpoint)
    {
        var metadata = endpoint?.Metadata.GetMetadata<Speed.FreshCallerCheckMetadata>();
        return (metadata is not null, metadata?.AllowsTokenWithoutKey ?? false);
    }

    private static async Task<Result> CheckKeyAsync(string apiKey, IServiceProvider services, CancellationToken cancellationToken)
    {
        var keyPrefix = KeyPrefixOf(apiKey);
        if (keyPrefix is null)
            return default;

        var keys = services.GetRequiredService<IApiKeyRepository>();
        var credential = await keys.GetByKeyPrefixAsync(keyPrefix, cancellationToken);
        if (credential is null || !credential.VerifyKey(apiKey))
            return default;

        var participants = services.GetRequiredService<IParticipantRepository>();
        var participant = await participants.GetByIdAsync(credential.ParticipantId, cancellationToken);
        if (participant is null || participant.DeletedAt is not null)
            return default;

        // T20: the key's bot and scope, from the row already read.
        return Decide(participant, new CheckedCaller(participant.Sub, participant.Id, credential.Id, null, null, IsApiKey: true,
            Kind: CallerKind.Key, BotId: credential.BotId, Scope: credential.EffectiveScope), services);
    }

    private static async Task<Result> CheckTokenAsync(string token, bool refuseWithoutKey, IServiceProvider services, CancellationToken cancellationToken)
    {
        var jwt = services.GetRequiredService<JwtService>();
        var (isValid, principal, _) = await jwt.ValidateTokenAsync(token, cancellationToken);
        if (!isValid || principal is null)
            return default;

        var sub = JwtService.GetSubFromPrincipal(principal);
        if (string.IsNullOrEmpty(sub))
            return default;

        var participants = services.GetRequiredService<IParticipantRepository>();
        var participant = await participants.GetBySubAsync(sub, cancellationToken);
        if (participant is null || participant.DeletedAt is not null)
            return default;

        // A token from T18 on names its key; it stops working with the key. A token issued before
        // T18's release names none and is counted under its participant only until it expires.
        // Review fix (security S1): such a token cannot be checked against its key, so a route
        // that always checks in full (a new key, a callback address) refuses it; otherwise a
        // cancelled key's old token could make itself a new key that outlives it. Re-check fix:
        // POST /auth/revoke alone lets such a token through, to revoke itself (question 7).
        Guid? keyId = null;
        Guid? botId = null;
        var scope = Bot.ScopeFull;
        var keyClaim = principal.FindFirst(KeyClaim)?.Value;
        if (keyClaim is null && refuseWithoutKey)
            return default;
        if (keyClaim is { } keyText)
        {
            if (!Guid.TryParse(keyText, out var parsed))
                return default;
            var key = await services.GetRequiredService<IApiKeyRepository>().GetByIdAsync(parsed, cancellationToken);
            if (key is null || !key.IsValid || key.ParticipantId != participant.Id)
                return default;
            keyId = parsed;
            // T20 (E6.3): a token has its key's scope; a token with no dlw_key (from before T18,
            // from a participant key) is full.
            botId = key.BotId;
            scope = key.EffectiveScope;
        }

        var jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
        DateTimeOffset? expiresAt = long.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Exp)?.Value, out var exp)
            ? DateTimeOffset.FromUnixTimeSeconds(exp)
            : null;
        return Decide(participant, new CheckedCaller(participant.Sub, participant.Id, keyId, jti, expiresAt, IsApiKey: false,
            Kind: CallerKind.Token, BotId: botId, Scope: scope), services);
    }

    /// <summary>
    /// T20 (task document 2.6): a pass's full check, on a signed call only: signature, issuer,
    /// audience <c>dealoware-pass</c>, lifetime (5 minutes, 30 seconds of skew, on this copy's
    /// clock), <c>jti</c> not revoked, the participant active and not deleted. A pass never names a
    /// key; it is <c>full</c> and has no bot.
    /// </summary>
    private static async Task<Result> CheckPassAsync(string pass, DateTimeOffset now, IServiceProvider services, CancellationToken cancellationToken)
    {
        var jwt = services.GetRequiredService<JwtService>();
        var (isValid, principal) = await jwt.ValidatePassAsync(pass, now, cancellationToken);
        if (!isValid || principal is null)
            return default;

        var sub = JwtService.GetSubFromPrincipal(principal);
        if (string.IsNullOrEmpty(sub))
            return default;

        var participants = services.GetRequiredService<IParticipantRepository>();
        var participant = await participants.GetBySubAsync(sub, cancellationToken);
        if (participant is null || participant.DeletedAt is not null)
            return default;

        var jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
        if (string.IsNullOrEmpty(jti))
            return default;
        DateTimeOffset? expiresAt = long.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Exp)?.Value, out var exp)
            ? DateTimeOffset.FromUnixTimeSeconds(exp) + JwtService.PassClockSkew
            : null;
        return Decide(participant, new CheckedCaller(participant.Sub, participant.Id, null, jti, expiresAt, IsApiKey: false,
            Kind: CallerKind.Pass, BotId: null, Scope: Bot.ScopeFull), services);
    }

    private static string? KeyPrefixOf(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return null;
        var parts = apiKey.Split('_');
        return parts.Length >= 2 && parts[0] == "dlw" ? parts[1] : null;
    }

    public void Dispose() => _cache.Dispose();
}
