namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// Request to create a new strategy.
/// MVP Stage B minimal CRUD; T21 adds the guardrails.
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

    /// <summary>T21: the guardrails; left out, every one takes its default.</summary>
    public StrategyGuardrailsDto? Guardrails { get; set; }
}
