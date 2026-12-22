namespace Dealoware.Domain.Participants;

/// <summary>
/// T18 (task document §2.8, owner's decision 7 (b)): a token as <c>POST /auth/token</c> issued it:
/// its <c>jti</c>, the participant and the key it was issued to, and when it expires. Written once,
/// at issue. <c>POST /auth/revoke</c> revokes a token ID only when it was issued to the caller (a
/// row here with the caller's participant) or is the ID of the token the caller presents. The
/// clean-up deletes a row an hour after its token expired. Holds no token and no key.
/// </summary>
public sealed class IssuedToken
{
    public const string TableName = "IssuedTokens";

    public const int JtiMax = 64;

    public string Jti { get; private set; } = string.Empty;

    public Guid ParticipantId { get; private set; }

    public Guid KeyId { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private IssuedToken() { }

    public static IssuedToken Create(string jti, Guid participantId, Guid keyId, DateTimeOffset expiresAt, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        if (jti.Length > JtiMax)
            throw new ArgumentException("A token ID is at most 64 characters.", nameof(jti));
        return new IssuedToken
        {
            Jti = jti,
            ParticipantId = participantId,
            KeyId = keyId,
            ExpiresAt = expiresAt.ToUniversalTime(),
            CreatedAt = createdAt.ToUniversalTime()
        };
    }
}
