namespace Dealoware.Domain.Strategies;

/// <summary>
/// T21b (task document 2.8): how a hold on a copy's target ended. <see cref="Held"/>: the row is
/// taken until the transaction ends. <see cref="NotFound"/>: no such target, or not the caller's
/// (404, no body). <see cref="Ended"/>: the caller's, but it takes no copy and no edit now (409):
/// a Completed listing, or a negotiation Agreed, Closed, Expired, or Open or Paused past its end
/// time.
/// </summary>
public enum StrategyTargetHold
{
    Held,
    NotFound,
    Ended
}

/// <summary>
/// T21b (E5.2, task document 2.4, 2.8, 3.1): the copies of strategies, addressed by their target
/// and side, and the holds an attach, an edit and a detach take, in the order of 2.8: the
/// original's row, then the target's row, then copy rows. Every hold is a conditional update that
/// sets a column to itself (it changes nothing a reader sees) and says whether it matched; the
/// writes are made inside the engine's unit of work. No method deletes a copy.
/// </summary>
public interface IStrategyCopyRepository
{
    /// <summary>
    /// Takes the original's row (its <c>Version</c> set to itself) where it is the owner's and not
    /// deleted, then reads it, after the hold, in the same transaction: exactly one committed state.
    /// Null when the hold matched nothing.
    /// </summary>
    Task<Strategy?> HoldOriginalAsync(Guid strategyId, string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the listing's row for an attach or a copy edit: the owner's, not removed, not
    /// Completed. When that matches nothing, a read tells <see cref="StrategyTargetHold.NotFound"/>
    /// (unknown, another's or removed) from <see cref="StrategyTargetHold.Ended"/> (Completed).
    /// </summary>
    Task<StrategyTargetHold> HoldListingAsync(Guid listingId, string ownerParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the negotiation's row for an attach or a copy edit: the caller a party, not
    /// soft-deleted, Open or Paused, and its end time null or later than <paramref name="now"/>.
    /// When that matches nothing, a read tells <see cref="StrategyTargetHold.NotFound"/> (unknown,
    /// not a party, soft-deleted) from <see cref="StrategyTargetHold.Ended"/>.
    /// </summary>
    Task<StrategyTargetHold> HoldNegotiationAsync(Guid negotiationId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Takes the target's row for a detach: the listing where owner, removed or not; the negotiation where party, any status, soft-deleted or not.</summary>
    Task<bool> HoldForDetachAsync(StrategyTargetKind targetKind, Guid targetId, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A read, with no lock, for the routes that only read a target or check it before their
    /// transaction: whether the listing is the caller's and not removed, or the negotiation has the
    /// caller as a party and is not soft-deleted.
    /// </summary>
    Task<bool> IsVisibleTargetAsync(StrategyTargetKind targetKind, Guid targetId, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The side's live copy on the target, with its original's state, read in one statement; null
    /// when none. T63d (task document 2.11): a platform default copy's state is read against its
    /// platform default's row (the same version, another, or deleted or missing).
    /// </summary>
    Task<StrategyCopyView?> GetLiveAsync(string ownerParticipantId, StrategyTargetKind targetKind, Guid targetId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T62 (task document 2.2, 2.8): the side's live copy on the target as stored, one statement
    /// on <c>AttachedStrategies</c> alone, no lock; null when none. The start reads the seller's
    /// listing copy with it after its claim on the listing row, which every writer of that copy
    /// takes first.
    /// </summary>
    Task<AttachedStrategy?> GetLiveCopyAsync(string ownerParticipantId, StrategyTargetKind targetKind, Guid targetId, CancellationToken cancellationToken = default);

    /// <summary>The highest version of the side's copies on the target, live or detached; null when there is none.</summary>
    Task<uint?> HighestVersionAsync(string ownerParticipantId, StrategyTargetKind targetKind, Guid targetId, CancellationToken cancellationToken = default);

    /// <summary>Adds a new copy; the unit of work saves it.</summary>
    Task AddAsync(AttachedStrategy copy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Detaches the side's live copy on the target, if there is one: <c>DetachedAt</c> and the
    /// reason set, nothing else. How many rows changed (0 or 1).
    /// </summary>
    Task<int> DetachLiveAsync(
        string ownerParticipantId,
        StrategyTargetKind targetKind,
        Guid targetId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes <paramref name="edited"/>'s name, body, guardrails, change time and version, where
    /// the row is that copy, the owner's, not detached, and at <paramref name="expectedVersion"/>.
    /// 1 when saved; 0 when it matched nothing (nothing changed). T63e (task document 2.8): and its
    /// not-set bits (<see cref="AttachedStrategy.NotSet"/>), in the same statement.
    /// </summary>
    Task<int> SaveEditAsync(AttachedStrategy edited, uint expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// The live copies of the owner's originals named, in one query, ordered by the time they
    /// were attached (then by ID). For the originals' <c>copies</c>. T62 (task document 3.5): a
    /// start copy (<see cref="AttachedStrategy.SourceCopyId"/> set) only while its negotiation is
    /// Open or Paused and not soft-deleted; every other live copy as in T21. T63d (task document
    /// 2.17): a default copy (<see cref="AttachedStrategy.DefaultKind"/> not none) as a start copy.
    /// </summary>
    Task<IReadOnlyList<AttachedStrategy>> GetLiveCopiesOfAsync(
        string ownerParticipantId,
        IReadOnlyCollection<Guid> strategyIds,
        CancellationToken cancellationToken = default);
}
