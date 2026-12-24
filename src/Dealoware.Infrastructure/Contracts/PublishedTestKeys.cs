using System.Security.Cryptography;
using Dealoware.Infrastructure.Events;

namespace Dealoware.Infrastructure.Contracts;

/// <summary>
/// T25e (the Platform contract): the test-only keys published in the engine's contract folder,
/// <c>contracts/platform/v1/test-keys.json</c>, with which the folder's examples are signed: one
/// Platform secret (the HMAC of a signed call, T20) and one event signing key (ES256, T17).
/// Anyone can read them, so neither may ever be a live key: outside Development the engine
/// refuses to start when <c>DEALOWARE_PLATFORM_KEYS</c> holds the published secret, or when its
/// event signing key or a retired key it publishes is the published event key. Development takes
/// them, so a developer can run the engine against the examples.
/// <para>
/// Only fingerprints are kept here, never a secret: the SHA-256 of the Platform secret's bytes,
/// and the event key's public point. <c>PlatformContractTests</c> checks that they are the keys
/// of the folder, so a key added to the folder without its fingerprint here fails the build.
/// </para>
/// </summary>
public static class PublishedTestKeys
{
    /// <summary>The contract folder that publishes the keys, as the refusals name it.</summary>
    public const string Folder = "contracts/platform/v1";

    /// <summary>The end of every refusal's line: what the key is and why it is refused.</summary>
    public const string Refusal = "is a published test-only key (" + Folder + "/test-keys.json); it is refused outside Development. Make a key of your own.";

    // The SHA-256 of each published Platform secret's bytes (base64url decoded), hex.
    private static readonly byte[][] PlatformSecretHashes =
    [
        Convert.FromHexString("351e8bf82490159ede5cf910310271a6d617a3440bcb06dad96294466ad5f75f"),
    ];

    // The public point of each published event signing key (P-256), x and y in base64url.
    private static readonly (byte[] X, byte[] Y)[] EventPublicPoints =
    [
        (FromBase64Url("Sgg86JO-kAlIo00hXc16yxZ3C8EZ0C-difi_kgY8v3Q"), FromBase64Url("MaFQ2B_tk3bYZGo1VULALxrbE1FD4ZAG3KMz6r1CIUw")),
    ];

    /// <summary>The fingerprints of the published Platform secrets, hex lower case (for the contract tests).</summary>
    public static IReadOnlyList<string> PlatformSecretFingerprints
        => PlatformSecretHashes.Select(h => Convert.ToHexString(h).ToLowerInvariant()).ToList();

    /// <summary>The public points of the published event keys, base64url (for the contract tests).</summary>
    public static IReadOnlyList<(string X, string Y)> EventKeyPoints
        => EventPublicPoints.Select(p => (EventSigner.Base64Url(p.X), EventSigner.Base64Url(p.Y))).ToList();

    /// <summary>Whether <paramref name="secret"/> (the decoded bytes) is a published Platform secret.</summary>
    public static bool IsPlatformSecret(ReadOnlySpan<byte> secret)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(secret, hash);
        var found = false;
        foreach (var published in PlatformSecretHashes)
            found |= CryptographicOperations.FixedTimeEquals(hash, published);
        return found;
    }

    /// <summary>Whether <paramref name="key"/> (a private or a public key) is a published event key, by its public point.</summary>
    public static bool IsEventKey(ECParameters key)
    {
        if (key.Q.X is not { } x || key.Q.Y is not { } y)
            return false;
        foreach (var (publishedX, publishedY) in EventPublicPoints)
        {
            if (x.AsSpan().SequenceEqual(publishedX) && y.AsSpan().SequenceEqual(publishedY))
                return true;
        }

        return false;
    }

    private static byte[] FromBase64Url(string text) => EventSigner.FromBase64Url(text);
}
