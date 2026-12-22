namespace Dealoware.Domain.Strategies;

/// <summary>
/// Repository interface for Strategy persistence.
/// Owner-scoped query-plane authorization (OwnerParticipantId == principal sub).
/// <para>
/// T21 (task document 2.8): the writes are made inside the engine's unit of work. A create is
/// added and saved by the unit of work; an edit and a delete are conditional updates that change
/// the row only while it is the caller's and not deleted (and, for an edit, at the version the
/// save checks), and say how many rows they changed.
/// </para>
/// </summary>
public interface IStrategyRepository
{
    /// <summary>
    /// Gets a strategy by ID only if the caller is the owner and it is not deleted, untracked.
    /// Returns null if the strategy doesn't exist, is deleted, OR if the caller is not the owner.
    /// This enforces owner-scope authorization at the query plane (not fetch-then-filter).
    /// </summary>
    Task<Strategy?> GetByIdForOwnerAsync(Guid id, string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the strategies owned by the specified participant and not deleted, the newest change
    /// first, sorted in the database. Returns only strategies where OwnerParticipantId matches.
    /// </summary>
    Task<IReadOnlyList<Strategy>> GetByOwnerAsync(string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>T21 (question 5 (a)): how many originals not deleted the participant keeps.</summary>
    Task<int> CountKeptAsync(string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new strategy.
    /// </summary>
    Task AddAsync(Strategy strategy, CancellationToken cancellationToken = default);

    /// <summary>
    /// T21 (task document 2.8): writes <paramref name="edited"/>'s name, body, guardrails, change
    /// time and version, where the row is the owner's, not deleted, and at
    /// <paramref name="expectedVersion"/>. 1 when saved; 0 when it matched nothing (nothing changed).
    /// </summary>
    Task<int> SaveEditAsync(Strategy edited, uint expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// T21 (task document 2.8): hides the strategy (<c>IsActive</c> false), moves its version and
    /// its change time, where it is the owner's and not deleted, whatever its version. 1 when
    /// hidden; 0 when it matched nothing.
    /// </summary>
    Task<int> DeleteAsync(Guid id, string ownerParticipantId, DateTimeOffset now, CancellationToken cancellationToken = default);
}
