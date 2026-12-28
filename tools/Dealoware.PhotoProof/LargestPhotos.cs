using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Dealoware.Domain.Photos;
using SkiaSharp;

namespace Dealoware.PhotoProof;

/// <summary>
/// The largest file of each type that the engine takes, drawn here: 5,000 by 5,000 pixels for a JPEG,
/// 4,000 by 3,000 for the others. The JPEG keeps every colour sample and the pictures have
/// transparency, which take the most memory. The progressive JPEG is made of the first one by
/// <c>jpegtran</c>, since the library writes none.
/// </summary>
internal static class LargestPhotos
{
    private const int JpegSide = 5_000;
    private const int OtherWidth = 4_000;
    private const int OtherHeight = 3_000;

    public static void Make(string folder)
    {
        Directory.CreateDirectory(folder);
        using (var picture = Drawn(JpegSide, JpegSide, SKAlphaType.Opaque))
        {
            Write(folder, "jpeg.jpg", picture.Encode(new SKJpegEncoderOptions(85, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore)));
        }

        using (var picture = Drawn(OtherWidth, OtherHeight, SKAlphaType.Premul))
        {
            Write(folder, "png.png", picture.Encode(SKEncodedImageFormat.Png, 100));
            Write(folder, "webp.webp", picture.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 80)));
            Write(folder, "webp-lossless.webp", picture.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 0)));
        }

        Write(folder, "png-interlaced.png", InterlacedPng(OtherWidth, OtherHeight));
        Write(folder, "jpeg-noise.jpg", NoisyJpeg());
    }

    /// <summary>
    /// The largest JPEG in pixels and nearly in bytes too: noise, at the highest quality whose file an
    /// upload may still have.
    /// </summary>
    private static byte[] NoisyJpeg()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(JpegSide, JpegSide, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var pixels = new byte[bitmap.ByteCount];
        new Random(23).NextBytes(pixels);
        for (var i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);

        using var picture = bitmap.PeekPixels();
        byte[]? largest = null;
        for (int low = 1, high = 100; low <= high;)
        {
            var quality = (low + high) / 2;
            using var data = picture.Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore));
            if (data.Size <= PhotoLimits.MaxUploadBytes)
            {
                largest = data.ToArray();
                low = quality + 1;
            }
            else
            {
                high = quality - 1;
            }
        }

        return largest is { Length: > 9_000_000 }
            ? largest
            : throw new InvalidOperationException($"The noisy JPEG has {largest?.Length ?? 0} bytes, not nearly 10 MB.");
    }

    private static SKPixmap Drawn(int width, int height, SKAlphaType alpha)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, alpha));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(alpha == SKAlphaType.Opaque ? SKColors.White : SKColors.Transparent);
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < 40; i++)
        {
            paint.Color = SKColor.FromHsv(i * 9, 80, 90).WithAlpha((byte)(255 - i * 4));
            canvas.DrawCircle(width * (i % 8) / 8f, height * (i / 8) / 5f, 200 + i * 10, paint);
        }

        // The pixmap keeps the bitmap: the program ends right after.
        return bitmap.PeekPixels();
    }

    /// <summary>
    /// A PNG in seven passes with 16 bits a channel, by hand: the decoder keeps all of it in memory
    /// at that depth before it gives the first row.
    /// </summary>
    private static byte[] InterlacedPng(int width, int height)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            foreach (var (left, top, across, down) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
            {
                var row = new byte[1 + (width - left + across - 1) / across * 8];
                for (var y = top; y < height; y += down)
                {
                    row.AsSpan(1).Fill((byte)(y * 255 / height));
                    zlib.Write(row);
                }
            }
        }

        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        head[8] = 16; // bits a channel
        head[9] = 6;  // colour and transparency
        head[12] = 1; // in seven passes
        WriteChunk(file, "IHDR"u8, head);
        WriteChunk(file, "IDAT"u8, packed.ToArray());
        WriteChunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void WriteChunk(Stream file, ReadOnlySpan<byte> type, byte[] content)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
        file.Write(number);
        byte[] named = [.. type, .. content];
        file.Write(named);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(named));
        file.Write(number);
    }

    private static uint Crc(byte[] bytes)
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

    private static void Write(string folder, string name, SKData? file)
        => Write(folder, name, file?.ToArray() ?? throw new InvalidOperationException(name + " could not be written."));

    private static void Write(string folder, string name, byte[] file)
    {
        if (file.Length > PhotoLimits.MaxUploadBytes)
            throw new InvalidOperationException($"{name} has {file.Length} bytes, more than an upload may have.");
        File.WriteAllBytes(Path.Combine(folder, name), file);
        Console.WriteLine($"{name}: {file.Length} bytes");
    }
}
