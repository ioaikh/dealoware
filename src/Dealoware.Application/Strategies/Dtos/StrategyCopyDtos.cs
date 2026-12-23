namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// T21b (task document 3.1): <c>PUT /artifacts/{id}/strategy</c> and
/// <c>PUT /negotiations/{id}/strategy</c>: the original to copy onto the target. Read as text and
/// checked by the route, so a missing or malformed ID is a listed fault (3.3).
/// </summary>
public class AttachStrategyRequest
{
    public string? StrategyId { get; set; }
}

/// <summary>
/// T21b (task document 3.2): a copy as the target routes answer it. Its name and the members of
/// the copy as such are read with FieldClass StrategyAttachment; its body with StrategyBody; its
/// guardrails with StrategyGuardrails (null where the caller may not read them).
/// </summary>
public class StrategyCopyResponse
{
    public Guid CopyId { get; set; }

    public string? Name { get; set; }

    public string? StrategyBody { get; set; }

    public bool IncludesStrategyBody { get; set; }

    /// <summary>The version to send back with an edit of the copy (question 7, point D).</summary>
    public uint Version { get; set; }

    public DateTimeOffset AttachedAt { get; set; }

    /// <summary>The time of the copy's last edit; null while it was never edited.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public StrategyCopiedFromResponse CopiedFrom { get; set; } = new();

    public StrategyGuardrailsDto? Guardrails { get; set; }
}

/// <summary>
/// T21b (task document 3.2): the original a copy was made from, for display only: its ID, its
/// version when copied, and whether it is unchanged since (<c>same</c>), edited (<c>changed</c>)
/// or deleted (<c>deleted</c>).
/// </summary>
public class StrategyCopiedFromResponse
{
    public Guid StrategyId { get; set; }

    public uint Version { get; set; }

    public string State { get; set; } = string.Empty;
}

/// <summary>T21b (task document 3.2): <c>GET</c>, <c>PUT</c> and <c>PATCH /artifacts/{id}/strategy</c>.</summary>
public class ListingStrategyResponse
{
    public Guid ListingId { get; set; }

    /// <summary>The owner's live copy on the listing; null when nothing is attached.</summary>
    public StrategyCopyResponse? Copy { get; set; }
}

/// <summary>
/// T21b (task document 3.2): <c>GET</c>, <c>PUT</c> and <c>PATCH /negotiations/{id}/strategy</c>,
/// the caller's side only. T21b answers <c>attached</c>; <c>applies</c> comes with T21c.
/// </summary>
public class NegotiationStrategyResponse
{
    public Guid NegotiationId { get; set; }

    /// <summary>The caller's live copy on the negotiation; null when it has none.</summary>
    public StrategyCopyResponse? Attached { get; set; }
}
