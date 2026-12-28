namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (task document 3.1, 3.5): the names of a photo's files in the store, always the same three. They
/// hold the photo's random ID, and nothing about the listing or a person.
/// </summary>
public static class PhotoFiles
{
    /// <summary>
    /// The folder of the uploaded originals. It is never served, and a rule of the store empties it
    /// after a day, so nothing else may be put there.
    /// </summary>
    public const string UploadFolder = "uploads/";

    /// <summary>The folder of the re-encoded pictures.</summary>
    public const string PictureFolder = "photos/";

    /// <summary>The uploaded file, until it is re-encoded.</summary>
    public static string Original(Guid photoId) => UploadFolder + photoId.ToString("D");

    /// <summary>The large picture.</summary>
    public static string Large(Guid photoId) => Picture(photoId, "large.jpg");

    /// <summary>The small picture.</summary>
    public static string Small(Guid photoId) => Picture(photoId, "small.jpg");

    private static string Picture(Guid photoId, string file) => PictureFolder + photoId.ToString("D") + "/" + file;
}
