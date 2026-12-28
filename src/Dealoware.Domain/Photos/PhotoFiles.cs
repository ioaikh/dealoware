using System.Globalization;

namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (task document 3.1, 3.4, 3.5): the names of a photo's files in the store. They hold the
/// photo's random ID and the attempt's number, and nothing about the listing or a person.
/// </summary>
public static class PhotoFiles
{
    /// <summary>
    /// The folder of the uploaded originals. It is never served, and a rule of the store empties it
    /// after a day, so nothing that has to stay may be put there.
    /// </summary>
    public const string UploadFolder = "uploads/";

    /// <summary>The folder of the re-encoded pictures.</summary>
    public const string PictureFolder = "photos/";

    /// <summary>The uploaded file, until it is re-encoded.</summary>
    public static string Original(Guid photoId) => UploadFolder + photoId.ToString("D");

    /// <summary>The large picture that one attempt wrote. No other attempt writes this name.</summary>
    public static string Large(Guid photoId, int attempt) => Picture(photoId, attempt, "large.jpg");

    /// <summary>The small picture that one attempt wrote.</summary>
    public static string Small(Guid photoId, int attempt) => Picture(photoId, attempt, "small.jpg");

    private static string Picture(Guid photoId, int attempt, string file)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        return PictureFolder + photoId.ToString("D") + "/" + attempt.ToString(CultureInfo.InvariantCulture) + "/" + file;
    }
}
