using System.Text.Json.Serialization;

namespace Dealoware.Application.Artifacts.Dtos;

/// <summary>
/// Request DTO for creating an artifact.
/// Uses explicit properties to prevent secret-smuggling via unknown fields.
/// JsonExtensionData is NOT used — unknown fields are ignored by default.
/// </summary>
public sealed record CreateArtifactRequest
{
    /// <summary>
    /// D1: Subject entities (1..n required, max 50)
    /// </summary>
    [JsonPropertyName("entities")]
    public List<CreateSubjectEntityDto>? Entities { get; init; }

    /// <summary>
    /// D2: Intent (required, e.g., buy, sell, rent, exchange)
    /// </summary>
    [JsonPropertyName("intent")]
    public string? Intent { get; init; }

    /// <summary>
    /// D3: Values (0..n, max 20, at most one per currency)
    /// </summary>
    [JsonPropertyName("values")]
    public List<CreateValueDto>? Values { get; init; }

    /// <summary>
    /// D4: Locations (0..n strings, max 50)
    /// </summary>
    [JsonPropertyName("locations")]
    public List<string>? Locations { get; init; }

    /// <summary>
    /// D5: Time periods (0..n, max 50)
    /// </summary>
    [JsonPropertyName("timePeriods")]
    public List<CreateTimePeriodDto>? TimePeriods { get; init; }

    /// <summary>
    /// T10: "single" or "repeatable", any case. Left out, null or empty: single.
    /// </summary>
    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    /// <summary>
    /// T10: one of goods, vehicles, property, services, rentals, other, any
    /// case. Left out, null or empty: other.
    /// </summary>
    [JsonPropertyName("category")]
    public string? Category { get; init; }

    /// <summary>
    /// T10: the structured US location, beside the free-text locations. Left
    /// out or null: no location.
    /// </summary>
    [JsonPropertyName("location")]
    public CreateLocationDto? Location { get; init; }
}

/// <summary>
/// T10: a US location in three parts. An empty or all-space part counts as
/// left out; the state is needed when a city or a ZIP is given.
/// </summary>
public sealed record CreateLocationDto
{
    /// <summary>The two-letter code of a state or DC, any case.</summary>
    [JsonPropertyName("state")]
    public string? State { get; init; }

    /// <summary>1 to 100 characters after trimming.</summary>
    [JsonPropertyName("city")]
    public string? City { get; init; }

    /// <summary>Exactly 5 digits.</summary>
    [JsonPropertyName("zip")]
    public string? Zip { get; init; }
}

public sealed record CreateSubjectEntityDto
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>
    /// Properties (0..n, max 50 per entity)
    /// </summary>
    [JsonPropertyName("properties")]
    public List<CreatePropertyDto>? Properties { get; init; }

    /// <summary>
    /// Facts (0..n strings, max 100 per entity)
    /// </summary>
    [JsonPropertyName("facts")]
    public List<string>? Facts { get; init; }
}

public sealed record CreatePropertyDto
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("value")]
    public string? Value { get; init; }
}

public sealed record CreateValueDto
{
    [JsonPropertyName("amount")]
    public decimal Amount { get; init; }

    [JsonPropertyName("currency")]
    public string? Currency { get; init; }
}

public sealed record CreateTimePeriodDto
{
    [JsonPropertyName("start")]
    public DateTimeOffset Start { get; init; }

    [JsonPropertyName("end")]
    public DateTimeOffset End { get; init; }
}
