using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.VersionControl;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// Represents a displayable file system entry (file, or directory) in the FileSurfer application.
/// Manages properties associated with files and directories, such as
/// their name, size, type, last modification time, and icon. Also includes data about special conditions
/// like hidden files, or version control status.
/// </summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are used by the window."
)]
public sealed class FileSystemEntryViewModel : ReactiveObject
{
    private const double HiddenOpacity = 0.5;
    private const string DirectoryLabel = "File folder"; // as in Explorer
    private static readonly IReadOnlyList<string> ByteUnits =
    [
        "B",
        "KiB",
        "MiB",
        "GiB",
        "TiB",
        "PiB",
    ];

    /// <summary>
    /// Path to the file, directory, or drive represented by this <see cref="FileSystemEntryViewModel"/>.
    /// </summary>
    public string PathToEntry => FileSystemEntry.PathToEntry;

    /// <summary>
    /// Specifies if this <see cref="FileSystemEntryViewModel"/> is a directory.
    /// </summary>
    public bool IsDirectory => FileSystemEntry is DirectoryEntry;

    /// <summary>
    /// Holds a <see cref="Bitmap"/> representing the file.
    /// </summary>
    public Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }
    private Bitmap? _icon = null;

    /// <summary>
    /// Holds the name of file, directory, or drive represented by this <see cref="FileSystemEntryViewModel"/>.
    /// </summary>
    public string Name => FileSystemEntry.Name;

    public string DisplayName =>
        !IsDirectory && !FileSurferSettings.ShowExtensions
            ? System.IO.Path.GetFileNameWithoutExtension(Name)
            : Name;

    /// <summary>
    /// Holds the <see cref="DateTime"/> of this entry's last modification date.
    /// </summary>
    public DateTime LastModTime { get; }

    /// <summary>
    /// Gets when the entry was created, if known (the Date created column).
    /// </summary>
    public DateTime? CreatedTime { get; }

    /// <summary>
    /// Gets the Date created column's text; empty when unknown.
    /// </summary>
    public string DateCreated => CreatedTime is { } t ? GetLastModified(t) : string.Empty;

    /// <summary>
    /// Holds this entry's last modification date as <see cref="string"/>.
    /// </summary>
    public string LastModified { get; }

    /// <summary>
    /// Holds this entry's size in bytes.
    /// </summary>
    public long? SizeB { get; }

    /// <summary>
    /// Holds this entry's size as human-readable <see cref="string"/>.
    /// </summary>
    public string Size
    {
        get => _size;
        private set => this.RaiseAndSetIfChanged(ref _size, value);
    }
    private string _size = string.Empty;

    /// <summary>
    /// Holds this entry's type in the context of <see cref="FileSurfer"/>.
    /// </summary>
    public string Type { get; }

    /// <summary>
    /// Gets the folder a Recycle Bin item was deleted from (its Original Location column).
    /// </summary>
    public string? OriginalLocation { get; set; }

    /// <summary>
    /// Gets or sets the picture dimensions and play length read from inside the file, once known
    /// (<see langword="null"/> until read).
    /// </summary>
    public Services.FileInformation.MediaInfo? Media
    {
        get => _media;
        set
        {
            this.RaiseAndSetIfChanged(ref _media, value);
            this.RaisePropertyChanged(nameof(Dimensions));
            this.RaisePropertyChanged(nameof(Length));
        }
    }
    private Services.FileInformation.MediaInfo? _media;

    /// <summary>
    /// Gets the Dimensions column's text ("1920 x 1080"); empty when none or not yet read.
    /// </summary>
    public string Dimensions => _media?.DimensionsText ?? string.Empty;

    /// <summary>
    /// Gets the Length column's text ("00:03:25"); empty when none or not yet read.
    /// </summary>
    public string Length => _media?.LengthText ?? string.Empty;

    /// <summary>
    /// Gets whether this folder is pinned to Quick access (the Quick access page shows a pin).
    /// </summary>
    public bool IsPinned { get; set; }

    /// <summary>
    /// Gets whether this entry is a drive in This PC (shown with a capacity bar).
    /// </summary>
    public bool IsDrive { get; }

    /// <summary>
    /// Gets the used share of the drive (0 to 1), for the capacity bar.
    /// </summary>
    public double DriveUsedFraction
    {
        get => _driveUsedFraction;
        private set => this.RaiseAndSetIfChanged(ref _driveUsedFraction, value);
    }
    private double _driveUsedFraction;

    /// <summary>
    /// Gets whether the drive is nearly full (Explorer draws the bar red past 90%).
    /// </summary>
    public bool DriveNearlyFull => _driveUsedFraction >= 0.9;

    /// <summary>
    /// Gets "X GB free of Y GB" for a drive, once measured.
    /// </summary>
    public string DriveSpaceText
    {
        get => _driveSpaceText;
        private set => this.RaiseAndSetIfChanged(ref _driveSpaceText, value);
    }
    private string _driveSpaceText = string.Empty;

    /// <summary>
    /// Holds this <see cref="FileSystemEntryViewModel"/>'s opacity in the context of <see cref="Views.MainWindow"/>.
    /// </summary>
    public double Opacity { get; }

    /// <summary>
    /// Specifies if the file represented by this <see cref="FileSystemEntryViewModel"/> is part of a repository.
    /// </summary>
    public bool VersionControlled
    {
        get => _versionControlled;
        private set => this.RaiseAndSetIfChanged(ref _versionControlled, value);
    }
    private bool _versionControlled;

    /// <summary>
    /// Specifies if the file represented by this <see cref="FileSystemEntryViewModel"/> has been staged for the next commit.
    /// </summary>
    public bool Staged
    {
        get => _staged;
        private set => this.RaiseAndSetIfChanged(ref _staged, value);
    }
    private bool _staged;

    /// <summary>
    /// Specifies if the file is in an archived format supported by <see cref="FileSurfer"/>.
    /// </summary>
    public bool IsArchived { get; } = false;

    /// <summary>
    /// Specifies if the file is a Linux archive package that can be installed via
    /// <see cref="Services.PackageInstaller.IPackageInstaller"/>.
    /// </summary>
    public bool IsInstallable { get; } = false;

    /// <summary>
    /// Specifies if the open as dialog can be invoked on this entry
    /// </summary>
    public bool SupportsOpenAs { get; }

    /// <summary>
    /// Holds the underlying <see cref="IFileSystemEntry"/>.
    /// </summary>
    public IFileSystemEntry FileSystemEntry { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSystemEntryViewModel"/> class for a file or directory.
    /// <para>
    /// Sets up properties like the name, icon, size, type, and last modified date based on
    /// the provided path and version control status.
    /// </para>
    /// </summary>
    /// <param name="fileSystem">
    /// The file-system services used to resolve icon data, archive capabilities, and visibility state.
    /// </param>
    /// <param name="entry">
    /// The file entry model used to initialize metadata such as size, extension, and timestamps.
    /// </param>
    public FileSystemEntryViewModel(IFileSystem fileSystem, FileEntryInfo entry)
    {
        FileSystemEntry = entry;
        LastModTime = entry.LastModified;
        LastModified = GetLastModified(LastModTime);
        CreatedTime = entry.Created;
        SizeB = entry.SizeB;
        Size = GetSizeString(entry.SizeB);
        string extension = entry.Extension.TrimStart('.').ToUpperInvariant();
        Type =
            fileSystem.FileInfoProvider.GetTypeName(entry.Extension)
            ?? (string.IsNullOrEmpty(extension) ? "File" : $"{extension} File");

        Opacity = fileSystem.FileInfoProvider.IsHidden(entry.PathToEntry, IsDirectory)
            ? HiddenOpacity
            : 1;
        IsArchived = fileSystem.ArchiveManager.IsArchived(entry.PathToEntry);
        if (fileSystem is LocalFileSystem localFs)
            IsInstallable = localFs.PackageInstaller?.IsInstallable(entry.PathToEntry) ?? false;
        SupportsOpenAs = fileSystem.FileProperties.SupportsOpenAs(entry);

        _ = LoadIconAsync(entry, fileSystem.IconProvider);
    }

    private async Task LoadIconAsync(FileEntryInfo entry, IIconProvider iconProvider)
    {
        IconLoadScheduler scheduler = IconLoadScheduler.Shared;
        Bitmap? icon = await scheduler.RunAsync<Bitmap>(
            async () => await iconProvider.GetFileIconAsync(entry.PathToEntry),
            scheduler.CurrentToken
        );
        if (icon is not null)
            Icon = icon;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSystemEntryViewModel"/> class for a directory.
    /// <para>
    /// Sets up directory-specific display data and asynchronously resolves the directory icon.
    /// </para>
    /// </summary>
    /// <param name="fileSystem">
    /// The file-system services used to resolve icon data, archive capabilities, and visibility state.
    /// </param>
    /// <param name="entry">
    /// The directory entry model used to initialize metadata such as name and timestamps.
    /// </param>
    public FileSystemEntryViewModel(IFileSystem fileSystem, DirectoryEntryInfo entry)
    {
        FileSystemEntry = entry;
        LastModTime = entry.LastModified;
        LastModified = GetLastModified(LastModTime);
        CreatedTime = entry.Created;
        SizeB = null;
        Size = string.Empty;
        Type = DirectoryLabel;

        // Drives in This PC: drive icon, "Local Disk", and free space measured in the
        // background (a network mount may be slow to answer).
        if (fileSystem is ThisPcFileSystem thisPc && thisPc.DriveAt(entry.PathToEntry) is { } drive)
        {
            IsDrive = true;
            Type = drive.IsNetwork ? "Network location"
                : drive.IsRemovable || drive.Volume is { IsRemovable: true } ? "Removable Disk"
                : "Local Disk";
            _ = LoadDriveSpaceAsync(entry.PathToEntry);
            _ = LoadDriveIconAsync(drive, fileSystem.IconProvider);
            Opacity = 1;
            IsArchived = false;
            SupportsOpenAs = false;
            return;
        }

        Opacity = fileSystem.FileInfoProvider.IsHidden(entry.PathToEntry, IsDirectory)
            ? HiddenOpacity
            : 1;
        IsArchived = fileSystem.ArchiveManager.IsArchived(entry.PathToEntry);
        SupportsOpenAs = fileSystem.FileProperties.SupportsOpenAs(entry);

        _ = LoadIconAsync(entry, fileSystem.IconProvider);
    }

    private async Task LoadDriveIconAsync(DriveEntryInfo drive, IIconProvider iconProvider)
    {
        try
        {
            Icon = await iconProvider.GetDriveIconAsync(drive);
        }
        catch (Exception)
        {
            // Keep the default icon.
        }
    }

    private async Task LoadDriveSpaceAsync(string path)
    {
        (long Total, long Free)? space = await Task.Run<(long, long)?>(() =>
        {
            try
            {
                System.IO.DriveInfo info = new(path);
                return info.IsReady ? (info.TotalSize, info.AvailableFreeSpace) : null;
            }
            catch (Exception)
            {
                return null;
            }
        });
        if (space is not { Total: > 0 } s)
            return;

        DriveUsedFraction = 1.0 - (double)s.Free / s.Total;
        this.RaisePropertyChanged(nameof(DriveNearlyFull));
        DriveSpaceText = $"{FormatDriveBytes(s.Free)} free of {FormatDriveBytes(s.Total)}";
        Size = $"{FormatDriveBytes(s.Free)} free";
    }

    /// <summary>
    /// Formats a drive size the way This PC does: "931 GB", "1.81 TB", "14.9 GB".
    /// </summary>
    public static string FormatDriveBytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        string number = value >= 100 ? value.ToString("0") : value >= 10 ? value.ToString("0.#") : value.ToString("0.##");
        return $"{number} {units[unit]}";
    }

    private async Task LoadIconAsync(DirectoryEntryInfo entry, IIconProvider iconProvider)
    {
        IconLoadScheduler scheduler = IconLoadScheduler.Shared;
        Bitmap? icon = await scheduler.RunAsync<Bitmap>(
            async () => await iconProvider.GetDirectoryIconAsync(entry.PathToEntry),
            scheduler.CurrentToken
        );
        if (icon is not null)
            Icon = icon;
    }

    /// <summary>
    /// Updates version-control flags shown for this entry based on a new Git status value.
    /// </summary>
    /// <param name="newStatus">
    /// The Git status to apply when determining whether the entry is tracked and staged.
    /// </param>
    internal void UpdateGitStatus(GitStatus newStatus)
    {
        VersionControlled = newStatus is not GitStatus.NotVersionControlled;
        Staged = newStatus is GitStatus.Staged;
    }

    // No date (computers and shares in the Network folder) shows as blank, not 01/01/0001.
    private static string GetLastModified(DateTime time) =>
        time == DateTime.MinValue ? string.Empty : $"{time.ToShortDateString()} {time.ToShortTimeString()}";

    /// <summary>
    /// Converts file size in bytes to a human-readable format.
    /// </summary>
    /// <param name="sizeInB">Size of the file in bytes</param>
    /// <returns>Human-readable file size as <see cref="string"/>.</returns>
    public static string GetSizeString(long sizeInB)
    {
        long size = sizeInB;
        foreach (string notation in ByteUnits)
        {
            if (size <= FileSurferSettings.FileSizeUnitLimit)
                return $"{size} {notation}";

            size = (size + 1023) / 1024;
        }
        return $"{size * 1024} {ByteUnits[^1]}";
    }
}
