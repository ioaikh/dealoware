using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Dealoware.Api.Platform;

/// <summary>
/// A request the Platform signed: the key ID it signed with, the call's nonce and, T28, the time and
/// the version it was signed with.
/// </summary>
public sealed record PlatformCall(string KeyId, string Nonce, long Seconds = 0, int Version = 1);

/// <summary>
/// T20 (question 4 (a), task document 2.3): the Platform's signed call. The Platform holds a
/// secret the engine is set up with; each call carries one header,
/// <c>Dealoware-Platform: kid=&lt;key ID&gt;,t=&lt;Unix seconds&gt;,n=&lt;nonce&gt;,sig=&lt;base64url HMAC-SHA256&gt;</c>,
/// the signature over <see cref="SignedText"/>: <c>v1</c>, the time, the nonce, the method (upper
/// case, as sent), the raw request target, the base64url SHA-256 of the body, the
/// <c>Authorization</c> header's value and T16's <c>Idempotency-Key</c> header's value (each
/// empty when there is none), joined by line feeds. The secret never travels.
/// <para>
/// A call is signed when the header appears once with each of its four parts once, the request
/// has at most one <c>Authorization</c> and at most one <c>Idempotency-Key</c> header, the target
/// is in origin form, the key ID is one the engine knows, the time is within
/// <see cref="Window"/> of the engine's clock, and the signature matches in fixed time. The form,
/// the key ID and the time are checked before the body is read and hashed, so a forged header
/// with an unknown key ID or an old time costs no body hash. Nothing here touches the database.
/// </para>
/// <para>
/// T28 (P1.2): version 2 says so in the header (<c>v=2</c>), its text starts with <c>v2</c> and ends
/// with two more values, the <c>Content-Type</c> and the <c>If-Match</c> header's value
/// (<see cref="SignedTextV2"/>). Version 1 is taken as before, but not with an <c>If-Match</c>, which
/// it does not cover. Neither version may have either header more than once. A second use of an
/// accepted call's nonce is <see cref="PlatformNonces"/>' to refuse.
/// </para>
/// </summary>
public static partial class PlatformSignature
{
    public const string HeaderName = "Dealoware-Platform";

    /// <summary>The scheme a refusal names in <c>WWW-Authenticate</c>.</summary>
    public const string Challenge = "Dealoware-Platform";

    /// <summary>T16's request key, signed with the call.</summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>The request item that holds the request's <see cref="PlatformCall"/> when it is signed.</summary>
    public const string ItemKey = "Dealoware.PlatformCall";

    public const string Version = "v1";

    /// <summary>T28: the first line of version 2's signed text.</summary>
    public const string VersionTwo = "v2";

    /// <summary>T28: the value of the header's <c>v</c> part, which only version 2 has.</summary>
    public const string VersionTwoPart = "2";

    /// <summary>How far the call's time may be from the engine's clock, either way.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    public const int NonceMin = 22;

    public const int NonceMax = 64;

    // The reason classes of a refusal (task document 4.7).
    public const string UnknownKey = "unknown-key";
    public const string Time = "time";
    public const string Signature = "signature";
    public const string Form = "form";
    public const string Replay = "replay";

    [GeneratedRegex("^[A-Za-z0-9_-]{22,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex NonceForm();

    [GeneratedRegex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Base64UrlForm();

    [GeneratedRegex("^[0-9]{1,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex SecondsForm();

    /// <summary>The request's signed call, or null when it is not signed.</summary>
    public static PlatformCall? CallOf(HttpContext context)
        => context.Items.TryGetValue(ItemKey, out var call) ? call as PlatformCall : null;

    /// <summary>Whether the request is a signed call of the Platform (checked on this request).</summary>
    public static bool IsSigned(HttpContext context) => CallOf(context) is not null;

    /// <summary>
    /// Checks the request's <see cref="HeaderName"/> header. The signed call, or the reason class
    /// of the refusal. Reads (and buffers) the body only once the form, the key ID and the time
    /// pass; the body is left at its start for the endpoint.
    /// </summary>
    public static async Task<(PlatformCall? Call, string? Refusal)> VerifyAsync(
        HttpContext context,
        PlatformSettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var request = context.Request;
        if (!request.Headers.TryGetValue(HeaderName, out var headerValues) || headerValues.Count != 1)
            return (null, Form);
        if (request.Headers.TryGetValue(HeaderNames.Authorization, out var authorization) && authorization.Count > 1)
            return (null, Form);
        if (request.Headers.TryGetValue(IdempotencyKeyHeader, out var idempotency) && idempotency.Count > 1)
            return (null, Form);
        // T28: the two headers version 2 signs, each at most once in either version.
        if (request.Headers.TryGetValue(HeaderNames.ContentType, out var contentType) && contentType.Count > 1)
            return (null, Form);
        if (request.Headers.TryGetValue(HeaderNames.IfMatch, out var ifMatch) && ifMatch.Count > 1)
            return (null, Form);

        var target = RawTargetOf(context);
        if (target is null)
            return (null, Form);

        if (Parse(headerValues[0]) is not { } parts)
            return (null, Form);

        // T28: version 1 does not sign If-Match, so a call of version 1 may not have one.
        if (parts.Version == 1 && ifMatch.Count > 0)
            return (null, Form);

        var secret = settings.SecretOf(parts.KeyId);
        if (secret is null)
            return (null, UnknownKey);

        // Compared in whole seconds, before any conversion: a time past the calendar's end (12
        // digits allow it) is simply outside the window, not an error.
        if (!IsInWindow(parts.Seconds, now))
            return (null, Time);

        var bodyHash = await BodyHashAsync(request, cancellationToken);
        var seconds = parts.Seconds.ToString(CultureInfo.InvariantCulture);
        var authorizationValue = authorization.Count == 1 ? authorization[0] : null;
        var idempotencyValue = idempotency.Count == 1 ? idempotency[0] : null;
        var text = parts.Version == 2
            ? SignedTextV2(
                seconds, parts.Nonce, request.Method, target, bodyHash, authorizationValue, idempotencyValue,
                contentType.Count == 1 ? contentType[0] : null,
                ifMatch.Count == 1 ? ifMatch[0] : null)
            : SignedText(seconds, parts.Nonce, request.Method, target, bodyHash, authorizationValue, idempotencyValue);
        var expected = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text));
        if (!CryptographicOperations.FixedTimeEquals(expected, parts.Signature))
            return (null, Signature);

        return (new PlatformCall(parts.KeyId, parts.Nonce, parts.Seconds, parts.Version), null);
    }

    /// <summary>Whether a call signed at <paramref name="seconds"/> is within <see cref="Window"/> of <paramref name="now"/>.</summary>
    public static bool IsInWindow(long seconds, DateTimeOffset now)
        => Math.Abs(now.ToUnixTimeSeconds() - seconds) <= (long)Window.TotalSeconds;

    /// <summary>
    /// The text the signature is over: <c>v1</c>, the time, the nonce, the method upper case, the
    /// raw target, the body's hash, the <c>Authorization</c> value and the <c>Idempotency-Key</c>
    /// value, joined by line feeds.
    /// </summary>
    public static string SignedText(string seconds, string nonce, string method, string target, string bodyHash, string? authorization, string? idempotencyKey)
        => string.Join('\n', Version, seconds, nonce, method.ToUpperInvariant(), target, bodyHash, authorization ?? string.Empty, idempotencyKey ?? string.Empty);

    /// <summary>
    /// T28: version 2's text: <c>v2</c>, the same seven values as <see cref="SignedText"/>, then the
    /// <c>Content-Type</c> and the <c>If-Match</c> header's value exactly as sent, each empty when
    /// there is none.
    /// </summary>
    public static string SignedTextV2(
        string seconds, string nonce, string method, string target, string bodyHash,
        string? authorization, string? idempotencyKey, string? contentType, string? ifMatch)
        => string.Join(
            '\n', VersionTwo, seconds, nonce, method.ToUpperInvariant(), target, bodyHash,
            authorization ?? string.Empty, idempotencyKey ?? string.Empty, contentType ?? string.Empty, ifMatch ?? string.Empty);

    /// <summary>The base64url SHA-256 of a body.</summary>
    public static string BodyHash(ReadOnlySpan<byte> body) => Base64Url.EncodeToString(SHA256.HashData(body));

    /// <summary>
    /// A header value as the Platform makes it (used by the tests): the signature of the call over
    /// <see cref="SignedText"/> with the secret.
    /// </summary>
    public static string Header(string keyId, byte[] secret, DateTimeOffset at, string nonce, string method, string target, ReadOnlySpan<byte> body, string? authorization, string? idempotencyKey)
    {
        var seconds = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var text = SignedText(seconds, nonce, method, target, BodyHash(body), authorization, idempotencyKey);
        var signature = Base64Url.EncodeToString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));
        return $"kid={keyId},t={seconds},n={nonce},sig={signature}";
    }

    /// <summary>T28: a version 2 header value as the Platform makes it (used by the tests), over <see cref="SignedTextV2"/>.</summary>
    public static string HeaderV2(
        string keyId, byte[] secret, DateTimeOffset at, string nonce, string method, string target, ReadOnlySpan<byte> body,
        string? authorization, string? idempotencyKey, string? contentType, string? ifMatch)
    {
        var seconds = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var text = SignedTextV2(seconds, nonce, method, target, BodyHash(body), authorization, idempotencyKey, contentType, ifMatch);
        var signature = Base64Url.EncodeToString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));
        return $"v={VersionTwoPart},kid={keyId},t={seconds},n={nonce},sig={signature}";
    }

    /// <summary>A fresh nonce: 128 random bits as base64url (22 characters).</summary>
    public static string NewNonce() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// The request target exactly as sent (<c>IHttpRequestFeature.RawTarget</c>), or null when it
    /// is not in origin form (an absolute-form target is refused).
    /// </summary>
    public static string? RawTargetOf(HttpContext context)
    {
        var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw))
            raw = context.Request.PathBase.Add(context.Request.Path).ToUriComponent() + context.Request.QueryString.ToUriComponent();
        return raw.StartsWith('/') ? raw : null;
    }

    private sealed record Parts(string KeyId, long Seconds, string Nonce, byte[] Signature, int Version);

    private static Parts? Parse(string? header)
    {
        if (string.IsNullOrEmpty(header))
            return null;
        string? kid = null, t = null, n = null, sig = null, v = null;
        foreach (var part in header.Split(','))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
                return null;
            var name = part[..equals].Trim();
            var value = part[(equals + 1)..].Trim();
            switch (name)
            {
                case "kid" when kid is null: kid = value; break;
                case "t" when t is null: t = value; break;
                case "n" when n is null: n = value; break;
                case "sig" when sig is null: sig = value; break;
                case "v" when v is null: v = value; break;
                default: return null; // unknown, or a part given twice
            }
        }

        if (kid is null || t is null || n is null || sig is null)
            return null;
        // T28: version 1 has no v part; the part says 2 and nothing else.
        if (v is not (null or VersionTwoPart))
            return null;
        if (kid.Length is 0 or > PlatformSettings.KeyIdMax)
            return null;
        if (!SecondsForm().IsMatch(t) || !long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return null;
        if (!NonceForm().IsMatch(n))
            return null;
        if (!Base64UrlForm().IsMatch(sig))
            return null;
        byte[] signature;
        try
        {
            signature = Base64Url.DecodeFromChars(sig);
        }
        catch (FormatException)
        {
            return null;
        }

        return signature.Length == 32 ? new Parts(kid, seconds, n, signature, v is null ? 1 : 2) : null;
    }

    private static async Task<string> BodyHashAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy, cancellationToken);
        request.Body.Position = 0;
        return BodyHash(copy.GetBuffer().AsSpan(0, (int)copy.Length));
    }
}

/// <summary>
/// T20 (task document 2.9, 4.7): the warning of refused Platform signatures, at most one line a
/// minute in all (so a flood from many addresses cannot grow the copy's memory), with the masked
/// address of that failure, its reason class and the number of failures since the last line. It
/// never holds the header, a signature, a nonce or a secret.
/// </summary>
public sealed class PlatformSignatureWarnings
{
    private readonly object _gate = new();
    private DateTimeOffset _lastLine = DateTimeOffset.MinValue;
    private long _since;

    public void Report(ILogger logger, TimeProvider clock, string maskedAddress, string reason)
    {
        var now = clock.GetUtcNow();
        long count;
        lock (_gate)
        {
            _since++;
            if (now - _lastLine < TimeSpan.FromMinutes(1))
                return;
            count = _since;
            _since = 0;
            _lastLine = now;
        }

        logger.LogWarning(
            "[Platform] A call with a Platform signature was refused: Reason={Reason}, Address={Address}, RefusedSinceLastLine={Count}",
            reason, maskedAddress, count);
    }
}
