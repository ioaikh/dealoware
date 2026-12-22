namespace Dealoware.Domain.Participants;

/// <summary>
/// Repository for Participant persistence.
/// </summary>
public interface IParticipantRepository
{
    Task<Participant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Participant?> GetBySubAsync(string sub, CancellationToken cancellationToken = default);
    Task AddAsync(Participant participant, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §7.6, §11.3): the create's claim on the owner's participant
    /// row, the first statement of the create's transaction. An update that
    /// changes nothing and matches only while the participant is active and
    /// not deleted. Matching, it holds the row until the transaction ends, so
    /// a second create by the same owner waits, then counts the first.
    /// Returns the rows matched, 1 or 0; it never throws for 0.
    /// </summary>
    Task<int> ClaimForNewListingAsync(string sub, CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §7.2): the participant's own listing limit, as stored now,
    /// or null when the engine setting applies (or there is no such participant).
    /// </summary>
    Task<int?> GetListingLimitOverrideAsync(string sub, CancellationToken cancellationToken = default);

    /// <summary>
    /// T20 (E3.1, task document 2.7): whether the participant (not deleted) has the verified mark on
    /// its contact email, read as stored now.
    /// </summary>
    Task<bool> HasVerifiedContactEmailAsync(string sub, CancellationToken cancellationToken = default);
}
