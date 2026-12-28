using System.Buffers.Binary;
using Dealoware.Domain.Photos;
using SkiaSharp;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (E1.5, task document 3.5, steps 3 and 4): the two pictures out of an uploaded file. It runs
/// only in the separate process of <see cref="PhotoDecodeCommand"/>, since the file may be built to
/// break the decoder. The sizes come from the header before anything is decoded. The pictures are
/// written from the pixels alone, so nothing else of the file is in them: no place, camera, time,
/// name, thumbnail, colour profile or appended bytes.
/// </summary>
internal static class PhotoPictures
{
    private const int LargeQuality = 85;
    private const int SmallQuality = 80;
    private const int QualityStep = 10;
    private const int LowestQuality = 15;

    /// <summary>Smooth at every reduction, the one from 10,000 pixels to 2,048 included.</summary>
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    public static ReencodedPhoto Make(byte[] file)
    {
        if (PhotoHeader.TypeOf(file) is not { } type)
            return ReencodedPhoto.Refuse(PhotoFileRefusals.NotAnImage);
        // The library may take a huge PNG for a broken one; its size stands at a fixed place.
        if (type == PhotoHeader.Png && PngSize(file) is (var pngWidth, var pngHeight) && IsTooLarge(type, pngWidth, pngHeight))
            return ReencodedPhoto.Refuse(PhotoFileRefusals.TooLarge);

        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
            return ReencodedPhoto.Refuse(PhotoFileRefusals.NotAnImage);

        var source = codec.Info;
        if (IsTooLarge(type, source.Width, source.Height))
            return ReencodedPhoto.Refuse(PhotoFileRefusals.TooLarge);

        var origin = codec.EncodedOrigin;
        // The library reads how a JPEG or a WebP is turned, and not how a PNG is.
        if (type == PhotoHeader.Png && origin == SKEncodedOrigin.TopLeft)
            origin = PngOrigin(file);
        var onItsSide = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var largeSize = Fit(onItsSide ? new SKSizeI(source.Height, source.Width) : source.Size, PhotoLimits.LargeSide);
        if (Math.Min(largeSize.Width, largeSize.Height) < PhotoLimits.MinLargeShortSide)
            return ReencodedPhoto.Refuse(PhotoFileRefusals.TooSmall);

        using var large = NewPicture(largeSize);
        // The decoded pixels go before the pictures are written, to keep the most memory in use low.
        using (var decoded = Decode(codec, type, onItsSide ? new SKSizeI(largeSize.Height, largeSize.Width) : largeSize))
        {
            if (decoded is null)
                return ReencodedPhoto.Refuse(PhotoFileRefusals.NotAnImage);
            Draw(decoded, large, origin, onItsSide);
        }

        using var small = NewPicture(Fit(largeSize, PhotoLimits.SmallSide));
        Draw(large, small, SKEncodedOrigin.TopLeft, onItsSide: false);

        return ReencodedPhoto.Of(
            new PhotoPicture(EncodeUnder(large, LargeQuality, PhotoLimits.LargeBytesLimit), large.Width, large.Height),
            new PhotoPicture(Encode(small, SmallQuality), small.Width, small.Height));
    }

    /// <summary>The JPEG at this quality, or at the first lower one that brings it under the limit.</summary>
    internal static byte[] EncodeUnder(SKBitmap picture, int quality, int limit)
    {
        for (var q = quality; q >= LowestQuality; q -= QualityStep)
        {
            var jpeg = Encode(picture, q);
            if (jpeg.Length < limit)
                return jpeg;
        }

        throw new InvalidOperationException("The picture stays over its limit at the lowest quality.");
    }

    private static bool IsTooLarge(string type, long width, long height)
        => Math.Max(width, height) > PhotoLimits.MaxSide
           || width * height > (type == PhotoHeader.Jpeg ? PhotoLimits.MaxJpegPixels : PhotoLimits.MaxOtherPixels);

    private static (long Width, long Height)? PngSize(ReadOnlySpan<byte> file)
        => file.Length >= 24 && file[12..].StartsWith("IHDR"u8)
            ? (BinaryPrimitives.ReadUInt32BigEndian(file[16..]), BinaryPrimitives.ReadUInt32BigEndian(file[20..]))
            : null;

    /// <summary>
    /// How a PNG says it is turned: the orientation in the first list of its <c>eXIf</c> part. A file
    /// without one, or with one that is not as it should be, is upright. The file may be hostile, so
    /// every place is checked against what is there before it is read.
    /// </summary>
    internal static SKEncodedOrigin PngOrigin(ReadOnlySpan<byte> file)
    {
        const int signature = 8;
        const int aroundContent = 12; // length, name and checksum
        for (var rest = file.Length > signature ? file[signature..] : default; rest.Length >= aroundContent;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (length > (uint)(rest.Length - aroundContent))
                break;
            if (rest[4..].StartsWith("eXIf"u8))
                return ExifOrigin(rest.Slice(8, (int)length));
            rest = rest[((int)length + aroundContent)..];
        }

        return SKEncodedOrigin.TopLeft;
    }

    private static SKEncodedOrigin ExifOrigin(ReadOnlySpan<byte> exif)
    {
        const int entrySize = 12;
        const ushort orientation = 0x0112;
        const ushort shortNumber = 3;
        var lowFirst = exif.StartsWith("II*\0"u8);
        if (exif.Length < 8 || (!lowFirst && !exif.StartsWith("MM\0*"u8)))
            return SKEncodedOrigin.TopLeft;

        var listAt = lowFirst ? BinaryPrimitives.ReadUInt32LittleEndian(exif[4..]) : BinaryPrimitives.ReadUInt32BigEndian(exif[4..]);
        if (listAt > (uint)(exif.Length - 2))
            return SKEncodedOrigin.TopLeft;

        var list = exif[(int)listAt..];
        var entries = list[2..];
        for (var left = Short(list); left > 0 && entries.Length >= entrySize; left--, entries = entries[entrySize..])
        {
            if (Short(entries) != orientation)
                continue;
            var count = lowFirst ? BinaryPrimitives.ReadUInt32LittleEndian(entries[4..]) : BinaryPrimitives.ReadUInt32BigEndian(entries[4..]);
            var value = Short(entries[8..]);
            return Short(entries[2..]) == shortNumber && count == 1 && value is >= 1 and <= 8
                ? (SKEncodedOrigin)value
                : SKEncodedOrigin.TopLeft;
        }

        return SKEncodedOrigin.TopLeft;

        ushort Short(ReadOnlySpan<byte> at)
            => lowFirst ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at);
    }

    /// <summary>The size whose longest side is at most <paramref name="side"/>; never enlarged.</summary>
    private static SKSizeI Fit(SKSizeI size, int side)
    {
        var longest = Math.Max(size.Width, size.Height);
        return longest <= side
            ? size
            : new SKSizeI(Scaled(size.Width), Scaled(size.Height));

        int Scaled(int length) => Math.Max(1, (int)Math.Round((double)length * side / longest));
    }

    /// <summary>
    /// The first frame's pixels in the standard colours, at least as large as <paramref name="needed"/>;
    /// null when the file is broken or cut off. A JPEG is decoded at the smallest eighth that is
    /// large enough, which is what lets it have more pixels than the other two.
    /// </summary>
    private static SKBitmap? Decode(SKCodec codec, string type, SKSizeI needed)
    {
        var size = codec.Info.Size;
        for (var eighths = 1; type == PhotoHeader.Jpeg && eighths < 8; eighths++)
        {
            var reduced = codec.GetScaledDimensions(eighths / 8f);
            if (reduced.Width >= needed.Width && reduced.Height >= needed.Height)
            {
                size = reduced;
                break;
            }
        }

        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        using var standard = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, alpha, standard);
        var pixels = NewBitmap(info);
        if (codec.GetPixels(info, pixels.GetPixels(), pixels.RowBytes, SKCodecOptions.Default) == SKCodecResult.Success)
            return pixels;

        pixels.Dispose();
        return null;
    }

    private static SKBitmap NewPicture(SKSizeI size)
    {
        using var standard = SKColorSpace.CreateSrgb();
        return NewBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Opaque, standard));
    }

    private static SKBitmap NewBitmap(SKImageInfo info)
    {
        var bitmap = new SKBitmap();
        if (bitmap.TryAllocPixels(info))
            return bitmap;
        bitmap.Dispose();
        throw new OutOfMemoryException();
    }

    /// <summary>Draws the picture upright on white, over the whole of <paramref name="to"/>.</summary>
    private static void Draw(SKBitmap from, SKBitmap to, SKEncodedOrigin origin, bool onItsSide)
    {
        using var canvas = new SKCanvas(to);
        canvas.Clear(SKColors.White);
        var upright = Upright(origin, to.Width, to.Height);
        canvas.Concat(in upright);
        using var pixels = from.PeekPixels();
        using var image = SKImage.FromPixels(pixels);
        canvas.DrawImage(
            image,
            onItsSide ? SKRect.Create(to.Height, to.Width) : SKRect.Create(to.Width, to.Height),
            Smooth,
            null);
    }

    /// <summary>From the file's own axes to the upright picture's, <paramref name="w"/> by <paramref name="h"/>, for each of the eight origins.</summary>
    private static SKMatrix Upright(SKEncodedOrigin origin, float w, float h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
        _ => SKMatrix.Identity
    };

    private static byte[] Encode(SKBitmap picture, int quality)
    {
        // Without a colour space the encoder writes no colour profile; a JPEG without one is read in
        // the standard colours, which these pixels are in.
        var info = new SKImageInfo(picture.Width, picture.Height, picture.ColorType, picture.AlphaType);
        using var pixels = new SKPixmap(info, picture.GetPixels(), picture.RowBytes);
        using var jpeg = pixels.Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore))
                         ?? throw new InvalidOperationException("The picture could not be written.");
        return jpeg.ToArray();
    }
}
