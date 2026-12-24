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
/// Only fingerprints are kept here, never a secret: the SHA-256 of the key HMAC-SHA256 makes of
/// the Platform secret (<see cref="HmacKey"/>), and the event key's public point.
/// <c>PlatformContractTests</c> checks that they are the keys of the folder, so a key added to the
/// folder without its fingerprint here fails the build.
/// </para>
/// </summary>
public static class PublishedTestKeys
{
    /// <summary>The contract folder that publishes the keys, as the refusals name it.</summary>
    public const string Folder = "contracts/platform/v1";

    /// <summary>The end of every refusal's line: what the key is and why it is refused.</summary>
    public const string Refusal = "is a published test-only key (" + Folder + "/test-keys.json); it is refused outside Development. Make a key of your own.";

    /// <summary>The block of SHA-256, in bytes: HMAC-SHA256 pads a key to it, or hashes a longer one first.</summary>
    public const int HmacBlockBytes = 64;

    // The SHA-256 of the HMAC key of each published Platform secret (base64url decoded, then HmacKey), hex.
    private static readonly byte[][] PlatformSecretHashes =
    [
        Convert.FromHexString("345531345995bda2894e15280f646b69bb426de46aac95c03891210389fc71d5"),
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

    /// <summary>
    /// The key HMAC-SHA256 really signs with for <paramref name="secret"/> (RFC 2104): a secret
    /// longer than the 64-byte block is hashed first, and the key is padded with zero bytes to the
    /// block. Two secrets with the same block are one key: a secret with zero bytes added to its
    /// end signs exactly as the secret does, so secrets are compared by this block.
    /// </summary>
    public static byte[] HmacKey(ReadOnlySpan<byte> secret)
    {
        var block = new byte[HmacBlockBytes];
        if (secret.Length > HmacBlockBytes)
            SHA256.HashData(secret, block);
        else
            secret.CopyTo(block);
        return block;
    }

    /// <summary>Whether two secrets are one HMAC-SHA256 key (<see cref="HmacKey"/>), compared in fixed time.</summary>
    public static bool IsSameHmacKey(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
        => CryptographicOperations.FixedTimeEquals(HmacKey(first), HmacKey(second));

    /// <summary>
    /// Whether <paramref name="secret"/> (the decoded bytes) is a published Platform secret as an
    /// HMAC-SHA256 key: with zero bytes added to its end, too.
    /// </summary>
    public static bool IsPlatformSecret(ReadOnlySpan<byte> secret)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(HmacKey(secret), hash);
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
