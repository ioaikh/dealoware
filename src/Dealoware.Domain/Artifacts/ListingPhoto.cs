namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T23 (E1.5): one photo on a listing. Nobody sees the bytes until the image check passes.
/// At most ten live photos. The upload grant lasts ten minutes.
/// </summary>
public sealed class ListingPhoto
{
    public const string TableName = "ListingPhotos";

    public const int MaxPerListing = 10;

    public static readonly TimeSpan UploadLifetime = TimeSpan.FromMinutes(10);

    public const int MaxBytes = 5_000_000;

    public Guid Id { get; private set; }

    public Guid ArtifactId { get; private set; }

    public string OwnerSub { get; private set; } = string.Empty;

    public string Status { get; private set; } = "pending";

    public string? TokenHash { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public byte[]? Content { get; private set; }

    public string? ContentType { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CheckedAt { get; private set; }

    private ListingPhoto() { }

    public static ListingPhoto Grant(Guid artifactId, string ownerSub, string tokenHash, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ArtifactId = artifactId,
            OwnerSub = ownerSub,
            TokenHash = tokenHash,
            ExpiresAt = now.ToUniversalTime().Add(UploadLifetime),
            CreatedAt = now.ToUniversalTime()
        };

    public bool Accept(string tokenHash, byte[] content, string contentType, string status, DateTimeOffset now)
    {
        if (Status != "pending" || TokenHash != tokenHash || now > ExpiresAt)
            return false;
        Content = content;
        ContentType = contentType;
        Status = status;
        TokenHash = null;
        CheckedAt = now.ToUniversalTime();
        return true;
    }

    public void Remove()
    {
        Status = "removed";
        Content = null;
        TokenHash = null;
    }
}
