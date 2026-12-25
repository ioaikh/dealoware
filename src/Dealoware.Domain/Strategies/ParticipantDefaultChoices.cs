namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63 (E5.8, answers Q3 and Q4, task document 2.6, 2.7, 3.6): a person's own default choices,
/// one row per participant who has made either: the original marked as their default
/// (<see cref="DefaultStrategyId"/>, one per person) and their usual goal (<see cref="Goal"/>).
/// Its own table, as T62 keeps the profile defaults in theirs: the participant row is held by
/// every claim, and a column on <c>Strategies</c> would change an original's row without moving
/// its version. Keyed by the participant's row and removed with it (cascade). Each write is one
/// insert-or-update statement keyed on the participant that changes only its own column. Strategy
/// data, read and written by its owner only (field class <c>StrategyDefaults</c>). T63a adds the
/// table and this entity only; the mark, the goal and their routes come with T63b.
/// </summary>
public sealed class ParticipantDefaultChoices
{
    public const string TableName = "ParticipantDefaultChoices";

    /// <summary>The database's check that the goal is none or one of the seven codes.</summary>
    public const string GoalCheck = "CK_ParticipantDefaultChoices_Goal";

    /// <summary>The check's text, valid on both databases (<see cref="NegotiationGoals.All"/>).</summary>
    public const string GoalCheckSql = "\"Goal\" IS NULL OR \"Goal\" IN ('max-value', 'fair-value', 'limited-time', 'unlimited-time', 'express', 'few-offers', 'max-benefits')";

    /// <summary>The participant's row (<c>Participants.Id</c>); the key, and a foreign key that cascades.</summary>
    public Guid ParticipantId { get; private set; }

    /// <summary>
    /// The participant's own original marked as its default; null when none. No foreign key: the
    /// original's delete clears it in its own transaction (task document 2.6).
    /// </summary>
    public Guid? DefaultStrategyId { get; private set; }

    /// <summary>The usual goal, one of <see cref="NegotiationGoals.All"/>; null when never picked or cleared (read as <see cref="NegotiationGoals.Default"/>).</summary>
    public string? Goal { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private ParticipantDefaultChoices() { }
}
