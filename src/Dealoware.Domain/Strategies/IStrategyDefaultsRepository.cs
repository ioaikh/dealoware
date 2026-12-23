namespace Dealoware.Domain.Strategies;

/// <summary>
/// T62 (task document 2.14, 2.15, 2.8): a person's profile defaults. The row is keyed by the
/// participant's row (<c>Participants.Id</c>) and found from the caller's sub through
/// <c>Participants.Sub</c>, in the statement itself. Reads take no lock; every write is one
/// insert-or-update statement keyed on the participant, so two first saves at once never meet a
/// key violation; no path takes this row and then another.
/// </summary>
public interface IStrategyDefaultsRepository
{
    /// <summary>The caller's row, or null when none is saved.</summary>
    Task<ParticipantStrategyDefaults?> GetAsync(string sub, CancellationToken cancellationToken = default);

    /// <summary>
    /// An assignment's save (task document 2.14, "Saving to the profile"): writes only the
    /// <paramref name="columns"/> named, each from <paramref name="values"/>, with their "no limit"
    /// bits; the other defaults stay. On the row's insert the other columns are null and their
    /// bits 0. Only while the row is still at <paramref name="readVersion"/>, the version the
    /// assignment read (0 when it read none), so the save's clash check (task document 2.14) holds
    /// for the row it writes; the version moves. How many rows were written: 0 when the
    /// participant is not active or the row changed since it was read.
    /// </summary>
    Task<int> SaveAsync(string sub, ParameterDefaults values, ParameterColumns columns, uint readVersion, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>PUT /profile/strategy-defaults</c> (task document 2.15): replaces the whole set. With
    /// <paramref name="expectedVersion"/>, only while the stored version is that one (0 when no
    /// row is stored). How many rows were written: 0 when the version is out of date or the
    /// participant is not active.
    /// </summary>
    Task<int> ReplaceAsync(string sub, ParameterDefaults values, uint? expectedVersion, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the caller's participant is active and not deleted, read with no lock: after a
    /// write that matched nothing, it tells a participant no longer active (401) from an
    /// out-of-date version (409).
    /// </summary>
    Task<bool> IsActiveAsync(string sub, CancellationToken cancellationToken = default);
}
