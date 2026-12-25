using System.Text.Json.Serialization;

namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// Response representing a strategy.
/// Only returned to the owning participant.
/// Never exposed via Negotiation DTOs to counterparty.
/// </summary>
public class StrategyResponse
{
    /// <summary>
    /// Strategy identifier.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Owning participant's subject identifier.
    /// </summary>
    public string OwnerParticipantId { get; set; } = string.Empty;

    /// <summary>
    /// Optional human-readable name.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Strategy body content (only visible to owner/OwnAgent).
    /// FieldClass: StrategyBody - Counterparty/Stranger/Unauth Deny.
    /// </summary>
    public string? StrategyBody { get; set; }

    /// <summary>
    /// Whether StrategyBody is included (for ACL transparency).
    /// </summary>
    public bool IncludesStrategyBody { get; set; }

    /// <summary>
    /// When this strategy was created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// When this strategy was last updated.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>T21 (question 7): the version to send back with an edit.</summary>
    public uint Version { get; set; }

    /// <summary>
    /// T21: the guardrails (FieldClass StrategyGuardrails); null where the caller may not read
    /// them. T62: the end time's default as a duration and the "no limit" defaults in place of
    /// <c>latestEndAt</c>.
    /// </summary>
    public StrategyOriginalGuardrailsDto? Guardrails { get; set; }

    /// <summary>
    /// T21: the live copies made from this original (FieldClass StrategyAttachment); null where
    /// the caller may not read them.
    /// </summary>
    public List<StrategyCopyLinkResponse>? Copies { get; set; }

    /// <summary>
    /// T63b (E5.8, task document 2.6, 3.2): whether this original is the one its owner marked as
    /// their default (FieldClass StrategyDefaults); null where the caller may not read the mark.
    /// </summary>
    public bool? IsDefault { get; set; }
}

/// <summary>
/// T21 (task document 3.2): one live copy of an original, as the original's answer lists it:
/// the copy's ID, its target (a listing or a negotiation, only the one that applies is written),
/// when it was attached, and when it was last edited (null when never).
/// </summary>
public class StrategyCopyLinkResponse
{
    public Guid CopyId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ListingId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NegotiationId { get; set; }

    public DateTimeOffset AttachedAt { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>
    /// T62 (task document 3.2, 3.5): on a start copy, the listing copy it was made from; null on
    /// every other copy.
    /// </summary>
    public Guid? ListingCopyId { get; set; }
}

/// <summary>
/// T62c (task document 2.5, 3.2): <c>POST /artifacts/{id}/strategy/template</c> and
/// <c>POST /negotiations/{id}/strategy/template</c>: the name of the new original; left out or
/// null, the copy's name.
/// </summary>
public class SaveStrategyTemplateRequest
{
    public string? Name { get; set; }
}

/// <summary>
/// T62c (task document 2.5, 3.2): the answer of a save as template: the new original in T21's
/// strategy shape, plus <see cref="SavedFrom"/>, in this answer only (not stored).
/// </summary>
public class StrategyTemplateResponse : StrategyResponse
{
    /// <summary>The copy saved, and whether its end time was cut to the most allowed (FieldClass StrategyAttachment).</summary>
    [JsonPropertyOrder(1)]
    public StrategySavedFromResponse SavedFrom { get; set; } = new();
}

/// <summary>T62c (task document 3.2): <c>savedFrom</c>.</summary>
public class StrategySavedFromResponse
{
    public Guid CopyId { get; set; }

    /// <summary>True when the copy's end time, as a duration, was cut to 525,600 minutes (task document 2.14).</summary>
    public bool EndsAfterClamped { get; set; }
}
