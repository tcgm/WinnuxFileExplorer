using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Shell;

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

    // Content-sniffed types of files whose extension the globs table doesn't know, keyed by path
    // and kept while the file is unchanged, so a reload doesn't start xdg-mime again.
    private readonly ConcurrentDictionary<string, (DateTime Modified, string Mime)> _sniffed = new(StringComparer.Ordinal);

    private readonly IShellHandler _shellHandler;
    private readonly IReadOnlyList<string> _searchPaths;
    private readonly ConcurrentDictionary<string, string> _extToMime;
    private readonly ConcurrentDictionary<(string mime, int size), Lazy<Task<Bitmap>>> _mimeToIcon = new();
    private readonly ConcurrentDictionary<(string name, int size), Lazy<Task<Bitmap?>>> _folderIcons = new();
    private readonly Lazy<IReadOnlyDictionary<string, string>> _specialFolders = new(
        () => SpecialFolderIcons(
            XdgUserDirs.Load(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify)
        )
    );

    // Rendered on first use rather than at startup.
    private readonly Lazy<Bitmap?> _themedGenericFileIcon;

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
        _themedGenericFileIcon = new(() => ExtractIcon(GenericMimeType, FileSurferSettings.ThumbnailSize));
    }

    private Bitmap GenericFileIcon => _themedGenericFileIcon.Value ?? base.GetFileIconAsync(string.Empty).Result;

    private static string NormalizeMime(string mime) =>
        mime.Trim().ToLowerInvariant().Replace('/', '-');

    public override async Task<Bitmap> GetFileIconAsync(string filePath)
    {
        int size = FileSurferSettings.ThumbnailSize;
        string ext = Path.GetExtension(filePath);

        bool isImage = ImageThumbnailExtensions.Contains(ext);
        if (isImage || VideoThumbnailExtensions.Contains(ext))
        {
            // The shared freedesktop.org cache first; generate (and cache) only when it has
            // nothing current for this file.
            Bitmap? thumb =
                await Task.Run(() => FromCache(filePath, size))
                ?? (isImage
                    ? await Task.Run(() => ExtractImageThumbnail(filePath, size))
                    : await ExtractVideoThumbnailAsync(filePath, size));
            if (thumb is not null)
                return thumb;
        }

        string mimeType = await GetMimeTypeAsync(filePath);

        // PDFs, SVGs, HEIC/RAW photos, office documents...: the desktop's thumbnailers.
        if (DesktopThumbnailers.Value.Handles(mimeType))
        {
            Bitmap? thumb =
                await Task.Run(() => FromCache(filePath, size))
                ?? await ExtractWithThumbnailerAsync(filePath, mimeType, size);
            if (thumb is not null)
                return thumb;
        }

        Lazy<Task<Bitmap>> lazy = _mimeToIcon.GetOrAdd(
            (mimeType, size),
            key => new Lazy<Task<Bitmap>>(
                () => Task.Run(() => ExtractIcon(key.mime, key.size) ?? GenericFileIcon),
                LazyThreadSafetyMode.ExecutionAndPublication
            )
        );
        return await lazy.Value;
    }

    private static readonly FreedesktopThumbnails Thumbnails = FreedesktopThumbnails.ForCurrentUser();

    // At most two ffmpeg processes at a time, however many videos are on screen.
    private static readonly SemaphoreSlim VideoThumbnailGate = new(2);

    // Images up to this size are decoded whole; larger ones are decoded straight to thumbnail
    // width instead of into a full-resolution bitmap.
    private const long FullDecodeLimit = 2 * 1024 * 1024;

    private static Bitmap? FromCache(string path, int size)
    {
        try
        {
            if (Thumbnails.TryRead(path, size) is not { } png)
                return null;
            using MemoryStream stream = new(png);
            using Bitmap cached = new(stream);
            return ScaleToFit(cached, size);
        }
        catch
        {
            return null;
        }
    }

    // Shrinks (never enlarges) to fit in size x size, keeping the aspect ratio.
    private static Bitmap ScaleToFit(Bitmap source, int size)
    {
        int w = source.PixelSize.Width;
        int h = source.PixelSize.Height;
        double ratio = Math.Min(1.0, Math.Min((double)size / w, (double)size / h));
        PixelSize dest = new(Math.Max(1, (int)(w * ratio)), Math.Max(1, (int)(h * ratio)));
        return source.CreateScaledBitmap(dest, BitmapInterpolationMode.MediumQuality);
    }

    private static Bitmap? ExtractImageThumbnail(string path, int size)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            // Generated at the cache's size class (128 px for normal icons) so other apps can
            // reuse it, then shrunk for display.
            int cacheSize = FreedesktopThumbnails.SizeClassFor(size).Size;
            using Bitmap decoded = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg"
                    && DecodeJpegUpright(path, cacheSize) is { } jpeg
                ? jpeg
                : new FileInfo(path).Length <= FullDecodeLimit
                    ? new Bitmap(path)
                    : DecodeToWidth(path, cacheSize);
            using Bitmap forCache = ScaleToFit(decoded, cacheSize);
            SaveToCache(path, cacheSize, forCache);
            return ScaleToFit(forCache, size);
        }
        catch
        {
            return null;
        }
    }

    // JPEGs: decoded at a reduced scale (JPEG supports 1/2, 1/4, 1/8 natively) and drawn upright
    // according to their EXIF orientation, so photos rotated by a camera or by Picture Tools
    // show the right way up.
    private static Bitmap? DecodeJpegUpright(string path, int size)
    {
        try
        {
            using SkiaSharp.SKCodec? codec = SkiaSharp.SKCodec.Create(path);
            if (codec is null)
                return null;

            SkiaSharp.SKImageInfo full = codec.Info;
            float scale = Math.Min(1f, 2f * size / Math.Max(full.Width, full.Height));
            SkiaSharp.SKSizeI dims = codec.GetScaledDimensions(scale);
            using SkiaSharp.SKBitmap pixels = new(new SkiaSharp.SKImageInfo(dims.Width, dims.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul));
            if (codec.GetPixels(pixels.Info, pixels.GetPixels()) is not (SkiaSharp.SKCodecResult.Success or SkiaSharp.SKCodecResult.IncompleteInput))
                return null;

            using SkiaSharp.SKBitmap upright = FileSurfer.Core.Services.FileOperations.ImageRotation.ApplyOrigin(pixels, codec.EncodedOrigin);
            using SkiaSharp.SKData png = upright.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using MemoryStream stream = new(png.ToArray());
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap DecodeToWidth(string path, int width)
    {
        using FileStream stream = File.OpenRead(path);
        return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.MediumQuality);
    }

    private static void SaveToCache(string path, int cacheSize, Bitmap thumbnail)
    {
        using MemoryStream png = new();
        thumbnail.Save(png);
        Thumbnails.Write(path, cacheSize, png.ToArray());
    }

    private static readonly Lazy<Thumbnailers> DesktopThumbnailers = new(() => Thumbnailers.Load());

    // The preview pane: the same thumbnailers, rendered large.
    public override async Task<Bitmap?> GetPreviewAsync(string filePath, int size)
    {
        string mimeType = await GetMimeTypeAsync(filePath);
        if (!DesktopThumbnailers.Value.Handles(mimeType))
            return null;
        return await Task.Run(() => FromCache(filePath, size))
            ?? await ExtractWithThumbnailerAsync(filePath, mimeType, size);
    }

    // Files a thumbnailer failed on (by modification time), so they aren't retried on every
    // scroll. Failures are also recorded in the spec's fail/ directory, so they survive restarts.
    private static readonly ConcurrentDictionary<string, DateTime> ThumbnailerFailures = new(StringComparer.Ordinal);

    private async Task<Bitmap?> ExtractWithThumbnailerAsync(string path, string mime, int size)
    {
        DateTime modified;
        try
        {
            modified = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            return null;
        }
        if (ThumbnailerFailures.TryGetValue(path, out DateTime failed) && failed == modified)
            return null;
        if (await Task.Run(() => Thumbnails.HasFailed(path)))
        {
            ThumbnailerFailures[path] = modified;
            return null;
        }

        int cacheSize = FreedesktopThumbnails.SizeClassFor(size).Size;
        string tempPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");
        if (DesktopThumbnailers.Value.Command(mime, path, tempPath, cacheSize) is not { } command)
            return null;

        await VideoThumbnailGate.WaitAsync();
        try
        {
            using Process process = new()
            {
                StartInfo = new ProcessStartInfo(command.Program) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true },
            };
            foreach (string arg in command.Args)
                process.StartInfo.ArgumentList.Add(arg);
            process.Start();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
            }

            if (!process.HasExited || process.ExitCode != 0 || !File.Exists(tempPath))
            {
                ThumbnailerFailures[path] = modified;
                // A timeout may be the machine being busy; only a real failure is recorded on disk.
                if (process.HasExited)
                    Thumbnails.WriteFailure(path);
                return null;
            }

            byte[] png = await File.ReadAllBytesAsync(tempPath);
            using MemoryStream stream = new(png);
            using Bitmap rendered = new(stream);
            Thumbnails.Write(path, cacheSize, png);
            return ScaleToFit(rendered, size);
        }
        catch
        {
            ThumbnailerFailures[path] = modified;
            return null;
        }
        finally
        {
            VideoThumbnailGate.Release();
            try { File.Delete(tempPath); } catch { }
        }
    }

    private async Task<Bitmap?> ExtractVideoThumbnailAsync(string path, int size)
    {
        int cacheSize = FreedesktopThumbnails.SizeClassFor(size).Size;
        string tempPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");
        await VideoThumbnailGate.WaitAsync();
        try
        {
            // -ss before -i seeks without decoding the first second.
            ValueResult<string> result = await _shellHandler.ExecuteCommandAsync(
                "ffmpeg",
                "-nostdin", "-loglevel", "error",
                "-ss", "00:00:01.000",
                "-i", path,
                "-frames:v", "1", "-an",
                "-vf", $"scale={cacheSize}:{cacheSize}:force_original_aspect_ratio=decrease",
                "-y", tempPath
            );
            if (!result.IsOk || !File.Exists(tempPath))
                return null;

            byte[] png = await File.ReadAllBytesAsync(tempPath);
            Thumbnails.Write(path, cacheSize, png);
            using MemoryStream stream = new(png);
            using Bitmap frame = new(stream);
            return ScaleToFit(frame, size);
        }
        catch
        {
            return null;
        }
        finally
        {
            VideoThumbnailGate.Release();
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

        // Unknown extension or none: let shared-mime-info's magic rules decide (xdg-mime), the
        // way GNOME and KDE file managers do.
        DateTime modified;
        try
        {
            modified = File.GetLastWriteTimeUtc(filePath);
        }
        catch
        {
            return GenericMimeType;
        }
        if (_sniffed.TryGetValue(filePath, out (DateTime Modified, string Mime) cached) && cached.Modified == modified)
            return cached.Mime;

        string mimeType;
        try
        {
            mimeType = await GetXdgMimeTypeAsync(filePath);
        }
        catch
        {
            mimeType = GenericMimeType;
        }
        _sniffed[filePath] = (modified, mimeType);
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

    // The MIME icon across the whole theme chain first, then its generic fallbacks
    // (image-x-generic, text-x-generic...), as the icon theme spec does.
    // Drives get the theme's device icons, as in a desktop file manager: optical discs, USB
    // sticks and cards, network locations; other drives (and themes without them) keep the
    // bundled drive icon.
    public override async Task<Bitmap> GetDriveIconAsync(DriveEntryInfo driveEntryInfo)
    {
        string? name = DriveIconName(driveEntryInfo);
        if (name is not null && await GetNamedIconAsync(name, 48) is { } themed)
            return themed;
        return await base.GetDriveIconAsync(driveEntryInfo);
    }

    // Folders get the theme's folder icon, and home and the user's folders (Desktop, Documents,
    // Downloads...) their own, as Explorer and desktop file managers show them. A theme without
    // folder icons keeps the bundled one.
    public override async Task<Bitmap> GetDirectoryIconAsync(string dirPath)
    {
        int size = FileSurferSettings.ThumbnailSize;
        string key = dirPath.Length > 1 ? dirPath.TrimEnd('/') : dirPath;
        if (_specialFolders.Value.TryGetValue(key, out string? special) && await FolderIconAsync(special, size) is { } specialIcon)
            return specialIcon;
        return await FolderIconAsync("folder", size) ?? await base.GetDirectoryIconAsync(dirPath);
    }

    private Task<Bitmap?> FolderIconAsync(string name, int size) =>
        _folderIcons
            .GetOrAdd(
                (name, size),
                key => new Lazy<Task<Bitmap?>>(() => GetNamedIconAsync(key.name, key.size), LazyThreadSafetyMode.ExecutionAndPublication)
            )
            .Value;

    /// <summary>
    /// The icon-theme names for home and the xdg-user-dirs folders, by path. With no
    /// <c>user-dirs.dirs</c> the folders' default names are assumed; with one, only the folders
    /// it lists.
    /// </summary>
    public static IReadOnlyDictionary<string, string> SpecialFolderIcons(IReadOnlyDictionary<string, string>? userDirs, string home)
    {
        (string Key, string Default, string Icon)[] folders =
        [
            ("XDG_DESKTOP_DIR", "Desktop", "user-desktop"),
            ("XDG_DOCUMENTS_DIR", "Documents", "folder-documents"),
            ("XDG_DOWNLOAD_DIR", "Downloads", "folder-download"),
            ("XDG_MUSIC_DIR", "Music", "folder-music"),
            ("XDG_PICTURES_DIR", "Pictures", "folder-pictures"),
            ("XDG_VIDEOS_DIR", "Videos", "folder-videos"),
            ("XDG_TEMPLATES_DIR", "Templates", "folder-templates"),
            ("XDG_PUBLICSHARE_DIR", "Public", "folder-publicshare"),
        ];
        string homeKey = home.TrimEnd('/');
        Dictionary<string, string> icons = new(StringComparer.Ordinal) { [homeKey] = "user-home" };
        foreach ((string key, string fallback, string icon) in folders)
        {
            string? dir = userDirs is null ? Path.Combine(homeKey, fallback) : userDirs.GetValueOrDefault(key);
            if (dir is not null)
                icons.TryAdd(dir.TrimEnd('/'), icon);
        }
        return icons;
    }

    /// <summary>
    /// The icon-theme name for a drive, or null for an ordinary disk.
    /// </summary>
    public static string? DriveIconName(DriveEntryInfo drive) =>
        drive.Volume is { IsOptical: true } ? "drive-optical"
        : drive.IsRemovable || drive.Volume is { IsRemovable: true } ? "drive-removable-media"
        : drive.IsNetwork ? "folder-remote"
        : null;

    // App icons: an absolute path, or a name looked up in the theme's apps directories (the
    // mimetypes directories' siblings) and /usr/share/pixmaps.
    public override Task<Bitmap?> GetNamedIconAsync(string iconName, int size) =>
        Task.Run(() =>
        {
            try
            {
                if (Path.IsPathRooted(iconName))
                    return File.Exists(iconName) ? LoadIconFile(iconName, size) : null;

                // The mimetypes directories' siblings: apps (programs), devices (drives) and places.
                IEnumerable<string> dirs = _searchPaths
                    .SelectMany(p => new[] { "apps", "devices", "places" }.Select(kind => Path.Combine(Path.GetDirectoryName(p) ?? p, kind)))
                    .Concat(_searchPaths)
                    .Concat(IconPathResolver.PixmapDirs)
                    .Distinct();
                foreach (string dir in dirs)
                    foreach (string ext in new[] { ".svg", ".png", ".xpm" })
                    {
                        string path = Path.Combine(dir, iconName + ext);
                        if (File.Exists(path) && LoadIconFile(path, size) is { } icon)
                            return icon;
                    }
            }
            catch { }
            return null;
        });

    private static Bitmap? LoadIconFile(string path, int size) =>
        path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? SvgHelper.RenderSvg(path, size)
        : path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? new Bitmap(path)
        : null;

    private Bitmap? ExtractIcon(string mimeType, int size)
    {
        foreach (string name in IconTheme.FallbackNames(mimeType))
            foreach (string path in _searchPaths)
            {
                // An SVG that can't be rendered (no resvg) doesn't end the search: a PNG of the
                // same icon in another size directory will do.
                string svgPath = Path.Combine(path, name + ".svg");
                if (File.Exists(svgPath) && SvgHelper.RenderSvg(svgPath, size) is { } svg)
                    return svg;

                string pngPath = Path.Combine(path, name + ".png");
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
        foreach (Lazy<Task<Bitmap?>> task in _folderIcons.Values)
            if (task.IsValueCreated && task.Value.IsCompletedSuccessfully)
                task.Value.Result?.Dispose();
        _folderIcons.Clear();
        if (_themedGenericFileIcon.IsValueCreated)
            _themedGenericFileIcon.Value?.Dispose();
        base.Dispose();
    }
}
