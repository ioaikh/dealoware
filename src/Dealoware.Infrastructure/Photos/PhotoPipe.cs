using System.Buffers.Binary;
using Dealoware.Domain.Photos;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (task document 3.5): what the picture process writes on its output: one byte for the outcome
/// and, when there are pictures, each one's width, height, length and bytes, the large one first. The
/// engine trusts none of it: an answer that is not exactly this is no answer.
/// </summary>
internal static class PhotoPipe
{
    private const byte Pictures = 0;
    private static readonly string[] Refusals = [PhotoFileRefusals.NotAnImage, PhotoFileRefusals.TooLarge];

    private const int HeadBytes = 12;

    /// <summary>More than a picture of the large size has at its quality, whatever is in it.</summary>
    private const int MaxPictureBytes = 10_000_000;

    /// <summary>The most bytes an answer can have.</summary>
    public const int MaxBytes = 1 + 2 * (HeadBytes + MaxPictureBytes);

    public static void Write(ReencodedPhoto photo, Stream output)
    {
        if (photo.Refused is { } refused)
        {
            output.WriteByte((byte)(1 + Array.IndexOf(Refusals, refused)));
            return;
        }

        output.WriteByte(Pictures);
        WritePicture(photo.Large!);
        WritePicture(photo.Small!);

        void WritePicture(PhotoPicture picture)
        {
            Span<byte> head = stackalloc byte[HeadBytes];
            BinaryPrimitives.WriteInt32LittleEndian(head, picture.Width);
            BinaryPrimitives.WriteInt32LittleEndian(head[4..], picture.Height);
            BinaryPrimitives.WriteInt32LittleEndian(head[8..], picture.Jpeg.Length);
            output.Write(head);
            output.Write(picture.Jpeg);
        }
    }

    /// <summary>The answer, or null when it is not one.</summary>
    public static ReencodedPhoto? Read(ReadOnlySpan<byte> answer)
    {
        if (answer.IsEmpty)
            return null;
        if (answer[0] != Pictures)
            return answer.Length == 1 && answer[0] <= Refusals.Length ? ReencodedPhoto.Refuse(Refusals[answer[0] - 1]) : null;

        var rest = answer[1..];
        var large = ReadPicture(ref rest, PhotoLimits.LargeSide);
        var small = ReadPicture(ref rest, PhotoLimits.SmallSide);
        return large is not null && small is not null && rest.IsEmpty ? ReencodedPhoto.Of(large, small) : null;
    }

    private static PhotoPicture? ReadPicture(ref ReadOnlySpan<byte> rest, int maxSide)
    {
        if (rest.Length < HeadBytes)
            return null;
        var width = BinaryPrimitives.ReadInt32LittleEndian(rest);
        var height = BinaryPrimitives.ReadInt32LittleEndian(rest[4..]);
        var length = BinaryPrimitives.ReadInt32LittleEndian(rest[8..]);
        rest = rest[HeadBytes..];
        if (width < 1 || width > maxSide || height < 1 || height > maxSide
            || length < 1 || length > MaxPictureBytes || length > rest.Length)
        {
            return null;
        }

        var jpeg = rest[..length].ToArray();
        rest = rest[length..];
        return PhotoHeader.TypeOf(jpeg) == PhotoHeader.Jpeg ? new PhotoPicture(jpeg, width, height) : null;
    }
}
