using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Models.Sftp;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileInformation;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.Services.VersionControl;
using FileSurfer.Core.Views;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class LoadOperation
    {
        public bool IsSoft { get; }
        public Task LoadTask { get; }

        public bool IsCompleted => LoadTask.IsCompleted;

        private LoadOperation(bool isSoft, Task loadTask)
        {
            IsSoft = isSoft;
            LoadTask = loadTask;
        }

        public static LoadOperation Soft(Task task) => new(true, task);

        public static LoadOperation Hard(Task task) => new(false, task);

        public LoadOperation ChainHardOp(Func<Task> taskFunc) =>
            new(
                false,
                LoadTask
                    .ContinueWith(
                        _ => taskFunc(),
                        TaskScheduler.FromCurrentSynchronizationContext()
                    )
                    .Unwrap()
            );
    }

    private LoadOperation _loadOp = LoadOperation.Soft(Task.CompletedTask);

    private void SoftReload()
    {
        if (_loadOp.IsCompleted)
            _loadOp = LoadOperation.Soft(ExecuteReloadAsync(false));
    }

    private void HardReload()
    {
        if (_loadOp.IsCompleted)
            _loadOp = LoadOperation.Hard(ExecuteReloadAsync(true));
        else if (_loadOp.IsSoft)
            _loadOp = _loadOp.ChainHardOp(() => ExecuteReloadAsync(true));
    }

    private async Task WaitForHardReloadAsync()
    {
        HardReload();
        await _loadOp.LoadTask;
    }

    private async Task ExecuteReloadAsync(bool forceHardReload)
    {
        try
        {
            await ReloadAsync(forceHardReload);
        }
        catch (Exception ex)
        {
            // The reload task is stored, not awaited by anyone: without this a failure would
            // leave a half-loaded list behind without a trace.
            Console.Error.WriteLine($"Reload failed: {ex}");
            ShowError($"The folder couldn't be refreshed: {ex.Message}");
        }
    }

    private async Task ReloadAsync(bool forceHardReload)
    {
        if (Searching)
            return;

        // Sorting changes (header clicks, View tab, settings) all end in a hard reload; keep the
        // header and menu sort arrows in step.
        if (forceHardReload)
            this.RaisePropertyChanged(nameof(SortInfo));

        IResult result = await UpdateEntriesAsync(forceHardReload);
        ShowIfError(result);
        if (!result.IsOk)
            return;

        await CheckVersionControlAsync(CurrentLocation);
        CurrentInfoMessage = FileEntries.Count > 0 ? null : EmptyDirMessage;
        _lastRefreshedUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Shows an error message to the user (for failures in window-level actions).
    /// </summary>
    public void ReportError(string message) => ShowError(message);

    private void ShowError(string? errorMessage)
    {
        if (!string.IsNullOrWhiteSpace(errorMessage))
            _dialogService.InfoDialog("Unexpected error", errorMessage);
    }

    private void ShowInfo(string? infoMessage)
    {
        if (!string.IsNullOrWhiteSpace(infoMessage))
            _dialogService.InfoDialog("Info dialog", infoMessage);
    }

    private void ShowIfError(IResult result)
    {
        if (!result.IsOk)
            foreach (string errorMessage in result.Errors)
                ShowError(errorMessage);
    }

    private async Task OpenEntryAsync(FileSystemEntryViewModel entry)
    {
        IFileSystem fs = CurrentLocation.FileSystem;
        if (fs is RecycleBinFileSystem)
            return; // deleted items aren't opened or browsed; restore them first

        if (entry.FileSystemEntry is DirectoryEntry)
            await SetNewLocationAsync(entry.PathToEntry);
        else if (fs is ZipFileSystem)
        {
            // A file in a compressed folder opens from a temporary copy, as in Explorer.
            ValueResult<string> copy = ZipFileSystem.ExtractForOpening(entry.PathToEntry);
            ShowIfError(copy);
            if (copy.IsOk)
                await OpenLocalFileAsync(copy.Value);
        }
        else if (fs.IsLocal() && ZipFileSystem.IsBrowsableArchive(entry.PathToEntry))
            await SetNewLocationAsync(entry.PathToEntry); // a .zip opens like a folder
        else if (fs.FileInfoProvider.IsLinkedToDirectory(entry.PathToEntry, out string? dir))
            await SetNewLocationAsync(dir);
        else if (fs.IsLocal())
            await OpenLocalFileAsync(entry.PathToEntry);
    }

    /// <summary>
    /// Opens a local file with its default app. Programs and scripts that run when opened (as
    /// an .exe or .bat does in Explorer) are run; other executable files ask whether to run them
    /// or open them.
    /// </summary>
    private async Task OpenLocalFileAsync(string filePath)
    {
        ILocalShellHandler shell = _localFs.LocalShellHandler;
        if (shell.RunsOnOpen(filePath))
        {
            ShowIfError(shell.RunProgram(filePath));
            return;
        }
        if (!shell.IsRunnableProgram(filePath))
        {
            ShowIfError(shell.OpenFile(filePath));
            return;
        }

        string name = LocalPathTools.GetFileName(filePath);
        bool? run = await _dialogService.ChoiceDialogAsync(
            "Run or open?",
            $"\"{name}\" is a program.\n\nDo you want to run it, or open it with its default app?",
            "Run",
            "Open"
        );
        if (run is null)
            return;

        ShowIfError(run.Value ? shell.RunProgram(filePath) : shell.OpenFile(filePath));
    }

    private async Task OpenSideBarEntryAsync(SideBarEntryViewModel entry)
    {
        // An unmounted volume (e.g. a USB stick): mount it first, like opening a drive in Explorer.
        if (entry.Volume is { IsMounted: false } volume && _localFs.VolumeManager is { } volumes)
        {
            ValueResult<string> mounted = await volumes.MountAsync(volume);
            ShowIfError(mounted);
            if (mounted.IsOk)
                await SetLocationAsync(_localFs.GetLocation(mounted.Value));
            return;
        }

        if (entry.IsDirectory)
            await SetLocationAsync(_localFs.GetLocation(entry.PathToEntry));
        else if (
            _localFs.LocalFileInfoProvider.IsLinkedToDirectory(entry.PathToEntry, out string? dir)
        )
            await SetLocationAsync(_localFs.GetLocation(dir));
        else
            await OpenLocalFileAsync(entry.PathToEntry);
    }

    /// <summary>
    /// Gets the local folder that dropped items would go into when dropped on the file list's
    /// background (the current folder), or <see langword="null"/> when it isn't a local folder.
    /// </summary>
    public string? CurrentDropFolder => CurrentLocation.FileSystem.IsLocal() ? CurrentLocation.Path : null;

    /// <summary>
    /// Copies or moves dropped local items into <paramref name="destinationDir"/> (drag and drop).
    /// Items dropped onto themselves, into their own subfolders, or moved into the folder they
    /// are already in are skipped. Undoable, and never overwrites (like copy/paste).
    /// </summary>
    public async Task DropPathsAsync(IReadOnlyList<string> sourcePaths, string destinationDir, bool move)
    {
        string dest = LocalPathTools.NormalizePath(destinationDir);
        List<IFileSystemEntry> entries = new();
        foreach (string raw in sourcePaths)
        {
            string path = LocalPathTools.NormalizePath(raw);
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path))
                continue;
            if (LocalPathTools.PathsAreEqualNormalized(path, dest))
                continue; // onto itself
            if (isDir && IsSameOrInside(dest, path))
                continue; // into its own subfolder
            if (move && LocalPathTools.PathsAreEqualNormalized(LocalPathTools.GetParentDir(path), dest))
                continue; // already there

            entries.Add(
                isDir
                    ? new DirectoryEntry(path, LocalPathTools.Instance)
                    : new FileEntry(path, LocalPathTools.Instance)
            );
        }
        if (entries.Count == 0)
            return;

        IFileSystemEntry[] items = entries.ToArray();
        IUndoableFileOperation op = move
            ? new MoveFilesTo(_localFs.LocalFileInfoProvider, _localFs.FileIoHandler, items, dest, Conflicts(), _localFs.BinInteraction)
            : new CopyFilesTo(_localFs.LocalFileInfoProvider, _localFs.FileIoHandler, items, dest, Conflicts(), _localFs.BinInteraction);

        IResult result = await _dialogService.BackgroundDialogAsync(
            move ? "Moving files" : "Copying files",
            op.InvokeAsync
        );
        if (
            !result.IsOk
            && await RetryElevatedAsync(
                result,
                $"{(move ? "move" : "copy")} {Quoted(items)} to \"{dest}\"",
                new ElevatedOperation(move ? ElevatedKind.Move : ElevatedKind.Copy, items.Select(i => i.PathToEntry).ToArray(), dest)
            )
        )
            return;
        ShowIfError(result);
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);

        HardReload();
    }

    private async Task ReleaseDriveAsync(SideBarEntryViewModel entry, bool eject)
    {
        if (entry.Volume is not { } volume || _localFs.VolumeManager is not { } volumes)
            return;

        // Leave the volume first: an open folder on it keeps it busy.
        if (
            volume.MountPoint is { } mount
            && CurrentLocation.FileSystem.IsLocal()
            && IsSameOrInside(CurrentLocation.Path, mount)
        )
            await SetLocationAsync(
                _localFs.GetLocation(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            );

        ShowIfError(eject ? await volumes.EjectAsync(volume) : await volumes.UnmountAsync(volume));
    }

    private static bool IsSameOrInside(string path, string dir)
    {
        string normalizedDir = LocalPathTools.NormalizePath(dir);
        string normalizedPath = LocalPathTools.NormalizePath(path);
        return LocalPathTools.PathsAreEqualNormalized(normalizedPath, normalizedDir)
            || normalizedPath.StartsWith(
                normalizedDir.TrimEnd(LocalPathTools.DirSeparator) + LocalPathTools.DirSeparator,
                LocalPathTools.Comparison
            );
    }

    private async Task OpenSftpConnectionAsync(SftpConnectionViewModel connectionVm)
    {
        SftpConnection connection = connectionVm.SftpConnection;

        if (connectionVm.FileSystem is not null)
        {
            string initialDir =
                connection.InitialDirectory ?? connectionVm.FileSystem.FileInfoProvider.GetRoot();
            await SetLocationAsync(new Location(connectionVm.FileSystem, initialDir));
            return;
        }
        ValueResult<SftpFileSystem> result = await SftpFsFactory.TryConnectAsync(connection);
        ShowIfError(result);
        if (!result.IsOk)
            return;

        SftpFileSystem fs = result.Value;
        connectionVm.FileSystem = fs;

        if (string.IsNullOrWhiteSpace(connection.InitialDirectory))
            await SetLocationAsync(new Location(fs, fs.FileInfoProvider.GetRoot()));
        else
            await SetLocationAsync(new Location(fs, connection.InitialDirectory));
    }

    private Task CloseSftpConnection(SftpConnectionViewModel connectionVm)
    {
        if (connectionVm.FileSystem is null)
        {
            ShowError("Connection is not active.");
            return Task.CompletedTask;
        }

        SftpFileSystem remoteFs = connectionVm.FileSystem;
        remoteFs.Dispose();
        connectionVm.FileSystem = null;

        if (ReferenceEquals(remoteFs, CurrentLocation.FileSystem))
            return SetLocationAsync(
                new Location(_localFs, _localFs.LocalFileInfoProvider.GetRoot())
            );

        return Task.CompletedTask;
    }

    private void OpenAs(FileSystemEntryViewModel entry)
    {
        if (!entry.IsDirectory)
            ShowIfError(
                CurrentLocation.FileSystem.FileProperties.ShowOpenAsDialog(entry.FileSystemEntry)
            );
    }

    private async Task OpenEntries()
    {
        IFileSystem fs = CurrentLocation.FileSystem;
        FileSystemEntryViewModel[] entries = SelectedFiles.ConvertToArray();

        if (!fs.IsLocal() || entries.Length == 0)
            return;

        foreach (FileSystemEntryViewModel e in entries)
            if (e.IsDirectory || fs.FileInfoProvider.IsLinkedToDirectory(e.PathToEntry, out _))
                return;

        foreach (FileSystemEntryViewModel entry in entries)
            await OpenLocalFileAsync(entry.PathToEntry);
    }

    private void OpenInNotepad()
    {
        IFileSystem fs = CurrentLocation.FileSystem;
        if (!fs.IsLocal())
            return;

        foreach (FileSystemEntryViewModel e in SelectedFiles)
            if (!e.IsDirectory)
                ShowIfError(_localFs.LocalShellHandler.OpenInNotepad(e.PathToEntry));
    }

    private void ToggleRibbonMode()
    {
        IsRibbonTabbed = !IsRibbonTabbed;
        FileSurferSettings.RibbonMode = IsRibbonTabbed ? RibbonMode.Tabbed : RibbonMode.Grouped;
    }

    private void ToggleRibbonMinimized()
    {
        if (!IsRibbonTabbed)
        {
            IsRibbonTabbed = true;
            FileSurferSettings.RibbonMode = RibbonMode.Tabbed;
            IsRibbonMinimized = false;
        }
        else
            IsRibbonMinimized = !IsRibbonMinimized;
        FileSurferSettings.RibbonMinimized = IsRibbonMinimized;
    }

    private void ToggleHiddenItems()
    {
        FileSurferSettings.ShowHiddenFiles = !FileSurferSettings.ShowHiddenFiles;
        ShowHiddenFiles = FileSurferSettings.ShowHiddenFiles;
        HardReload();
    }

    private void ToggleExtensions()
    {
        FileSurferSettings.ShowExtensions = !FileSurferSettings.ShowExtensions;
        ShowExtensions = FileSurferSettings.ShowExtensions;
        HardReload();
    }

    private void ToggleItemCheckboxes()
    {
        FileSurferSettings.ShowItemCheckboxes = !FileSurferSettings.ShowItemCheckboxes;
        ShowItemCheckboxes = FileSurferSettings.ShowItemCheckboxes;
    }


    // Explorer's Hide selected items toggles: when everything selected is hidden it shows them
    // again, otherwise it hides them all.
    private void HideSelectedItems()
    {
        if (_localFs.HiddenItems is not { } hiddenItems || SelectedFiles.Count == 0)
            return;
        string[] paths = SelectedFiles.Select(e => e.PathToEntry).ToArray();
        bool allHidden = SelectedFiles.All(e => _localFs.LocalFileInfoProvider.IsHidden(e.PathToEntry, e.IsDirectory));
        ShowIfError(hiddenItems.SetHidden(paths, hidden: !allHidden));
        SelectNone();
        HardReload();
    }

    /// <summary>
    /// Home › Move to / Copy to: moves or copies the selection into <paramref name="destPath"/>
    /// (chosen from the dropdown or with "Choose location..."). Null does nothing (a click on
    /// the button itself just opens the dropdown).
    /// </summary>
    public async Task TransferSelectionToAsync(string? destPath, bool move)
    {
        if (string.IsNullOrWhiteSpace(destPath) || SelectedFiles.Count == 0 || !CurrentLocation.FileSystem.IsLocal())
            return;

        IFileSystem fs = CurrentLocation.FileSystem;
        IFileSystemEntry[] entries = SelectedFiles.ConvertToArray(e => e.FileSystemEntry);
        IUndoableFileOperation op = move
            ? new MoveFilesTo(fs.FileInfoProvider, fs.FileIoHandler, entries, destPath, Conflicts(), fs.BinInteraction)
            : new CopyFilesTo(fs.FileInfoProvider, fs.FileIoHandler, entries, destPath, Conflicts(), fs.BinInteraction);

        IResult result = await _dialogService.BackgroundDialogAsync(move ? "Moving files" : "Copying files", op.InvokeAsync);
        ShowIfError(result);
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);

        HardReload();
    }

    /// <summary>
    /// The Move to / Copy to dropdown's places, as in Explorer: recently visited folders (most
    /// recent first, not the current one), then the user folders.
    /// </summary>
    public IReadOnlyList<(string Name, string Path)> OrganizeDestinations()
    {
        List<(string, string)> places = [];
        HashSet<string> seen = new(StringComparer.Ordinal) { CurrentLocation.Path };
        foreach (string path in RecentLocalPaths.Take(10))
            if (places.Count < 5 && Directory.Exists(path) && seen.Add(path))
                places.Add((LocalPathTools.GetFileName(path) is { Length: > 0 } name ? name : path, path));

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string folder in _localFs.LocalFileInfoProvider.GetSpecialFolders())
            if (!string.IsNullOrEmpty(folder) && folder != home && Directory.Exists(folder) && seen.Add(folder))
                places.Add((LocalPathTools.GetFileName(folder), folder));
        return places;
    }

    // Explorer's Replace or Skip Files / Confirm Folder Replace, one per operation.
    private DialogConflictResolver Conflicts() => new(_dialogService);

    private Task GoHomeAsync() =>
        SetNewLocationAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private Task GoUpAsync()
    {
        Location current = CurrentLocation;
        IPathTools pathTools = current.PathTools();

        string parent = pathTools.GetParentDir(pathTools.NormalizePath(current.Path));

        if (!string.IsNullOrWhiteSpace(parent))
            return SetNewLocationAsync(parent);

        // Up from a drive's root ("C:\", "/") goes to This PC, as in Explorer.
        if (current.FileSystem.IsLocal())
            return OpenThisPcAsync();

        return Task.CompletedTask;
    }

    private void AddToQuickAccess(FileSystemEntryViewModel? entry)
    {
        Location current = CurrentLocation;
        if (!current.FileSystem.IsLocal())
        {
            ShowError("Cannot add remote directories to Quick Access.");
            return;
        }

        IFileSystemEntry fsEntry =
            entry?.FileSystemEntry ?? new DirectoryEntry(current.Path, LocalPathTools.Instance);

        QuickAccess.Add(new SideBarEntryViewModel(_localFs, fsEntry));
    }

    private void PinSelectionToQuickAccess()
    {
        if (SelectedFiles.Count == 0)
        {
            AddToQuickAccess(null);
            return;
        }

        foreach (FileSystemEntryViewModel entry in SelectedFiles.ToArray())
            AddToQuickAccess(entry);
    }

    private async Task<IResult> UpdateEntriesAsync(bool forceHardReload)
    {
        Location current = CurrentLocation;

        if (!forceHardReload && !await CompareSetLastWriteTimeAsync(current))
            return SimpleResult.Ok();

        ValueResult<DirectoryContents> contentsR =
            await current.FileSystem.FileInfoProvider.GetPathEntriesAsync(
                CurrentLocation.Path,
                FileSurferSettings.ShowHiddenFiles,
                FileSurferSettings.ShowProtectedFiles,
                CancellationToken.None
            );
        if (!contentsR.IsOk)
            return contentsR;

        LoadDirEntries(CurrentLocation, contentsR.Value);
        return SimpleResult.Ok();
    }

    private void LoadDirEntries(Location location, DirectoryContents contents)
    {
        IFileSystem fs = location.FileSystem;

        Dictionary<string, FileSystemEntryViewModel>? previous = null;
        if (_reuseUnchangedEntries)
        {
            previous = new Dictionary<string, FileSystemEntryViewModel>(FileEntries.Count);
            foreach (FileSystemEntryViewModel vm in FileEntries)
                previous.TryAdd(vm.PathToEntry, vm);
        }
        else
        {
            // Every current entry is being replaced: drop their queued icon/thumbnail loads.
            IconLoadScheduler.Shared.CancelPending();
        }
        _reuseUnchangedEntries = false;

        FileSystemEntryViewModel[] dirs = contents.Dirs.ConvertToArray(entry =>
            Reusable(previous, entry.PathToEntry, true, entry.LastModified, null)
            ?? new FileSystemEntryViewModel(fs, entry)
        );
        FileSystemEntryViewModel[] files = contents.Files.ConvertToArray(entry =>
            Reusable(previous, entry.PathToEntry, false, entry.LastModified, entry.SizeB)
            ?? new FileSystemEntryViewModel(fs, entry)
        );
        if (fs is RecycleBinFileSystem bin)
            foreach (FileSystemEntryViewModel item in dirs.Concat(files))
                item.OriginalLocation = bin.Find(item.PathToEntry)?.OriginalPath is { } original
                    ? Path.GetDirectoryName(original)
                    : null;
        if (fs is QuickAccessFileSystem)
            foreach (FileSystemEntryViewModel dir in dirs)
                dir.IsPinned = _session.QuickAccess.Any(q => LocalPathTools.PathsAreEqual(q.PathToEntry, dir.PathToEntry));

        if (fs.IsLocal())
            foreach (FileSystemEntryViewModel file in files)
                if (file.Media is null && MediaColumnReader.TryGetCached(file.PathToEntry, file.LastModTime, out MediaInfo media))
                    file.Media = media;
        AddEntries(dirs, files);
        StartMediaDetails();
    }

    private CancellationTokenSource? _mediaLoad;

    // The Dimensions and Length columns, or sorting by them, need details read from the files.
    private bool MediaDetailsWanted =>
        ColumnWidths.ShowDimensions
        || ColumnWidths.ShowLength
        || FileSurferSettings.SortingMode is SortBy.Dimensions or SortBy.Length;

    /// <summary>
    /// Reads dimensions and lengths for the listed files in the background (as Explorer fills
    /// those columns in after the listing appears), then re-sorts if sorted by them.
    /// </summary>
    private void StartMediaDetails()
    {
        _mediaLoad?.Cancel();
        _mediaLoad = null;
        if (!MediaDetailsWanted || _currentLocation?.FileSystem is not { } fs || !fs.IsLocal())
            return;

        FileSystemEntryViewModel[] pending = FileEntries
            .Where(e => !e.IsDirectory && e.Media is null && MediaColumnReader.MayHaveDetails(e.PathToEntry))
            .ToArray();
        if (pending.Length == 0)
            return;

        CancellationTokenSource load = new();
        _mediaLoad = load;
        CancellationToken token = load.Token;
        _ = Task.Run(
            () =>
            {
                foreach (FileSystemEntryViewModel entry in pending)
                {
                    if (token.IsCancellationRequested)
                        return;
                    MediaInfo info = MediaColumnReader.Read(entry.PathToEntry, entry.LastModTime);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => entry.Media = info, Avalonia.Threading.DispatcherPriority.Background);
                }
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (!token.IsCancellationRequested && FileSurferSettings.SortingMode is SortBy.Dimensions or SortBy.Length)
                            ResortEntries();
                    },
                    Avalonia.Threading.DispatcherPriority.Background
                );
            },
            token
        );
    }

    // Sorts the listed entries again (after details used by the sort were read).
    private void ResortEntries()
    {
        if (Searching)
            return;
        FileSystemEntryViewModel[] all = [.. FileEntries];
        AddEntries([.. all.Where(e => e.IsDirectory)], [.. all.Where(e => !e.IsDirectory)]);
    }

    private static FileSystemEntryViewModel? Reusable(
        Dictionary<string, FileSystemEntryViewModel>? previous,
        string path,
        bool isDirectory,
        DateTime lastModified,
        long? sizeB
    ) =>
        previous is not null
        && previous.TryGetValue(path, out FileSystemEntryViewModel? vm)
        && vm.IsDirectory == isDirectory
        && vm.LastModTime == lastModified
        && vm.SizeB == sizeB
            ? vm
            : null;

    private void AddEntries(FileSystemEntryViewModel[] dirs, FileSystemEntryViewModel[] files)
    {
        StartupTrace.MarkFirstListing();
        SortBy sortBy = FileSurferSettings.SortingMode;
        bool sortReversed = FileSurferSettings.SortReversed;

        // Quick access keeps its own order, as in Explorer: pinned then frequent folders, and
        // recent files newest first.
        if (_currentLocation?.FileSystem is QuickAccessFileSystem)
        {
            FileEntries.ReplaceAll([.. dirs, .. files]);
            return;
        }

        SortInPlace(files, sortBy);
        SortInPlace(dirs, sortBy);

        HashSet<string>? selectedPaths = null;
        if (SelectedFiles.Count > 0)
            selectedPaths = SelectedFiles.Select(entry => entry.Name).ToHashSet();

        // Folders first, then files; one Reset for the whole list.
        List<FileSystemEntryViewModel> ordered = new(dirs.Length + files.Length);
        if (!sortReversed || sortBy is SortBy.Type or SortBy.Size)
            ordered.AddRange(dirs);
        else
            for (int i = dirs.Length - 1; i >= 0; i--)
                ordered.Add(dirs[i]);

        if (!sortReversed)
            ordered.AddRange(files);
        else
            for (int i = files.Length - 1; i >= 0; i--)
                ordered.Add(files[i]);
        FileEntries.ReplaceAll(ordered);

        if (selectedPaths is null)
            return;

        foreach (FileSystemEntryViewModel entry in FileEntries)
            if (selectedPaths.Contains(entry.Name))
                SelectedFiles.Add(entry);
    }

    private static void SortInPlace(FileSystemEntryViewModel[] entries, SortBy sortBy)
    {
        Comparison<FileSystemEntryViewModel>[] comparisons =
        [
            (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            (a, b) => DateTime.Compare(a.LastModTime, b.LastModTime),
            (a, b) => string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase),
            (a, b) => (a.SizeB ?? 0).CompareTo(b.SizeB ?? 0),
            (a, b) => string.Compare(a.OriginalLocation, b.OriginalLocation, StringComparison.OrdinalIgnoreCase),
            (a, b) => Nullable.Compare(a.CreatedTime, b.CreatedTime),
            (a, b) => (a.Media?.Pixels ?? 0).CompareTo(b.Media?.Pixels ?? 0),
            (a, b) => (a.Media?.Length ?? TimeSpan.Zero).CompareTo(b.Media?.Length ?? TimeSpan.Zero),
        ];
        Array.Sort(entries, Comparison);
        return;

        int Comparison(FileSystemEntryViewModel a, FileSystemEntryViewModel b)
        {
            Comparison<FileSystemEntryViewModel> preferred = comparisons[(int)sortBy];
            int compVal;
            if ((compVal = preferred(a, b)) != 0)
                return compVal;

            foreach (Comparison<FileSystemEntryViewModel> comp in comparisons)
                if ((compVal = comp(a, b)) != 0)
                    return compVal;

            return 0;
        }
    }

    private async Task CheckVersionControlAsync(Location location)
    {
        // This PC is virtual: probing its path for a repository would resolve it relative to the
        // working directory.
        IsVersionControlled =
            FileSurferSettings.GitIntegration
            && location.FileSystem is not ThisPcFileSystem and not RecycleBinFileSystem and not QuickAccessFileSystem
            && location.FileSystem.GitIntegration.InitIfGitRepository(location.Path);

        if (IsVersionControlled)
        {
            LoadBranches(location);
            LoadRepoStateInfo(location);
            await SetGitStatusesAsync(location);
        }
    }

    private async Task SetGitStatusesAsync(Location location)
    {
        FileSystemEntryViewModel[] entries = FileEntries.ConvertToArray();
        GitStatus[] statuses = await Task.Run(() =>
            entries.ConvertToArray(e => GetGitStatus(e, location.FileSystem))
        );
        for (int i = 0; i < statuses.Length; i++)
            entries[i].UpdateGitStatus(statuses[i]);
    }

    private GitStatus GetGitStatus(FileSystemEntryViewModel entry, IFileSystem fileSystem) =>
        IsVersionControlled
            ? fileSystem.GitIntegration.GetStatus(entry.PathToEntry)
            : GitStatus.NotVersionControlled;

    private void LoadBranches(Location location)
    {
        string currentBranch = location.FileSystem.GitIntegration.GetCurrentBranchName();
        string[] branches = location.FileSystem.GitIntegration.GetBranches();

        if (
            string.Equals(CurrentBranch, currentBranch, StringComparison.Ordinal)
            && Branches.EqualsUnordered(branches)
        )
            return;

        Branches.Clear();
        foreach (string branch in branches)
        {
            Branches.Add(branch);

            if (string.Equals(currentBranch, branch, StringComparison.Ordinal)) // References must match
                currentBranch = branch;
        }

        SetCurrentBranchSilent(currentBranch);
    }

    private void LoadRepoStateInfo(Location location) =>
        RepoStateInfo = location.FileSystem.GitIntegration.GetRepositoryState() is RepoDetails info
            ? new RepoStateInfo(
                info.CommitsToPull.ToString(NumberFormatInfo.InvariantInfo),
                info.CommitsToPush.ToString(NumberFormatInfo.InvariantInfo)
            )
            : new RepoStateInfo(NoRemoteMark, NoRemoteMark);

    private async Task<ValueResult<DirectoryContents>> GetEntriesAsync(Location location)
    {
        if (!await location.ExistsAsync())
            return ValueResult<DirectoryContents>.Error(
                $"Location {location.FileSystem.GetLabel()}:{location.Path} does not exist."
            );

        return await location.FileSystem.FileInfoProvider.GetPathEntriesAsync(
            location.Path,
            FileSurferSettings.ShowHiddenFiles,
            FileSurferSettings.ShowProtectedFiles,
            CancellationToken.None
        );
    }

    private async Task<IResult> SetLocationInternalAsync(Location location)
    {
        if (!location.FileSystem.IsReady() && location.FileSystem is SftpFileSystem)
        {
            SftpConnectionViewModel? vm = SftpConnectionsVms.FirstOrDefault(v =>
                ReferenceEquals(v.FileSystem, location.FileSystem)
            );
            if (vm is not null)
                await CloseSftpConnection(vm);

            return SimpleResult.Error($"'{location.FileSystem.GetLabel()}' has disconnected.");
        }

        if (Searching)
            await CancelSearchAsync();

        // Navigate immediately — show empty folder and populate as entries arrive
        FileEntries.Clear();
        CurrentLocation = location;
        CurrentInfoMessage = null;

        ValueResult<DirectoryContents> contentsR = await GetEntriesAsync(location);
        if (!contentsR.IsOk)
            return contentsR;

        LoadDirEntries(location, contentsR.Value);
        await CheckVersionControlAsync(location);
        _lastRefreshedUtc = DateTime.UtcNow;
        CurrentInfoMessage = FileEntries.Count > 0 ? null : EmptyDirMessage;

        return SimpleResult.Ok();
    }

    private Task<IResult> SetLocationNoHistoryAsync(Location location)
    {
        Task<IResult> resultTask = _loadOp
            .LoadTask.ContinueWith(
                _ => SetLocationInternalAsync(location),
                TaskScheduler.FromCurrentSynchronizationContext()
            )
            .Unwrap();
        _loadOp = LoadOperation.Hard(resultTask);
        return resultTask;
    }

    private async Task SetLocationAsync(Location location)
    {
        IResult result = await SetLocationNoHistoryAsync(location);

        ShowIfError(result);
        if (result.IsOk && !location.IsSame(_locationHistory.Current))
            _locationHistory.AddNewNode(location);
    }

    private Task SetNewLocationAsync(string path)
    {
        // The Network folder and its computers (before smb:// is taken as something to mount).
        if (_session.Network is { } network && network.Shows(path.Trim()))
            return SetLocationAsync(new Location(network, NetworkFileSystem.IsRootPath(path) ? NetworkFileSystem.RootPath : path.Trim()));
        if (NetworkUri.IsNetwork(path))
            return OpenNetworkLocationAsync(path.Trim());
        if (QuickAccessFileSystem.IsRootPath(path))
            return SetLocationAsync(new Location(_session.QuickAccessPage, QuickAccessFileSystem.RootPath));
        if (ThisPcFileSystem.IsRootPath(path))
            return SetLocationAsync(ThisPcLocation);
        if (RecycleBinFileSystem.IsRootPath(path) && _session.RecycleBin.IsSupported)
            return SetLocationAsync(RecycleBinLocation);

        // A .zip (or a folder inside one) opens as a compressed folder, as in Explorer; a path
        // outside any archive (going up out of one) is local again.
        bool localish = CurrentLocation.FileSystem.IsLocal() || CurrentLocation.FileSystem is ZipFileSystem
            or ThisPcFileSystem or RecycleBinFileSystem or QuickAccessFileSystem or NetworkFileSystem;
        if (localish && ZipFileSystem.Split(path) is not null)
            return SetLocationAsync(new Location(_session.Zips, path));

        // Paths reached from the virtual folders (This PC, Recycle Bin) are real local paths.
        IFileSystem fs = CurrentLocation.FileSystem is ThisPcFileSystem or RecycleBinFileSystem or QuickAccessFileSystem or ZipFileSystem or NetworkFileSystem
            ? _localFs
            : CurrentLocation.FileSystem;
        return SetLocationAsync(fs.GetLocation(path));
    }

    /// <summary>
    /// Opens smb://, sftp://, ftp://... typed in the address bar: mounted through the platform
    /// (GVfs on Linux, asking for a login in "Enter network credentials"), then browsed at the
    /// folder it appears at.
    /// </summary>
    private async Task OpenNetworkLocationAsync(string uri)
    {
        if (_localFs.NetworkMounter is not { } mounter || !mounter.CanMount(uri))
        {
            ShowIfError(SimpleResult.Error($"Winnux can't open \"{uri}\" on this system."));
            return;
        }

        ValueResult<string> mounted = await mounter.MountAsync(uri, _dialogService.CredentialsDialogAsync, CancellationToken.None);
        if (!mounted.IsOk)
        {
            ShowIfError(mounted);
            return;
        }
        await SetLocationAsync(_localFs.GetLocation(mounted.Value));
    }

    private Location ThisPcLocation => new(_session.ThisPc, ThisPcFileSystem.RootPath);

    private Task OpenThisPcAsync() => SetLocationAsync(ThisPcLocation);

    private Location RecycleBinLocation => new(_session.RecycleBin, RecycleBinFileSystem.RootPath);

    private Task OpenRecycleBinAsync() => SetLocationAsync(RecycleBinLocation);

    private Task OpenNetworkAsync() =>
        _session.Network is { } network ? SetLocationAsync(new Location(network, NetworkFileSystem.RootPath)) : Task.CompletedTask;

    private bool InRecycleBin => CurrentLocation.FileSystem is RecycleBinFileSystem;

    private async Task RestoreSelectedAsync() =>
        await RestoreItemsAsync(
            SelectedFiles.Select(e => _session.RecycleBin.Find(e.PathToEntry)).OfType<TrashedItem>().ToArray()
        );

    private async Task RestoreAllAsync() =>
        await RestoreItemsAsync(await Task.Run(() => _session.RecycleBin.Refresh().ToArray()));

    private async Task RestoreItemsAsync(TrashedItem[] items)
    {
        if (!InRecycleBin || items.Length == 0)
            return;

        // Undoable, as in Explorer (Ctrl+Z sends them back to the Recycle Bin).
        RestoreFromBin op = new(_localFs.BinInteraction, items);
        IResult result = await _dialogService.BackgroundDialogAsync("Restoring", op.InvokeAsync);
        ShowIfError(result);
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);
        HardReload();
    }

    private async Task EmptyRecycleBinAsync()
    {
        TrashedItem[] items = await Task.Run(() => _session.RecycleBin.Refresh().ToArray());
        if (items.Length == 0)
            return;

        string question =
            items.Length == 1
                ? $"Are you sure you want to permanently delete this {(items[0].IsDirectory ? "folder" : "file")}?\n\n{items[0].Name}"
                : $"Are you sure you want to permanently delete these {items.Length} items?";
        if (!await _dialogService.ConfirmationDialogAsync("Empty Recycle Bin", question))
            return;

        IBinInteraction bin = _localFs.BinInteraction;
        IResult result = await _dialogService.BackgroundDialogAsync(
            "Emptying the Recycle Bin",
            (_, ct) =>
                Task.Run<IResult>(
                    () =>
                    {
                        Result combined = Result.Ok();
                        foreach (TrashedItem item in items)
                        {
                            if (ct.IsCancellationRequested)
                                break;
                            combined.MergeResult(bin.PurgeItem(item));
                        }
                        return combined;
                    },
                    ct
                )
        );
        ShowIfError(result);
        if (InRecycleBin)
            HardReload();
    }

    private async Task GoBackAsync()
    {
        if (Searching)
            await CancelSearchAsync();

        while (_locationHistory.GetPrevious() is Location prevLocation)
        {
            _locationHistory.MoveToPrevious();

            if (await prevLocation.ExistsAsync())
            {
                await SetLocationNoHistoryAsync(prevLocation);
                return;
            }
            _locationHistory.RemoveCurrent(true);
        }
    }

    private async Task GoBackToLocationAsync(LocationDisplay locationDisplay)
    {
        if (Searching)
            await CancelSearchAsync();

        Location location = locationDisplay.GetLocation();
        if (!LocationsBack.Any(l => l.Equals(locationDisplay)))
        {
            ShowError($"Could not find location: \"{location}\" in history.");
            return;
        }

        while (_locationHistory.GetPrevious() is Location nextLocation)
        {
            _locationHistory.MoveToPrevious();
            if (ReferenceEquals(location, nextLocation))
                break;
        }
        await SetLocationAsync(location);
    }

    private async Task GoForwardAsync()
    {
        if (Searching)
            await CancelSearchAsync();

        while (_locationHistory.GetNext() is Location nextLocation)
        {
            _locationHistory.MoveToNext();

            if (await nextLocation.ExistsAsync())
            {
                await SetLocationNoHistoryAsync(nextLocation);
                return;
            }
            _locationHistory.RemoveCurrent(true);
        }
    }

    private async Task GoForwardToLocationAsync(LocationDisplay locationDisplay)
    {
        if (Searching)
            await CancelSearchAsync();

        Location location = locationDisplay.GetLocation();
        if (!LocationsForward.Any(l => l.Equals(locationDisplay)))
        {
            ShowError($"Could not find location: \"{location}\" in history.");
            return;
        }

        while (_locationHistory.GetNext() is Location nextLocation)
        {
            _locationHistory.MoveToNext();
            if (ReferenceEquals(location, nextLocation))
                break;
        }
        await SetLocationAsync(location);
    }

    private void OpenTerminal()
    {
        Location current = CurrentLocation;

        if (
            current.FileSystem.IsLocal()
            && _localFs.LocalFileInfoProvider.Exists(current.Path).AsDir
        )
            ShowIfError(_localFs.LocalShellHandler.OpenTerminalAt(current.Path));
    }

    private void OpenElevatedTerminal()
    {
        Location current = CurrentLocation;

        if (
            current.FileSystem.IsLocal()
            && _localFs.LocalFileInfoProvider.Exists(current.Path).AsDir
        )
            ShowIfError(_localFs.LocalShellHandler.OpenElevatedTerminalAt(current.Path));
    }

    /// <summary>
    /// Gets whether searches include subfolders (Search tab › Location › All subfolders).
    /// </summary>
    public bool SearchSubfolders
    {
        get => _searchSubfolders;
        private set => this.RaiseAndSetIfChanged(ref _searchSubfolders, value);
    }
    private bool _searchSubfolders = true;

    /// <summary>
    /// Gets whether the search covers This PC rather than the current folder.
    /// </summary>
    public bool SearchThisPc
    {
        get => _searchThisPc;
        private set => this.RaiseAndSetIfChanged(ref _searchThisPc, value);
    }
    private bool _searchThisPc;

    private string? _lastSearchQuery;

    /// <summary>
    /// Gets whether name words also match inside files (Search tab › Advanced options › File
    /// contents). Local files only.
    /// </summary>
    public bool SearchFileContents
    {
        get => _searchFileContents;
        private set => this.RaiseAndSetIfChanged(ref _searchFileContents, value);
    }
    private bool _searchFileContents;

    public Task ToggleSearchFileContentsAsync()
    {
        SearchFileContents = !SearchFileContents;
        return RerunSearchAsync();
    }

    /// <summary>
    /// Search tab › Location: search the current folder again (This PC off).
    /// </summary>
    public Task SearchCurrentFolderAsync()
    {
        SearchThisPc = false;
        return RerunSearchAsync();
    }

    /// <summary>
    /// Search tab › Location › This PC: search the user's folders and every drive.
    /// </summary>
    public Task SearchThisPcAsync()
    {
        SearchThisPc = true;
        return RerunSearchAsync();
    }

    /// <summary>
    /// Search tab › Location › All subfolders: include subfolders or not.
    /// </summary>
    public Task ToggleSearchSubfoldersAsync()
    {
        SearchSubfolders = !SearchSubfolders;
        return RerunSearchAsync();
    }

    private Task RerunSearchAsync() =>
        Searching && _lastSearchQuery is { } query ? SearchAsync(query) : Task.CompletedTask;

    /// <summary>
    /// This PC's search roots: the home folder, then each drive not inside it. On Linux the root
    /// file system itself is left out (walking /proc and /sys is endless and pointless).
    /// </summary>
    public IReadOnlyList<string> ThisPcSearchRoots()
    {
        List<string> roots = [];
        void Add(string? path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return;
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!OperatingSystem.IsWindows() && full == "/")
                return;
            static bool Within(string inner, string outer) =>
                inner == outer || inner.StartsWith(outer.EndsWith(Path.DirectorySeparatorChar) ? outer : outer + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            if (roots.Any(r => Within(full, r)))
                return;
            roots.RemoveAll(r => Within(r, full));
            roots.Add(full);
        }
        if (!OperatingSystem.IsWindows())
            Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        foreach (SideBarEntryViewModel drive in Drives)
            Add(drive.PathToEntry);
        return roots;
    }

    /// <summary>
    /// Clears Recent searches (its "Clear search history").
    /// </summary>
    public void ClearSearchHistory() => FileSurferSettings.RecentSearches = [];

    private async Task SearchAsync(string searchQuery)
    {
        // Typing on during a search refines the newest Recent searches entry rather than adding one.
        FileSurferSettings.RecentSearches = RecentSearches.Add(FileSurferSettings.RecentSearches, searchQuery, refining: Searching);
        _lastSearchQuery = searchQuery;
        IFileSystem fs = SearchThisPc ? _localFs : CurrentLocation.FileSystem;
        IReadOnlyList<string> roots = SearchThisPc ? ThisPcSearchRoots() : [CurrentLocation.Path];

        // The highlight follows the longest name word, not filter tokens such as size:large.
        CurrentQuery = SearchQuery.Parse(searchQuery).Words.OrderByDescending(w => w.Length).FirstOrDefault() ?? string.Empty;
        if (Searching)
        {
            CurrentInfoMessage = null;
            await _searchManager.CancelSearchAsync();
        }
        Searching = true;
        IconLoadScheduler.Shared.CancelPending();
        FileEntries.Clear();

        int? foundEntries = await _searchManager.SearchAsync(fs, searchQuery, roots, SearchSubfolders, SearchFileContents);
        if (foundEntries is 0)
            CurrentInfoMessage = EmptySearchMessage;
    }

    private async Task CancelSearchAsync()
    {
        Searching = false;
        SearchThisPc = false; // a new search starts in the folder shown, as in Explorer
        CurrentQuery = string.Empty;
        await _searchManager.CancelSearchAsync();

        if (_searchStatus is not null)
        {
            _searchStatus = null;
            PathBoxText = CurrentLocation.Path;
        }
    }

    private async Task CancelSearchAndGoBackAsync()
    {
        await CancelSearchAsync();

        if (_locationHistory.Current is Location location)
        {
            IResult result = await SetLocationNoHistoryAsync(location);
            if (!result.IsOk)
                await GoBackAsync();
        }
    }

    /// <summary>
    /// Explorer's name for New › Text Document.
    /// </summary>
    private const string NewTextDocumentName = "New Text Document.txt";

    private Task NewFileAsync() => NewFileNamedAsync(FileSurferSettings.NewFileName);

    private Task NewTextDocumentAsync() => NewFileNamedAsync(NewTextDocumentName);

    private async Task NewFileNamedAsync(string baseName)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        IPathTools pathTools = current.PathTools();

        string newFileName = null!;
        NewFileAt op = null!;
        IResult result = await _dialogService.BackgroundDialogAsync(
            "Creating a new file",
            async (r, ct) =>
            {
                newFileName = await FileNameGenerator.GetAvailableNameAsync(
                    fs.FileInfoProvider,
                    current.Path,
                    baseName
                );
                op = new NewFileAt(pathTools, fs.FileIoHandler, current.Path, newFileName);
                return await op.InvokeAsync(r, ct);
            }
        );

        if (result.IsOk)
        {
            _undoRedoHistory.AddNewNode(op);
            await SelectAndRenameAsync(newFileName);
        }
        ShowIfError(result);
    }

    /// <summary>
    /// Raised after a New-menu command created an item, so the window can start renaming it in
    /// place (as Explorer does).
    /// </summary>
    public event Action<FileSystemEntryViewModel>? RenameRequested;

    /// <summary>
    /// A dynamically built menu entry (New, Send to): its text and what it does.
    /// </summary>
    public sealed record MenuAction(string Header, Func<Task> Create);

    /// <summary>
    /// Gets Explorer's "Send to" targets for the selection: Compressed (zipped) folder, Desktop
    /// (create shortcut), Documents, and each mounted removable drive. "Mail recipient" is added
    /// by the window. Empty unless the selection is local.
    /// </summary>
    public IReadOnlyList<MenuAction> GetSendToEntries()
    {
        if (!CurrentLocation.FileSystem.IsLocal() || SelectedFiles.Count == 0)
            return [];

        string[] paths = SelectedFiles.Select(e => e.PathToEntry).ToArray();
        List<MenuAction> entries = [new("Compressed (zipped) folder", AddToArchiveAsync)];

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Directory.Exists(desktop))
            entries.Add(new("Desktop (create shortcut)", () => SendShortcutsToAsync(paths, desktop)));

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (Directory.Exists(documents))
            entries.Add(new("Documents", () => DropPathsAsync(paths, documents, move: false)));

        foreach (SideBarEntryViewModel drive in Drives)
            if (drive.Volume is { IsRemovable: true, MountPoint: { } mount })
                entries.Add(new(drive.Name, () => DropPathsAsync(paths, mount, move: false)));
        return entries;
    }

    private Task SendShortcutsToAsync(IEnumerable<string> paths, string folder) =>
        CreateUndoablyAsync(folder, () => CreateLinks(paths, folder));

    private IResult CreateLinks(IEnumerable<string> paths, string folder)
    {
        Result result = Result.Ok();
        foreach (string path in paths)
            result.MergeResult(_localFs.LocalShellHandler.CreateLinkIn(path, folder));
        return result;
    }

    /// <summary>
    /// Runs <paramref name="create"/> (shortcuts and the like) as an undoable operation: Undo
    /// removes what appeared in <paramref name="folder"/>, as Explorer's "Undo New".
    /// </summary>
    private async Task CreateUndoablyAsync(string folder, Func<IResult> create)
    {
        CreateItemsIn op = new(folder, create);
        IResult result = await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);
        ShowIfError(result);
        if (op.Created.Count > 0)
            _undoRedoHistory.AddNewNode(op);
    }

    /// <summary>
    /// Creates shortcuts to <paramref name="sourcePaths"/> in <paramref name="destinationDir"/>
    /// (a drop with Alt held, or "Create shortcuts here" after a right-drag).
    /// </summary>
    public async Task DropLinksAsync(IReadOnlyList<string> sourcePaths, string destinationDir)
    {
        await SendShortcutsToAsync(sourcePaths.Where(p => File.Exists(p) || Directory.Exists(p)), destinationDir);
        HardReload();
    }

    /// <summary>
    /// Gets the New-menu entries for the current folder: Folder, Text Document, then the
    /// platform's templates. Empty when the current folder isn't a local one.
    /// </summary>
    public IReadOnlyList<MenuAction> GetNewMenuEntries()
    {
        if (!CurrentLocation.FileSystem.IsLocal())
            return [];

        List<MenuAction> entries =
        [
            new("Folder", NewDirAsync),
            new("Text Document", NewTextDocumentAsync),
        ];
        HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase) { ".txt" };
        foreach (FileTemplate template in _localFs.TemplateProvider?.GetTemplates() ?? [])
            if (extensions.Add(Path.GetExtension(template.NewFileName)) || Path.GetExtension(template.NewFileName).Length == 0)
                entries.Add(new(template.MenuText, () => NewFromTemplateAsync(template)));
        return entries;
    }

    private async Task NewFromTemplateAsync(FileTemplate template)
    {
        string dir = CurrentLocation.Path;
        string name = await FileNameGenerator.GetAvailableNameAsync(_localFs.LocalFileInfoProvider, dir, template.NewFileName);
        CreateFromTemplate op = new(template, LocalPathTools.Combine(dir, name));
        IResult result = await op.InvokeAsync(ProgressReporter.None, System.Threading.CancellationToken.None);
        ShowIfError(result);
        if (!result.IsOk)
            return;

        _undoRedoHistory.AddNewNode(op);
        await SelectAndRenameAsync(name);
    }

    // After creating an item: reload, select it and start renaming it in place.
    private async Task SelectAndRenameAsync(string name)
    {
        await WaitForHardReloadAsync();
        if (FileEntries.FirstOrDefault(e => e.Name == name) is not { } entry)
            return;

        SelectedFiles.Clear();
        SelectedFiles.Add(entry);
        RenameRequested?.Invoke(entry);
    }

    /// <summary>
    /// Explorer's "You'll need to provide administrator permission": when <paramref name="failed"/>
    /// was refused for lack of permission, asks the user and retries <paramref name="operation"/>
    /// with administrator rights (pkexec / UAC). Returns whether the failure was handled (retried
    /// or declined), in which case the caller shouldn't report it again. Elevated operations
    /// aren't added to undo: undoing them without the same rights would fail.
    /// </summary>
    private async Task<bool> RetryElevatedAsync(IResult failed, string action, ElevatedOperation operation)
    {
        if (
            failed.IsOk
            || _localFs.Elevation is not { } elevation
            || !CurrentLocation.FileSystem.IsLocal()
            || !PermissionErrors.IsPermissionDenied(failed)
        )
            return false;

        // Copy / move: items that already got there before the failure aren't sent again.
        if (operation.Kind is ElevatedKind.Copy or ElevatedKind.Move && operation.Target is { } dest)
        {
            string[] remaining = operation.Sources
                .Where(s => !File.Exists(Path.Combine(dest, Path.GetFileName(s))) && !Directory.Exists(Path.Combine(dest, Path.GetFileName(s))))
                .ToArray();
            if (remaining.Length == 0)
                return false;
            operation = operation with { Sources = remaining };
        }

        if (!await _dialogService.ConfirmationDialogAsync(
            "Administrator permission",
            $"You'll need to provide administrator permission to {action}.\n\nContinue?"
        ))
            return true;

        IResult result = await Task.Run(() => elevation.Run(operation));
        ShowIfError(result);
        HardReload();
        return true;
    }

    private static string Quoted(IReadOnlyList<IFileSystemEntry> entries) =>
        entries.Count == 1 ? $"\"{entries[0].Name}\"" : $"these {entries.Count} items";

    private async Task NewDirAsync()
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        IPathTools pathTools = current.PathTools();

        string newDirName = null!;
        NewDirAt op = null!;
        IResult result = await _dialogService.BackgroundDialogAsync(
            "Creating a new directory",
            async (r, ct) =>
            {
                newDirName = await FileNameGenerator.GetAvailableNameAsync(
                    fs.FileInfoProvider,
                    current.Path,
                    FileSurferSettings.NewDirectoryName
                );
                op = new NewDirAt(pathTools, fs.FileIoHandler, current.Path, newDirName);
                return await op.InvokeAsync(r, ct);
            }
        );

        if (result.IsOk)
        {
            _undoRedoHistory.AddNewNode(op);
            await SelectAndRenameAsync(newDirName);
        }
        else if (
            newDirName is not null
            && await RetryElevatedAsync(
                result,
                $"create a folder in \"{current.Path}\"",
                new ElevatedOperation(ElevatedKind.CreateDirectory, [LocalPathTools.Combine(current.Path, newDirName)])
            )
        )
        {
            await SelectAndRenameAsync(newDirName);
            return;
        }
        ShowIfError(result);
    }

    private Task AddToArchiveAsync() => CompressSelectionAsync(ArchiveFormat.Zip);

    /// <summary>
    /// Gets the "Compress to" entries (Windows 11's backported submenu): one per format.
    /// </summary>
    public IReadOnlyList<MenuAction> GetCompressToEntries() =>
        CurrentLocation.FileSystem.IsLocal() && SelectedFiles.Count > 0
            ? ArchiveFormats.All.Select(f => new MenuAction(ArchiveFormats.Label(f), () => CompressSelectionAsync(f))).ToList()
            : [];

    private async Task CompressSelectionAsync(ArchiveFormat format)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        string cd = current.Path;

        IFileSystemEntry[] selected = SelectedFiles.ConvertToArray(e => e.FileSystemEntry);
        if (
            !fs.IsLocal()
            || !(await fs.FileInfoProvider.ExistsAsync(cd)).AsDir
            || selected.Length == 0
        )
            return;

        string archName =
            selected.Length == 1 ? SelectedFiles[0].FileSystemEntry.NameWoExtension : ArchiveName;

        // Undo removes the new archive, as Explorer's undo after "Send to › Compressed folder".
        CreateItemsIn op = new(cd, (r, ct) => fs.ArchiveManager.ArchiveEntriesAsync(selected, cd, archName, format, r, ct));
        IResult result = await _dialogService.BackgroundDialogAsync<IResult>("Archiving files", op.InvokeAsync);

        ShowIfError(result);
        if (result.IsOk && op.Created.Count > 0)
            _undoRedoHistory.AddNewNode(op);
        HardReload();
    }

    private async Task ExtractArchiveAsync()
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        string cd = current.Path;

        if (!fs.IsLocal() || !(await fs.FileInfoProvider.ExistsAsync(cd)).AsDir)
            return;

        IFileSystemEntry[] selected = SelectedFiles.ConvertToArray(e => e.FileSystemEntry);
        foreach (IFileSystemEntry entry in selected)
            if (!fs.ArchiveManager.IsArchived(entry.PathToEntry))
            {
                ShowError($"Entry \"{entry.Name}\" is not an archive.");
                return;
            }

        // Explorer's "Extract all": one destination dialog per archive.
        foreach (IFileSystemEntry archive in selected)
        {
            string suggested = LocalPathTools.Combine(cd, fs.ArchiveManager.ExtractFolderName(archive.PathToEntry));
            if (await _dialogService.ExtractAllDialogAsync(suggested) is not { } choice)
                continue;

            string destination = Path.IsPathRooted(choice.Destination)
                ? choice.Destination
                : LocalPathTools.Combine(cd, choice.Destination);
            ExtractArchive op = new(
                fs.BinInteraction,
                destination,
                (r, ct) => fs.ArchiveManager.ExtractArchiveToAsync(archive.PathToEntry, destination, r, ct)
            );
            IResult result = await _dialogService.BackgroundDialogAsync<IResult>($"Extracting \"{archive.Name}\"", op.InvokeAsync);
            ShowIfError(result);
            if (result.IsOk && op.Created.Count > 0)
                _undoRedoHistory.AddNewNode(op);
            if (choice.ShowWhenDone && Directory.Exists(destination))
                OpenNewWindow?.Invoke(destination);
        }

        HardReload();
    }

    private async Task InstallPackageAsync()
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        string cd = current.Path;

        if (
            !fs.IsLocal()
            || !(await fs.FileInfoProvider.ExistsAsync(cd)).AsDir
            || _localFs.PackageInstaller is null
        )
            return;

        IFileSystemEntry[] selected = SelectedFiles.ConvertToArray(e => e.FileSystemEntry);
        if (selected.Length == 0)
            return;

        foreach (IFileSystemEntry entry in selected)
        {
            if (_localFs.PackageInstaller.IsInstallable(entry.PathToEntry))
                continue;

            ShowError($"\"{entry.Name}\" is not an installable archive.");
            return;
        }

        foreach (IFileSystemEntry entry in selected)
        {
            string archiveName = entry.Name;
            IResult result = await _dialogService.BackgroundDialogAsync<IResult>(
                $"Installing \"{archiveName}\"",
                (r, ct) => _localFs.PackageInstaller.InstallAsync(entry.PathToEntry, r, ct)
            );

            if (result.IsOk)
                _dialogService.InfoDialog(
                    "Installation complete",
                    $"\"{archiveName}\" was installed successfully.\nStart Menu and Desktop shortcuts have been created."
                );
            else
                ShowIfError(result);
        }
    }

    private async Task CopyPathAsync(FileSystemEntryViewModel? entry) =>
        ShowIfError(
            await ClipboardManager.CopyPathToFileAsync(
                entry is null ? CurrentLocation.Path : entry.PathToEntry
            )
        );

    private async Task CopySelectionPathsAsync()
    {
        string[] paths =
            SelectedFiles.Count == 0
                ? [CurrentLocation.Path]
                : SelectedFiles.Select(e => e.PathToEntry).ToArray();

        string text = string.Join(Environment.NewLine, paths.Select(p => $"\"{p}\""));
        ShowIfError(await ClipboardManager.CopyPathToFileAsync(text));
    }

    private async Task CutAsync()
    {
        if (SelectedFiles.Count <= 0)
            return;

        IResult result = await ClipboardManager.CutAsync(
            SelectedFiles.ConvertToArray(entry => entry.FileSystemEntry),
            CurrentLocation
        );
        ShowIfError(result);
    }

    private async Task CopyAsync()
    {
        if (SelectedFiles.Count <= 0)
            return;

        IResult result = await ClipboardManager.CopyAsync(
            SelectedFiles.ConvertToArray(entry => entry.FileSystemEntry),
            CurrentLocation
        );
        ShowIfError(result);
    }

    private async Task PasteAsync()
    {
        ValueResult<IUndoableFileOperation?> r = await _dialogService.BackgroundDialogAsync(
            "Pasting...",
            (r, ct) => ClipboardManager.PasteAsync(CurrentLocation, r, ct, new DialogConflictResolver(_dialogService))
        );

        if (!r.IsOk && CurrentLocation.FileSystem.IsLocal())
        {
            IFileSystemEntry[] entries = await ClipboardManager.GetLocalEntriesAsync();
            bool cut = ClipboardManager.IsCut;
            if (
                entries.Length > 0
                && await RetryElevatedAsync(
                    r,
                    $"{(cut ? "move" : "copy")} {Quoted(entries)} to \"{CurrentLocation.Path}\"",
                    new ElevatedOperation(cut ? ElevatedKind.Move : ElevatedKind.Copy, entries.Select(e => e.PathToEntry).ToArray(), CurrentLocation.Path)
                )
            )
                return;
        }

        ShowIfError(r);
        if (r is { IsOk: true, Value: IUndoableFileOperation operation })
            _undoRedoHistory.AddNewNode(operation);

        HardReload();
    }

    private async Task CreateShortcutAsync(FileSystemEntryViewModel entry)
    {
        if (InRecycleBin)
            return;

        IFileSystem fs = CurrentLocation.FileSystem;
        IResult Create() =>
            entry.IsDirectory
                ? fs.ShellHandler.CreateDirectoryLink(entry.PathToEntry)
                : fs.ShellHandler.CreateFileLink(entry.PathToEntry);

        if (fs.IsLocal())
            await CreateUndoablyAsync(CurrentLocation.Path, Create);
        else
            ShowIfError(Create());
        HardReload();
    }

    private async Task PasteShortcutAsync()
    {
        IFileSystemEntry[] entries = await ClipboardManager.GetLocalEntriesAsync();
        if (entries.Length == 0)
        {
            ShowError("There are no files on the clipboard to create shortcuts to.");
            return;
        }

        string destination = CurrentLocation.Path;
        await CreateUndoablyAsync(destination, () => CreateLinks(entries.Select(e => e.PathToEntry), destination));
        HardReload();
    }

    // A right-clicked item that is part of a multi-selection shows the selection's sheet.
    private void ShowProperties(FileSystemEntryViewModel entry) =>
        ShowIfError(
            SelectedFiles.Count > 1 && SelectedFiles.Contains(entry)
                ? CurrentLocation.FileSystem.FileProperties.ShowMultipleProperties(SelectedFiles.ToArray())
                : CurrentLocation.FileSystem.FileProperties.ShowFileProperties(entry, op => _undoRedoHistory.AddNewNode(op))
        );

    /// <summary>
    /// Gets whether the current location has a properties page named <paramref name="page"/>
    /// ("Security", "Sharing").
    /// </summary>
    public bool HasPropertiesPage(string page) => CurrentLocation.FileSystem.FileProperties.HasPropertiesPage(page);

    /// <summary>
    /// Opens the first selected item's properties on <paramref name="page"/> (Share tab's
    /// Advanced security, Specific people, Remove access).
    /// </summary>
    public void ShowSelectionPropertiesPage(string page)
    {
        if (SelectedFiles.FirstOrDefault() is { } entry)
            ShowIfError(CurrentLocation.FileSystem.FileProperties.ShowFileProperties(entry, page));
    }

    /// <summary>
    /// Prints the selected files (Share > Print): the shell's print verb on Windows, CUPS
    /// (<c>lp</c>) on Linux. Folders are skipped, as in Explorer.
    /// </summary>
    public async Task PrintSelectionAsync()
    {
        string[] files = SelectedFiles.Where(e => !e.IsDirectory).Select(e => e.PathToEntry).ToArray();
        if (files.Length == 0)
        {
            ShowError("Select one or more files to print.");
            return;
        }

        IResult result = await Task.Run(() => PrintFiles(files));
        ShowIfError(result);
    }

    private static IResult PrintFiles(string[] files)
    {
        Result result = Result.Ok();
        foreach (string file in files)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using System.Diagnostics.Process? _ = System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(file) { Verb = "print", UseShellExecute = true }
                    );
                    continue;
                }

                System.Diagnostics.ProcessStartInfo psi = new("lp")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(file);
                using System.Diagnostics.Process process = System.Diagnostics.Process.Start(psi)!;
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit(15000);
                if (process.ExitCode != 0)
                    result.AddError($"\"{Path.GetFileName(file)}\" couldn't be printed: {error.Trim()}");
            }
            catch (System.ComponentModel.Win32Exception) when (!OperatingSystem.IsWindows())
            {
                return SimpleResult.Error("Printing needs CUPS (the \"lp\" command), which isn't installed.");
            }
            catch (Exception ex)
            {
                result.AddError($"\"{Path.GetFileName(file)}\" couldn't be printed: {ex.Message}");
            }
        }
        return result;
    }

    private async Task SynchronizeDirAsync(FileSystemEntryViewModel? entry)
    {
        Location current = CurrentLocation;
        if (current.FileSystem is not SftpFileSystem sftpFs)
        {
            ShowError("Cannot synchronize with a local directory.");
            return;
        }

        Location remoteLocation = entry is null ? current : sftpFs.GetLocation(entry.PathToEntry);

        ValueResult<string> localPathResult = await SftpSynchronizerViewModel.GetLocalPath(
            remoteLocation,
            _localPathsOrdered,
            _dialogService
        );
        ShowIfError(localPathResult);
        if (!localPathResult.IsOk)
            return;

        SftpSynchronizerWindow syncWindow = new();
        syncWindow.DataContext = new SftpSynchronizerViewModel(
            new AvaloniaDialogService(syncWindow),
            new Location(_localFs, localPathResult.Value),
            remoteLocation
        );
        syncWindow.Show();
    }

    private Task RenameAsync(string newName)
    {
        newName = newName.Trim();

        if (SelectedFiles.Count == 1)
            return RenameOneAsync(newName);
        if (SelectedFiles.Count > 1)
            return RenameMultipleAsync(newName);

        return Task.CompletedTask;
    }

    private async Task RenameOneAsync(string newName)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        IPathTools pathTools = current.PathTools();

        FileSystemEntryViewModel? entry = SelectedFiles.FirstOrDefault();
        if (entry is null || string.Equals(newName, entry.Name, StringComparison.Ordinal))
            return;

        // Explorer warns before a file's extension changes.
        if (
            !entry.IsDirectory
            && FileNameGenerator.ExtensionChanges(entry.Name, newName)
            && !await _dialogService.ConfirmationDialogAsync(
                "Rename",
                "If you change a file name extension, the file might become unusable.\n\nAre you sure you want to change it?"
            )
        )
            return;

        RenameOne op = new(pathTools, fs.FileIoHandler, entry.FileSystemEntry, newName);

        IResult result = await _dialogService.BackgroundDialogAsync(
            $"Renaming {entry.Name}",
            op.InvokeAsync
        );
        if (result.IsOk)
        {
            _undoRedoHistory.AddNewNode(op);
            StageSilently([entry.FileSystemEntry]);
            await WaitForHardReloadAsync();

            FileSystemEntryViewModel? newEntry = FileEntries.FirstOrDefault(e =>
                pathTools.NamesAreEqual(e.Name, newName)
            );
            if (newEntry is not null)
                SelectedFiles.Add(newEntry);
        }
        else if (
            current.FileSystem.IsLocal()
            && await RetryElevatedAsync(
                result,
                $"rename \"{entry.Name}\"",
                new ElevatedOperation(
                    ElevatedKind.Rename,
                    [entry.PathToEntry],
                    LocalPathTools.Combine(LocalPathTools.GetParentDir(entry.PathToEntry), newName)
                )
            )
        )
            return;
        ShowIfError(result);
    }

    private async Task RenameMultipleAsync(string namingPattern)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;
        IPathTools pathTools = current.PathTools();

        IFileSystemEntry[] entries = SelectedFiles.ConvertToArray(entry => entry.FileSystemEntry);

        string[] availableNames = FileNameGenerator.GetAvailableNames(
            fs.FileInfoProvider,
            entries,
            namingPattern
        );
        RenameMultiple op = new(pathTools, fs.FileIoHandler, entries, availableNames);
        IResult result = await _dialogService.BackgroundDialogAsync(
            "Renaming multiple files",
            op.InvokeAsync
        );
        if (result.IsOk)
        {
            _undoRedoHistory.AddNewNode(op);
            StageSilently(entries);
        }

        ShowIfError(result);
        HardReload();
    }

    private void StageSilently(IEnumerable<IFileSystemEntry> entries)
    {
        if (!IsVersionControlled)
            return;

        IFileSystem fs = CurrentLocation.FileSystem;
        foreach (IFileSystemEntry entry in entries)
            _ = fs.GitIntegration.StagePath(entry.PathToEntry);
    }

    private async Task MoveToTrashAsync()
    {
        // Explorer: Delete inside the Recycle Bin deletes permanently (after confirmation).
        if (InRecycleBin)
        {
            await Delete();
            return;
        }

        IFileSystem fs = CurrentLocation.FileSystem;

        IFileSystemEntry[] entries = SelectedFiles.ConvertToArray(entry => entry.FileSystemEntry);
        if (FileSurferSettings.ShowRecycleConfirmation && entries.Length > 0)
        {
            (string title, string question) = DeleteConfirmation.ForRecycle(entries);
            if (!await _dialogService.ConfirmationDialogAsync(title, question))
                return;
        }
        MoveFilesToTrash op = new(fs.BinInteraction, fs.FileIoHandler, entries);

        IResult result = await _dialogService.BackgroundDialogAsync(
            "Moving to Trash",
            op.InvokeAsync
        );
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);
        else
        {
            // Items owned by another user (root) can't go to this user's trash: offer to delete
            // them permanently with administrator rights instead.
            IFileSystemEntry[] left = entries.Where(e => File.Exists(e.PathToEntry) || Directory.Exists(e.PathToEntry)).ToArray();
            if (
                left.Length > 0
                && await RetryElevatedAsync(
                    result,
                    $"delete {Quoted(left)}. They can't be moved to the trash and will be deleted permanently",
                    new ElevatedOperation(ElevatedKind.Delete, left.Select(e => e.PathToEntry).ToArray())
                )
            )
                return;
        }

        StageSilently(entries);
        ShowIfError(result);
        HardReload();
    }

    private async Task FlattenFolderAsync(FileSystemEntryViewModel entry)
    {
        IFileSystem fs = CurrentLocation.FileSystem;

        if (!entry.IsDirectory)
        {
            ShowError($"Cannot flatten a file: \"{entry.Name}\".");
            return;
        }

        FlattenFolder op = new(fs.FileIoHandler, fs.FileInfoProvider, entry.PathToEntry);
        IResult result = await _dialogService.BackgroundDialogAsync(
            $"Flattening \"{entry.Name}\"",
            op.InvokeAsync
        );
        if (result.IsOk)
            _undoRedoHistory.AddNewNode(op);

        ShowIfError(result);
        HardReload();
    }

    private async Task Delete()
    {
        IFileSystem fs = CurrentLocation.FileSystem;
        IFileSystemEntry[] entries = SelectedFiles.ConvertToArray(e => e.FileSystemEntry);
        if (entries.Length == 0)
            return;

        // Permanent deletion can't be undone, so always confirm (as Windows 10 Explorer does).
        (string title, string question) = DeleteConfirmation.ForPermanentDelete(entries);
        if (!await _dialogService.ConfirmationDialogAsync(title, question))
            return;

        DeleteFiles op = new(fs.FileIoHandler, entries);
        IResult result = await _dialogService.BackgroundDialogAsync(
            "Deleting files",
            op.InvokeAsync
        );

        IFileSystemEntry[] left = entries.Where(e => File.Exists(e.PathToEntry) || Directory.Exists(e.PathToEntry)).ToArray();
        if (
            !result.IsOk
            && left.Length > 0
            && await RetryElevatedAsync(
                result,
                $"delete {Quoted(left)}",
                new ElevatedOperation(ElevatedKind.Delete, left.Select(e => e.PathToEntry).ToArray())
            )
        )
            return;

        ShowIfError(result);
        if (result.IsOk)
            StageSilently(entries);

        HardReload();
    }

    /// <summary>
    /// Sorts by <paramref name="sortBy"/> in the given direction (the background menu's Sort by).
    /// </summary>
    public void SetSort(SortBy sortBy, bool descending)
    {
        FileSurferSettings.SortingMode = sortBy;
        FileSurferSettings.SortReversed = descending;
        RememberFolderView();
        HardReload();
    }

    private Task SetSortBy(SortBy sortBy)
    {
        FileSurferSettings.SortReversed =
            FileSurferSettings.SortingMode == sortBy && !FileSurferSettings.SortReversed;

        FileSurferSettings.SortingMode = sortBy;
        RememberFolderView();
        HardReload();
        return Task.CompletedTask;
    }

    private async Task UndoAsync()
    {
        if (_undoRedoHistory.IsTail())
            _undoRedoHistory.MoveToPrevious();

        if (_undoRedoHistory.IsHead())
            return;

        IUndoableFileOperation op = _undoRedoHistory.Current ?? throw new UnreachableException();

        IResult result = await _dialogService.BackgroundDialogAsync(
            "Undoing Operation",
            op.UndoAsync
        );
        if (result.IsOk)
        {
            _undoRedoHistory.MoveToPrevious();
            HardReload();
        }
        else
        {
            if (FileSurferSettings.ShowUndoRedoErrorDialogs)
                ShowIfError(result);

            _undoRedoHistory.RemoveCurrent(true);
        }
    }

    private async Task RedoAsync()
    {
        _undoRedoHistory.MoveToNext();
        if (_undoRedoHistory.Current is null)
            return;

        IUndoableFileOperation op = _undoRedoHistory.Current;
        IResult result = await _dialogService.BackgroundDialogAsync(
            "Redoing Operation",
            op.InvokeAsync
        );
        if (result.IsOk)
            HardReload();
        else
        {
            if (FileSurferSettings.ShowUndoRedoErrorDialogs)
                ShowIfError(result);

            _undoRedoHistory.RemoveCurrent(true);
        }
    }

    private void SelectAll()
    {
        SelectedFiles.Clear();
        foreach (FileSystemEntryViewModel entry in FileEntries)
            SelectedFiles.Add(entry);
    }

    private void SelectNone() => SelectedFiles.Clear();

    private void InvertSelection()
    {
        HashSet<string> oldSelectionNames = SelectedFiles.Select(entry => entry.Name).ToHashSet();

        SelectedFiles.Clear();
        foreach (FileSystemEntryViewModel entry in FileEntries)
        {
            if (!oldSelectionNames.Contains(entry.Name))
                SelectedFiles.Add(entry);
        }
    }

    private void GitStage(FileSystemEntryViewModel? entry)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;

        if (IsVersionControlled)
            ShowIfError(fs.GitIntegration.StagePath(entry?.PathToEntry ?? current.Path));
    }

    private void GitUnstage(FileSystemEntryViewModel? entry)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;

        if (IsVersionControlled)
            ShowIfError(fs.GitIntegration.UnstagePath(entry?.PathToEntry ?? current.Path));
    }

    private void GitRestore(FileSystemEntryViewModel? entry)
    {
        Location current = CurrentLocation;
        IFileSystem fs = current.FileSystem;

        if (IsVersionControlled)
        {
            ShowIfError(fs.GitIntegration.RestorePath(entry?.PathToEntry ?? current.Path));
            HardReload();
        }
    }

    private void GitSwitchBranch(string branchName)
    {
        if (string.IsNullOrEmpty(branchName) || !Branches.Contains(branchName))
            return;

        string previous = CurrentBranch;
        IResult result = CurrentLocation.FileSystem.GitIntegration.SwitchBranches(branchName);
        ShowIfError(result);
        if (result.IsOk)
            HardReload();
        else
            SetCurrentBranchSilent(previous);
    }

    private void GitStash()
    {
        IFileSystem fs = CurrentLocation.FileSystem;

        if (IsVersionControlled)
        {
            ShowIfError(fs.GitIntegration.StashChanges());
            HardReload();
        }
    }

    private void GitStashPop()
    {
        IFileSystem fs = CurrentLocation.FileSystem;

        if (IsVersionControlled)
        {
            ShowIfError(fs.GitIntegration.PopChanges());
            HardReload();
        }
    }

    private async Task GitFetchAsync()
    {
        IFileSystem fs = CurrentLocation.FileSystem;

        if (!IsVersionControlled)
            return;

        IResult result = await _dialogService.BackgroundDialogAsync(
            "Fetching changes",
            () => fs.GitIntegration.FetchChangesAsync()
        );
        ShowIfError(result);
        SoftReload();
    }

    private async Task GitPullAsync()
    {
        IFileSystem fs = CurrentLocation.FileSystem;

        if (!IsVersionControlled)
            return;

        ValueResult<string> result = await _dialogService.BackgroundDialogAsync(
            "Pulling changes",
            () => fs.GitIntegration.PullChangesAsync()
        );
        if (result.IsOk)
            ShowInfo(result.Value);
        else
            ShowIfError(result);

        HardReload();
    }

    private async Task GitCommitAsync(string commitMessage)
    {
        commitMessage = commitMessage.Trim();
        IFileSystem fs = CurrentLocation.FileSystem;

        if (!IsVersionControlled)
            return;

        ValueResult<string> result = await _dialogService.BackgroundDialogAsync(
            "Commiting changes",
            () => fs.GitIntegration.CommitChangesAsync(commitMessage)
        );
        if (result.IsOk)
            ShowInfo(result.Value);
        else
            ShowIfError(result);

        HardReload();
    }

    private async Task GitPushAsync()
    {
        IFileSystem fs = CurrentLocation.FileSystem;

        if (!IsVersionControlled)
            return;

        ValueResult<string> result = await _dialogService.BackgroundDialogAsync(
            "Pushing changes",
            () => fs.GitIntegration.PushChangesAsync()
        );
        if (result.IsOk)
            ShowInfo(result.Value);
        else
            ShowIfError(result);

        SoftReload();
    }
}
