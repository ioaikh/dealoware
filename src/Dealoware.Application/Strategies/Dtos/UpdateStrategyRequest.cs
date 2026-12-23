namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// Request to update an existing strategy.
/// MVP Stage B minimal CRUD; T21 adds the guardrails and the version.
/// PUT replaces name, body and guardrails (an absent member takes its default); PATCH changes
/// only the members given, and <see cref="Guardrails"/>, when given, replaces the whole set.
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

    /// <summary>T21: the guardrails, as one set.</summary>
    public StrategyGuardrailsDto? Guardrails { get; set; }

    /// <summary>
    /// T21 (question 7 (a)): when given, the version the caller read; the edit is refused (409)
    /// when the stored one is another. When absent, the engine checks against the version it read.
    /// </summary>
    public long? Version { get; set; }
}
