using System;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.PackageInstaller;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.Services.VersionControl;

namespace FileSurfer.Core.Models;

/// <summary>
/// Represents a generic file system and provides its functionality
/// </summary>
public interface IFileSystem : IDisposable
{
    /// <summary>
    /// Gets the provider used to retrieve file information.
    /// </summary>
    public IFileInfoProvider FileInfoProvider { get; }

    /// <summary>
    /// Gets the provider used to resolve file, drive, and directory icons.
    /// </summary>
    public IIconProvider IconProvider { get; }

    /// <summary>
    /// Gets the service used to manage archive operations.
    /// </summary>
    public IArchiveManager ArchiveManager { get; }

    /// <summary>
    /// Gets the service used for file I/O operations.
    /// </summary>
    public IFileIoHandler FileIoHandler { get; }

    /// <summary>
    /// Gets the service used to interact with the recycle bin or trash.
    /// </summary>
    public IBinInteraction BinInteraction { get; }

    /// <summary>
    /// Gets the service used to read file and directory properties.
    /// </summary>
    public IFileProperties FileProperties { get; }

    /// <summary>
    /// Gets the shell integration handler for this file system.
    /// </summary>
    public IShellHandler ShellHandler { get; }

    /// <summary>
    /// Gets the version control integration for this file system.
    /// </summary>
    public IGitIntegration GitIntegration { get; }

    /// <summary>
    /// Determines whether the file system is ready for use.
    /// </summary>
    /// <returns><see langword="true"/> when the file system is ready; otherwise, <see langword="false"/>.</returns>
    public bool IsReady();

    /// <summary>
    /// Determines whether this file system is local.
    /// </summary>
    /// <returns><see langword="true"/> when this file system is local; otherwise, <see langword="false"/>.</returns>
    public bool IsLocal();

    /// <summary>
    /// Determines whether the specified file system is the same instance as this one.
    /// </summary>
    /// <param name="fileSystem">The file system instance to compare with this instance.</param>
    /// <returns><see langword="true"/> when both references point to the same instance; otherwise, <see langword="false"/>.</returns>
    public bool IsSame(IFileSystem? fileSystem) => ReferenceEquals(this, fileSystem);

    /// <summary>
    /// Gets a label that identifies this file system.
    /// </summary>
    /// <returns>The file system label.</returns>
    public string GetLabel();
}

/// <summary>
/// Represents a local file system with more specialized versions of <see cref="IFileSystem"/>'s models
/// </summary>
public sealed class LocalFileSystem : IFileSystem
{
    private const string Label = "local";

    IFileInfoProvider IFileSystem.FileInfoProvider => LocalFileInfoProvider;
    IShellHandler IFileSystem.ShellHandler => LocalShellHandler;

    /// <summary>
    /// Gets the local file information provider used by this file system.
    /// </summary>
    public required ILocalFileInfoProvider LocalFileInfoProvider { get; init; }

    /// <summary>
    /// Gets the local shell integration handler.
    /// </summary>
    public required ILocalShellHandler LocalShellHandler { get; init; }

    public required IIconProvider IconProvider { get; init; }

    public required IArchiveManager ArchiveManager { get; init; }

    public required IFileIoHandler FileIoHandler { get; init; }

    public required IBinInteraction BinInteraction { get; init; }

    public required IFileProperties FileProperties { get; init; }

    public required IGitIntegration GitIntegration { get; init; }

    /// <summary>
    /// Gets the optional package installer for this file system, or <see langword="null"/> when
    /// archive installation is not supported on the current platform.
    /// </summary>
    public IPackageInstaller? PackageInstaller { get; init; }

    /// <summary>
    /// Gets the live volume backend (udisks2 on Linux), if the platform has one; otherwise the
    /// drive list comes from <see cref="ILocalFileInfoProvider"/>.
    /// </summary>
    public IVolumeManager? VolumeManager { get; init; }

    /// <summary>
    /// Gets the platform's New-menu templates (XDG Templates folder, Windows ShellNew), if any.
    /// </summary>
    public ITemplateProvider? TemplateProvider { get; init; }

    /// <summary>
    /// Gets how failed operations are retried with administrator rights, if the platform can.
    /// </summary>
    public Services.Shell.IElevation? Elevation { get; init; }

    /// <summary>
    /// Gets how network locations typed in the address bar are mounted, if the platform can.
    /// </summary>
    public Services.Shell.INetworkMounter? NetworkMounter { get; init; }

    /// <summary>
    /// Discovers computers and shares for the Network folder; null where not supported.
    /// </summary>
    public Services.Shell.INetworkBrowser? NetworkBrowser { get; init; }

    /// <summary>
    /// Gets the system's file index, so searches show results at once; null where none.
    /// </summary>
    public Services.Shell.ISearchIndex? SearchIndex { get; init; }

    /// <summary>
    /// Gets the right-click entries other programs add (shell extensions, file manager actions,
    /// Wine programs); null where none are read.
    /// </summary>
    public Services.Shell.IShellMenuProvider? ShellMenuProvider { get; init; }

    /// <summary>
    /// Gets the system's document previewers for the preview pane (Windows preview handlers),
    /// if any.
    /// </summary>
    public Services.Shell.IShellPreviews? ShellPreviews { get; init; }

    /// <summary>
    /// Gets Drive Tools' Optimize / Cleanup / Format (the system's own tools), if any.
    /// </summary>
    public Services.Shell.IDriveTools? DriveTools { get; init; }

    /// <summary>
    /// Gets how View › Hide selected items hides items, if the platform can.
    /// </summary>
    public Services.Shell.IHiddenItems? HiddenItems { get; init; }

    public bool IsReady() => true;

    public bool IsLocal() => true;

    public string GetLabel() => Label;

    public void Dispose()
    {
        IconProvider.Dispose();
        BinInteraction.Dispose();
        VolumeManager?.Dispose();
        GitIntegration.Dispose();
    }
}
