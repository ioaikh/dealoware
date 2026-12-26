namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.1, E10.3, E10.4, task document 2.2 to 2.4): the ratings. Every write runs inside the
/// transaction of one set of power 4, after that set has held the subject's participant row
/// (<c>IParticipantRepository.HoldAsync</c>), so the sets of one participant, its bots and its
/// listings run one after the other.
/// </summary>
public interface IRatingRepository
{
    /// <summary>A subject's stored rating, or null; not tracked.</summary>
    Task<Rating?> GetAsync(string kind, Guid subjectId, CancellationToken cancellationToken = default);

    /// <summary>The stored rating of the participant with this sub, or null; one statement, no lock. Never another's.</summary>
    Task<Rating?> GetOfParticipantAsync(string sub, CancellationToken cancellationToken = default);

    /// <summary>A subject's first rating, written with the transaction's save.</summary>
    Task AddAsync(Rating rating, CancellationToken cancellationToken = default);

    /// <summary>Replaces a subject's stored score, level and reasons, and moves its time and version. The rows changed, 1 or 0.</summary>
    Task<int> ReplaceAsync(string kind, Guid subjectId, int score, string level, string reasonsJson, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// E10.4: lowers to <paramref name="level"/> every stored rating of the participant's bots,
    /// cancelled ones included, that is above it (a name no longer on the list counts as above).
    /// Their scores and reasons stay. The rows lowered.
    /// </summary>
    Task<int> LowerBotsAsync(Guid participantId, string level, DateTimeOffset now, CancellationToken cancellationToken = default);
}
