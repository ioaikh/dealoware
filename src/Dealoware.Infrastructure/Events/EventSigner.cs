using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Infrastructure.Events;

/// <summary>
/// T17 (task document 2.9): signs with the current key, ES256 (ECDSA P-256, SHA-256), over the
/// exact bytes sent. The signature is base64url of the 64-byte <c>r||s</c> form. Publishes the
/// public keys as a JSON Web Key Set.
/// </summary>
public sealed class EventSigner : IDisposable
{
    private readonly ECDsa _key;
    private readonly object _gate = new();

    public EventSigner(EventSigningKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        Keys = keys;
        _key = ECDsa.Create(keys.Current);
    }

    public EventSigningKeys Keys { get; }

    /// <summary>The ID of the key every new signature is made with.</summary>
    public string KeyId => Keys.CurrentKeyId;

    /// <summary>The signature of <paramref name="body"/>'s UTF-8 bytes.</summary>
    public string Sign(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Sign(Encoding.UTF8.GetBytes(body));
    }

    public string Sign(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        byte[] signature;
        lock (_gate)
            signature = _key.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return Base64Url(signature);
    }

    /// <summary>
    /// The public keys as a JSON Web Key Set: <c>{"keys":[{kty, crv, alg, use, kid, x, y}]}</c>,
    /// the current key first.
    /// </summary>
    public object KeySet() => new
    {
        keys = Keys.Published.Select(k => new
        {
            kty = "EC",
            crv = "P-256",
            alg = "ES256",
            use = "sig",
            kid = k.KeyId,
            x = Base64Url(k.PublicKey.Q.X!),
            y = Base64Url(k.PublicKey.Q.Y!)
        }).ToList()
    };

    /// <summary>A check of a signature against a published key, as a receiver makes it (tests and tools).</summary>
    public static bool Verify(byte[] body, string signature, ECParameters publicKey)
    {
        using var key = ECDsa.Create(publicKey);
        byte[] raw;
        try
        {
            raw = FromBase64Url(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        return key.VerifyData(body, raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        s = (s.Length % 4) switch { 2 => s + "==", 3 => s + "=", 0 => s, _ => throw new FormatException() };
        return Convert.FromBase64String(s);
    }

    public void Dispose() => _key.Dispose();
}
