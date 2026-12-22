namespace Dealoware.Domain.Platform;

/// <summary>
/// T20 (E6.1 power 2, task document 2.6): a pass as <c>POST /platform/passes</c> issued it: its
/// <c>jti</c>, the participant, the SHA-256 of the Platform's session reference (never the
/// reference itself), and when it expires. Written once, at issue, so a session's passes can be
/// found and ended; T18's clean-up deletes a row an hour after it expired. Holds no pass.
/// </summary>
public sealed class PlatformPass
{
    public const string TableName = "PlatformPasses";

    public const int JtiMax = 64;

    public const int SessionHashMax = 64;

    public string Jti { get; private set; } = string.Empty;

    public Guid ParticipantId { get; private set; }

    public string SessionHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    private PlatformPass() { }

    public static PlatformPass Create(string jti, Guid participantId, string sessionHash, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionHash);
        if (jti.Length > JtiMax || sessionHash.Length > SessionHashMax)
            throw new ArgumentException("A pass's ID and session hash are at most 64 characters.");
        return new PlatformPass
        {
            Jti = jti,
            ParticipantId = participantId,
            SessionHash = sessionHash,
            CreatedAt = createdAt.ToUniversalTime(),
            ExpiresAt = expiresAt.ToUniversalTime()
        };
    }
}
