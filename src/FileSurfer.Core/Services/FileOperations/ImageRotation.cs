using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileSurfer.Core.Models;
using SkiaSharp;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Explorer's Picture Tools rotation, without losing quality: a JPEG is rotated by updating its
/// EXIF Orientation tag (as Windows Photos and phones do; the pixels are untouched), a PNG is
/// re-encoded, which is lossless. Other formats are refused rather than degraded.
/// </summary>
public static class ImageRotation
{
    private const ushort OrientationTag = 0x0112;

    // Orientation after a 90° clockwise turn, for each of the eight EXIF orientations.
    private static readonly int[] Clockwise = [0, 6, 7, 8, 5, 2, 3, 4, 1];
    private static readonly int[] CounterClockwise = [0, 8, 5, 6, 7, 4, 1, 2, 3];

    /// <summary>
    /// Gets whether <paramref name="path"/> is an image Picture Tools can rotate.
    /// </summary>
    public static bool CanRotate(string path) => Kind(path) is not null;

    /// <summary>
    /// Gets whether <paramref name="path"/> looks like a picture (for showing Picture Tools).
    /// </summary>
    public static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff";

    private static string? Kind(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "jpeg",
            ".png" => "png",
            _ => null,
        };

    /// <summary>
    /// Rotates the image at <paramref name="path"/> by 90°.
    /// </summary>
    public static IResult Rotate(string path, bool clockwise)
    {
        try
        {
            byte[] original = File.ReadAllBytes(path);
            byte[] rotated = Kind(path) switch
            {
                "jpeg" => RotateJpeg(original, clockwise),
                "png" => RotatePng(original, clockwise),
                _ => throw new NotSupportedException($"\"{Path.GetFileName(path)}\" can't be rotated without losing quality."),
            };
            ReplaceContents(path, rotated);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // Writes to a temporary file next to the image, then swaps it in, so a failure never leaves
    // a half-written picture.
    private static void ReplaceContents(string path, byte[] contents)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path) ?? ".", $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, contents);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    /// <summary>
    /// Returns the JPEG with its EXIF orientation turned by 90°. Adds a minimal EXIF block when
    /// the file has none.
    /// </summary>
    public static byte[] RotateJpeg(byte[] jpeg, bool clockwise)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            throw new InvalidDataException("Not a JPEG file.");

        int[] table = clockwise ? Clockwise : CounterClockwise;
        if (FindOrientation(jpeg) is { } found)
        {
            int current = found.Value is >= 1 and <= 8 ? found.Value : 1;
            byte[] copy = (byte[])jpeg.Clone();
            WriteUInt16(copy, found.Offset, (ushort)table[current], found.LittleEndian);
            return copy;
        }
        if (HasExif(jpeg))
            throw new NotSupportedException("This JPEG has EXIF data without an orientation; it can't be rotated losslessly.");

        return InsertExif(jpeg, table[1]);
    }

    /// <summary>
    /// Reads a JPEG's EXIF orientation (1 to 8), or 1 when it has none.
    /// </summary>
    public static int ReadOrientation(byte[] jpeg) => FindOrientation(jpeg)?.Value is int v and >= 1 and <= 8 ? v : 1;

    private sealed record OrientationEntry(int Offset, int Value, bool LittleEndian);

    // Walks the JPEG markers to the EXIF APP1 segment and finds IFD0's Orientation entry.
    private static OrientationEntry? FindOrientation(byte[] jpeg)
    {
        foreach ((int start, int length) in Segments(jpeg))
        {
            if (jpeg[start + 1] != 0xE1 || !IsExifHeader(jpeg, start + 4))
                continue;

            int tiff = start + 10;
            bool little = jpeg[tiff] == (byte)'I';
            int ifd0 = tiff + (int)ReadUInt32(jpeg, tiff + 4, little);
            int segmentEnd = start + 2 + length;
            if (ifd0 + 2 > segmentEnd)
                return null;

            int count = ReadUInt16(jpeg, ifd0, little);
            for (int i = 0; i < count; i++)
            {
                int entry = ifd0 + 2 + i * 12;
                if (entry + 12 > segmentEnd)
                    break;
                if (ReadUInt16(jpeg, entry, little) == OrientationTag)
                    return new OrientationEntry(entry + 8, ReadUInt16(jpeg, entry + 8, little), little);
            }
            return null;
        }
        return null;
    }

    private static bool HasExif(byte[] jpeg)
    {
        foreach ((int start, _) in Segments(jpeg))
            if (jpeg[start + 1] == 0xE1 && IsExifHeader(jpeg, start + 4))
                return true;
        return false;
    }

    // Marker segments before the image data: (offset of 0xFF, length field value).
    private static IEnumerable<(int Start, int Length)> Segments(byte[] jpeg)
    {
        int pos = 2;
        while (pos + 4 <= jpeg.Length && jpeg[pos] == 0xFF)
        {
            byte marker = jpeg[pos + 1];
            if (marker is 0xDA or 0xD9) // start of scan / end of image
                yield break;
            int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
            if (length < 2 || pos + 2 + length > jpeg.Length)
                yield break;
            yield return (pos, length);
            pos += 2 + length;
        }
    }

    private static bool IsExifHeader(byte[] data, int at) =>
        at + 6 <= data.Length && data.AsSpan(at, 6).SequenceEqual("Exif\0\0"u8);

    // A minimal big-endian EXIF block holding only IFD0 with the Orientation, placed after
    // the JFIF APP0 segment when there is one (JFIF wants APP0 first).
    private static byte[] InsertExif(byte[] jpeg, int orientation)
    {
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, // APP1, length 34
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08, // TIFF header, IFD0 at 8
            0x00, 0x01, // one entry
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, // Orientation, SHORT, count 1
            0x00, (byte)orientation, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, // no next IFD
        ];

        int insertAt = 2;
        foreach ((int start, int length) in Segments(jpeg))
        {
            if (jpeg[start + 1] == 0xE0)
                insertAt = start + 2 + length;
            break;
        }

        byte[] result = new byte[jpeg.Length + exif.Length];
        jpeg.AsSpan(0, insertAt).CopyTo(result);
        exif.CopyTo(result, insertAt);
        jpeg.AsSpan(insertAt).CopyTo(result.AsSpan(insertAt + exif.Length));
        return result;
    }

    private static byte[] RotatePng(byte[] png, bool clockwise)
    {
        using SKBitmap source = SKBitmap.Decode(png) ?? throw new InvalidDataException("Not a readable PNG file.");
        using SKBitmap rotated = Rotate90(source, clockwise);
        using SKData data = rotated.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// Returns <paramref name="source"/> turned by 90°.
    /// </summary>
    public static SKBitmap Rotate90(SKBitmap source, bool clockwise)
    {
        SKBitmap result = new(source.Height, source.Width, source.ColorType, source.AlphaType);
        using SKCanvas canvas = new(result);
        canvas.Clear(SKColors.Transparent);
        if (clockwise)
        {
            canvas.Translate(source.Height, 0);
            canvas.RotateDegrees(90);
        }
        else
        {
            canvas.Translate(0, source.Width);
            canvas.RotateDegrees(-90);
        }
        canvas.DrawBitmap(source, 0, 0);
        return result;
    }

    /// <summary>
    /// Returns <paramref name="source"/> drawn upright according to an EXIF origin (for
    /// thumbnails of rotated photos).
    /// </summary>
    public static SKBitmap ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        SKBitmap result = swap
            ? new SKBitmap(source.Height, source.Width, source.ColorType, source.AlphaType)
            : new SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType);
        using SKCanvas canvas = new(result);
        canvas.Clear(SKColors.Transparent);
        int w = source.Width;
        int h = source.Height;
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Scale(-1, 1, w / 2f, 0); break;
            case SKEncodedOrigin.BottomRight: canvas.RotateDegrees(180, w / 2f, h / 2f); break;
            case SKEncodedOrigin.BottomLeft: canvas.Scale(1, -1, 0, h / 2f); break;
            case SKEncodedOrigin.LeftTop: canvas.Translate(h, 0); canvas.RotateDegrees(90); canvas.Scale(1, -1, 0, h / 2f); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(h, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(h, 0); canvas.RotateDegrees(90); canvas.Scale(-1, 1, w / 2f, 0); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, w); canvas.RotateDegrees(-90); break;
        }
        canvas.DrawBitmap(source, 0, 0);
        return result;
    }

    private static ushort ReadUInt16(byte[] data, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));

    private static uint ReadUInt32(byte[] data, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

    private static void WriteUInt16(byte[] data, int at, ushort value, bool little)
    {
        if (little)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), value);
        else
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), value);
    }
}
