using System.Text.Json.Serialization;

namespace Dealoware.Application.Artifacts.Dtos;

/// <summary>T23 (E1.5): the body of <c>POST /artifacts/{id}/photos</c>.</summary>
public sealed record CreatePhotoSlotRequest
{
    /// <summary>The type of the file to come: <c>image/jpeg</c>, <c>image/png</c> or <c>image/webp</c>.</summary>
    [JsonPropertyName("contentType")]
    public string? ContentType { get; init; }
}

/// <summary>T23 (E1.5, task document 3.1): a place for one photo, and where its file goes.</summary>
public sealed record PhotoSlotResponse
{
    [JsonPropertyName("photoId")]
    public Guid PhotoId { get; init; }

    [JsonPropertyName("upload")]
    public PhotoUploadDto Upload { get; init; } = new();
}

/// <summary>
/// T23: the file goes to <see cref="Url"/> as a <c>multipart/form-data</c> POST with every one of
/// <see cref="Fields"/> first and the file last, as <c>file</c>. Whoever has them can send this one file.
/// </summary>
public sealed record PhotoUploadDto
{
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("fields")]
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();

    [JsonPropertyName("expiresAt")]
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Never the fields: they are signed, and no log may hold them.</summary>
    public override string ToString() => nameof(PhotoUploadDto);
}

/// <summary>T23 (E1.5, task document 3.4): a shown photo of a listing.</summary>
public sealed record ListingPhotoDto
{
    [JsonPropertyName("photoId")]
    public Guid PhotoId { get; init; }

    /// <summary>True for the listing's first photo, the one a search result shows.</summary>
    [JsonPropertyName("cover")]
    public bool Cover { get; init; }

    [JsonPropertyName("large")]
    public PhotoPictureDto Large { get; init; } = new();

    [JsonPropertyName("small")]
    public PhotoPictureDto Small { get; init; } = new();

    /// <summary>When the two addresses end; ask again for new ones.</summary>
    [JsonPropertyName("expiresAt")]
    public DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>T23: a JPEG picture: where it is, for a short time, and its size in pixels.</summary>
public sealed record PhotoPictureDto
{
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    /// <summary>Never the address: it is signed, and no log may hold it.</summary>
    public override string ToString() => nameof(PhotoPictureDto);
}
