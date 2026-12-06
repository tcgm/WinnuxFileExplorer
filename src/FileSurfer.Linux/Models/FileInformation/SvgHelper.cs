using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// Provides Linux helpers for rendering SVG files into bitmaps.
/// </summary>
public static class SvgHelper
{
    /// <summary>
    /// Renders the SVG at the given path to a square bitmap using the requested size: in-process
    /// with Svg.Skia (icon themes are mostly SVG, so this runs for most icons), or with the
    /// <c>resvg</c> program for the rare file Svg.Skia can't read.
    /// </summary>
    internal static Bitmap? RenderSvg(string svgPath, int size) =>
        RenderInProcess(svgPath, size) ?? RenderWithResvg(svgPath, size);

    private static Bitmap? RenderInProcess(string svgPath, int size)
    {
        if (RenderPng(svgPath, size) is not { } png)
            return null;
        try
        {
            using MemoryStream stream = new(png);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Renders an SVG with Svg.Skia into a size x size PNG, fitted and centred; null when it
    /// can't be read.
    /// </summary>
    public static byte[]? RenderPng(string svgPath, int size)
    {
        try
        {
            using SKSvg? svg = SKSvg.CreateFromFile(svgPath);
            if (svg?.Picture is not { } picture)
                return null;

            SKRect bounds = picture.CullRect;
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return null;

            // Fitted into size x size, centred, keeping the aspect ratio.
            float scale = Math.Min(size / bounds.Width, size / bounds.Height);
            using SKSurface surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface is null)
                return null;
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Translate((size - bounds.Width * scale) / 2, (size - bounds.Height * scale) / 2);
            canvas.Scale(scale);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
            canvas.Flush();

            using SKImage image = surface.Snapshot();
            using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Bitmap? RenderWithResvg(string svgPath, int size)
    {
        string sizeStr = size.ToString(CultureInfo.InvariantCulture);
        using Process process = new();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "resvg",
            ArgumentList = { svgPath, "-w", sizeStr, "-h", sizeStr, "--quiet", "-c" },
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
            process.Start();
            using MemoryStream pngStream = new();
            process.StandardOutput.BaseStream.CopyTo(pngStream);
            process.WaitForExit();

            if (process.ExitCode != 0)
                return null;

            pngStream.Position = 0;
            return new Bitmap(pngStream);
        }
        catch
        {
            return null;
        }
    }
}
