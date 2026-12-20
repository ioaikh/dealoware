namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// Request to update an existing strategy.
/// MVP Stage B minimal CRUD.
/// Null values indicate no change (PATCH semantics).
/// </summary>
public class UpdateStrategyRequest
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

    /// <summary>T21 (E5.1). Null means the guardrails are left as they are.</summary>
    public StrategyGuardrailsRequest? Guardrails { get; set; }
}
