namespace Dealoware.Domain.Participants;

/// <summary>
/// Repository for revoked token tracking.
/// </summary>
public interface IRevokedTokenRepository
{
    Task<bool> IsRevokedAsync(string jti, CancellationToken cancellationToken = default);
    Task AddAsync(RevokedToken revokedToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// T20 (task document 2.6, C3): revokes a token ID at once, in one statement that adds the row
    /// only where the ID is not there yet, so two revokes of one ID at once (a session's end and
    /// the pass's own revoke) both succeed and the ID is revoked once. True when this call added it.
    /// </summary>
    Task<bool> AddIfAbsentAsync(string jti, string sub, DateTimeOffset expiresAt, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task CleanupExpiredAsync(CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
