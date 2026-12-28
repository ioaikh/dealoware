namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (task document 3.5, step 3): what kind of picture a file is, by its first bytes alone, never
/// by the name or the type that was sent with it. The three kinds here are the only ones that ever
/// reach the picture library, so its other decoders stay out of reach.
/// </summary>
public static class PhotoHeader
{
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";
    public const string WebP = "image/webp";

    /// <summary>The types an upload may be asked for.</summary>
    public static readonly IReadOnlyList<string> Types = [Jpeg, Png, WebP];

    /// <summary>One of <see cref="Types"/>, or null when the file begins as none of them.</summary>
    public static string? TypeOf(ReadOnlySpan<byte> file)
    {
        if (file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return Jpeg;
        if (file.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
            return Png;
        if (file.Length >= 12 && file.StartsWith("RIFF"u8) && file[8..].StartsWith("WEBP"u8))
            return WebP;
        return null;
    }
}
