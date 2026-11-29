using FileSurfer.Core.Services.FileOperations;
using SkiaSharp;

namespace Tests.Core;

public sealed class ImageRotationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-rotate-" + Guid.NewGuid().ToString("N"));

    public ImageRotationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    // A 2x1 image: red on the left, blue on the right.
    private static SKBitmap RedBlue()
    {
        SKBitmap bitmap = new(2, 1, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.SetPixel(0, 0, SKColors.Red);
        bitmap.SetPixel(1, 0, SKColors.Blue);
        return bitmap;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using SKData data = bitmap.Encode(format, 100);
        return data.ToArray();
    }

    private static string Pixels(SKBitmap b)
    {
        static char C(SKColor c) => c.Red > 128 && c.Blue < 128 ? 'R' : c.Blue > 128 && c.Red < 128 ? 'B' : '?';
        return string.Join("|", Enumerable.Range(0, b.Height).Select(y => new string(Enumerable.Range(0, b.Width).Select(x => C(b.GetPixel(x, y))).ToArray())));
    }

    [Fact]
    public void Jpeg_rotation_only_changes_the_orientation_tag()
    {
        using SKBitmap source = RedBlue();
        byte[] jpeg = Encode(source, SKEncodedImageFormat.Jpeg);
        Assert.Equal(1, ImageRotation.ReadOrientation(jpeg));

        byte[] cw = ImageRotation.RotateJpeg(jpeg, clockwise: true);
        Assert.Equal(6, ImageRotation.ReadOrientation(cw));
        Assert.Equal(jpeg.AsSpan(jpeg.Length - 200).ToArray(), cw.AsSpan(cw.Length - 200).ToArray()); // image data untouched

        byte[] cw2 = ImageRotation.RotateJpeg(cw, clockwise: true);
        Assert.Equal(3, ImageRotation.ReadOrientation(cw2));
        Assert.Equal(cw.Length, cw2.Length); // updated in place
        Assert.Equal(6, ImageRotation.ReadOrientation(ImageRotation.RotateJpeg(cw2, clockwise: false)));
        Assert.Equal(8, ImageRotation.ReadOrientation(ImageRotation.RotateJpeg(jpeg, clockwise: false)));

        // Skia (and any EXIF-aware viewer) reads the new orientation.
        using SKCodec codec = SKCodec.Create(new SKMemoryStream(cw));
        Assert.Equal(SKEncodedOrigin.RightTop, codec.EncodedOrigin);
    }

    [Fact]
    public void Four_turns_get_back_to_the_start()
    {
        using SKBitmap source = RedBlue();
        byte[] jpeg = ImageRotation.RotateJpeg(Encode(source, SKEncodedImageFormat.Jpeg), true);
        for (int i = 0; i < 4; i++)
            jpeg = ImageRotation.RotateJpeg(jpeg, true);
        Assert.Equal(6, ImageRotation.ReadOrientation(jpeg));
    }

    [Fact]
    public void Png_is_rotated_losslessly()
    {
        using SKBitmap source = RedBlue();
        string path = Path.Combine(_root, "p.png");
        File.WriteAllBytes(path, Encode(source, SKEncodedImageFormat.Png));

        Assert.True(ImageRotation.Rotate(path, clockwise: true).IsOk);
        using (SKBitmap cw = SKBitmap.Decode(path))
            Assert.Equal("R|B", Pixels(cw));

        Assert.True(ImageRotation.Rotate(path, clockwise: false).IsOk);
        using SKBitmap back = SKBitmap.Decode(path);
        Assert.Equal("RB", Pixels(back));
    }

    [Fact]
    public void Other_formats_are_refused_and_left_alone()
    {
        string path = Path.Combine(_root, "p.gif");
        File.WriteAllText(path, "GIF89a");

        Assert.False(ImageRotation.Rotate(path, true).IsOk);
        Assert.Equal("GIF89a", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft, "RB")]
    [InlineData(SKEncodedOrigin.TopRight, "BR")]
    [InlineData(SKEncodedOrigin.BottomRight, "BR")]
    [InlineData(SKEncodedOrigin.BottomLeft, "RB")]
    [InlineData(SKEncodedOrigin.LeftTop, "R|B")]
    [InlineData(SKEncodedOrigin.RightTop, "R|B")]
    [InlineData(SKEncodedOrigin.RightBottom, "B|R")]
    [InlineData(SKEncodedOrigin.LeftBottom, "B|R")]
    public void Exif_origins_are_drawn_upright(SKEncodedOrigin origin, string expected)
    {
        using SKBitmap source = RedBlue();
        using SKBitmap upright = ImageRotation.ApplyOrigin(source, origin);
        Assert.Equal(expected, Pixels(upright));
    }
}
