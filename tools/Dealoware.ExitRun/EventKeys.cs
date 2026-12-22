using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dealoware.ExitRun;

/// <summary>
/// T19 (C01, C03, C13, C17): the engine's published signing keys, read from
/// <c>GET /events/keys</c> (a JSON Web Key Set of ES256 keys), and the checks a receiver makes:
/// ES256 over the exact bytes, the signature in base64url of the 64-byte <c>r||s</c> form. A key
/// ID the set does not hold makes the tool read the set again, once; then the check fails.
/// </summary>
internal sealed class EventKeys(Func<CancellationToken, Task<JsonElement?>> fetch)
{
    private readonly Dictionary<string, ECParameters> _keys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _readAgainFor = new(StringComparer.Ordinal);

    /// <summary>How many times the set was read.</summary>
    public int Reads { get; private set; }

    public int Count => _keys.Count;

    /// <summary>Reads the set; the number of ES256 keys in it (0 when the read failed).</summary>
    public async Task<int> LoadAsync(CancellationToken cancellationToken)
    {
        Reads++;
        var set = await fetch(cancellationToken);
        if (set is null)
            return 0;
        foreach (var (id, key) in Parse(set.Value))
            _keys[id] = key;
        return _keys.Count;
    }

    /// <summary>The key of <paramref name="keyId"/>, the set read again once when it is unknown; null when still unknown.</summary>
    public async Task<ECParameters?> FindAsync(string keyId, CancellationToken cancellationToken)
    {
        if (_keys.TryGetValue(keyId, out var key))
            return key;
        if (!_readAgainFor.Add(keyId))
            return null;
        await LoadAsync(cancellationToken);
        return _keys.TryGetValue(keyId, out key) ? key : null;
    }

    /// <summary>The ES256 keys of a key set, by ID; any other key is left out.</summary>
    public static IReadOnlyDictionary<string, ECParameters> Parse(JsonElement set)
    {
        var keys = new Dictionary<string, ECParameters>(StringComparer.Ordinal);
        if (set.ValueKind != JsonValueKind.Object || !set.TryGetProperty("keys", out var list) || list.ValueKind != JsonValueKind.Array)
            return keys;
        foreach (var item in list.EnumerateArray())
        {
            string? Text(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Text("kty") != "EC" || Text("crv") != "P-256" || Text("alg") != "ES256" || Text("kid") is not { } kid
                || Text("x") is not { } x || Text("y") is not { } y)
            {
                continue;
            }

            try
            {
                var parameters = new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = FromBase64Url(x), Y = FromBase64Url(y) },
                };
                parameters.Validate();
                keys[kid] = parameters;
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
            }
        }

        return keys;
    }

    /// <summary>Whether <paramref name="signature"/> is <paramref name="key"/>'s ES256 signature of <paramref name="body"/>.</summary>
    public static bool Verify(byte[] body, string? signature, ECParameters key)
    {
        if (string.IsNullOrEmpty(signature))
            return false;
        byte[] raw;
        try
        {
            raw = FromBase64Url(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        try
        {
            using var ecdsa = ECDsa.Create(key);
            return ecdsa.VerifyData(body, raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// The check of one message: its <c>Dealoware-Key-Id</c> names a published key, its
    /// <c>Dealoware-Signature</c> checks over the exact body bytes, its <c>Dealoware-Message-Id</c>
    /// is the body's <c>id</c>, and the same body with one byte changed fails the same check (the
    /// checker's own control). Null when it holds; otherwise why not.
    /// </summary>
    public async Task<string?> CheckMessageAsync(ReceivedMessage message, CancellationToken cancellationToken)
    {
        var keyId = message.Header(ReceivedMessage.KeyIdHeader);
        var signature = message.Header(ReceivedMessage.SignatureHeader);
        if (keyId is null || signature is null)
            return "a message without the key ID or the signature header";
        if (!string.Equals(message.Header(ReceivedMessage.MessageIdHeader), message.Id, StringComparison.OrdinalIgnoreCase))
            return "a message whose Dealoware-Message-Id is not its id";
        if (await FindAsync(keyId, cancellationToken) is not { } key)
            return "a message signed with a key ID GET /events/keys does not list";
        if (!Verify(message.Body, signature, key))
            return "a message whose signature does not check over its exact bytes";
        if (Verify(Changed(message.Body), signature, key))
            return "the control failed: a changed byte still checks";
        return null;
    }

    /// <summary>The deal's own signature: <c>dealSignature</c> over the <c>deal</c> text, with <c>dealKeyId</c>'s key.</summary>
    public async Task<string?> CheckDealAsync(string dealText, string? dealSignature, string? dealKeyId, CancellationToken cancellationToken)
    {
        if (dealSignature is null || dealKeyId is null)
            return "the deal has no dealSignature or dealKeyId";
        if (await FindAsync(dealKeyId, cancellationToken) is not { } key)
            return "the deal is signed with a key ID GET /events/keys does not list";
        var bytes = Encoding.UTF8.GetBytes(dealText);
        if (!Verify(bytes, dealSignature, key))
            return "the deal text does not check against dealSignature";
        if (Verify(Changed(bytes), dealSignature, key))
            return "the control failed: a changed byte of the deal still checks";
        return null;
    }

    /// <summary>The same bytes with the middle one changed.</summary>
    public static byte[] Changed(byte[] body)
    {
        var copy = (byte[])body.Clone();
        if (copy.Length > 0)
            copy[copy.Length / 2] ^= 0x01;
        return copy;
    }

    public static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        s = (s.Length % 4) switch { 2 => s + "==", 3 => s + "=", 0 => s, _ => throw new FormatException() };
        return Convert.FromBase64String(s);
    }

    public static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
