using System.Text.Json.Serialization;

namespace Dealoware.Application.Artifacts.Dtos;

/// <summary>
/// Response DTO for an artifact.
/// </summary>
public sealed record ArtifactResponse
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("ownerParticipantId")]
    public string OwnerParticipantId { get; init; } = string.Empty;

    [JsonPropertyName("entities")]
    public List<SubjectEntityDto> Entities { get; init; } = new();

    [JsonPropertyName("intent")]
    public string Intent { get; init; } = string.Empty;

    [JsonPropertyName("values")]
    public List<ValueDto> Values { get; init; } = new();

    [JsonPropertyName("locations")]
    public List<string> Locations { get; init; } = new();

    [JsonPropertyName("timePeriods")]
    public List<TimePeriodDto> TimePeriods { get; init; } = new();

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>T10: the listing's version, the same number the ETag header carries.</summary>
    [JsonPropertyName("version")]
    public uint Version { get; init; }

    /// <summary>T10: the content version, which moves only on a material edit by the owner.</summary>
    [JsonPropertyName("contentVersion")]
    public uint ContentVersion { get; init; }

    /// <summary>T10: Active, Paused, Held, Reserved or Completed. A removed listing is not found.</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    /// <summary>T10: single or repeatable.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    /// <summary>T10: one of the six category keys.</summary>
    [JsonPropertyName("category")]
    public string Category { get; init; } = string.Empty;

    /// <summary>T10: the structured US location, or null.</summary>
    [JsonPropertyName("location")]
    public LocationDto? Location { get; init; }

    /// <summary>T61 (E1.6): why the listing waits for the operator, or null. Only its owner is told.</summary>
    [JsonPropertyName("hold")]
    public ListingHoldDto? Hold { get; init; }

    /// <summary>
    /// T23 (E1.5): the listing's shown photos, the cover first; empty when there are none. Null when
    /// their addresses cannot be signed now: ask again.
    /// </summary>
    [JsonPropertyName("photos")]
    public IReadOnlyList<ListingPhotoDto>? Photos { get; init; } = [];
}

/// <summary>
/// T61 (task document 2.6), T23 (task document 3.2, 3.4): a listing's open hold, as its owner sees it:
/// the source, the field and the reason of the newest doubt, since when, and every doubt in
/// <see cref="Findings"/>. The field check's reason is always <c>not-sure</c>: the stored code tells
/// whether a service was off or over its cap, and is the operator's.
/// </summary>
public sealed record ListingHoldDto
{
    /// <summary>Which check: <c>field-check</c> or <c>prohibited-list</c>.</summary>
    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;

    /// <summary>The kind of field in doubt, for example <c>description</c>.</summary>
    [JsonPropertyName("field")]
    public string Field { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    /// <summary>Since when the listing waits.</summary>
    [JsonPropertyName("since")]
    public DateTimeOffset Since { get; init; }

    /// <summary>T23: every doubt, the newest first. Empty when an edit took the last one away: the listing still waits for the operator.</summary>
    [JsonPropertyName("findings")]
    public List<ListingFindingDto> Findings { get; init; } = [];

    /// <summary>T23: how many more listed words there are than <see cref="Findings"/> names.</summary>
    [JsonPropertyName("findingsLeftOut")]
    public int FindingsLeftOut { get; init; }
}

/// <summary>
/// T23 (task document 3.2, 3.4): one doubt about a listing, as its owner sees it: the check, the kind
/// of field, and the reason; for a listed word the word as listed.
/// </summary>
public sealed record ListingFindingDto
{
    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;

    [JsonPropertyName("field")]
    public string Field { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    [JsonPropertyName("word")]
    public string? Word { get; init; }
}

/// <summary>T10: a US location in three parts; city and ZIP may be null.</summary>
public sealed record LocationDto
{
    [JsonPropertyName("state")]
    public string State { get; init; } = string.Empty;

    [JsonPropertyName("city")]
    public string? City { get; init; }

    [JsonPropertyName("zip")]
    public string? Zip { get; init; }
}

public sealed record SubjectEntityDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("properties")]
    public List<PropertyDto> Properties { get; init; } = new();

    [JsonPropertyName("facts")]
    public List<string> Facts { get; init; } = new();
}

public sealed record PropertyDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("value")]
    public string Value { get; init; } = string.Empty;
}

public sealed record ValueDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("amount")]
    public decimal Amount { get; init; }

    [JsonPropertyName("currency")]
    public string Currency { get; init; } = string.Empty;
}

public sealed record TimePeriodDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("start")]
    public DateTimeOffset Start { get; init; }

    [JsonPropertyName("end")]
    public DateTimeOffset End { get; init; }
}
