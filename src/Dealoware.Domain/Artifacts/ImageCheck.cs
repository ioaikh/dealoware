namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T23 (E1.5, E1.6): jpeg and png only. Hidden chunks are dropped.
/// An email or a phone number in the file holds the photo, so it is not shown.
/// </summary>
public static class ImageCheck
{
    public readonly record struct Result(string Outcome, string? ContentType, byte[]? Content, string? Reason);

    public static Result Examine(byte[] original)
    {
        if (original is null || original.Length == 0 || original.Length > ListingPhoto.MaxBytes)
            return new("block", null, null, "The photo is empty or too large.");
        if (IsPng(original))
            return Finish(original, "image/png", StripPng(original));
        if (IsJpeg(original))
            return Finish(original, "image/jpeg", StripJpeg(original));
        return new("block", null, null, "The photo must be a jpeg or a png.");
    }

    private static Result Finish(byte[] original, string type, byte[]? stripped)
    {
        if (stripped is null || stripped.Length == 0)
            return new("block", null, null, "The photo could not be read.");
        if (Dealoware.Domain.Negotiations.OfferTerms.HasContactDetails(TextOf(original)))
            return new("hold", type, stripped, "The photo contains a contact detail.");
        return new("passed", type, stripped, null);
    }

    private static string TextOf(byte[] bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
            chars[i] = bytes[i] is >= 32 and < 127 ? (char)bytes[i] : ' ';
        return new string(chars);
    }

    private static bool IsPng(byte[] bytes)
        => bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

    private static bool IsJpeg(byte[] bytes)
        => bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;

    private static byte[]? StripPng(byte[] bytes)
    {
        if (bytes.Length < 8)
            return null;
        using var output = new MemoryStream();
        output.Write(bytes, 0, 8);
        var i = 8;
        while (i + 8 <= bytes.Length)
        {
            var length = (bytes[i] << 24) | (bytes[i + 1] << 16) | (bytes[i + 2] << 8) | bytes[i + 3];
            if (length < 0 || i + 12 + length > bytes.Length)
                return null;
            var kind = System.Text.Encoding.ASCII.GetString(bytes, i + 4, 4);
            if (kind is "IHDR" or "PLTE" or "IDAT" or "IEND" or "tRNS")
                output.Write(bytes, i, 12 + length);
            i += 12 + length;
            if (kind == "IEND")
                return output.ToArray();
        }
        return null;
    }

    private static byte[]? StripJpeg(byte[] bytes)
    {
        using var output = new MemoryStream();
        output.WriteByte(0xFF);
        output.WriteByte(0xD8);
        var i = 2;
        while (i + 1 < bytes.Length)
        {
            if (bytes[i] != 0xFF)
                return null;
            var marker = bytes[i + 1];
            if (marker == 0xDA)
            {
                output.Write(bytes, i, bytes.Length - i);
                return output.ToArray();
            }
            if (marker == 0xD9)
                return output.ToArray();
            if (i + 4 > bytes.Length)
                return null;
            var length = (bytes[i + 2] << 8) | bytes[i + 3];
            if (length < 2 || i + 2 + length > bytes.Length)
                return null;
            var app = marker is >= 0xE0 and <= 0xEF;
            if (!app)
                output.Write(bytes, i, 2 + length);
            i += 2 + length;
        }
        return null;
    }
}
