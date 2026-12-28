namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (E1.5, task document 3.1, 3.5, 3.12): the sizes and times of a listing's photos that no
/// setting changes.
/// </summary>
public static class PhotoLimits
{
    /// <summary>The most bytes of an uploaded file: 10 MB. The store refuses a larger one itself.</summary>
    public const int MaxUploadBytes = 10 * 1024 * 1024;

    /// <summary>How long an upload address and a read address work, unless the engine's own credentials end earlier.</summary>
    public static readonly TimeSpan AddressLifetime = TimeSpan.FromMinutes(10);

    /// <summary>The longest side of a picture that is read at all.</summary>
    public const int MaxSide = 10_000;

    /// <summary>The most pixels of a JPEG, which is decoded at a reduced scale.</summary>
    public const long MaxJpegPixels = 25_000_000;

    /// <summary>The most pixels of a PNG or a WebP, which are decoded whole.</summary>
    public const long MaxOtherPixels = 12_000_000;

    /// <summary>The longest side of the large picture.</summary>
    public const int LargeSide = 2_048;

    /// <summary>The longest side of the small picture.</summary>
    public const int SmallSide = 480;

    /// <summary>The shortest side the large picture may have; the image check reads nothing smaller.</summary>
    public const int MinLargeShortSide = 80;

    /// <summary>
    /// The large picture's file stays under this: 5 MB, the most the image check takes, counted in
    /// millions so that it holds for either meaning of "MB".
    /// </summary>
    public const int LargeBytesLimit = 5_000_000;
}
