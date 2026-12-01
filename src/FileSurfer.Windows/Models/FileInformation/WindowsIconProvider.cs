using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using FileSurfer.Core;
using FileSurfer.Core.Models.FileInformation;

namespace FileSurfer.Windows.Models.FileInformation;

/// <summary>
/// Optimizes Windows icon delivery based on the file extension.
/// </summary>
public sealed class WindowsIconProvider : BaseIconProvider
{
    private static readonly IReadOnlyList<string> HaveUniqueIcons =
    [
        ".exe",
        ".lnk",
        ".url",
        ".dll",
        ".ico",
        ".msi",
        ".scr",
        ".pif",
        ".scf",
        ".ocx",
        ".cpl",
        ".cur",
        ".ani",
        ".library-ms",
        ".appref-ms",
    ];

    // These extensions produce per-file thumbnails — must bypass the extension cache
    private static readonly HashSet<string> HaveUniqueThumbnails = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tiff", ".tif",
        ".heic", ".heif", ".raw", ".cr2", ".nef", ".arw", ".dng",
        ".mp4", ".mov", ".avi", ".mkv", ".wmv", ".pdf",
    };

    private readonly ConcurrentDictionary<string, Bitmap> _icons = new();
    private readonly IconWorker _iconWorker = new();
    private readonly object _genericIconLock = new();
    private Bitmap? _genericFileIcon = null;

    private async Task<Bitmap> GetGenericFileIcon(string filePath)
    {
        if (_genericFileIcon is not null)
            return _genericFileIcon;

        Bitmap? icon = await CreateIconTask(filePath);

        if (icon is null)
            return await base.GetFileIconAsync(filePath);

        lock (_genericIconLock)
            _genericFileIcon ??= icon;

        return icon;
    }

    public override async Task<Bitmap> GetFileIconAsync(string filePath)
    {
        string extension = Path.GetExtension(filePath).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(extension))
            return await GetGenericFileIcon(filePath);

        if (HaveUniqueIcons.Contains(extension) || HaveUniqueThumbnails.Contains(extension))
            return await CreateIconTask(filePath) ?? await GetGenericFileIcon(filePath);

        if (_icons.TryGetValue(extension, out Bitmap? cachedIcon))
            return cachedIcon;

        Bitmap? icon = await CreateIconTask(filePath);
        if (icon is null)
            return await GetGenericFileIcon(filePath);

        _icons.TryAdd(extension, icon);
        return icon;
    }

    // App icons for the Open with submenu: a resource location from the file association.
    public override Task<Bitmap?> GetNamedIconAsync(string iconName, int size) =>
        Task.Run(() =>
        {
            if (ShellImages.IconResourcePng(iconName, size) is not { } png)
                return null;
            using MemoryStream stream = new(png);
            return (Bitmap?)new Bitmap(stream);
        });

    private ConfiguredTaskAwaitable<Bitmap?> CreateIconTask(string filePath) =>
        _iconWorker.Enqueue(filePath, FileSurferSettings.ThumbnailSize).ConfigureAwait(false);

    public override void Dispose()
    {
        foreach (Bitmap icon in _icons.Values)
            icon.Dispose();

        _genericFileIcon?.Dispose();
        _iconWorker.Dispose();
        base.Dispose();
    }
}
