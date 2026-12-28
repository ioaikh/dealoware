using System.Text;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Photos;
using SkiaSharp;
using static Dealoware.Api.Tests.PhotoTestPictures;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-04 to T23-07, and the noise of T23-17 (task document 3.5, steps 3 and 4): what the picture
/// process makes of a file: two upright JPEGs on white with nothing in them but the picture, or one
/// of the three refusals. The work itself, in this process; the process of its own is
/// <see cref="PhotoProcessTests"/>.
/// </summary>
public class PhotoPictureTests
{
    private static ReencodedPhoto Make(byte[] file) => PhotoPictures.Make(file);

    private static (PhotoPicture Large, PhotoPicture Small) Made(byte[] file)
    {
        var photo = Make(file);
        Assert.Null(photo.Refused);
        return (photo.Large!, photo.Small!);
    }

    /// <summary>The colour at a place given in parts of the picture's width and height.</summary>
    private static void AssertColor(SKColor expected, PhotoPicture picture, double across, double down)
    {
        using var bitmap = SKBitmap.Decode(picture.Jpeg);
        Assert.Equal((picture.Width, picture.Height), (bitmap.Width, bitmap.Height));
        var found = bitmap.GetPixel((int)(across * (bitmap.Width - 1)), (int)(down * (bitmap.Height - 1)));
        Assert.True(
            Math.Abs(found.Red - expected.Red) <= 12 && Math.Abs(found.Green - expected.Green) <= 12 && Math.Abs(found.Blue - expected.Blue) <= 12,
            $"At {across}, {down}: {found}, not {expected}.");
    }

    // ---- T23-04 ------------------------------------------------------------------------------------

    [Fact]
    public void T23_04_NothingHidden_ComesThrough_InEitherSize()
    {
        var file = WithHiddenData(Jpeg(1_000, 600, canvas => Fill(canvas, SKColors.Red, 0, 0, 500, 600)));
        // The test's own file does hold it all: the camera, the name, the place, the thumbnail, the
        // text about it, the comment and the appended bytes.
        Assert.Equal(7, Count(file));

        var (large, small) = Made(file);

        Assert.Equal((1_000, 600, 480, 288), (large.Width, large.Height, small.Width, small.Height));
        foreach (var picture in new[] { large, small })
        {
            Assert.Equal(0, Count(picture.Jpeg));
            Assert.Equal(-1, picture.Jpeg.AsSpan().IndexOf("Exif"u8));
            Assert.Equal(-1, picture.Jpeg.AsSpan().IndexOf("2026:12:28"u8));
            var (markers, endsAtItsEnd) = Parts(picture.Jpeg);
            // The format's own mark, the tables, the size and the picture: no other part.
            Assert.All(markers, marker => Assert.Contains(marker, new byte[] { 0xE0, 0xDB, 0xC0, 0xC4, 0xDA }));
            Assert.True(endsAtItsEnd);
            AssertColor(SKColors.Red, picture, 0.25, 0.5);
            AssertColor(SKColors.White, picture, 0.75, 0.5);
        }

        static int Count(byte[] bytes) => Encoding.Latin1.GetString(bytes).Split(Hidden).Length - 1;
    }

    // ---- T23-05 ------------------------------------------------------------------------------------

    public static TheoryData<string> Formats => new() { "png", "webp" };

    [Theory]
    [MemberData(nameof(Formats))]
    public void T23_05_PngAndWebP_ComeOutAsJpeg_TransparencyIsWhite(string format)
    {
        Action<SKCanvas> draw = canvas =>
        {
            Fill(canvas, SKColors.Blue, 0, 0, 300, 300);
            // Half of black over nothing, and over white.
            Fill(canvas, SKColors.Black.WithAlpha(128), 300, 300, 300, 300);
        };
        var file = format == "png" ? Png(600, 600, draw, SKAlphaType.Premul) : WebP(600, 600, draw, SKAlphaType.Premul);

        var (large, small) = Made(file);

        foreach (var picture in new[] { large, small })
        {
            Assert.Equal(PhotoHeader.Jpeg, PhotoHeader.TypeOf(picture.Jpeg));
            AssertColor(SKColors.Blue, picture, 0.25, 0.25);
            AssertColor(SKColors.White, picture, 0.75, 0.25);
            AssertColor(new SKColor(127, 127, 127), picture, 0.75, 0.75);
        }
    }

    [Theory]
    // The way it is turned, and where the file's top left and top right corners then are.
    [InlineData(1, 0, 0, 1, 0)]
    [InlineData(2, 1, 0, 0, 0)]
    [InlineData(3, 1, 1, 0, 1)]
    [InlineData(4, 0, 1, 1, 1)]
    [InlineData(5, 0, 0, 0, 1)]
    [InlineData(6, 1, 0, 1, 1)]
    [InlineData(7, 1, 1, 1, 0)]
    [InlineData(8, 0, 1, 0, 0)]
    public void T23_05_ATurnedPhonePhoto_IsUpright(int orientation, int leftX, int leftY, int rightX, int rightY)
    {
        var file = Turned(
            Jpeg(1_200, 600, canvas =>
            {
                Fill(canvas, SKColors.Red, 0, 0, 400, 200);
                Fill(canvas, SKColors.Blue, 800, 0, 400, 200);
            }),
            orientation);

        var (large, small) = Made(file);

        Assert.Equal(orientation < 5 ? (1_200, 600) : (600, 1_200), (large.Width, large.Height));
        Assert.Equal(orientation < 5 ? (480, 240) : (240, 480), (small.Width, small.Height));
        foreach (var picture in new[] { large, small })
        {
            AssertColor(SKColors.Red, picture, At(leftX), At(leftY));
            AssertColor(SKColors.Blue, picture, At(rightX), At(rightY));
            AssertColor(SKColors.White, picture, 0.5, 0.5);
        }

        static double At(int corner) => corner == 0 ? 0.1 : 0.9;
    }

    [Fact]
    public void T23_05_AnAnimation_GivesItsFirstFrame()
    {
        var file = AnimatedWebP(320, 200, SKColors.Red, SKColors.Blue, SKColors.Lime);
        using (var data = SKData.CreateCopy(file))
        using (var codec = SKCodec.Create(data))
            Assert.Equal(3, codec.FrameCount);

        var (large, _) = Made(file);

        AssertColor(SKColors.Red, large, 0.5, 0.5);
    }

    [Theory]
    [InlineData(4_000, 3_000, 2_048, 1_536, 480, 360)]
    [InlineData(1_500, 5_000, 614, 2_048, 144, 480)]
    [InlineData(2_048, 2_048, 2_048, 2_048, 480, 480)]
    // Never enlarged.
    [InlineData(300, 200, 300, 200, 300, 200)]
    public void T23_05_TheTwoSizes(int width, int height, int largeWidth, int largeHeight, int smallWidth, int smallHeight)
    {
        var (large, small) = Made(Jpeg(width, height, canvas => Fill(canvas, SKColors.Red, 0, 0, width / 2f, height)));

        Assert.Equal((largeWidth, largeHeight), (large.Width, large.Height));
        Assert.Equal((smallWidth, smallHeight), (small.Width, small.Height));
        AssertColor(SKColors.Red, large, 0.25, 0.9);
        AssertColor(SKColors.White, large, 0.75, 0.9);
    }

    // ---- T23-06 ------------------------------------------------------------------------------------

    public static TheoryData<string, byte[]> NoPictures => new()
    {
        { "nothing", [] },
        { "a PDF", Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n") },
        { "an SVG", Encoding.ASCII.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"200\" height=\"200\"/>") },
        { "a GIF", [.. "GIF89a"u8, 200, 0, 200, 0, 0, 0, 0, 0x3B] },
        { "HTML", Encoding.ASCII.GetBytes("<!DOCTYPE html><script>alert(1)</script>") },
        { "a BMP", [.. "BM"u8, .. new byte[60]] },
        { "a sound in the same wrapper as WebP", [.. "RIFF"u8, 36, 0, 0, 0, .. "WAVEfmt "u8, .. new byte[28]] },
        { "the first bytes of a JPEG alone", [0xFF, 0xD8, 0xFF, 0xE0] },
        { "the first bytes of a PNG alone", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A] },
        { "the first bytes of a WebP alone", [.. "RIFF"u8, 4, 0, 0, 0, .. "WEBP"u8] }
    };

    [Theory]
    [MemberData(nameof(NoPictures))]
    public void T23_06_WhatIsNoPicture_IsRefused(string what, byte[] file)
    {
        Assert.NotEmpty(what);
        Assert.Equal(PhotoFileRefusals.NotAnImage, Make(file).Refused);
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("webp")]
    public void T23_06_ACutOffFile_IsRefused(string format)
    {
        Action<SKCanvas> draw = canvas =>
        {
            for (var i = 0; i < 40; i++)
                Fill(canvas, SKColor.FromHsv(i * 9, 80, 80), i * 20, i * 13, 90, 70);
        };
        var whole = format switch
        {
            "jpeg" => Jpeg(800, 600, draw),
            "png" => Png(800, 600, draw),
            _ => WebP(800, 600, draw)
        };
        Assert.Null(Make(whole).Refused);

        Assert.Equal(PhotoFileRefusals.NotAnImage, Make(whole[..(whole.Length / 2)]).Refused);
    }

    // ---- T23-07 ------------------------------------------------------------------------------------

    [Theory]
    // Refused by the size the header claims: the file holds a picture of 64 by 64.
    [InlineData("jpeg", 60_000, 60_000, PhotoFileRefusals.TooLarge)]
    [InlineData("png", 60_000, 60_000, PhotoFileRefusals.TooLarge)]
    [InlineData("jpeg", 10_001, 200, PhotoFileRefusals.TooLarge)]
    [InlineData("png", 200, 10_001, PhotoFileRefusals.TooLarge)]
    [InlineData("webp", 10_001, 200, PhotoFileRefusals.TooLarge)]
    [InlineData("jpeg", 5_001, 5_000, PhotoFileRefusals.TooLarge)]
    [InlineData("png", 4_001, 3_000, PhotoFileRefusals.TooLarge)]
    [InlineData("webp", 4_001, 3_000, PhotoFileRefusals.TooLarge)]
    // At the limit it is opened. A JPEG that says it ends early is whole, with its rest in grey; the
    // other two are found to be cut off.
    [InlineData("jpeg", 5_000, 5_000, null)]
    [InlineData("png", 4_000, 3_000, PhotoFileRefusals.NotAnImage)]
    [InlineData("webp", 4_000, 3_000, PhotoFileRefusals.NotAnImage)]
    public void T23_07_TheSizeIsReadFromTheHeader(string format, int width, int height, string? refused)
    {
        var file = format switch
        {
            "jpeg" => JpegClaiming(width, height),
            "png" => PngClaiming(width, height),
            _ => WebPClaiming(width, height)
        };

        Assert.Equal(refused, Make(file).Refused);
    }

    [Theory]
    [InlineData(10_000, 100, false)]
    [InlineData(100, 10_000, false)]
    [InlineData(79, 200, false)]
    [InlineData(80, 200, true)]
    [InlineData(100, 100, true)]
    [InlineData(10_000, 400, true)]
    public void T23_07_TheLargePicture_HasAShortSideOf80AtLeast(int width, int height, bool taken)
        => Assert.Equal(taken ? null : PhotoFileRefusals.TooSmall, Make(Jpeg(width, height)).Refused);

    // ---- The noise of T23-17 -------------------------------------------------------------------------

    [Fact]
    public void T23_17_NoiseGivesALargeFileUnderFiveMegabytes()
    {
        using var noise = Drawn(2_048, 2_048);
        var random = new Random(23);
        var pixels = new byte[noise.ByteCount];
        random.NextBytes(pixels);
        for (var i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, noise.GetPixels(), pixels.Length);
        using var png = noise.Encode(SKEncodedImageFormat.Png, 100);

        var (large, _) = Made(png.ToArray());

        Assert.Equal((2_048, 2_048), (large.Width, large.Height));
        Assert.InRange(large.Jpeg.Length, 1, PhotoLimits.LargeBytesLimit - 1);

        // The quality goes down until the file fits, and no further.
        var atFirst = PhotoPictures.EncodeUnder(noise, 85, int.MaxValue);
        var lower = PhotoPictures.EncodeUnder(noise, 85, atFirst.Length);
        var lowerStill = PhotoPictures.EncodeUnder(noise, 85, lower.Length);
        Assert.True(lowerStill.Length < lower.Length && lower.Length < atFirst.Length);
        Assert.Equal(lower, PhotoPictures.EncodeUnder(noise, 75, int.MaxValue));
        Assert.Throws<InvalidOperationException>(() => PhotoPictures.EncodeUnder(noise, 85, 1_000));
    }

    // ---- The pipe --------------------------------------------------------------------------------------

    [Fact]
    public void TheProcesssAnswer_IsReadAsItWasWritten_AndNothingElseIs()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        var whole = Written(ReencodedPhoto.Of(new PhotoPicture(jpeg, 2_048, 100), new PhotoPicture(jpeg, 480, 23)));

        var read = PhotoPipe.Read(whole)!;
        Assert.Equal((2_048, 100, 480, 23), (read.Large!.Width, read.Large.Height, read.Small!.Width, read.Small.Height));
        Assert.Equal(jpeg, read.Large.Jpeg);
        foreach (var refusal in new[] { PhotoFileRefusals.NotAnImage, PhotoFileRefusals.TooLarge, PhotoFileRefusals.TooSmall })
            Assert.Equal(refusal, PhotoPipe.Read(Written(ReencodedPhoto.Refuse(refusal)))!.Refused);

        Assert.Null(PhotoPipe.Read([]));
        Assert.Null(PhotoPipe.Read([4]));
        Assert.Null(PhotoPipe.Read([1, 1]));
        Assert.Null(PhotoPipe.Read(whole[..^1]));
        Assert.Null(PhotoPipe.Read([.. whole, 0]));
        // Not a JPEG, a side of nothing, a side too long.
        Assert.Null(PhotoPipe.Read(Written(ReencodedPhoto.Of(new PhotoPicture([1, 2, 3], 10, 10), new PhotoPicture(jpeg, 10, 10)))));
        Assert.Null(PhotoPipe.Read(Written(ReencodedPhoto.Of(new PhotoPicture(jpeg, 0, 10), new PhotoPicture(jpeg, 10, 10)))));
        Assert.Null(PhotoPipe.Read(Written(ReencodedPhoto.Of(new PhotoPicture(jpeg, 100, 100), new PhotoPicture(jpeg, 481, 10)))));

        static byte[] Written(ReencodedPhoto photo)
        {
            using var output = new MemoryStream();
            PhotoPipe.Write(photo, output);
            return output.ToArray();
        }
    }
}
