using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dealoware.Infrastructure.Events;

/// <summary>
/// T17 (task document 2.9): the engine's signing keys. The current private key, ECDSA P-256,
/// with its ID, and the public halves of the retired keys still published. Read once at start
/// by <see cref="EventSigningKeyValidator"/>. No message ever holds key material.
/// </summary>
public sealed class EventSigningKeys
{
    /// <summary>The current private key, PKCS#8 PEM.</summary>
    public const string KeySetting = "DEALOWARE_EVENT_SIGNING_KEY";

    /// <summary>The current key's ID, sent as <c>Dealoware-Key-Id</c> and stored with each deal.</summary>
    public const string KeyIdSetting = "DEALOWARE_EVENT_SIGNING_KEY_ID";

    /// <summary>Optional JSON list of <c>{kid, publicKeyPem}</c>: retired keys, still published.</summary>
    public const string RetiredKeysSetting = "DEALOWARE_EVENT_RETIRED_KEYS";

    /// <summary>The longest key ID (the deliveries' and deals' <c>KeyId</c> column).</summary>
    public const int MaxKeyIdLength = 40;

    /// <summary>The OID of the P-256 curve (secp256r1, nistP256).</summary>
    internal const string P256Oid = "1.2.840.10045.3.1.7";

    private static readonly Regex KeyIdForm = new("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);

    internal EventSigningKeys(ECParameters current, string currentKeyId, IReadOnlyList<PublishedKey> retired, bool generated)
    {
        Current = current;
        CurrentKeyId = currentKeyId;
        Generated = generated;
        var published = new List<PublishedKey> { new(currentKeyId, PublicOf(current)) };
        published.AddRange(retired);
        Published = published;
    }

    /// <summary>The current key's ID.</summary>
    public string CurrentKeyId { get; }

    /// <summary>True when Development made this key at start, as no key was set.</summary>
    public bool Generated { get; }

    /// <summary>The keys <c>GET /events/keys</c> lists: the current one first, then the retired ones.</summary>
    public IReadOnlyList<PublishedKey> Published { get; }

    /// <summary>The current private key's parameters.</summary>
    internal ECParameters Current { get; }

    /// <summary>A key as published: its ID and its public point.</summary>
    public sealed record PublishedKey(string KeyId, ECParameters PublicKey);

    internal static bool IsKeyId(string? value)
        => !string.IsNullOrEmpty(value) && value.Length <= MaxKeyIdLength && KeyIdForm.IsMatch(value);

    internal static ECParameters PublicOf(ECParameters key)
        => new() { Curve = key.Curve, Q = key.Q };

    /// <summary>A new P-256 key, as a PKCS#8 PEM (Development's own key, and tests).</summary>
    public static string NewPrivateKeyPem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKeyPem();
    }

    /// <summary>The public half of a PKCS#8 PEM private key, as a SubjectPublicKeyInfo PEM.</summary>
    public static string PublicKeyPemOf(string privateKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        return key.ExportSubjectPublicKeyInfoPem();
    }

    /// <summary>The retired-keys setting's JSON for the given keys.</summary>
    public static string RetiredKeysJson(params (string KeyId, string PublicKeyPem)[] keys)
        => JsonSerializer.Serialize(keys.Select(k => new { kid = k.KeyId, publicKeyPem = k.PublicKeyPem }));
}
