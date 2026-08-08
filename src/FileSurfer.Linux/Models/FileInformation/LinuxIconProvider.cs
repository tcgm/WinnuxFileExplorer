using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Shell;
using MimeDetective;
using MimeDetective.Engine;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// Provides Linux file icons by resolving MIME types and loading themed icon assets.
/// </summary>
public sealed class LinuxIconProvider : BaseIconProvider
{
    private const string GenericMimeType = "unknown";

    private static readonly HashSet<string> ImageThumbnailExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tiff", ".tif", ".webp",
    };

    private static readonly HashSet<string> VideoThumbnailExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".avi", ".mkv", ".wmv", ".flv", ".webm", ".m4v",
    };

    private static readonly Task<IContentInspector> MimeInspectorTask = Task.Run(() =>
        new ContentInspectorBuilder
        {
            Definitions = new MimeDetective.Definitions.ExhaustiveBuilder
            {
                UsageType = MimeDetective.Definitions.Licensing.UsageType.PersonalNonCommercial,
            }.Build(),
        }.Build()
    );

    private readonly IShellHandler _shellHandler;
    private readonly IReadOnlyList<string> _searchPaths;
    private readonly ConcurrentDictionary<string, string> _extToMime;
    private readonly ConcurrentDictionary<(string mime, int size), Lazy<Task<Bitmap>>> _mimeToIcon = new();
    private readonly Bitmap _themedGenericFileIcon;

    /// <summary>
    /// Creates a Linux icon provider that uses the shell for MIME and icon path integration.
    /// </summary>
    public LinuxIconProvider(
        IShellHandler shellHandler,
        IReadOnlyList<string> searchPaths,
        Dictionary<string, string> extToMime
    )
    {
        _shellHandler = shellHandler;
        _searchPaths = searchPaths;
        _extToMime = new ConcurrentDictionary<string, string>(extToMime);
        _themedGenericFileIcon =
            ExtractIcon(GenericMimeType, FileSurferSettings.ThumbnailSize) ?? base.GetFileIconAsync(string.Empty).Result;
    }

    private static string NormalizeMime(string mime) =>
        mime.Trim().ToLowerInvariant().Replace('/', '-');

    public override async Task<Bitmap> GetFileIconAsync(string filePath)
    {
        int size = FileSurferSettings.ThumbnailSize;
        string ext = Path.GetExtension(filePath);

        if (ImageThumbnailExtensions.Contains(ext))
        {
            Bitmap? thumb = await Task.Run(() => ExtractImageThumbnail(filePath, size));
            if (thumb is not null)
                return thumb;
        }
        else if (VideoThumbnailExtensions.Contains(ext))
        {
            Bitmap? thumb = await ExtractVideoThumbnailAsync(filePath, size);
            if (thumb is not null)
                return thumb;
        }

        string mimeType = await GetMimeTypeAsync(filePath);
        Lazy<Task<Bitmap>> lazy = _mimeToIcon.GetOrAdd(
            (mimeType, size),
            key => new Lazy<Task<Bitmap>>(
                () => Task.Run(() => ExtractIcon(key.mime, key.size) ?? _themedGenericFileIcon),
                LazyThreadSafetyMode.ExecutionAndPublication
            )
        );
        return await lazy.Value;
    }

    private static Bitmap? ExtractImageThumbnail(string path, int size)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var original = new Bitmap(path);
            int w = original.PixelSize.Width;
            int h = original.PixelSize.Height;
            // Scale down preserving aspect ratio; never upscale beyond the source
            double ratio = Math.Min(1.0, Math.Min((double)size / w, (double)size / h));
            var dest = new PixelSize(Math.Max(1, (int)(w * ratio)), Math.Max(1, (int)(h * ratio)));
            return original.CreateScaledBitmap(dest, BitmapInterpolationMode.MediumQuality);
        }
        catch
        {
            return null;
        }
    }

    private async Task<Bitmap?> ExtractVideoThumbnailAsync(string path, int size)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");
        try
        {
            ValueResult<string> result = await _shellHandler.ExecuteCommandAsync(
                "ffmpeg",
                "-i", path,
                "-ss", "00:00:01.000",
                "-vframes", "1",
                "-vf", $"scale={size}:{size}:force_original_aspect_ratio=decrease",
                "-y", tempPath
            );
            if (!result.IsOk || !File.Exists(tempPath))
                return null;
            return new Bitmap(tempPath);
        }
        catch
        {
            return null;
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }

    private async Task<string> GetMimeTypeAsync(string filePath)
    {
        string? extension = null;
        foreach (string ext in LocalPathTools.EnumerateExtensions(filePath))
        {
            extension = ext;
            if (_extToMime.TryGetValue(ext, out string? mime))
                return mime;
        }

        string mimeType;
        try
        {
            IContentInspector inspector = await MimeInspectorTask;
            ImmutableArray<MimeTypeMatch> result = await Task.Run(() =>
                inspector.Inspect(filePath).ByMimeType()
            );
            mimeType = result.IsEmpty
                ? await GetXdgMimeTypeAsync(filePath)
                : NormalizeMime(result[0].MimeType);
        }
        catch
        {
            mimeType = GenericMimeType;
        }
        if (!string.IsNullOrEmpty(extension) && mimeType != GenericMimeType)
            _extToMime.TryAdd(extension, mimeType);

        return mimeType;
    }

    private async Task<string> GetXdgMimeTypeAsync(string filePath)
    {
        ValueResult<string> result = await _shellHandler.ExecuteCommandAsync(
            "xdg-mime",
            "query",
            "filetype",
            filePath
        );
        if (!result.IsOk || string.IsNullOrEmpty(result.Value))
            return GenericMimeType;

        return NormalizeMime(result.Value);
    }

    private Bitmap? ExtractIcon(string mimeType, int size)
    {
        foreach (string path in _searchPaths)
        {
            string svgPath = Path.Combine(path, mimeType + ".svg");
            if (File.Exists(svgPath))
                return SvgHelper.RenderSvg(svgPath, size);

            string pngPath = Path.Combine(path, mimeType + ".png");
            if (File.Exists(pngPath))
                return new Bitmap(pngPath);
        }
        return null;
    }

    public override void Dispose()
    {
        foreach (Lazy<Task<Bitmap>> task in _mimeToIcon.Values)
            if (task.Value.IsCompletedSuccessfully)
                task.Value.Result.Dispose();

        _mimeToIcon.Clear();
        _themedGenericFileIcon.Dispose();
        base.Dispose();
    }
}
