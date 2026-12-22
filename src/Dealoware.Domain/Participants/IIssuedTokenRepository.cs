namespace Dealoware.Domain.Participants;

/// <summary>
/// T18 (task document §2.8): the record of each token at issue, so <c>POST /auth/revoke</c> with a
/// token ID revokes only a token issued to the caller.
/// </summary>
public interface IIssuedTokenRepository
{
    /// <summary>Records a token as it is issued (saved by <see cref="SaveChangesAsync"/>).</summary>
    Task AddAsync(IssuedToken token, CancellationToken cancellationToken = default);

    /// <summary>Whether the token ID was recorded as issued to the participant.</summary>
    Task<bool> IsIssuedToAsync(string jti, Guid participantId, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
