namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// Request to create a new strategy.
/// MVP Stage B minimal CRUD.
/// </summary>
public class CreateStrategyRequest
{
    /// <summary>
    /// Optional human-readable name for this strategy.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// The strategy body content (opaque/text for MVP).
    /// FieldClass: StrategyBody - owner-only access.
    /// </summary>
    public string? StrategyBody { get; set; }

    /// <summary>T21 (E5.1). Omitted: an accept needs the owner, and the after-deal rule is not stricter.</summary>
    public StrategyGuardrailsRequest? Guardrails { get; set; }
}

/// <summary>T21 (E5.1): the owner's limits. Null fields mean "not set", except the two switches.</summary>
public class StrategyGuardrailsRequest
{
    public decimal? LowestValue { get; set; }

    public decimal? HighestValue { get; set; }

    public string? ValueCurrency { get; set; }

    public int? MaxRounds { get; set; }

    public DateTimeOffset? LatestEndAt { get; set; }

    public bool? AcceptNeedsOwner { get; set; }

    public string? AcceptedTerms { get; set; }

    public bool? StricterAfterDeal { get; set; }
}
