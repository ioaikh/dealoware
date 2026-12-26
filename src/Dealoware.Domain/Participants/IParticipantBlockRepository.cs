namespace Dealoware.Domain.Participants;

/// <summary>
/// T24 (E6.8, task document 3.9): whom a participant has blocked. Only the live blocks (not lifted)
/// are ever read; a lifted one stays as a row and answers nothing.
/// </summary>
public interface IParticipantBlockRepository
{
    /// <summary>
    /// The start's question (3.9): whether <paramref name="ownerSub"/> has blocked
    /// <paramref name="blockedSub"/>, in that direction only. As stored now.
    /// </summary>
    Task<bool> IsBlockedAsync(string ownerSub, string blockedSub, CancellationToken cancellationToken = default);

    /// <summary>The live block of <paramref name="blockedSub"/> by <paramref name="ownerSub"/>, tracked; null when there is none.</summary>
    Task<ParticipantBlock?> FindLiveAsync(string ownerSub, string blockedSub, CancellationToken cancellationToken = default);

    /// <summary>How many live blocks the participant has, for <see cref="ParticipantBlock.MostPerParticipant"/>.</summary>
    Task<int> CountLiveAsync(string ownerSub, CancellationToken cancellationToken = default);

    /// <summary>The participant's own live blocks, newest first.</summary>
    Task<IReadOnlyList<ParticipantBlock>> ListLiveAsync(string ownerSub, CancellationToken cancellationToken = default);

    /// <summary>Adds the block; the caller's unit of work saves it.</summary>
    Task AddAsync(ParticipantBlock block, CancellationToken cancellationToken = default);
}
