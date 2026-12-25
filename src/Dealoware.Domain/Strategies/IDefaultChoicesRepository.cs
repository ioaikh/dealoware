namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63b (E5.8, answers Q3 and Q4, task document 2.6, 2.7, 2.15): a person's own default choices,
/// the original marked as their default and their usual goal (<see cref="ParticipantDefaultChoices"/>).
/// The row is keyed by the participant's row (<c>Participants.Id</c>) and found from the caller's
/// sub through <c>Participants.Sub</c>, in the statement itself. Reads take no lock. Each write is
/// one statement keyed on the participant that changes only its own column: the mark and the goal
/// are an insert-or-update (two first writes at once never meet a key violation); the unmark is a
/// conditional update where the row names that original. No path takes this row and then another.
/// </summary>
public interface IDefaultChoicesRepository
{
    /// <summary>The caller's row, or null when the caller has made no choice.</summary>
    Task<ParticipantDefaultChoices?> GetAsync(string sub, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks <paramref name="strategyId"/> as the caller's default, in place of any mark (the goal
    /// kept). How many rows were written: 0 when the participant is not active or is deleted.
    /// </summary>
    Task<int> MarkAsync(string sub, Guid strategyId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the caller's mark where it names <paramref name="strategyId"/> (the goal kept); a
    /// mark on another original, or none, is left as it is. How many rows were changed (0 or 1).
    /// The unmark route and the original's delete use it.
    /// </summary>
    Task<int> UnmarkAsync(string sub, Guid strategyId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the caller's usual goal (one of <see cref="NegotiationGoals.All"/>), or clears it with
    /// null (the mark kept). How many rows were written: 0 when the participant is not active or
    /// is deleted.
    /// </summary>
    Task<int> SetGoalAsync(string sub, string? goal, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T63d (task document 2.3, item 1, 2.11, 2.15): the original the caller marked, read with the
    /// mark in one statement with no lock, while it is still the caller's and not deleted; null
    /// when the caller marked none or the original is gone. The default finder's first source.
    /// </summary>
    Task<Strategy?> GetMarkedOriginalAsync(string sub, CancellationToken cancellationToken = default);

    /// <summary>
    /// T63d (task document 2.7, 3.5): the caller's own side's goal in a negotiation the caller is
    /// a party to, read in one statement (the side found from the negotiation's parties); null
    /// when that side has no goal row (a negotiation started before T63) or the caller is not a
    /// party. Never the other side's.
    /// </summary>
    Task<NegotiationSideGoal?> GetSideGoalAsync(Guid negotiationId, string sub, CancellationToken cancellationToken = default);
}
