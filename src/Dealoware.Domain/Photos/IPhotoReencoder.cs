namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (E1.5, task document 3.5, steps 3 and 4): makes the two pictures people see out of the file
/// that was uploaded, or says why it makes none. An answer is final, a refusal too: the same file is
/// not tried again.
/// </summary>
public interface IPhotoReencoder
{
    /// <exception cref="OperationCanceledException">
    /// The caller stopped it, as the engine does when it closes down: that is no error of the picture.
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

/// <summary>The reasons of task document 3.6 that the uploaded file itself gives.</summary>
public static class PhotoFileRefusals
{
    /// <summary>Not a JPEG, PNG or WebP by its content, cut off, or a file that stopped its decoder.</summary>
    public const string NotAnImage = "not-an-image";

    /// <summary>Too many bytes or pixels.</summary>
    public const string TooLarge = "too-large";

    /// <summary>The large picture's short side would be under <see cref="PhotoLimits.MinLargeShortSide"/> pixels.</summary>
    public const string TooSmall = "too-small";
}

/// <summary>Nothing can be re-encoded on this engine now, whatever the file: worth another try later.</summary>
public sealed class PhotoReencoderException(string reason)
    : Exception("The photo could not be re-encoded (" + reason + ").")
{
    /// <summary>A short code, safe to log.</summary>
    public string Reason { get; } = reason;
}
