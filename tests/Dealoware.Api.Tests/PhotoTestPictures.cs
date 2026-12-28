using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23: the pictures of the photo tests, all drawn here, and the few bytes the picture library cannot
/// write: hidden data in each type, a header that claims another size, an animation. No picture of a
/// real person or place is in the repository.
/// </summary>
internal static class PhotoTestPictures
{
    /// <summary>A word that stands in every hidden part of <see cref="WithHiddenData"/>.</summary>
    public const string Hidden = "SENTINEL";

    public static SKBitmap Drawn(int width, int height, Action<SKCanvas>? draw = null, SKAlphaType alpha = SKAlphaType.Opaque)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, alpha));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(alpha == SKAlphaType.Opaque ? SKColors.White : SKColors.Transparent);
        draw?.Invoke(canvas);
        return bitmap;
    }

    public static byte[] Encoded(SKBitmap bitmap, SKEncodedImageFormat format, int quality = 95)
    {
        using (bitmap)
        using (var data = bitmap.Encode(format, quality))
            return data.ToArray();
    }

    public static byte[] Jpeg(int width, int height, Action<SKCanvas>? draw = null)
        => Encoded(Drawn(width, height, draw), SKEncodedImageFormat.Jpeg);

    public static byte[] Png(int width, int height, Action<SKCanvas>? draw = null, SKAlphaType alpha = SKAlphaType.Opaque)
        => Encoded(Drawn(width, height, draw, alpha), SKEncodedImageFormat.Png);

    public static byte[] WebP(int width, int height, Action<SKCanvas>? draw = null, SKAlphaType alpha = SKAlphaType.Opaque)
        => Encoded(Drawn(width, height, draw, alpha), SKEncodedImageFormat.Webp);

    public static void Fill(SKCanvas canvas, SKColor color, float left, float top, float width, float height)
    {
        using var paint = new SKPaint { Color = color };
        canvas.DrawRect(SKRect.Create(left, top, width, height), paint);
    }

    /// <summary>A picture whose colours are those of a wider screen than the standard one, with the profile that says so.</summary>
    public static byte[] WideColors(int width, int height, SKEncodedImageFormat format, Action<SKCanvas> draw)
    {
        using var wide = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3);
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, wide));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            draw(canvas);
        }

        return Encoded(bitmap, format);
    }

    // ---- Hidden data ---------------------------------------------------------------------------

    /// <summary>
    /// The JPEG with what a phone and an editor leave in one: the camera, the time, a name, the place
    /// and a thumbnail (Exif), a text about it (XMP), a comment, and bytes after its end.
    /// </summary>
    public static byte[] WithHiddenData(byte[] jpeg)
        =>
        [
            .. jpeg.AsSpan(0, 2),
            .. Segment(0xE1, [.. "Exif\0\0"u8, .. Exif(orientation: 1, withAll: true)]),
            .. Segment(0xE1, Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0<x:xmpmeta>" + Hidden + "-xmp</x:xmpmeta>")),
            .. Segment(0xFE, Encoding.ASCII.GetBytes(Hidden + "-comment")),
            .. jpeg.AsSpan(2),
            .. Encoding.ASCII.GetBytes(Hidden + "-appended")
        ];

    /// <summary>The JPEG marked as turned, one of Exif's eight ways.</summary>
    public static byte[] Turned(byte[] jpeg, int orientation)
        => [.. jpeg.AsSpan(0, 2), .. Segment(0xE1, [.. "Exif\0\0"u8, .. Exif(orientation, withAll: false)]), .. jpeg.AsSpan(2)];

    /// <summary>The same in a PNG: Exif, a text, a text about it (XMP), and bytes after its end.</summary>
    public static byte[] PngWithHiddenData(byte[] png)
        =>
        [
            .. PngWith(
                png,
                ("eXIf", Exif(orientation: 1, withAll: true)),
                ("tEXt", Encoding.ASCII.GetBytes("Author\0" + Hidden + "-text")),
                ("iTXt", Encoding.ASCII.GetBytes("XML:com.adobe.xmp\0\0\0\0\0<x:xmpmeta>" + Hidden + "-xmp</x:xmpmeta>"))),
            .. Encoding.ASCII.GetBytes(Hidden + "-appended")
        ];

    /// <summary>The same in a WebP: Exif, a text about it (XMP), and bytes after its end.</summary>
    public static byte[] WebPWithHiddenData(byte[] webp, int width, int height)
        =>
        [
            .. WebPWith(
                webp, width, height, flags: 0x08 | 0x04,
                ("EXIF", Exif(orientation: 1, withAll: true)),
                ("XMP ", Encoding.ASCII.GetBytes("<x:xmpmeta>" + Hidden + "-xmp</x:xmpmeta>"))),
            .. Encoding.ASCII.GetBytes(Hidden + "-appended")
        ];

    /// <summary>The PNG marked as turned.</summary>
    public static byte[] TurnedPng(byte[] png, int orientation) => PngWith(png, ("eXIf", Exif(orientation, withAll: false)));

    /// <summary>The WebP marked as turned.</summary>
    public static byte[] TurnedWebP(byte[] webp, int width, int height, int orientation)
        => WebPWith(webp, width, height, flags: 0x08, ("EXIF", Exif(orientation, withAll: false)));

    /// <summary>The PNG with more parts, right after its head.</summary>
    public static byte[] PngWith(byte[] png, params (string Name, byte[] Content)[] parts)
    {
        const int afterHead = 33;
        return [.. png.AsSpan(0, afterHead), .. parts.SelectMany(p => PngPart(p.Name, p.Content)), .. png.AsSpan(afterHead)];
    }

    private static byte[] PngPart(string name, byte[] content)
    {
        byte[] named = [.. Encoding.ASCII.GetBytes(name), .. content];
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, content.Length);
        var checksum = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(checksum, Crc(named));
        return [.. length, .. named, .. checksum];
    }

    private static byte[] WebPWith(byte[] webp, int width, int height, byte flags, params (string Name, byte[] Content)[] parts)
        => WebPFile([Chunk("VP8X", ExtendedHead(width, height, flags)), Chunk("VP8 ", LossyData(webp)), .. parts.Select(p => Chunk(p.Name, p.Content))]);

    /// <summary>The markers of a JPEG up to its picture data, and whether anything follows its end.</summary>
    public static (IReadOnlyList<byte> Markers, bool EndsAtItsEnd) Parts(byte[] jpeg)
    {
        var markers = new List<byte>();
        var at = 2;
        while (jpeg[at] == 0xFF)
        {
            var marker = jpeg[at + 1];
            markers.Add(marker);
            if (marker == 0xDA)
                break;
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
        }

        return (markers, jpeg.AsSpan().IndexOf(new byte[] { 0xFF, 0xD9 }) == jpeg.Length - 2);
    }

    private static byte[] Segment(byte marker, byte[] content)
    {
        var head = new byte[4];
        head[0] = 0xFF;
        head[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(2), (ushort)(content.Length + 2));
        return [.. head, .. content];
    }

    /// <summary>A small TIFF block, low byte first, as Exif has it.</summary>
    private static byte[] Exif(int orientation, bool withAll)
    {
        var thumbnail = Encoding.ASCII.GetBytes("\u007f" + Hidden + "-thumbnail");
        List<(ushort Tag, ushort Type, int Count, byte[] Value)> main = [(0x0112, 3, 1, BitConverter.GetBytes(orientation))];
        if (withAll)
        {
            main.Insert(0, Ascii(0x010F, Hidden + "-camera"));
            main.Add(Ascii(0x0132, "2026:12:28 09:30:15"));
            main.Add(Ascii(0x013B, Hidden + "-name"));
        }

        // The main list, then the place's, then the thumbnail's; each list, then its long values.
        const int start = 8;
        var mainEntries = main.Count + (withAll ? 1 : 0);
        var placeAt = start + Size(mainEntries, main);
        List<(ushort, ushort, int, byte[])> place = [Ascii(0x001D, Hidden + "-place"), (0x0002, 5, 3, Rationals(40, 26, 46))];
        place.Reverse();
        var thumbnailAt = placeAt + Size(place.Count, place);
        if (withAll)
            main.Add((0x8825, 4, 1, BitConverter.GetBytes(placeAt)));

        using var block = new MemoryStream();
        block.Write([(byte)'I', (byte)'I', 42, 0, start, 0, 0, 0]);
        WriteList(block, main, withAll ? thumbnailAt : 0);
        if (withAll)
        {
            WriteList(block, place, 0);
            const int thumbnailEntries = 2;
            var bytesAt = thumbnailAt + 2 + thumbnailEntries * 12 + 4;
            WriteList(block, [(0x0201, 4, 1, BitConverter.GetBytes(bytesAt)), (0x0202, 4, 1, BitConverter.GetBytes(thumbnail.Length))], 0);
            block.Write(thumbnail);
        }

        return block.ToArray();

        static (ushort, ushort, int, byte[]) Ascii(ushort tag, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text + "\0");
            return (tag, 2, bytes.Length, bytes);
        }

        static byte[] Rationals(params int[] values) => [.. values.SelectMany(v => BitConverter.GetBytes(v).Concat(BitConverter.GetBytes(1)))];

        static int Size(int entries, List<(ushort, ushort, int, byte[])> list)
            => 2 + entries * 12 + 4 + list.Where(e => e.Item4.Length > 4).Sum(e => e.Item4.Length);

        static void WriteList(MemoryStream block, List<(ushort Tag, ushort Type, int Count, byte[] Value)> list, int next)
        {
            var valuesAt = (int)block.Position + 2 + list.Count * 12 + 4;
            using var values = new MemoryStream();
            block.Write(BitConverter.GetBytes((ushort)list.Count));
            foreach (var (tag, type, count, value) in list)
            {
                block.Write(BitConverter.GetBytes(tag));
                block.Write(BitConverter.GetBytes(type));
                block.Write(BitConverter.GetBytes(count));
                if (value.Length > 4)
                {
                    block.Write(BitConverter.GetBytes(valuesAt + (int)values.Position));
                    values.Write(value);
                }
                else
                {
                    var inPlace = new byte[4];
                    value.CopyTo(inPlace, 0);
                    block.Write(inPlace);
                }
            }

            block.Write(BitConverter.GetBytes(next));
            block.Write(values.ToArray());
        }
    }

    // ---- Headers that claim another size ---------------------------------------------------------

    public static byte[] JpegClaiming(int width, int height)
    {
        var jpeg = Jpeg(64, 64);
        var at = 2;
        while (jpeg[at + 1] is not (0xC0 or 0xC2))
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(at + 5), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(at + 7), (ushort)width);
        return jpeg;
    }

    public static byte[] PngClaiming(int width, int height)
    {
        var png = Png(64, 64);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc(png.AsSpan(12, 17)));
        return png;
    }

    /// <summary>In the extended form, whose size stands apart from the picture's own.</summary>
    public static byte[] WebPClaiming(int width, int height)
        => WebPFile(Chunk("VP8X", ExtendedHead(width, height, flags: 0)), Chunk("VP8 ", LossyPicture(64, 64, SKColors.Red, width, height)));

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1)));
        }

        return ~crc;
    }

    // ---- An animation ------------------------------------------------------------------------------

    /// <summary>A WebP that shows one whole frame of each colour in turn.</summary>
    public static byte[] AnimatedWebP(int width, int height, params SKColor[] frames)
    {
        const byte animated = 0x02;
        List<byte[]> chunks = [Chunk("VP8X", ExtendedHead(width, height, animated)), Chunk("ANIM", [0, 0, 0, 0, 0, 0])];
        foreach (var color in frames)
        {
            byte[] head = [0, 0, 0, 0, 0, 0, .. Three(width - 1), .. Three(height - 1), .. Three(100), 0];
            chunks.Add(Chunk("ANMF", [.. head, .. Chunk("VP8 ", LossyPicture(width, height, color, width, height))]));
        }

        return WebPFile([.. chunks]);
    }

    /// <summary>The picture data of a lossy WebP of one colour, with the size it claims written into it.</summary>
    private static byte[] LossyPicture(int width, int height, SKColor color, int claimedWidth, int claimedHeight)
    {
        var picture = LossyData(WebP(width, height, canvas => canvas.Clear(color)));
        BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(6), (ushort)claimedWidth);
        BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(8), (ushort)claimedHeight);
        return picture;
    }

    private static byte[] LossyData(byte[] webp)
    {
        var at = webp.AsSpan().IndexOf("VP8 "u8);
        return webp.AsSpan(at + 8, BinaryPrimitives.ReadInt32LittleEndian(webp.AsSpan(at + 4))).ToArray();
    }

    private static byte[] ExtendedHead(int width, int height, byte flags) => [flags, 0, 0, 0, .. Three(width - 1), .. Three(height - 1)];

    private static byte[] Three(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16)];

    private static byte[] Chunk(string name, byte[] content)
        => [.. Encoding.ASCII.GetBytes(name), .. BitConverter.GetBytes(content.Length), .. content, .. new byte[content.Length % 2]];

    private static byte[] WebPFile(params byte[][] chunks)
    {
        var content = chunks.SelectMany(c => c).ToArray();
        return [.. "RIFF"u8, .. BitConverter.GetBytes(content.Length + 4), .. "WEBP"u8, .. content];
    }
}
