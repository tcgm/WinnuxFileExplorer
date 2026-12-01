using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

// Explorer's contextual ribbon tabs: Search Tools › Search, Compressed Folder Tools › Extract and
// Drive Tools › Manage. Each appears only while it applies.
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Gets whether every selected item is a local archive (Compressed Folder Tools).
    /// </summary>
    /// <summary>
    /// Gets whether every selected item is a local picture (Picture Tools).
    /// </summary>
    public bool SelectionIsPictures =>
        SelectedFiles.Count > 0
        && CurrentLocation.FileSystem.IsLocal()
        && SelectedFiles.All(e => !e.IsDirectory && Services.FileOperations.ImageRotation.IsPicture(e.PathToEntry));

    /// <summary>
    /// Picture Tools' Rotate left / Rotate right (undoable).
    /// </summary>
    public async Task RotateSelectionAsync(bool clockwise)
    {
        string[] paths = SelectedFiles.Select(e => e.PathToEntry).ToArray();
        string[] rotatable = paths.Where(Services.FileOperations.ImageRotation.CanRotate).ToArray();
        if (rotatable.Length < paths.Length)
            ShowError("Only JPEG and PNG pictures can be rotated without losing quality; the others were left as they are.");
        if (rotatable.Length == 0)
            return;

        Services.FileOperations.Undoable.RotateImages op = new(rotatable, clockwise);
        IResult result = await _dialogService.BackgroundDialogAsync("Rotating pictures", op.InvokeAsync);
        ShowIfError(result);
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);
        HardReload();
    }

    /// <summary>
    /// Saves properties edited in the Details pane (undoable). Returns whether they were saved.
    /// </summary>
    public async Task<bool> SaveMediaTagsAsync(string path, IReadOnlyDictionary<string, string> changes)
    {
        Services.FileOperations.Undoable.EditMediaTags op = new(path, changes);
        IResult result = await _dialogService.BackgroundDialogAsync("Saving properties", op.InvokeAsync);
        ShowIfError(result);
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);
        HardReload();
        return result.IsOk;
    }

    /// <summary>
    /// Picture Tools' Slide show: the selected pictures, or (with one selected) every picture
    /// in the folder from that one on. Null when there are none.
    /// </summary>
    public SlideShowList? CreateSlideShow()
    {
        static bool IsPicture(FileSystemEntryViewModel e) =>
            !e.IsDirectory && Services.FileOperations.ImageRotation.IsPicture(e.PathToEntry);

        return SlideShowList.Create(
            FileEntries.Where(IsPicture).Select(e => e.PathToEntry).ToArray(),
            SelectedFiles.Where(IsPicture).Select(e => e.PathToEntry).ToArray()
        );
    }

    /// <summary>
    /// Picture Tools' Set as background.
    /// </summary>
    public void SetSelectionAsBackground()
    {
        if (SelectedFiles.FirstOrDefault() is { } picture)
            ShowIfError(_localFs.LocalShellHandler.SetDesktopBackground(picture.PathToEntry));
    }

    public bool SelectionIsArchive =>
        SelectedFiles.Count > 0 && CurrentLocation.FileSystem.IsLocal() && SelectedFiles.All(e => e.IsArchived);

    /// <summary>
    /// Gets the drive the Drive Tools tab acts on: the drive selected in This PC, or the drive
    /// whose root is the current folder. <see langword="null"/> when neither applies.
    /// </summary>
    public SideBarEntryViewModel? ContextDrive
    {
        get
        {
            if (SelectedFiles.Count == 1 && FindDrive(SelectedFiles[0].PathToEntry) is { } selected)
                return selected;
            return FindDrive(CurrentLocation.Path);
        }
    }

    /// <summary>
    /// Gets whether the Drive Tools tab is shown.
    /// </summary>
    public bool HasContextDrive => ContextDrive is not null;

    private SideBarEntryViewModel? FindDrive(string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        string normalized = LocalPathTools.NormalizePath(path);
        return Drives.FirstOrDefault(d =>
            !d.IsPlaceholder
            && !string.IsNullOrEmpty(d.PathToEntry)
            && LocalPathTools.PathsAreEqualNormalized(LocalPathTools.NormalizePath(d.PathToEntry), normalized)
        );
    }

    // Called when the selection or the location changes.
    private void RaiseContextualTabsChanged()
    {
        this.RaisePropertyChanged(nameof(SelectionIsArchive));
        this.RaisePropertyChanged(nameof(SelectionIsPictures));
        this.RaisePropertyChanged(nameof(ContextDrive));
        this.RaisePropertyChanged(nameof(HasContextDrive));
    }

    public bool CanOptimizeDrive => _localFs.DriveTools?.CanOptimize == true;

    public bool CanCleanupDrive => _localFs.DriveTools?.CanCleanup == true;

    public bool CanFormatDrive => _localFs.DriveTools?.CanFormat == true;

    /// <summary>
    /// Drive Tools › Optimize, Cleanup or Format: hands the drive to the system's tool.
    /// </summary>
    public void RunDriveTool(string tool, nint owner)
    {
        if (ContextDrive is not { } drive || _localFs.DriveTools is not { } tools)
            return;
        string path = drive.PathToEntry;
        ShowIfError(tool switch
        {
            "optimize" => tools.Optimize(path, owner),
            "cleanup" => tools.Cleanup(path, owner),
            _ => tools.Format(path, owner),
        });
    }

    /// <summary>
    /// The navigation pane drive menu's Format...: the system's format tool.
    /// </summary>
    public void FormatDrive(SideBarEntryViewModel drive, nint owner)
    {
        if (_localFs.DriveTools is not { } tools)
        {
            ShowError("Formatting isn't available on this system.");
            return;
        }
        ShowIfError(tools.Format(drive.PathToEntry, owner));
    }

    /// <summary>
    /// The navigation pane drive menu's Properties.
    /// </summary>
    public void ShowDriveProperties(SideBarEntryViewModel drive) => ShowFolderProperties(drive.PathToEntry);

    /// <summary>
    /// The background menu's Properties: the open folder's.
    /// </summary>
    public void ShowCurrentFolderProperties()
    {
        if (CurrentLocation.FileSystem.IsLocal())
            ShowFolderProperties(CurrentLocation.Path);
    }

    private void ShowFolderProperties(string path)
    {
        try
        {
            DirectoryEntryInfo entry = new(new System.IO.DirectoryInfo(path));
            ShowIfError(_localFs.FileProperties.ShowFileProperties(new FileSystemEntryViewModel(_localFs, entry)));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError(ex.Message);
        }
    }

    /// <summary>
    /// Ejects (or, when it can't be ejected, unmounts) the Drive Tools tab's drive.
    /// </summary>
    public void EjectContextDrive()
    {
        if (ContextDrive is not { } drive)
            return;

        if (drive.CanEject)
            EjectDriveCommand.Execute(drive).Subscribe();
        else if (drive.CanUnmount)
            UnmountDriveCommand.Execute(drive).Subscribe();
        else
            ShowError($"\"{drive.Name}\" can't be ejected.");
    }

    /// <summary>
    /// Computer › Map network drive: the platform's dialog; This PC is refreshed to show it.
    /// </summary>
    public void MapNetworkDrive(nint owner)
    {
        if (_localFs.NetworkMounter is not { } mounter)
            return;
        ShowIfError(mounter.MapNetworkDrive(owner));
        HardReload();
    }

    /// <summary>
    /// Computer › Disconnect network drive.
    /// </summary>
    public void DisconnectNetworkDrive(nint owner)
    {
        if (_localFs.NetworkMounter is not { } mounter)
            return;
        ShowIfError(mounter.DisconnectNetworkDrive(owner));
        HardReload();
    }

    /// <summary>
    /// Computer › Connect to server: asks for an address (smb://, sftp://, ftp://, dav://...)
    /// and opens it as if typed in the address bar.
    /// </summary>
    public async Task ConnectToServerAsync()
    {
        string? address = await _dialogService.InputDialogAsync(
            "Connect to server",
            "Server address (for example smb://server/share, sftp://user@host or ftp://host):",
            secret: false
        );
        if (string.IsNullOrWhiteSpace(address))
            return;
        if (!Services.Shell.NetworkUri.IsNetwork(address))
        {
            ShowError($"\"{address.Trim()}\" isn't a server address. Start it with smb://, sftp://, ftp:// or dav://.");
            return;
        }
        await SetNewLocationAsync(address.Trim());
    }

    /// <summary>
    /// Search Tools › Open file location: leaves the search for the folder holding the selected
    /// result, with the result selected.
    /// </summary>
    public async Task OpenFileLocationAsync()
    {
        if (SelectedFiles.FirstOrDefault() is not { } entry)
            return;

        string parent = CurrentLocation.PathTools().GetParentDir(entry.PathToEntry);
        if (string.IsNullOrEmpty(parent))
            return;

        await SetNewLocationAsync(parent);
        await WaitForHardReloadAsync();
        if (FileEntries.FirstOrDefault(e => e.Name == entry.Name) is { } inFolder)
        {
            SelectedFiles.Clear();
            SelectedFiles.Add(inFolder);
        }
    }

    /// <summary>
    /// A quick destination of Compressed Folder Tools › Extract To.
    /// </summary>
    public sealed record ExtractDestination(string Name, string Path);

    /// <summary>
    /// Gets the user folders offered under Extract To, as in Explorer's gallery.
    /// </summary>
    public IReadOnlyList<ExtractDestination> ExtractDestinations
    {
        get
        {
            (string Name, Environment.SpecialFolder Folder)[] folders =
            [
                ("Desktop", Environment.SpecialFolder.DesktopDirectory),
                ("Documents", Environment.SpecialFolder.MyDocuments),
                ("Music", Environment.SpecialFolder.MyMusic),
                ("Pictures", Environment.SpecialFolder.MyPictures),
                ("Videos", Environment.SpecialFolder.MyVideos),
            ];
            List<ExtractDestination> result = folders
                .Select(f => new ExtractDestination(f.Name, Environment.GetFolderPath(f.Folder)))
                .ToList();
            result.Insert(1, new ExtractDestination("Downloads", KnownFolders.Downloads));
            return result.Where(d => !string.IsNullOrEmpty(d.Path) && Directory.Exists(d.Path)).ToList();
        }
    }

    /// <summary>
    /// Extracts each selected archive into a folder named after it inside
    /// <paramref name="destinationDir"/> (Extract To). Existing files are never replaced.
    /// </summary>
    public async Task ExtractSelectionToAsync(string destinationDir)
    {
        IFileSystem fs = CurrentLocation.FileSystem;
        if (!fs.IsLocal())
            return;

        foreach (FileSystemEntryViewModel archive in SelectedFiles.Where(e => e.IsArchived).ToArray())
        {
            string target = Path.Combine(destinationDir, fs.ArchiveManager.ExtractFolderName(archive.PathToEntry));
            ExtractArchive op = new(
                fs.BinInteraction,
                target,
                (r, ct) => fs.ArchiveManager.ExtractArchiveToAsync(archive.PathToEntry, target, r, ct)
            );
            IResult result = await _dialogService.BackgroundDialogAsync<IResult>($"Extracting \"{archive.Name}\"", op.InvokeAsync);
            ShowIfError(result);
            if (result.IsOk && op.Created.Count > 0)
                _undoRedoHistory.AddNewNode(op);
        }
        HardReload();
    }
}
