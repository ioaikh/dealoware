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
    /// T49 (task document 2.3, step 2): the hold a set of power 4 takes first, on the rated
    /// participant's row, or on that of the rated bot's or listing's participant. As
    /// <see cref="ClaimForNewListingAsync"/>, an update that changes nothing and holds the row until
    /// the transaction ends, but by the participant's ID and with no "active" condition: a suspended
    /// participant can be rated, a deleted one cannot. Returns the rows matched, 1 or 0.
    /// </summary>
    Task<int> HoldAsync(Guid id, CancellationToken cancellationToken = default);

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

    /// <summary>
    /// T28 (E4.1): the participant's contact email with its verified mark, read as stored now and never
    /// from a copy the request loaded before; null with no mark, no address or no such participant.
    /// </summary>
    Task<VerifiedContact?> GetVerifiedContactAsync(string sub, CancellationToken cancellationToken = default);
}
