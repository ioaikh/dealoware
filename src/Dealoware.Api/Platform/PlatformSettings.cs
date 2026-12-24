using System.Text;
using System.Buffers.Text;
using System.Text.RegularExpressions;
using Dealoware.Infrastructure.Contracts;

namespace Dealoware.Api.Platform;

/// <summary>
/// T20 (E6.2, task document 2.3, 2.4, 3.1): the engine's Platform identity and its open sign-up,
/// both deployment settings, read and checked once at start, so neither changes while the engine
/// runs.
/// <list type="bullet">
/// <item><see cref="KeysSetting"/>: empty (no Platform identity), or one or two entries
/// <c>kid:secret</c> separated by <c>;</c>. A key ID is 1 to 32 characters of <c>a-z</c>,
/// <c>0-9</c> and <c>-</c>, never repeated; a secret is base64url and at least 32 bytes decoded.
/// Two entries let the secret be replaced with no downtime.</item>
/// <item><see cref="OpenSignUpSetting"/>: <c>on</c> or <c>off</c>; missing is <c>on</c>.</item>
/// </list>
/// Anything else refuses the start (exit 1), and so does a Platform identity with open sign-up
/// on (GA section 11), and, outside Development, the contract's published test-only secret
/// (T25e). Messages never hold a secret. The verified-email rule applies exactly
/// where a Platform identity is set (question 1 (a)).
/// </summary>
public sealed partial class PlatformSettings
{
    public const string KeysSetting = "DEALOWARE_PLATFORM_KEYS";

    public const string OpenSignUpSetting = "DEALOWARE_OPEN_SIGNUP";

    public const int MostKeys = 2;

    public const int MinimumSecretBytes = 32;

    public const int KeyIdMax = 32;

    private readonly IReadOnlyDictionary<string, byte[]> _secrets;

    private PlatformSettings(IReadOnlyDictionary<string, byte[]> secrets, IReadOnlyList<string> keyIds, bool openSignUp)
    {
        _secrets = secrets;
        KeyIds = keyIds;
        OpenSignUp = openSignUp;
    }

    /// <summary>An engine with no Platform identity and open sign-up on: as before T20.</summary>
    public static PlatformSettings None { get; } = new(new Dictionary<string, byte[]>(StringComparer.Ordinal), [], openSignUp: true);

    /// <summary>The key IDs, in the order the setting names them; empty with no Platform identity.</summary>
    public IReadOnlyList<string> KeyIds { get; }

    /// <summary>Whether the engine is set up with a Platform identity (at least one key).</summary>
    public bool IdentitySet => KeyIds.Count > 0;

    /// <summary>Whether <c>POST /auth/register</c> makes participants.</summary>
    public bool OpenSignUp { get; }

    /// <summary>Question 1 (a): the verified-email rule applies whenever a Platform identity is set.</summary>
    public bool VerifiedEmailRuleApplies => IdentitySet;

    /// <summary>The secret of a key ID, or null when the engine does not know it.</summary>
    public byte[]? SecretOf(string keyId) => _secrets.TryGetValue(keyId, out var secret) ? secret : null;

    [GeneratedRegex("^[a-z0-9-]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyIdForm();

    /// <summary>
    /// Reads and checks both settings. Throws <see cref="InvalidOperationException"/>, with a
    /// message that names no secret, when either is malformed, when two entries share one secret,
    /// when a secret is the token signing key (<paramref name="tokenSigningKey"/>, as text or as
    /// its bytes), when a Platform identity is set while open sign-up is on, or (T25e) outside
    /// Development when a secret is the contract's published test-only key
    /// (<see cref="PublishedTestKeys"/>). Development takes that key, so the engine can be run
    /// against the contract's examples.
    /// </summary>
    public static PlatformSettings Read(Func<string, string?> setting, string? tokenSigningKey = null, bool isDevelopment = false)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var secrets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var keyIds = new List<string>();
        var keysText = setting(KeysSetting);
        if (!string.IsNullOrWhiteSpace(keysText))
        {
            var entries = keysText.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (entries.Length > MostKeys)
                throw new InvalidOperationException($"{KeysSetting} holds {entries.Length} entries; at most {MostKeys} (kid:secret;kid:secret) are allowed.");
            foreach (var entry in entries)
            {
                var colon = entry.IndexOf(':');
                if (colon <= 0 || colon == entry.Length - 1)
                    throw new InvalidOperationException($"{KeysSetting}: an entry is not of the form kid:secret.");
                var keyId = entry[..colon];
                var secretText = entry[(colon + 1)..];
                if (!KeyIdForm().IsMatch(keyId))
                    throw new InvalidOperationException($"{KeysSetting}: a key ID must be 1 to {KeyIdMax} characters of a-z, 0-9 and '-'.");
                if (secrets.ContainsKey(keyId))
                    throw new InvalidOperationException($"{KeysSetting}: the key ID {keyId} is given twice.");
                var secret = DecodeSecret(secretText);
                if (secret is null)
                    throw new InvalidOperationException($"{KeysSetting}: the secret of key ID {keyId} is not base64url.");
                if (secret.Length < MinimumSecretBytes)
                    throw new InvalidOperationException($"{KeysSetting}: the secret of key ID {keyId} is shorter than {MinimumSecretBytes} bytes.");
                if (!isDevelopment && PublishedTestKeys.IsPlatformSecret(secret))
                    throw new InvalidOperationException($"{KeysSetting}: the secret of key ID {keyId} {PublishedTestKeys.Refusal}");
                // T25e (review): secrets are compared as the HMAC keys they make, so zero bytes
                // added to the end of one do not make it another key.
                if (secrets.Values.Any(other => PublishedTestKeys.IsSameHmacKey(other, secret)))
                    throw new InvalidOperationException($"{KeysSetting}: the secret of key ID {keyId} is the secret of another key ID; each needs its own.");
                if (!string.IsNullOrEmpty(tokenSigningKey)
                    && (string.Equals(secretText, tokenSigningKey, StringComparison.Ordinal)
                        || PublishedTestKeys.IsSameHmacKey(secret, Encoding.UTF8.GetBytes(tokenSigningKey))))
                    throw new InvalidOperationException($"{KeysSetting}: the secret of key ID {keyId} is the token signing key; the Platform needs a secret of its own.");
                secrets[keyId] = secret;
                keyIds.Add(keyId);
            }
        }

        var signUpText = setting(OpenSignUpSetting);
        bool openSignUp;
        if (string.IsNullOrWhiteSpace(signUpText))
            openSignUp = true;
        else if (string.Equals(signUpText.Trim(), "on", StringComparison.Ordinal))
            openSignUp = true;
        else if (string.Equals(signUpText.Trim(), "off", StringComparison.Ordinal))
            openSignUp = false;
        else
            throw new InvalidOperationException($"{OpenSignUpSetting} must be on or off.");

        if (keyIds.Count > 0 && openSignUp)
        {
            throw new InvalidOperationException(
                $"[Platform] The engine is set up with a Platform identity ({KeysSetting}) while open sign-up is on ({OpenSignUpSetting} is "
                + (string.IsNullOrWhiteSpace(signUpText) ? "not set, so on" : "on")
                + "). Set " + OpenSignUpSetting + "=off: with a Platform, participants are made only through it.");
        }

        return new PlatformSettings(secrets, keyIds, openSignUp);
    }

    /// <summary>The start-up line (task document 2.4): key IDs, never a secret.</summary>
    public string StartupLine()
        => "[Platform] identity: "
           + (IdentitySet ? $"set (keys: {string.Join(", ", KeyIds)})" : "not set")
           + "; open sign-up: " + (OpenSignUp ? "on" : "off")
           + "; verified-email rule: " + (VerifiedEmailRuleApplies ? "on" : "off");

    /// <summary>Open sign-up off with no Platform identity: no participant can be made (a warning at start).</summary>
    public bool NoWayToMakeParticipants => !OpenSignUp && !IdentitySet;

    private static byte[]? DecodeSecret(string text)
    {
        if (text.Length == 0 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '=')))
            return null;
        try
        {
            return Base64Url.DecodeFromChars(text.TrimEnd('='));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
