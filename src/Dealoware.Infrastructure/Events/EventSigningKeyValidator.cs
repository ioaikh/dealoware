using System.Security.Cryptography;
using System.Text.Json;
using Dealoware.Infrastructure.Contracts;

namespace Dealoware.Infrastructure.Events;

/// <summary>
/// T17 (task document 2.9): reads and checks the signing keys at start. Outside Development a
/// missing key, a key that is not a P-256 private key, a missing or malformed key ID, or a
/// retired key that is not a P-256 public key or repeats an ID refuses the start (the API exits
/// with 1, as for the token key); so does (T25e) the contract's published test-only key, as
/// the current key or a retired one. In Development, with no key set, a new key is made, with the
/// ID <c>dev-</c> and a random suffix; a key that is set is checked as anywhere else. There is no
/// built-in key. Messages never hold key material.
/// </summary>
public static class EventSigningKeyValidator
{
    public static EventSigningKeys Load(Func<string, string?> read, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(read);
        var pem = read(EventSigningKeys.KeySetting);
        var keyId = read(EventSigningKeys.KeyIdSetting)?.Trim();
        var retired = Retired(read(EventSigningKeys.RetiredKeysSetting));

        if (string.IsNullOrWhiteSpace(pem))
        {
            if (!isDevelopment)
            {
                throw new InvalidOperationException(
                    $"{EventSigningKeys.KeySetting} is not set. An ECDSA P-256 private key (PKCS#8 PEM) is required outside Development.");
            }

            using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var devId = "dev-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            CheckRetiredIds(devId, retired);
            return new EventSigningKeys(made.ExportParameters(includePrivateParameters: true), devId, retired, generated: true);
        }

        if (!EventSigningKeys.IsKeyId(keyId))
        {
            throw new InvalidOperationException(
                $"{EventSigningKeys.KeyIdSetting} is not set or not valid: 1 to {EventSigningKeys.MaxKeyIdLength} letters, digits, '.', '_' or '-'.");
        }

        var current = PrivateKey(pem);
        CheckRetiredIds(keyId!, retired);
        if (!isDevelopment)
            RefusePublishedTestKeys(current, retired);
        return new EventSigningKeys(current, keyId!, retired, generated: false);
    }

    /// <summary>
    /// T25e: the contract's published test-only event key (<see cref="PublishedTestKeys"/>) can
    /// never sign or be published outside Development: anyone holds its private half, so a
    /// receiver that trusted it could be sent any message. As the current key or as a retired one.
    /// </summary>
    private static void RefusePublishedTestKeys(ECParameters current, IReadOnlyList<EventSigningKeys.PublishedKey> retired)
    {
        if (PublishedTestKeys.IsEventKey(current))
            throw new InvalidOperationException($"{EventSigningKeys.KeySetting} {PublishedTestKeys.Refusal}");
        if (retired.Any(key => PublishedTestKeys.IsEventKey(key.PublicKey)))
            throw new InvalidOperationException($"{EventSigningKeys.RetiredKeysSetting} holds a key that {PublishedTestKeys.Refusal}");
    }

    private static ECParameters PrivateKey(string pem)
    {
        var refused = new InvalidOperationException(
            $"{EventSigningKeys.KeySetting} is not an ECDSA P-256 private key in PKCS#8 PEM form.");
        if (!pem.Contains("-----BEGIN PRIVATE KEY-----", StringComparison.Ordinal))
            throw refused;
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            var parameters = key.ExportParameters(includePrivateParameters: true);
            if (!IsP256(parameters) || parameters.D is not { Length: > 0 })
                throw refused;
            return parameters;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            throw refused;
        }
    }

    private static List<EventSigningKeys.PublishedKey> Retired(string? json)
    {
        var keys = new List<EventSigningKeys.PublishedKey>();
        if (string.IsNullOrWhiteSpace(json))
            return keys;

        var refused = new InvalidOperationException(
            $"{EventSigningKeys.RetiredKeysSetting} must be a JSON list of {{\"kid\", \"publicKeyPem\"}}, each a P-256 public key with a valid ID.");
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw refused;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw refused;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("kid", out var kid) || kid.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("publicKeyPem", out var publicPem) || publicPem.ValueKind != JsonValueKind.String
                    || !EventSigningKeys.IsKeyId(kid.GetString()))
                {
                    throw refused;
                }

                try
                {
                    using var key = ECDsa.Create();
                    key.ImportFromPem(publicPem.GetString()!);
                    var parameters = key.ExportParameters(includePrivateParameters: false);
                    if (!IsP256(parameters))
                        throw refused;
                    keys.Add(new EventSigningKeys.PublishedKey(kid.GetString()!, EventSigningKeys.PublicOf(parameters)));
                }
                catch (Exception ex) when (ex is ArgumentException or CryptographicException)
                {
                    throw refused;
                }
            }
        }

        return keys;
    }

    private static void CheckRetiredIds(string currentId, IReadOnlyList<EventSigningKeys.PublishedKey> retired)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { currentId };
        foreach (var key in retired)
        {
            if (!seen.Add(key.KeyId))
            {
                throw new InvalidOperationException(
                    $"{EventSigningKeys.RetiredKeysSetting} repeats a key ID, or names the current key's ID.");
            }
        }
    }

    private static bool IsP256(ECParameters parameters)
        => parameters.Curve.IsNamed
           && (string.Equals(parameters.Curve.Oid.Value, EventSigningKeys.P256Oid, StringComparison.Ordinal)
               || string.Equals(parameters.Curve.Oid.FriendlyName, "nistP256", StringComparison.OrdinalIgnoreCase)
               || string.Equals(parameters.Curve.Oid.FriendlyName, "ECDSA_P256", StringComparison.OrdinalIgnoreCase));
}
