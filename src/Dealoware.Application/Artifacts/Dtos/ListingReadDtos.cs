using System.Text.Json.Serialization;

namespace Dealoware.Application.Artifacts.Dtos;

/// <summary>
/// T28 (E2.1): one listing of somebody else, <c>GET /search/artifacts/{id}</c>: what a search shows of
/// it, its photos, and what the caller may do. Never its owner, its status, or why it is not on offer.
/// </summary>
public sealed record ListingOfAnotherResponse : DiscoverableArtifactResponse
{
    public ListingOfAnotherResponse(DiscoverableArtifactResponse listing)
        : base(listing)
    {
    }

    /// <summary>
    /// The shown photos, the cover first, as <c>GET /artifacts/{id}/photos</c> gives them; empty when
    /// there are none, and while a search would not show the listing. Null when their addresses cannot
    /// be signed now: ask again.
    /// </summary>
    [JsonPropertyName("photos")]
    [JsonPropertyOrder(1)]
    public IReadOnlyList<ListingPhotoDto>? Photos { get; init; } = [];

    /// <summary>Whether a search would show the listing to the caller now.</summary>
    [JsonPropertyName("canNegotiate")]
    [JsonPropertyOrder(1)]
    public bool CanNegotiate { get; init; }

    /// <summary>The caller's open or paused negotiation on it, or null.</summary>
    [JsonPropertyName("negotiationId")]
    [JsonPropertyOrder(1)]
    public Guid? NegotiationId { get; init; }
}

/// <summary>T28 (E2.1): one of the caller's own listings in short, <c>GET /artifacts/summaries</c>.</summary>
public sealed record ListingSummaryResponse
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    /// <summary>The name of its part; of several, the first in the alphabet.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Active, Paused, Held, Reserved or Completed.</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    /// <summary>Whether it waits for the operator; a Paused listing may too.</summary>
    [JsonPropertyName("onHold")]
    public bool OnHold { get; init; }

    [JsonPropertyName("intent")]
    public string Intent { get; init; } = string.Empty;

    [JsonPropertyName("values")]
    public List<DiscoverableValueDto> Values { get; init; } = [];

    /// <summary>The address of the first photo's small picture, as in a search result.</summary>
    [JsonPropertyName("cover")]
    public string? Cover { get; init; }

    [JsonPropertyName("photoCount")]
    public int PhotoCount { get; init; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; init; }
}
