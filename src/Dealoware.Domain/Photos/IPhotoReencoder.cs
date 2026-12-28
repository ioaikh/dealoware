namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (E1.5, task document 3.5, steps 3 and 4): makes the two pictures people see out of the file
/// that was uploaded, or says why it makes none. It looks at nothing the picture shows.
/// </summary>
public interface IPhotoReencoder
{
    /// <exception cref="OperationCanceledException">
    /// The caller stopped it, at its own deadline or when the engine closes down: no error of the picture.
    /// </exception>
    /// <exception cref="PhotoReencoderException">The engine cannot re-encode anything now.</exception>
    Task<ReencodedPhoto> ReencodeAsync(ReadOnlyMemory<byte> original, CancellationToken cancellationToken = default);
}

/// <summary>The two pictures, or the reason there are none.</summary>
public sealed class ReencodedPhoto
{
    private ReencodedPhoto(string? refused, PhotoPicture? large, PhotoPicture? small)
    {
        Refused = refused;
        Large = large;
        Small = small;
    }

    /// <summary>One of <see cref="PhotoFileRefusals"/>, or null when both pictures are there.</summary>
    public string? Refused { get; }

    public PhotoPicture? Large { get; }

    public PhotoPicture? Small { get; }

    public static ReencodedPhoto Of(PhotoPicture large, PhotoPicture small)
    {
        ArgumentNullException.ThrowIfNull(large);
        ArgumentNullException.ThrowIfNull(small);
        return new ReencodedPhoto(null, large, small);
    }

    public static ReencodedPhoto Refuse(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new ReencodedPhoto(reason, null, null);
    }
}

/// <summary>A newly written JPEG and its size.</summary>
public sealed record PhotoPicture(byte[] Jpeg, int Width, int Height);

/// <summary>The reasons of task document 3.5 for which an uploaded file is refused.</summary>
public static class PhotoFileRefusals
{
    /// <summary>Not a JPEG, PNG or WebP by its content, cut off, or a file its decoder crashed or ran out of memory on.</summary>
    public const string NotAnImage = "not-an-image";

    /// <summary>Too many bytes or pixels.</summary>
    public const string TooLarge = "too-large";

    /// <summary>Its decoder was stopped at the time limit.</summary>
    public const string TookTooLong = "took-too-long";
}

/// <summary>Nothing can be re-encoded on this engine now, whatever the file: worth another try later.</summary>
public sealed class PhotoReencoderException(string reason)
    : Exception("The photo could not be re-encoded (" + reason + ").")
{
    /// <summary>A short code, safe to log.</summary>
    public string Reason { get; } = reason;
}
