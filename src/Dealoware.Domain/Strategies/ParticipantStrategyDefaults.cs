namespace Dealoware.Domain.Strategies;

/// <summary>
/// T62 (E5.2, PRD decisions 117 and 118, task document 2.15, 3.6): a person's own default
/// parameters, one row per participant who has saved any: the end time as a duration, the lowest
/// and highest value, the currency, and which of them default to "no limit". Strategy data, as
/// private as guardrails (field class <c>StrategyDefaults</c>). Read and written only for its
/// owner: <c>GET</c> and <c>PUT /profile/strategy-defaults</c>, and an assignment's read and its
/// save when the person asks (<see cref="IStrategyDefaultsRepository"/>). Every write is one
/// insert-or-update statement keyed on the participant.
/// </summary>
public sealed class ParticipantStrategyDefaults
{
    public const string TableName = "ParticipantStrategyDefaults";

    /// <summary>T62 (task document 3.6): the database's check that a default end time is 1 to 525,600 minutes, or none.</summary>
    public const string EndsAfterMinutesCheck = "CK_ParticipantStrategyDefaults_EndsAfterMinutes";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string EndsAfterMinutesCheckSql = "\"EndsAfterMinutes\" IS NULL OR (\"EndsAfterMinutes\" >= 1 AND \"EndsAfterMinutes\" <= 525600)";

    /// <summary>The participant's row (<c>Participants.Id</c>); the key, and a foreign key that cascades.</summary>
    public Guid ParticipantId { get; private set; }

    /// <summary>The end time's default as a duration in whole minutes; null when none.</summary>
    public int? EndsAfterMinutes { get; private set; }

    public decimal? LowestValue { get; private set; }

    public decimal? HighestValue { get; private set; }

    public string? Currency { get; private set; }

    /// <summary>Which parameters default to "no limit" (1 the end time, 2 the lowest value, 4 the highest value).</summary>
    public int NoLimit { get; private set; }

    /// <summary>The concurrency token, as on <see cref="Strategy.Version"/>.</summary>
    public uint Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The four defaults as an assignment reads them.</summary>
    public ParameterDefaults Defaults => new(EndsAfterMinutes, LowestValue, HighestValue, Currency, NoLimit);

    private ParticipantStrategyDefaults() { }
}
