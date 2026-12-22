namespace Dealoware.Domain.Strategies;

/// <summary>T21 (task document 3.6): what a copy is attached to.</summary>
public enum StrategyTargetKind
{
    /// <summary>A listing (an artifact).</summary>
    Listing = 1,

    /// <summary>One negotiation.</summary>
    Negotiation = 2
}

/// <summary>
/// T21 (E5.2, question 3, task document 2.4, 3.6): a copy of a strategy, attached to a listing
/// or to one negotiation for one side, holding everything the engine uses: its own name, body,
/// eight guardrails and <see cref="Version"/>. The original's ID and version are kept for display
/// only (<see cref="SourceStrategyId"/> has no foreign key): nothing done to the original changes
/// a copy. Each side has at most one live copy (<see cref="DetachedAt"/> null) on each target; a
/// detached copy keeps its row, with its time and reason.
/// <para>
/// T21a gives the table and its mapping only; attaching, editing and detaching are T21b's.
/// </para>
/// </summary>
public sealed class AttachedStrategy
{
    public const string TableName = "AttachedStrategies";

    /// <summary>The longest detach reason stored.</summary>
    public const int DetachReasonMax = 24;

    /// <summary>Detached by its owner.</summary>
    public const string ReasonDetached = "detached";

    /// <summary>Replaced by a new copy on the same target and side.</summary>
    public const string ReasonReplaced = "replaced";

    /// <summary>Detached by the operator's move of the listing to another owner (T13).</summary>
    public const string ReasonOwnerMoved = "owner-moved";

    public Guid Id { get; private set; }

    /// <summary>The copy's owner: the side's sub.</summary>
    public string OwnerParticipantId { get; private set; } = string.Empty;

    public StrategyTargetKind TargetKind { get; private set; }

    /// <summary>The listing's or the negotiation's ID.</summary>
    public Guid TargetId { get; private set; }

    /// <summary>The original copied, for display only; no foreign key.</summary>
    public Guid SourceStrategyId { get; private set; }

    /// <summary>The original's <see cref="Strategy.Version"/> when copied.</summary>
    public uint SourceVersion { get; private set; }

    public string? Name { get; private set; }

    public string? StrategyBody { get; private set; }

    public decimal? LowestValue { get; private set; }

    public decimal? HighestValue { get; private set; }

    public string? Currency { get; private set; }

    public int? MaxRounds { get; private set; }

    public DateTimeOffset? LatestEndAt { get; private set; }

    public bool AcceptNeedsOwner { get; private set; } = true;

    /// <summary>The accepted terms as stored (column <c>AcceptedTerms</c>); null means none.</summary>
    public string? AcceptedTermsJson { get; private set; }

    public bool StricterAfterDeal { get; private set; }

    /// <summary>The copy's own concurrency token; never repeats for a side on a target.</summary>
    public uint Version { get; private set; }

    public DateTimeOffset AttachedAt { get; private set; }

    /// <summary>Set by each edit of the copy; null while it was never edited.</summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    public DateTimeOffset? DetachedAt { get; private set; }

    /// <summary><see cref="ReasonDetached"/>, <see cref="ReasonReplaced"/> or <see cref="ReasonOwnerMoved"/>.</summary>
    public string? DetachReason { get; private set; }

    /// <summary>The eight guardrails as one value.</summary>
    public StrategyGuardrails Guardrails => new(
        LowestValue,
        HighestValue,
        Currency,
        MaxRounds,
        LatestEndAt,
        AcceptNeedsOwner,
        AcceptedTerms.FromStored(AcceptedTermsJson),
        StricterAfterDeal);

    private AttachedStrategy() { }
}
