using System.Text.Json.Serialization;
using Dealoware.Domain.Strategies;

namespace Dealoware.Application.Strategies.Dtos;

/// <summary>
/// T21b (task document 3.1): <c>PUT /artifacts/{id}/strategy</c> and
/// <c>PUT /negotiations/{id}/strategy</c>: the original to copy onto the target. Read as text and
/// checked by the route, so a missing or malformed ID is a listed fault (3.3). T62 (task document
/// 2.14, 3.2): the parameters of this assignment and whether to save, as the caller's profile
/// defaults, those that had no default.
/// </summary>
public class AttachStrategyRequest
{
    public string? StrategyId { get; set; }

    /// <summary>T62: the parameters given; a parameter left out takes the strategy's default, then the profile's.</summary>
    public StrategyParametersDto? Parameters { get; set; }

    /// <summary>T62: save the parameters given that had no default as the caller's profile defaults; false when left out.</summary>
    public bool? SaveAsMyDefaults { get; set; }
}

/// <summary>
/// T62 (task document 2.14, 3.2): the parameters of an assignment (<c>parameters</c>; on the
/// start, <c>strategyParameters</c>). Each member optional; <c>endsAfterMinutes</c> and
/// <c>latestEndAt</c> are never both sent. <c>noLimit</c> is sorted and each name kept once when
/// bound, so the same set in another order is the same request.
/// </summary>
public class StrategyParametersDto
{
    public long? EndsAfterMinutes { get; set; }

    public DateTimeOffset? LatestEndAt { get; set; }

    public decimal? LowestValue { get; set; }

    public decimal? HighestValue { get; set; }

    public string? Currency { get; set; }

    private List<string?>? _noLimit;

    public List<string?>? NoLimit
    {
        get => _noLimit;
        set => _noLimit = StrategyParameters.Normalised(value);
    }
}

/// <summary>
/// T62 (task document 2.15, 3.2): <c>PUT /profile/strategy-defaults</c>: the whole set; a member
/// left out clears that default. <c>version</c>, when given, the version read.
/// </summary>
public class StrategyDefaultsRequest
{
    public long? EndsAfterMinutes { get; set; }

    /// <summary>Not kept: the profile keeps durations only; sent with a value, refused as on an original.</summary>
    public DateTimeOffset? LatestEndAt { get; set; }

    public decimal? LowestValue { get; set; }

    public decimal? HighestValue { get; set; }

    public string? Currency { get; set; }

    private List<string?>? _noLimit;

    public List<string?>? NoLimit
    {
        get => _noLimit;
        set => _noLimit = StrategyParameters.Normalised(value);
    }

    public long? Version { get; set; }
}

/// <summary>
/// T62 (task document 2.15, 3.2): <c>GET</c> and <c>PUT /profile/strategy-defaults</c>: the
/// caller's own defaults (FieldClass StrategyDefaults). With none saved, every member null,
/// <c>noLimit</c> empty, <c>version</c> 0 and <c>updatedAt</c> null.
/// </summary>
public class StrategyDefaultsResponse
{
    public int? EndsAfterMinutes { get; set; }

    public decimal? LowestValue { get; set; }

    public decimal? HighestValue { get; set; }

    public string? Currency { get; set; }

    public List<string> NoLimit { get; set; } = [];

    public uint Version { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }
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

    /// <summary>T63d (task document 3.2): the copy's eight guardrails, with <c>notSet</c>.</summary>
    public StrategyCopyGuardrailsDto? Guardrails { get; set; }
}

/// <summary>
/// T21b (task document 3.2): the original a copy was made from, for display only: its ID, its
/// version when copied, and whether it is unchanged since (<c>same</c>), edited (<c>changed</c>)
/// or deleted (<c>deleted</c>). T62: and, on a start copy, the listing copy it was made from.
/// </summary>
public class StrategyCopiedFromResponse
{
    public Guid StrategyId { get; set; }

    public uint Version { get; set; }

    public string State { get; set; } = string.Empty;

    /// <summary>
    /// T62 (task document 2.2, 3.2): the listing's copy this copy was made from at the
    /// negotiation's start; null for a copy made by attaching.
    /// </summary>
    public Guid? ListingCopyId { get; set; }

    /// <summary>
    /// T63d (task document 2.11, 3.2): which default a default copy was made from; null for a copy
    /// that is not a default copy. Read with FieldClass StrategyAttachment, as the copy's other
    /// members. Never answered to the other side (4.3).
    /// </summary>
    public StrategyCopyDefaultResponse? Default { get; set; }
}

/// <summary>
/// T63d (task document 2.11, 3.2): <c>copiedFrom.default</c>: <c>{"kind": "own"}</c> for a copy of
/// the side's own default, <c>{"kind": "platform", "type": "sale"}</c> for a copy of the platform
/// default in use for that type.
/// </summary>
public class StrategyCopyDefaultResponse
{
    /// <summary><c>own</c> or <c>platform</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The type the platform default was chosen for; left out for an own default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; set; }
}

/// <summary>T21b (task document 3.2): <c>GET</c>, <c>PUT</c> and <c>PATCH /artifacts/{id}/strategy</c>.</summary>
public class ListingStrategyResponse
{
    public Guid ListingId { get; set; }

    /// <summary>The owner's live copy on the listing; null when nothing is attached.</summary>
    public StrategyCopyResponse? Copy { get; set; }

    /// <summary>
    /// T62 (task document 2.14, 3.2): on an attach with <c>saveAsMyDefaults</c> true whose save was
    /// skipped, why (a fixed text, no value named); left out otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultsNotSaved { get; set; }

    /// <summary>
    /// T22f (T22 task document 2.6, 3.5; question 9 (a)): whether every assistant's accept waits for
    /// its owner, the engine-wide setting, the same for every caller. Only the <c>GET</c> answer
    /// carries it; the attach and edit answers leave it out (null).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EveryAcceptWaits { get; set; }
}

/// <summary>
/// T21b (task document 3.2): <c>GET</c>, <c>PUT</c> and <c>PATCH /negotiations/{id}/strategy</c>,
/// the caller's side only: its own copy on the negotiation (<c>attached</c>) and, from T21c,
/// which copy applies to its side (<c>applies</c>, task document 2.5).
/// </summary>
public class NegotiationStrategyResponse
{
    public Guid NegotiationId { get; set; }

    /// <summary>The caller's live copy on the negotiation; null when it has none.</summary>
    public StrategyCopyResponse? Attached { get; set; }

    /// <summary>T21c: the copy that applies to the caller's side; null when none applies.</summary>
    public StrategyAppliesResponse? Applies { get; set; }

    /// <summary>
    /// T62 (task document 2.14, 3.2): on an attach with <c>saveAsMyDefaults</c> true whose save was
    /// skipped, why (a fixed text, no value named); left out otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultsNotSaved { get; set; }

    /// <summary>
    /// T22f (T22 task document 2.6, 3.5; question 9 (a)): whether every assistant's accept waits for
    /// its owner, the engine-wide setting, the same for every caller. Only the <c>GET</c> answer
    /// carries it; the attach and edit answers leave it out (null).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EveryAcceptWaits { get; set; }

    /// <summary>
    /// T63d (task document 2.7, 3.2): the caller's own side's goal in this negotiation
    /// (FieldClass StrategyDefaults): <c>fair-value</c>, not picked, for a side with no goal row.
    /// Only the <c>GET</c> answer carries it; the attach and edit answers leave it out (null).
    /// Never the other side's.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NegotiationGoalResponse? Goal { get; set; }
}

/// <summary>
/// T21c (task document 3.2): which copy applies to the caller's side of a negotiation (2.5): its
/// ID, and <c>from</c>, <c>negotiation</c> (the side's own copy there) or <c>listing</c> (the
/// side's copy on the listing it owns).
/// </summary>
public class StrategyAppliesResponse
{
    public Guid CopyId { get; set; }

    public string From { get; set; } = string.Empty;
}
