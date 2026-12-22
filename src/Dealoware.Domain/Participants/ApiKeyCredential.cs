using System.Security.Cryptography;

namespace Dealoware.Domain.Participants;

/// <summary>
/// API key credential for a Participant.
/// Stores only the hashed key - raw key is returned once at creation and never stored.
/// </summary>
public sealed class ApiKeyCredential
{
    /// <summary>
    /// Internal database identifier.
    /// </summary>
    public Guid Id { get; private set; }

    /// <summary>
    /// The participant this credential belongs to.
    /// </summary>
    public Guid ParticipantId { get; private set; }

    /// <summary>
    /// Key prefix for identification (first 8 chars of the key).
    /// Allows users to identify which key without exposing the full key.
    /// </summary>
    public string KeyPrefix { get; private set; } = string.Empty;

    /// <summary>
    /// SHA-256 hash of the API key. Never store raw keys.
    /// </summary>
    public string KeyHash { get; private set; } = string.Empty;

    /// <summary>
    /// When this credential was issued.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// When this credential was revoked (null if active).
    /// </summary>
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>
    /// T20 (S6, task document 2.5): the bot this key belongs to; null for a participant key (made by
    /// open sign-up or <c>POST /auth/rotate-key</c>).
    /// </summary>
    public Guid? BotId { get; private set; }

    /// <summary>
    /// T20 (E6.3): the key's scope, copied from its bot when the key is made (<c>full</c> or
    /// <c>assistant</c>); null for a participant key, which acts as <c>full</c>.
    /// </summary>
    public string? Scope { get; private set; }

    /// <summary>The scope the key acts with: its own, or <c>full</c> for a participant key.</summary>
    public string EffectiveScope => Scope ?? Bot.ScopeFull;

    /// <summary>
    /// Whether this credential is currently valid for authentication.
    /// </summary>
    public bool IsValid => RevokedAt is null;

    private ApiKeyCredential() { }

    /// <summary>
    /// Creates a new API key credential.
    /// Returns the raw API key - this is the only time it's available.
    /// Format: "dlw_{prefix}_{random}" where prefix is 8 chars for identification.
    /// </summary>
    public static (ApiKeyCredential Credential, string RawApiKey) Create(Guid participantId)
        => Create(participantId, null, null);

    /// <summary>
    /// T20 (task document 2.5): a bot's key, with the bot's ID and its scope copied from the bot.
    /// Shown once, stored as its hash. Made at <paramref name="createdAt"/>, the engine's clock of
    /// the power call (now when not given).
    /// </summary>
    public static (ApiKeyCredential Credential, string RawApiKey) CreateForBot(Bot bot, DateTimeOffset? createdAt = null)
    {
        ArgumentNullException.ThrowIfNull(bot);
        return Create(bot.ParticipantId, bot.Id, bot.Scope, createdAt);
    }

    private static (ApiKeyCredential Credential, string RawApiKey) Create(Guid participantId, Guid? botId, string? scope, DateTimeOffset? createdAt = null)
    {
        var randomBytes = RandomNumberGenerator.GetBytes(32);
        var randomPart = Convert.ToBase64String(randomBytes)
            .Replace("+", "")
            .Replace("/", "")
            .Replace("=", "");

        var prefix = randomPart[..8];
        var rawKey = $"dlw_{prefix}_{randomPart[8..]}";

        var credential = new ApiKeyCredential
        {
            Id = Guid.NewGuid(),
            ParticipantId = participantId,
            KeyPrefix = prefix,
            KeyHash = HashKey(rawKey),
            CreatedAt = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            BotId = botId,
            Scope = scope
        };

        return (credential, rawKey);
    }

    /// <summary>
    /// Revokes this credential, preventing further authentication.
    /// </summary>
    public void Revoke()
    {
        if (RevokedAt is null)
        {
            RevokedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// Verifies if the provided raw key matches this credential's hash.
    /// </summary>
    public bool VerifyKey(string rawKey)
    {
        if (!IsValid) return false;
        return HashKey(rawKey) == KeyHash;
    }

    /// <summary>
    /// Computes SHA-256 hash of an API key.
    /// </summary>
    public static string HashKey(string rawKey)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(rawKey);
        var hash = SHA256.HashData(bytes);
        return Convert.ToBase64String(hash);
    }
}
