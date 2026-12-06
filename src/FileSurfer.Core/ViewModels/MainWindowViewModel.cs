using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Models.Sftp;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileInformation;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// Bundles sorting state data for easier manipulation in the view.
/// </summary>
public record struct SortInfo(SortBy SortBy, bool SortReversed);

/// <summary>
/// Bundles repository state data for easier manipulation in the view.
/// </summary>
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global")]
public record struct RepoStateInfo(string CommitsToPull, string CommitsToPush);

/// <summary>
/// Represents a location displayable in the window.
/// </summary>
public record LocationDisplay
{
    private readonly Location _location;

    /// <summary>
    /// Gets the file system label displayed for this location in history menus.
    /// </summary>
    public string Label { get; init; }

    /// <summary>
    /// Gets the full path displayed for this location in history menus.
    /// </summary>
    public string Path { get; init; }

    /// <summary>
    /// Initializes a display wrapper for a concrete navigation location.
    /// </summary>
    /// <param name="location">
    /// The underlying navigation location to expose in UI-friendly form.
    /// </param>
    public LocationDisplay(Location location)
    {
        _location = location;
        Label = location.FileSystem.GetLabel();
        Path = location.Path;
    }

    /// <summary>
    /// Returns the underlying navigation location represented by this display entry.
    /// </summary>
    /// <returns>
    /// The wrapped <see cref="Location"/> instance.
    /// </returns>
    public Location GetLocation() => _location;

    public virtual bool Equals(LocationDisplay? other) =>
        ReferenceEquals(_location, other?._location);

    public override int GetHashCode() => HashCode.Combine(Label, Path);
}

// ReSharper disable UnusedAutoPropertyAccessor.Global - Used by MainWindow
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable CollectionNeverQueried.Global
// ReSharper disable UnusedMember.Global
#pragma warning disable CA1822 // Member can be marked as static.

/// <summary>
/// The MainWindowViewModel is the ViewModel for the main window of the application.
/// <para>
/// It serves as the intermediary between the View and the Model
/// in the MVVM (Model-View-ViewModel) design pattern.
/// </para>
/// Handles data directly bound to the View.
/// </summary>
public sealed partial class MainWindowViewModel : ReactiveObject, IDisposable
{
    private const string EmptyDirMessage = "This directory is empty.";
    private const string EmptySearchMessage = "No items match your query";
    private const string NoRemoteMark = "-";
    private const string ArchiveName = "Archive";

    private readonly UndoRedoHandler<IUndoableFileOperation> _undoRedoHistory;
    // The active tab's history (see MWVMTabs.cs).
    private UndoRedoHandler<Location> _locationHistory;
    private readonly SearchManager _searchManager;
    private readonly LocalFileSystem _localFs;
    private readonly AppSession _session;
    private readonly IDialogService _dialogService;
    private readonly Action<AppTheme> _setTheme;

    private readonly List<string> _localPathsOrdered = new();
    private readonly HashSet<string> _localPaths = new();

    /// <summary>
    /// Gets the local folders visited in this window, most recent first (the address bar's
    /// history).
    /// </summary>
    public IReadOnlyList<string> RecentLocalPaths => Enumerable.Reverse(_localPathsOrdered).ToList();

    /// <summary>
    /// The apps for an item's "Open with" submenu.
    /// </summary>
    public IReadOnlyList<Views.Dialogs.OpenWithChoice> GetOpenWithApps(FileSystemEntryViewModel entry) =>
        CurrentLocation.FileSystem.FileProperties.GetOpenWithApps(entry.FileSystemEntry);

    public void OpenWithApp(FileSystemEntryViewModel entry, Views.Dialogs.OpenWithChoice app) =>
        ShowIfError(CurrentLocation.FileSystem.FileProperties.OpenWithApp(entry.FileSystemEntry, app));

    public Task<Avalonia.Media.Imaging.Bitmap?> GetAppIconAsync(string iconName) =>
        _localFs.IconProvider.GetNamedIconAsync(iconName, 16);

    /// <summary>
    /// The entries other programs add to the right-click menu, for <paramref name="paths"/> or
    /// (when empty) the open folder's background, reported to <paramref name="onUpdate"/> as
    /// sources answer (on the UI thread). Local folders only.
    /// </summary>
    public async Task GetShellMenuItemsAsync(IReadOnlyList<string> paths, bool extended, Action<IReadOnlyList<Services.Shell.ShellMenuItem>> onUpdate)
    {
        if (_localFs.ShellMenuProvider is not { } provider || !CurrentLocation.FileSystem.IsLocal())
            return;
        Services.Shell.ShellMenuRequest request = new(CurrentLocation.Path, paths, extended);
        void Post(IReadOnlyList<Services.Shell.ShellMenuItem> items) => Avalonia.Threading.Dispatcher.UIThread.Post(() => onUpdate(items));
        try
        {
            if (provider is Services.Shell.CompositeShellMenuProvider composite)
                await composite.GetItemsProgressivelyAsync(request, Post, System.Threading.CancellationToken.None);
            else
                Post(await provider.GetItemsAsync(request, System.Threading.CancellationToken.None));
        }
        catch (Exception)
        {
            // No entries from other programs this time.
        }
    }

    /// <summary>
    /// Runs a right-click entry another program added.
    /// </summary>
    public void RunShellMenuItem(Services.Shell.ShellMenuItem item)
    {
        if (item.Invoke is { } invoke)
            ShowIfError(invoke());
    }

    /// <summary>
    /// File › Delete history › Address bar history.
    /// </summary>
    public void ClearAddressHistory()
    {
        _localPathsOrdered.Clear();
        _localPaths.Clear();
    }

    /// <summary>
    /// File › Help › About.
    /// </summary>
    public void ShowAbout()
    {
        System.Reflection.Assembly app = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(MainWindowViewModel).Assembly;
        string version = app.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion.Split('+')[0]
            ?? app.GetName().Version?.ToString()
            ?? "unknown";
        _dialogService.InfoDialog(
            "About Winnux Explorer",
            $"Winnux Explorer {version}\n\nA Windows 10 style file explorer for Linux and Windows.\n.NET {Environment.Version} on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}"
        );
    }

    /// <summary>
    /// Gets or initializes the factory used to create SFTP-backed file system instances.
    /// This is provided by the platform bootstrap during startup.
    /// </summary>
    public required SftpFileSystemFactory SftpFsFactory { private get; init; }

    /// <summary>
    /// Gets or initializes the clipboard manager used for copy, cut, paste, and path-copy operations.
    /// This is provided by the platform bootstrap during startup.
    /// </summary>
    public required IClipboardManager ClipboardManager { private get; init; }

    private DateTime _lastRefreshedUtc;
    private DispatcherTimer? _refreshTimer;

    // Pushes change notifications for the current local folder; the refresh timer only polls
    // remote folders, or local ones the watcher can't cover.
    private readonly LocalDirectoryWatcher _dirWatcher = new(TimeSpan.FromMilliseconds(300));

    // Set by watcher/timer-triggered reloads: entries whose path, date and size are unchanged
    // keep their view models (and so their icons and thumbnails). Explicit reloads, e.g. after a
    // settings change, rebuild everything.
    private bool _reuseUnchangedEntries;

    /// <summary>
    /// Gets the currently active sorting mode and direction.
    /// </summary>
    public DetailsColumnWidths ColumnWidths { get; } = CreateColumnWidths();

    // Restored from settings before any folder applies its own columns.
    private static DetailsColumnWidths CreateColumnWidths()
    {
        DetailsColumnWidths columns = new();
        if (FileSurferSettings.DetailsColumns is { } saved)
            columns.Restore(saved);
        return columns;
    }

    /// <summary>
    /// Gets the currently active sorting mode and direction.
    /// </summary>
    public SortInfo SortInfo =>
        new(FileSurferSettings.SortingMode, FileSurferSettings.SortReversed);

    /// <summary>
    /// Represents locations behind the current one in location history.
    /// </summary>
    public IEnumerable<LocationDisplay> LocationsBack =>
        _locationHistory.EnumerateFromCurrentBack().Select(l => new LocationDisplay(l));

    /// <summary>
    /// Gets the current location, as the history menus show it.
    /// </summary>
    public LocationDisplay CurrentLocationDisplay => new(CurrentLocation);

    /// <summary>
    /// Represents locations ahead of the current one in location history.
    /// </summary>
    public IEnumerable<LocationDisplay> LocationsForward =>
        _locationHistory.EnumerateFromCurrentForward().Select(l => new LocationDisplay(l));

    /// <summary>
    /// Holds the breadcrumb segments derived from the current path.
    /// </summary>
    public IReadOnlyList<BreadcrumbSegment> BreadcrumbSegments
    {
        get => _breadcrumbSegments;
        private set => this.RaiseAndSetIfChanged(ref _breadcrumbSegments, value);
    }
    private IReadOnlyList<BreadcrumbSegment> _breadcrumbSegments = [];

    /// <summary>
    /// Search progress text ("Searching...", "Searching finished") while search results are shown;
    /// <see langword="null"/> otherwise.
    /// </summary>
    private string? _searchStatus;

    private void SetSearchStatus(string status)
    {
        _searchStatus = status;
        PathBoxText = status;
    }

    private void BuildBreadcrumbs(string pathBoxText)
    {
        if (_searchStatus is not null && pathBoxText == _searchStatus)
        {
            // Like Explorer's "Search Results in ...": keep the searched folder's segments and
            // append the status, instead of turning the status text into a fake path segment.
            // A This PC search shows "This PC" (Explorer's "Search Results in This PC").
            BuildPathBreadcrumbs(SearchThisPc ? ThisPcFileSystem.RootPath : CurrentLocation.Path);
            BreadcrumbSegments =
            [
                .. BreadcrumbSegments,
                new BreadcrumbSegment(
                    _searchStatus,
                    CurrentLocation.Path,
                    BreadcrumbSegments.Count,
                    HasChevron: false
                ),
            ];
            return;
        }

        BuildPathBreadcrumbs(pathBoxText);
    }

    private void BuildPathBreadcrumbs(string path)
    {
        // Network › computer (the computer's own path opens it).
        if (NetworkFileSystem.IsRootPath(path) || _session.Network?.Browser.IsComputerPath(path) == true)
        {
            BreadcrumbSegment root = new(NetworkFileSystem.RootPath, NetworkFileSystem.RootPath, 0);
            BreadcrumbSegments = NetworkFileSystem.IsRootPath(path)
                ? [root with { HasChevron = false }]
                : [root, new BreadcrumbSegment(LocalPathTools.GetFileName(path.TrimEnd('/', '\\')) is { Length: > 0 } host ? host : path, path, 1, HasChevron: false)];
            return;
        }

        if (RecycleBinFileSystem.IsRootPath(path))
        {
            BreadcrumbSegments =
            [
                new BreadcrumbSegment(RecycleBinFileSystem.RootPath, RecycleBinFileSystem.RootPath, 0, HasChevron: false),
            ];
            return;
        }

        if (ThisPcFileSystem.IsRootPath(path))
        {
            BreadcrumbSegments = [new BreadcrumbSegment(ThisPcFileSystem.RootPath, ThisPcFileSystem.RootPath, 0)];
            return;
        }

        if (QuickAccessFileSystem.IsRootPath(path))
        {
            BreadcrumbSegments = [new BreadcrumbSegment(QuickAccessFileSystem.RootPath, QuickAccessFileSystem.RootPath, 0, HasChevron: false)];
            return;
        }

        if (string.IsNullOrEmpty(path))
        {
            BreadcrumbSegments = [];
            return;
        }

        // Local folders (and zips in them) are on This PC; an SFTP server's folders aren't.
        IReadOnlyList<BreadcrumbSegment> segments = BreadcrumbSegment.FromPath(path);
        BreadcrumbSegments = _currentLocation?.FileSystem is { } fs && (fs.IsLocal() || fs is ZipFileSystem)
            ? BreadcrumbSegment.WithThisPc(segments, ThisPcFileSystem.RootPath)
            : segments;
    }

    /// <summary>
    /// Holds <see cref="FileSystemEntryViewModel"/>s displayed in the main window.
    /// </summary>
    public BulkObservableCollection<FileSystemEntryViewModel> FileEntries { get; } = new();

    /// <summary>
    /// Holds the currently selected <see cref="FileSystemEntryViewModel"/>s.
    /// </summary>
    public EntrySelection SelectedFiles { get; } = new();

    /// <summary>
    /// Gets what the file list shows: <see cref="FileEntries"/> itself, or, when grouping, header
    /// rows interleaved with the entries.
    /// </summary>
    public System.Collections.IEnumerable DisplayItems => GroupingActive ? _groupedItems : FileEntries;

    // This PC is always sectioned, as in Explorer ("Folders", "Devices and drives", "Network
    // locations"), unless another grouping is chosen.
    private bool ThisPcSections => FileSurferSettings.GroupBy == GroupBy.None && (IsThisPc || IsQuickAccessPage);

    private bool GroupingActive => FileSurferSettings.GroupBy != GroupBy.None || ThisPcSections;

    /// <summary>
    /// Gets the current grouping.
    /// </summary>
    public GroupBy CurrentGroupBy => FileSurferSettings.GroupBy;

    private readonly ObservableCollection<object> _groupedItems = new();
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);
    private bool _regroupPending;

    /// <summary>
    /// Gets the command that sets the grouping (Explorer's View > Group by).
    /// </summary>
    public ReactiveCommand<GroupBy, Unit> GroupByCommand { get; }

    /// <summary>
    /// Gets the command that collapses or expands a group.
    /// </summary>
    public ReactiveCommand<GroupHeaderViewModel, Unit> ToggleGroupCommand { get; }

    private void SetGroupBy(GroupBy groupBy)
    {
        ApplyGroupBy(groupBy);
        RememberFolderView();
    }

    private void ApplyGroupBy(GroupBy groupBy)
    {
        FileSurferSettings.GroupBy = groupBy;
        _collapsedGroups.Clear();
        if (groupBy != GroupBy.None)
            Regroup();
        this.RaisePropertyChanged(nameof(DisplayItems));
        this.RaisePropertyChanged(nameof(CurrentGroupBy));
    }

    // ---- Per-folder view settings (Explorer's "Remember each folder's view settings").

    /// <summary>
    /// Raised when a folder's remembered view mode should be shown; the window applies it.
    /// </summary>
    public event Action<DisplayMode>? ViewModeRequested;

    /// <summary>
    /// Gets the command that makes the current view the default for all folders ("Apply to
    /// Folders").
    /// </summary>
    public ReactiveCommand<Unit, Unit> ApplyViewToAllFoldersCommand { get; }

    private bool _applyingFolderView;

    private FolderView CurrentFolderView =>
        new(
            FileSurferSettings.DisplayMode,
            FileSurferSettings.SortingMode,
            FileSurferSettings.SortReversed,
            FileSurferSettings.GroupBy,
            ColumnWidths.Snapshot()
        );

    private static string FolderKey(Location location)
    {
        string path = location.FileSystem.IsLocal()
            ? LocalPathTools.NormalizePath(location.Path)
            : location.Path;
        if (location.FileSystem.IsLocal() && OperatingSystem.IsWindows())
            path = path.ToLowerInvariant();
        return $"{location.FileSystem.GetLabel()}:{path}";
    }

    // Called when the view, sort or grouping changes: remember it for the current folder.
    private void RememberFolderView()
    {
        if (_applyingFolderView || !FileSurferSettings.RememberFolderViews || _currentLocation is null)
            return;

        _session.FolderViews.Set(FolderKey(_currentLocation), CurrentFolderView);
    }

    /// <summary>
    /// Tells the view model the window switched view mode (remembered for the current folder).
    /// </summary>
    public void NotifyViewModeChanged() => RememberFolderView();

    // On entering a folder: show its remembered view, or the defaults.
    private void ApplyFolderView(Location location)
    {
        if (!FileSurferSettings.RememberFolderViews)
            return;

        // This PC opens in Tiles, where drives show their capacity bars, unless the user chose
        // another view for it.
        FolderView? defaults = _session.FolderViews.Defaults;
        if (location.FileSystem is ThisPcFileSystem && defaults is not null)
            defaults = defaults with { View = DisplayMode.TilesView };
        if ((_session.FolderViews.Get(FolderKey(location)) ?? defaults) is not { } view)
            return;

        _applyingFolderView = true;
        try
        {
            FileSurferSettings.SortingMode = view.Sort;
            FileSurferSettings.SortReversed = view.SortReversed;
            this.RaisePropertyChanged(nameof(SortInfo));
            if ((view.Columns ?? defaults?.Columns) is { } columns)
                ColumnWidths.Restore(columns);
            if (FileSurferSettings.GroupBy != view.Group)
                ApplyGroupBy(view.Group);
            if (FileSurferSettings.DisplayMode != view.View)
            {
                // Before the window subscribes (the start folder), it reads the setting on opening.
                if (ViewModeRequested is null)
                    FileSurferSettings.DisplayMode = view.View;
                else
                    ViewModeRequested.Invoke(view.View);
            }
        }
        finally
        {
            _applyingFolderView = false;
        }
    }

    private void ApplyViewToAllFolders()
    {
        _session.FolderViews.ApplyToAllFolders(CurrentFolderView);
        _dialogService.InfoDialog(
            "Folder views",
            "All folders now use this view, except ones you change from now on."
        );
    }

    private void ToggleGroup(GroupHeaderViewModel header)
    {
        if (!_collapsedGroups.Remove(header.Title))
            _collapsedGroups.Add(header.Title);
        Regroup();
    }

    // FileEntries changes one item at a time while loading; rebuild the grouped view once after.
    private void ScheduleRegroup()
    {
        if (!GroupingActive || _regroupPending)
            return;

        _regroupPending = true;
        Dispatcher.UIThread.Post(Regroup, DispatcherPriority.Background);
    }

    private void Regroup()
    {
        _regroupPending = false;
        GroupBy groupBy = FileSurferSettings.GroupBy;
        if (!GroupingActive)
            return;

        DateTime now = DateTime.Now;
        ThisPcFileSystem? thisPc = ThisPcSections ? _currentLocation?.FileSystem as ThisPcFileSystem : null;
        var groups = FileEntries
            .Select(entry =>
                (
                    Entry: entry,
                    Key: IsQuickAccessPage && ThisPcSections
                        ? entry.IsDirectory ? new GroupKey(0, "Frequent folders") : new GroupKey(1, "Recent files")
                        : thisPc is not null
                        ? FileGrouping.ThisPcSection(thisPc.DriveAt(entry.PathToEntry))
                        : FileGrouping.KeyOf(
                            groupBy,
                            entry.Name,
                            entry.IsDirectory,
                            entry.Type,
                            entry.SizeB,
                            entry.LastModTime,
                            now
                        )
                )
            )
            .GroupBy(x => x.Key)
            .OrderBy(g => g.Key.Order)
            .ThenBy(g => g.Key.Title, StringComparer.CurrentCultureIgnoreCase);

        // Rebuilding the list drops the list box's selection; put it back afterwards.
        FileSystemEntryViewModel[] selected = SelectedFiles.ToArray();

        _groupedItems.Clear();
        foreach (var group in groups)
        {
            bool collapsed = _collapsedGroups.Contains(group.Key.Title);
            _groupedItems.Add(new GroupHeaderViewModel(group.Key.Title, group.Count(), collapsed));
            if (!collapsed)
                foreach (var item in group)
                    _groupedItems.Add(item.Entry);
        }

        // Re-publish the selection so the list box re-applies it to the rebuilt items.
        HashSet<FileSystemEntryViewModel> shown = _groupedItems.OfType<FileSystemEntryViewModel>().ToHashSet();
        SelectedFiles.Clear();
        foreach (FileSystemEntryViewModel entry in selected)
            if (shown.Contains(entry))
                SelectedFiles.Add(entry);
    }

    /// <summary>
    /// Holds <see cref="FileSystemEntryViewModel"/>s displayed in Quick Access.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> QuickAccess => _session.QuickAccess;

    /// <summary>
    /// Holds the Special Folders <see cref="FileSystemEntryViewModel"/>s.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> SpecialFolders { get; } = [];

    /// <summary>
    /// Expands the navigation pane's tree down to <paramref name="path"/> (Explorer's "Expand to
    /// open folder", Ctrl+Shift+E): from the deepest special folder or drive that contains it,
    /// one level at a time. Returns the deepest node reached, or null when no tree contains it.
    /// </summary>
    public async Task<SideBarEntryViewModel?> ExpandNavigationToAsync(string path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathRooted(path))
            return null;
        string target = LocalPathTools.NormalizePath(path);

        static bool Contains(string folder, string target)
        {
            string f = LocalPathTools.NormalizePath(folder);
            if (LocalPathTools.PathsAreEqualNormalized(f, target))
                return true;
            string prefix = f.EndsWith(System.IO.Path.DirectorySeparatorChar) ? f : f + System.IO.Path.DirectorySeparatorChar;
            return target.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        SideBarEntryViewModel? node = SpecialFolders
            .Concat(Drives)
            .Where(n => !n.IsPlaceholder && !string.IsNullOrEmpty(n.PathToEntry) && Contains(n.PathToEntry, target))
            .OrderByDescending(n => n.PathToEntry.Length)
            .FirstOrDefault();

        while (node is not null && !LocalPathTools.PathsAreEqualNormalized(LocalPathTools.NormalizePath(node.PathToEntry), target))
        {
            await node.ExpandAndLoadAsync();
            SideBarEntryViewModel? next = node.Children.FirstOrDefault(c =>
                !c.IsPlaceholder && Contains(c.PathToEntry, target)
            );
            if (next is null)
                break; // a hidden folder, or one that has gone
            node = next;
        }
        return node;
    }

    /// <summary>
    /// Holds the Drives <see cref="FileSystemEntryViewModel"/>s.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> Drives { get; } = [];

    /// <summary>
    /// Holds the parameters for <see cref="SftpConnection"/>
    /// </summary>
    public ObservableCollection<SftpConnectionViewModel> SftpConnectionsVms =>
        _session.SftpConnections;

    /// <summary>
    /// Holds the frequently used folders shown under the pinned Quick Access entries.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> FrequentFolders => _session.FrequentFolders;

    /// <summary>
    /// Gets the command that pins a frequent folder to Quick Access.
    /// </summary>
    public ReactiveCommand<SideBarEntryViewModel, Unit> PinFrequentFolderCommand { get; }

    /// <summary>
    /// Gets the command that removes a folder from the frequent folders.
    /// </summary>
    public ReactiveCommand<SideBarEntryViewModel, Unit> RemoveFrequentFolderCommand { get; }

    // The placeholder location set while the window is constructed isn't a real visit.
    private bool _recordVisits;

    /// <summary>
    /// Holds the label currently displayed in the PathBox.
    /// </summary>
    public string CurrentFsLabel
    {
        get => _currentFsLabel;
        set => this.RaiseAndSetIfChanged(ref _currentFsLabel, value);
    }
    private string _currentFsLabel = string.Empty;

    /// <summary>
    /// Holds the text currently displayed in the PathBox.
    /// </summary>
    public string PathBoxText
    {
        get => _pathBoxText;
        set => this.RaiseAndSetIfChanged(ref _pathBoxText, value);
    }
    private string _pathBoxText = string.Empty;

    private Location CurrentLocation
    {
        get =>
            _currentLocation
            ?? throw new InvalidOperationException("Location was not initialized.");
        set
        {
            _currentLocation = value;
            _searchStatus = null;
            ApplyFolderView(value);
            PathBoxText = value.Path;
            CurrentFsLabel = value.FileSystem.GetLabel();
            if (FileSurferSettings.OpenInLastLocation && (value.FileSystem.IsLocal() || value.FileSystem is ThisPcFileSystem or QuickAccessFileSystem))
                FileSurferSettings.OpenIn = value.Path;

            if (value.FileSystem.IsLocal())
            {
                // Most recent last: a revisited folder moves back to the top of the history.
                if (!_localPaths.Add(value.Path))
                    _localPathsOrdered.Remove(value.Path);
                _localPathsOrdered.Add(value.Path);
            }

            SetSearchWaterMark(value);
            this.RaisePropertyChanged(nameof(IsLocal));
            this.RaisePropertyChanged(nameof(IsRecycleBin));
            this.RaisePropertyChanged(nameof(DateColumnHeader));
            this.RaisePropertyChanged(nameof(IsThisPc));
            this.RaisePropertyChanged(nameof(IsQuickAccessPage));
            this.RaisePropertyChanged(nameof(DisplayItems));
            ScheduleRegroup();
            RaiseContextualTabsChanged();
            UpdateActiveTabTitle(value);
            UpdateDirWatcher();
            if (_recordVisits && value.FileSystem.IsLocal())
                _session.RecordVisit(value.Path);
        }
    }
    private Location? _currentLocation;

    private void UpdateDirWatcher()
    {
        if (
            FileSurferSettings.AutomaticRefresh
            && _currentLocation is { } location
            && location.FileSystem.IsLocal()
        )
            _dirWatcher.Watch(location.Path);
        else
            _dirWatcher.Stop();
    }

    private bool IsCurrentDirWatched =>
        _currentLocation is { } location
        && _dirWatcher.IsWatching
        && _dirWatcher.WatchedPath == location.Path;

    private void OnWatchedDirChanged()
    {
        if (Searching)
            return;

        // Don't drop a change that arrives mid-reload: the running reload may have listed the
        // directory before it.
        if (!_loadOp.IsCompleted)
        {
            _ = _loadOp.LoadTask.ContinueWith(
                _ => OnWatchedDirChanged(),
                TaskScheduler.FromCurrentSynchronizationContext()
            );
            return;
        }

        _reuseUnchangedEntries = true;
        HardReload();
    }

    /// <summary>
    /// Gets or sets the status/info message displayed in the main window.
    /// </summary>
    public string? CurrentInfoMessage
    {
        get => _currentInfoMessage;
        set => this.RaiseAndSetIfChanged(ref _currentInfoMessage, value);
    }
    private string? _currentInfoMessage = null;

    /// <summary>
    /// Watermark that will be displayed in the Search bar.
    /// </summary>
    public string SearchWaterMark
    {
        get => _searchWaterMark;
        set => this.RaiseAndSetIfChanged(ref _searchWaterMark, value);
    }
    private string _searchWaterMark = string.Empty;

    /// <summary>
    /// Info about the current directory and selection. Will be displayed in the Status bar.
    /// </summary>
    public string SelectionInfo
    {
        get => _selectionInfo;
        set => this.RaiseAndSetIfChanged(ref _selectionInfo, value);
    }
    private string _selectionInfo = string.Empty;

    /// <summary>
    /// Indicates whether the app is searching currently.
    /// </summary>
    public bool Searching
    {
        get => _searching;
        set
        {
            this.RaiseAndSetIfChanged(ref _searching, value);
            this.RaisePropertyChanged(nameof(NotSearching));
        }
    }
    private bool _searching;

    /// <summary>
    /// Current searching query.
    /// </summary>
    public string CurrentQuery
    {
        get => _currentQuery;
        set => this.RaiseAndSetIfChanged(ref _currentQuery, value);
    }
    private string _currentQuery = string.Empty;

    /// <summary>
    /// Contains a list of current repository's branches, displayed in the "Branches" combobox.
    /// </summary>
    public ObservableCollection<string> Branches { get; } = new();

    /// <summary>
    /// Currently selected branch in the "Branches" combobox.
    /// </summary>
    public string CurrentBranch
    {
        get => _currentBranch;
        set
        {
            if (!_suppressBranchSet)
                GitSwitchBranch(value);
            this.RaiseAndSetIfChanged(ref _currentBranch, value);
        }
    }
    private string _currentBranch = string.Empty;
    private bool _suppressBranchSet = false;

    private void SetCurrentBranchSilent(string branch) =>
        Dispatcher.UIThread.Post(() =>
        {
            _suppressBranchSet = true;
            CurrentBranch = branch;
            _suppressBranchSet = false;
        });

    /// <summary>
    /// Indicates whether the current directory is version controlled.
    /// </summary>
    public bool IsVersionControlled
    {
        get => _isVersionControlled;
        set => this.RaiseAndSetIfChanged(ref _isVersionControlled, value);
    }
    private bool _isVersionControlled = false;

    /// <summary>
    /// Holds the current commit repository state info
    /// </summary>
    public RepoStateInfo RepoStateInfo
    {
        get => _repoStateInfo;
        set => this.RaiseAndSetIfChanged(ref _repoStateInfo, value);
    }
    private RepoStateInfo _repoStateInfo = new(string.Empty, string.Empty);

    /// <summary>
    /// Gets the command that opens the currently selected entry or entries.
    /// </summary>
    public ReactiveCommand<Unit, Unit> OpenEntriesCommand { get; }

    /// <summary>
    /// Gets the command that opens a specific file-system entry.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel, Unit> OpenEntryCommand { get; }

    /// <summary>
    /// Gets the command that navigates to a selected sidebar entry.
    /// </summary>
    public ReactiveCommand<SideBarEntryViewModel, Unit> OpenSideBarEntryCommand { get; }

    /// <summary>
    /// Gets the command that opens a file entry with a user-selected application.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel, Unit> OpenAsCommand { get; }

    /// <summary>
    /// Gets the command that navigates to a user-specified location path.
    /// </summary>
    public ReactiveCommand<string, Unit> SetNewLocationCommand { get; }

    /// <summary>
    /// Gets the command that opens the current context in the configured text editor.
    /// </summary>
    public ReactiveCommand<Unit, Unit> OpenInNotepadCommand { get; }

    /// <summary>
    /// Gets the command that adds an entry to Quick Access.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel?, Unit> AddToQuickAccessCommand { get; }

    /// <summary>
    /// Gets the ribbon command that pins the selected entries to Quick Access, or the current
    /// folder when nothing is selected.
    /// </summary>
    public ReactiveCommand<Unit, Unit> PinSelectionToQuickAccessCommand { get; }

    /// <summary>
    /// Gets the command that creates shortcuts to the clipboard's files in the current folder.
    /// </summary>
    public ReactiveCommand<Unit, Unit> PasteShortcutCommand { get; }

    /// <summary>
    /// Gets the command that archives the selected entries.
    /// </summary>
    public ReactiveCommand<Unit, Task> AddToArchiveCommand { get; }

    /// <summary>
    /// Gets the command that extracts selected archive entries.
    /// </summary>
    public ReactiveCommand<Unit, Task> ExtractArchiveCommand { get; }

    /// <summary>
    /// Gets the command that navigates backward in location history.
    /// </summary>
    public ReactiveCommand<LocationDisplay?, Unit> GoBackCommand { get; }

    /// <summary>
    /// Gets the command that navigates forward in location history.
    /// </summary>
    public ReactiveCommand<LocationDisplay?, Unit> GoForwardCommand { get; }

    /// <summary>
    /// Gets the command that navigates to the parent directory.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GoUpCommand { get; }

    /// <summary>
    /// Gets the command that navigates to the user's home directory.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GoHomeCommand { get; }

    /// <summary>
    /// Gets the command that reloads the current location contents.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ReloadCommand { get; }

    /// <summary>
    /// Gets the command that opens a terminal rooted at the current location.
    /// </summary>
    public ReactiveCommand<Unit, Unit> OpenTerminalCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenElevatedTerminalCommand { get; }

    /// <summary>
    /// Gets the command that performs a recursive search for matching entry names.
    /// </summary>
    public ReactiveCommand<string, Task> SearchCommand { get; }

    /// <summary>
    /// Gets the command that cancels the active search and restores normal view state.
    /// </summary>
    public ReactiveCommand<Unit, Unit> CancelSearchCommand { get; }

    /// <summary>
    /// Gets the command that creates a new file.
    /// </summary>
    public ReactiveCommand<Unit, Unit> NewFileCommand { get; }

    /// <summary>
    /// Gets the command that creates "New Text Document.txt" (Explorer's New › Text Document).
    /// </summary>
    public ReactiveCommand<Unit, Unit> NewTextDocumentCommand { get; }

    /// <summary>
    /// Gets the command that opens a new window at the current local folder (Ctrl+N).
    /// </summary>
    public ReactiveCommand<Unit, Unit> NewWindowCommand { get; }

    /// <summary>
    /// Gets the command that opens a local folder in a new window (Explorer's "Open in new window").
    /// </summary>
    public ReactiveCommand<string, Unit> OpenInNewWindowCommand { get; }

    /// <summary>
    /// Gets the command that opens a terminal in a given local folder (Shift+right-click
    /// "Open terminal here").
    /// </summary>
    public ReactiveCommand<string, Unit> OpenTerminalAtCommand { get; }

    /// <summary>
    /// Gets the command that opens This PC (user folders and drives).
    /// </summary>
    public ReactiveCommand<Unit, Unit> OpenThisPcCommand { get; }

    /// <summary>
    /// Gets or sets Home › Delete › "Show recycle confirmation".
    /// </summary>
    public bool ShowRecycleConfirmation
    {
        get => FileSurferSettings.ShowRecycleConfirmation;
        set
        {
            FileSurferSettings.ShowRecycleConfirmation = value;
            this.RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Gets the command that opens the Quick access page.
    /// </summary>
    public ReactiveCommand<Unit, Unit> OpenQuickAccessPageCommand { get; }

    /// <summary>
    /// Gets the command that opens the Recycle Bin.
    /// </summary>
    public ReactiveCommand<Unit, Unit> OpenRecycleBinCommand { get; }

    /// <summary>
    /// Gets the command that restores the selected Recycle Bin items.
    /// </summary>
    public ReactiveCommand<Unit, Unit> RestoreSelectedCommand { get; }

    /// <summary>
    /// Gets the command that restores everything in the Recycle Bin.
    /// </summary>
    public ReactiveCommand<Unit, Unit> RestoreAllCommand { get; }

    /// <summary>
    /// Gets the command that permanently deletes everything in the Recycle Bin.
    /// </summary>
    public ReactiveCommand<Unit, Unit> EmptyRecycleBinCommand { get; }

    /// <summary>
    /// Gets whether the Recycle Bin is the current location (shows its Manage tab and menu items).
    /// </summary>
    public bool IsRecycleBin => _currentLocation?.FileSystem is RecycleBinFileSystem;

    /// <summary>
    /// Gets the date column's header: Explorer's Recycle Bin shows when items were deleted.
    /// </summary>
    public string DateColumnHeader => IsRecycleBin ? "Date Deleted" : "Modified";

    /// <summary>
    /// Gets whether This PC is open (its ribbon has Computer in place of Home and Share).
    /// </summary>
    public bool IsThisPc => _currentLocation?.FileSystem is ThisPcFileSystem;

    /// <summary>
    /// Gets whether the Quick access page is open.
    /// </summary>
    public bool IsQuickAccessPage => _currentLocation?.FileSystem is QuickAccessFileSystem;

    /// <summary>
    /// Renders a local document's preview (PDF, office files, SVG...) for the preview pane.
    /// </summary>
    /// <summary>
    /// Gets the system's document previewers (Windows preview handlers), if any.
    /// </summary>
    public Services.Shell.IShellPreviews? ShellPreviews => _localFs.ShellPreviews;

    public Task<Avalonia.Media.Imaging.Bitmap?> RenderPreviewAsync(string path, int size) =>
        _localFs.IconProvider.GetPreviewAsync(path, size);

    /// <summary>
    /// Gets whether This PC's Computer tab offers Map / Disconnect network drive (Windows).
    /// </summary>
    public bool CanMapNetworkDrives => _localFs.NetworkMounter?.CanMapDrives == true;

    /// <summary>
    /// Gets whether This PC's Computer tab offers Connect to server (GVfs on Linux).
    /// </summary>
    public bool CanConnectToServer => _localFs.NetworkMounter?.CanMount("smb://server/share") == true;

    /// <summary>
    /// Gets whether this platform can show the Recycle Bin.
    /// </summary>
    public bool IsRecycleBinSupported => _session.RecycleBin.IsSupported;

    /// <summary>
    /// Gets whether the Network folder is offered (the platform can browse the network).
    /// </summary>
    public bool HasNetwork => _session.Network is not null;

    public ReactiveCommand<Unit, Unit> OpenNetworkCommand { get; private set; } = null!;

    /// <summary>
    /// Gets whether the Recycle Bin is in the navigation tree: as in Explorer, only with
    /// "Show all folders".
    /// </summary>
    public bool ShowRecycleBinInTree => IsRecycleBinSupported && FileSurferSettings.ShowAllFolders;

    /// <summary>
    /// Gets or sets whether the navigation tree's Quick access node is expanded.
    /// </summary>
    public bool QuickAccessExpanded
    {
        get => _quickAccessExpanded;
        set => this.RaiseAndSetIfChanged(ref _quickAccessExpanded, value);
    }
    private bool _quickAccessExpanded = true;

    /// <summary>
    /// Gets or sets whether the navigation tree's This PC node is expanded.
    /// </summary>
    public bool ThisPcExpanded
    {
        get => _thisPcExpanded;
        set => this.RaiseAndSetIfChanged(ref _thisPcExpanded, value);
    }
    private bool _thisPcExpanded = true;

    /// <summary>
    /// Gets the command that safely removes a drive (unmount, then eject or power off).
    /// </summary>
    public ReactiveCommand<SideBarEntryViewModel, Unit> EjectDriveCommand { get; }

    /// <summary>
    /// Gets the command that unmounts a drive.
    /// </summary>
    public ReactiveCommand<SideBarEntryViewModel, Unit> UnmountDriveCommand { get; }

    /// <summary>
    /// Opens a new window at the given directory; provided by the app.
    /// </summary>
    public Action<string?>? OpenNewWindow { private get; init; }

    /// <summary>
    /// Gets the command that creates a new directory.
    /// </summary>
    public ReactiveCommand<Unit, Unit> NewDirCommand { get; }

    /// <summary>
    /// Gets the command that renames selected entries.
    /// </summary>
    public ReactiveCommand<string, Unit> RenameCommand { get; }

    /// <summary>
    /// Gets the command that cuts selected entries to the clipboard.
    /// </summary>
    public ReactiveCommand<Unit, Unit> CutCommand { get; }

    /// <summary>
    /// Gets the command that copies selected entries to the clipboard.
    /// </summary>
    public ReactiveCommand<Unit, Unit> CopyCommand { get; }

    /// <summary>
    /// Gets the command that copies the selected entry path (or current path) to the clipboard.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel?, Task> CopyPathCommand { get; }

    /// <summary>
    /// Gets the ribbon command that copies the quoted paths of the selected entries, one per line
    /// (the current folder when nothing is selected), like Explorer's Copy path.
    /// </summary>
    public ReactiveCommand<Unit, Unit> CopySelectionPathsCommand { get; }

    /// <summary>
    /// Gets the command that creates a shortcut for the given entry.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel, Unit> CreateShortcutCommand { get; }

    /// <summary>
    /// Gets the command that flattens a selected folder into the current directory.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel, Task> FlattenFolderCommand { get; }

    /// <summary>
    /// Gets the command that shows the properties dialog for a selected entry.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel, Unit> ShowPropertiesCommand { get; }

    /// <summary>
    /// Gets the command that starts synchronization between local and remote directories.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel?, Task> SyncDirCommand { get; }

    /// <summary>
    /// Gets the command that pastes clipboard entries into the current location.
    /// </summary>
    public ReactiveCommand<Unit, Task> PasteCommand { get; }

    /// <summary>
    /// Gets the command that moves selected entries to trash.
    /// </summary>
    public ReactiveCommand<Unit, Task> MoveToTrashCommand { get; }

    /// <summary>
    /// Gets the command that permanently deletes selected entries.
    /// </summary>
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }

    /// <summary>
    /// Gets the command that changes the active sort key.
    /// </summary>
    public ReactiveCommand<SortBy, Unit> SetSortByCommand { get; }

    /// <summary>
    /// Gets the command that undoes the most recent undoable file operation.
    /// </summary>
    public ReactiveCommand<Unit, Unit> UndoCommand { get; }

    /// <summary>
    /// Gets the command that redoes the most recently undone file operation.
    /// </summary>
    public ReactiveCommand<Unit, Unit> RedoCommand { get; }

    /// <summary>
    /// Gets the command that selects all visible entries.
    /// </summary>
    public ReactiveCommand<Unit, Unit> SelectAllCommand { get; }

    /// <summary>
    /// Gets the command that clears the current selection.
    /// </summary>
    public ReactiveCommand<Unit, Unit> SelectNoneCommand { get; }

    /// <summary>
    /// Gets the command that inverts the current selection.
    /// </summary>
    public ReactiveCommand<Unit, Unit> InvertSelectionCommand { get; }

    /// <summary>
    /// Gets the command that opens a configured SFTP connection.
    /// </summary>
    public ReactiveCommand<SftpConnectionViewModel, Unit> OpenSftpCommand { get; }

    /// <summary>
    /// Gets the command that closes an opened SFTP connection.
    /// </summary>
    public ReactiveCommand<SftpConnectionViewModel, Unit> CloseSftpCommand { get; }

    /// <summary>
    /// Gets the command that stages a file for Git commit.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel?, Unit> GitStageCommand { get; }

    /// <summary>
    /// Gets the command that unstages a file from Git commit.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel?, Unit> GitUnstageCommand { get; }

    /// <summary>
    /// Gets the command that restores file changes from Git.
    /// </summary>
    public ReactiveCommand<FileSystemEntryViewModel?, Unit> GitRestoreCommand { get; }

    /// <summary>
    /// Gets the command that creates a Git stash from local changes.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GitStashCommand { get; }

    /// <summary>
    /// Gets the command that reapplies and drops the latest Git stash.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GitStashPopCommand { get; }

    /// <summary>
    /// Gets the command that fetches remote Git changes.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GitFetchCommand { get; }

    /// <summary>
    /// Gets the command that pulls remote Git changes.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GitPullCommand { get; }

    /// <summary>
    /// Gets the command that creates a Git commit with the specified message.
    /// </summary>
    public ReactiveCommand<string, Unit> GitCommitCommand { get; }

    /// <summary>
    /// Gets the command that pushes commits to the configured remote.
    /// </summary>
    public ReactiveCommand<Unit, Unit> GitPushCommand { get; }

    /// <summary>
    /// Gets whether at least one file-system entry is currently selected.
    /// </summary>
    public bool SelectionNotEmpty => SelectedFiles.Count > 0;

    public bool IsRibbonTabbed
    {
        get => _isRibbonTabbed;
        set => this.RaiseAndSetIfChanged(ref _isRibbonTabbed, value);
    }
    private bool _isRibbonTabbed;

    /// <summary>
    /// Gets whether the ribbon is minimized to its tab names (Explorer's Ctrl+F1).
    /// </summary>
    public bool IsRibbonMinimized
    {
        get => _isRibbonMinimized;
        set => this.RaiseAndSetIfChanged(ref _isRibbonMinimized, value);
    }
    private bool _isRibbonMinimized;

    /// <summary>
    /// Minimizes or expands the ribbon (Ctrl+F1, the chevron, double-clicking a tab). From the
    /// compact toolbar it brings back the expanded ribbon.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleRibbonMinimizedCommand { get; }

    public ReactiveCommand<Unit, Task> InstallPackageCommand { get; }

    public ReactiveCommand<string?, Unit> MoveToCommand { get; }
    public ReactiveCommand<string?, Unit> CopyToCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleRibbonModeCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleHiddenItemsCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleExtensionsCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleItemCheckboxesCommand { get; }
    public ReactiveCommand<Unit, Unit> HideSelectedItemsCommand { get; }

    public bool ShowHiddenFiles
    {
        get => _showHiddenFiles;
        private set => this.RaiseAndSetIfChanged(ref _showHiddenFiles, value);
    }
    private bool _showHiddenFiles;

    public bool ShowExtensions
    {
        get => _showExtensions;
        private set => this.RaiseAndSetIfChanged(ref _showExtensions, value);
    }
    private bool _showExtensions;

    public bool ShowItemCheckboxes
    {
        get => _showItemCheckboxes;
        private set => this.RaiseAndSetIfChanged(ref _showItemCheckboxes, value);
    }
    private bool _showItemCheckboxes;

    /// <summary>
    /// Gets whether backward navigation is currently possible.
    /// </summary>
    public bool CanGoBack => _locationHistory.GetPrevious() is not null;

    /// <summary>
    /// Gets whether forward navigation is currently possible.
    /// </summary>
    public bool CanGoForward => _locationHistory.GetNext() is not null;

    /// <summary>
    /// Gets whether the currently displayed file system is local.
    /// </summary>
    public bool IsLocal => CurrentLocation.FileSystem.IsLocal();

    /// <summary>
    /// Gets whether the view model is currently not in search mode.
    /// </summary>
    public bool NotSearching => !Searching;

    /// <summary>
    /// Initializes the main window view model with required services and the initial location.
    /// </summary>
    /// <param name="initialDir">
    /// The initial local directory path to open when the window starts.
    /// </param>
    /// <param name="localFs">
    /// The local file-system integration used for browsing and file operations.
    /// </param>
    /// <param name="dialogService">
    /// The dialog service used to present input, confirmation, info, and progress dialogs.
    /// </param>
    /// <param name="setTheme">
    /// Callback that applies theme changes at the application level.
    /// </param>
    public MainWindowViewModel(
        string initialDir,
        AppSession session,
        IDialogService dialogService,
        Action<AppTheme> setTheme
    )
    {
        StartupTrace.Mark("view model: start");
        _session = session;
        _localFs = session.LocalFs;
        // Placeholder until SetInitialLocation; set directly so it isn't recorded as visited.
        _currentLocation = new Location(_localFs, _localFs.LocalFileInfoProvider.GetRoot());
        _dialogService = dialogService;
        _setTheme = setTheme;

        _searchManager = new SearchManager(SetSearchStatus, entry => FileEntries.Add(entry));
        _dirWatcher.Changed += () => Dispatcher.UIThread.Post(OnWatchedDirChanged);
        _undoRedoHistory = new UndoRedoHandler<IUndoableFileOperation>();
        _locationHistory = NewHistory();
        InitializeTabs();

        IObservable<bool> canGoForward = this.WhenAnyValue(x => x.CanGoForward);
        IObservable<bool> canGoBack = this.WhenAnyValue(x => x.CanGoBack);
        IObservable<bool> local = this.WhenAnyValue(x => x.IsLocal);
        IObservable<bool> notSearching = this.WhenAnyValue(x => x.NotSearching);
        IObservable<bool> selection = this.WhenAnyValue(x => x.SelectionNotEmpty);
        IObservable<bool> localNotSearching = local.CombineLatest(notSearching, (l, nS) => l && nS);
        IObservable<bool> localSelection = local.CombineLatest(selection, (l, sl) => l && sl);
        IObservable<bool> notLocalNotSearching = local.CombineLatest(
            notSearching,
            (loc, nSearch) => !loc && nSearch
        );

        OpenEntriesCommand = ReactiveCommand.CreateFromTask(
            () => SelectedFiles.Count == 1 ? OpenEntryAsync(SelectedFiles[0]) : OpenEntries(),
            local
        );
        OpenEntryCommand = ReactiveCommand.CreateFromTask<FileSystemEntryViewModel>(OpenEntryAsync);
        OpenSideBarEntryCommand = ReactiveCommand.CreateFromTask<SideBarEntryViewModel>(
            OpenSideBarEntryAsync
        );
        OpenInNotepadCommand = ReactiveCommand.Create(OpenInNotepad, local);
        OpenAsCommand = ReactiveCommand.Create<FileSystemEntryViewModel>(OpenAs, local);
        SetNewLocationCommand = ReactiveCommand.CreateFromTask<string>(SetNewLocationAsync);
        AddToQuickAccessCommand = ReactiveCommand.Create<FileSystemEntryViewModel?>(
            AddToQuickAccess,
            local
        );
        PinSelectionToQuickAccessCommand = ReactiveCommand.Create(PinSelectionToQuickAccess, local);
        PasteShortcutCommand = ReactiveCommand.CreateFromTask(PasteShortcutAsync, localNotSearching);
        CopySelectionPathsCommand = ReactiveCommand.CreateFromTask(CopySelectionPathsAsync);
        AddToArchiveCommand = ReactiveCommand.Create(AddToArchiveAsync, localNotSearching);
        ExtractArchiveCommand = ReactiveCommand.Create(ExtractArchiveAsync, localNotSearching);
        InstallPackageCommand = ReactiveCommand.Create(InstallPackageAsync, localNotSearching);
        GoBackCommand = ReactiveCommand.CreateFromTask<LocationDisplay?>(
            l => l is null ? GoBackAsync() : GoBackToLocationAsync(l),
            canGoBack
        );
        GoForwardCommand = ReactiveCommand.CreateFromTask<LocationDisplay?>(
            l => l is null ? GoForwardAsync() : GoForwardToLocationAsync(l),
            canGoForward
        );
        GoUpCommand = ReactiveCommand.CreateFromTask(GoUpAsync);
        GoHomeCommand = ReactiveCommand.CreateFromTask(GoHomeAsync);
        MoveToCommand = ReactiveCommand.CreateFromTask<string?>(dest => TransferSelectionToAsync(dest, move: true), localSelection);
        CopyToCommand = ReactiveCommand.CreateFromTask<string?>(dest => TransferSelectionToAsync(dest, move: false), localSelection);
        ToggleRibbonModeCommand = ReactiveCommand.Create(ToggleRibbonMode);
        _isRibbonTabbed = FileSurferSettings.RibbonMode == RibbonMode.Tabbed;
        _isRibbonMinimized = FileSurferSettings.RibbonMinimized;
        ToggleRibbonMinimizedCommand = ReactiveCommand.Create(ToggleRibbonMinimized);
        ToggleHiddenItemsCommand = ReactiveCommand.Create(ToggleHiddenItems);
        ToggleExtensionsCommand = ReactiveCommand.Create(ToggleExtensions);
        ToggleItemCheckboxesCommand = ReactiveCommand.Create(ToggleItemCheckboxes);
        HideSelectedItemsCommand = ReactiveCommand.Create(HideSelectedItems, localSelection);
        ReloadCommand = ReactiveCommand.Create(HardReload, notSearching);
        OpenTerminalCommand = ReactiveCommand.Create(OpenTerminal, localNotSearching);
        OpenTerminalAtCommand = ReactiveCommand.Create<string>(
            path => ShowIfError(_localFs.LocalShellHandler.OpenTerminalAt(path))
        );
        OpenElevatedTerminalCommand = ReactiveCommand.Create(OpenElevatedTerminal, localNotSearching);
        SearchCommand = ReactiveCommand.Create<string, Task>(SearchAsync);
        CancelSearchCommand = ReactiveCommand.CreateFromTask(CancelSearchAndGoBackAsync);
        NewFileCommand = ReactiveCommand.CreateFromTask(NewFileAsync, notSearching);
        NewTextDocumentCommand = ReactiveCommand.CreateFromTask(NewTextDocumentAsync, notSearching);
        OpenThisPcCommand = ReactiveCommand.CreateFromTask(OpenThisPcAsync);
        OpenQuickAccessPageCommand = ReactiveCommand.CreateFromTask(
            () => SetLocationAsync(new Location(_session.QuickAccessPage, QuickAccessFileSystem.RootPath))
        );
        GroupByCommand = ReactiveCommand.Create<GroupBy>(SetGroupBy);
        ApplyViewToAllFoldersCommand = ReactiveCommand.Create(ApplyViewToAllFolders);
        ToggleGroupCommand = ReactiveCommand.Create<GroupHeaderViewModel>(ToggleGroup);
        IObservable<bool> inBin = this.WhenAnyValue(x => x.IsRecycleBin);
        OpenRecycleBinCommand = ReactiveCommand.CreateFromTask(OpenRecycleBinAsync);
        OpenNetworkCommand = ReactiveCommand.CreateFromTask(OpenNetworkAsync);
        RestoreSelectedCommand = ReactiveCommand.CreateFromTask(
            RestoreSelectedAsync,
            inBin.CombineLatest(selection, (b, s) => b && s)
        );
        RestoreAllCommand = ReactiveCommand.CreateFromTask(RestoreAllAsync, inBin);
        EmptyRecycleBinCommand = ReactiveCommand.CreateFromTask(EmptyRecycleBinAsync);
        EjectDriveCommand = ReactiveCommand.CreateFromTask<SideBarEntryViewModel>(
            entry => ReleaseDriveAsync(entry, eject: true)
        );
        UnmountDriveCommand = ReactiveCommand.CreateFromTask<SideBarEntryViewModel>(
            entry => ReleaseDriveAsync(entry, eject: false)
        );
        NewWindowCommand = ReactiveCommand.Create(
            () => OpenNewWindow?.Invoke(CurrentLocation.FileSystem.IsLocal() ? CurrentLocation.Path : null)
        );
        OpenInNewWindowCommand = ReactiveCommand.Create<string>(path => OpenNewWindow?.Invoke(path));
        NewDirCommand = ReactiveCommand.CreateFromTask(NewDirAsync, notSearching);
        RenameCommand = ReactiveCommand.CreateFromTask<string>(RenameAsync, selection);
        CutCommand = ReactiveCommand.CreateFromTask(CutAsync, selection);
        CopyCommand = ReactiveCommand.CreateFromTask(CopyAsync, selection);
        CopyPathCommand = ReactiveCommand.Create<FileSystemEntryViewModel?, Task>(CopyPathAsync);
        CreateShortcutCommand = ReactiveCommand.CreateFromTask<FileSystemEntryViewModel>(CreateShortcutAsync);
        FlattenFolderCommand = ReactiveCommand.Create<FileSystemEntryViewModel, Task>(
            FlattenFolderAsync
        );
        ShowPropertiesCommand = ReactiveCommand.Create<FileSystemEntryViewModel>(ShowProperties);
        SyncDirCommand = ReactiveCommand.Create<FileSystemEntryViewModel?, Task>(
            SynchronizeDirAsync,
            notLocalNotSearching
        );
        PasteCommand = ReactiveCommand.Create(PasteAsync, notSearching);
        MoveToTrashCommand = ReactiveCommand.Create(MoveToTrashAsync, localSelection);
        DeleteCommand = ReactiveCommand.CreateFromTask(Delete, selection);
        SetSortByCommand = ReactiveCommand.CreateFromTask<SortBy>(SetSortBy);
        UndoCommand = ReactiveCommand.CreateFromTask(UndoAsync);
        RedoCommand = ReactiveCommand.CreateFromTask(RedoAsync);
        SelectAllCommand = ReactiveCommand.Create(SelectAll);
        SelectNoneCommand = ReactiveCommand.Create(SelectNone);
        InvertSelectionCommand = ReactiveCommand.Create(InvertSelection);
        OpenSftpCommand = ReactiveCommand.CreateFromTask<SftpConnectionViewModel>(
            OpenSftpConnectionAsync
        );
        CloseSftpCommand = ReactiveCommand.CreateFromTask<SftpConnectionViewModel>(
            CloseSftpConnection
        );
        GitStageCommand = ReactiveCommand.Create<FileSystemEntryViewModel?>(GitStage);
        GitUnstageCommand = ReactiveCommand.Create<FileSystemEntryViewModel?>(GitUnstage);
        GitRestoreCommand = ReactiveCommand.Create<FileSystemEntryViewModel?>(GitRestore);
        GitStashCommand = ReactiveCommand.Create(GitStash);
        GitStashPopCommand = ReactiveCommand.Create(GitStashPop);
        GitFetchCommand = ReactiveCommand.CreateFromTask(GitFetchAsync);
        GitPullCommand = ReactiveCommand.CreateFromTask(GitPullAsync);
        GitCommitCommand = ReactiveCommand.CreateFromTask<string>(GitCommitAsync);
        GitPushCommand = ReactiveCommand.CreateFromTask(GitPushAsync);

        PinFrequentFolderCommand = ReactiveCommand.Create<SideBarEntryViewModel>(entry =>
        {
            if (QuickAccess.Any(q => LocalPathTools.PathsAreEqualNormalized(
                    LocalPathTools.NormalizePath(q.PathToEntry), LocalPathTools.NormalizePath(entry.PathToEntry))))
                return;
            QuickAccess.Add(
                new SideBarEntryViewModel(
                    _localFs,
                    new DirectoryEntry(entry.PathToEntry, LocalPathTools.Instance)
                )
            );
        });
        RemoveFrequentFolderCommand = ReactiveCommand.Create<SideBarEntryViewModel>(entry =>
            _session.ForgetFrequentFolder(entry.PathToEntry)
        );

        // Details columns: saved whenever they change, and remembered for the current folder.
        ColumnWidths.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DetailsColumnWidths.ShowDimensions) or nameof(DetailsColumnWidths.ShowLength))
                StartMediaDetails();
            FileSurferSettings.DetailsColumns = ColumnWidths.Snapshot();
            RememberFolderView();
        };

        _recordVisits = true;
        StartupTrace.Mark("view model: commands created");
        LoadDrives();
        StartupTrace.Mark("view model: drives loaded");
        if (_localFs.VolumeManager is { } volumeManager)
            volumeManager.VolumesChanged += OnVolumesChanged;
        _localFs.LocalFileInfoProvider.WatchNetworkLocations(OnVolumesChanged);
        StartupTrace.Mark("view model: watching volumes");
        LoadSettings(false);
        StartupTrace.Mark("view model: settings applied");
        SetInitialLocation(initialDir);
        StartupTrace.Mark("view model: initial location set");
        FileSurferSettings.SettingsChanged += OnSettingsChanged;
        SelectedFiles.CollectionChanged += UpdateSelectionInfo;
        FileEntries.CollectionChanged += UpdateSelectionInfo;
        // Drives load after the first location; the Drive Tools tab depends on them.
        Drives.CollectionChanged += (_, _) => RaiseContextualTabsChanged();
        FileEntries.CollectionChanged += (_, _) => ScheduleRegroup();
        // Entries that leave the list are no longer selected. (The list box used to do this through
        // a two-way SelectedItems binding; without it, stale entries would stay "selected" after
        // navigating, and commands such as Delete act on SelectedFiles.)
        FileEntries.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
                SelectedFiles.Clear();
            else if (e.OldItems is not null)
                foreach (FileSystemEntryViewModel removed in e.OldItems.OfType<FileSystemEntryViewModel>())
                    SelectedFiles.Remove(removed);
        };
        this.WhenAnyValue(x => x.PathBoxText).Subscribe(BuildBreadcrumbs);
    }

    private void OnSettingsChanged()
    {
        LoadSettings(true);
        ApplyShowTabs();
    }

    /// <summary>
    /// Lists the subdirectories of <paramref name="path"/> on the current file system, sorted by
    /// name, for the address bar's chevron menus.
    /// </summary>
    public async Task<IReadOnlyList<(string Name, string Path)>> GetSubdirectoriesAsync(string path)
    {
        // This PC's chevron: its folders, then its drives, in the page's own order.
        if (ThisPcFileSystem.IsRootPath(path))
        {
            ValueResult<DirectoryContents> thisPc = await _session.ThisPc.FileInfoProvider.GetPathEntriesAsync(
                path,
                FileSurferSettings.ShowHiddenFiles,
                FileSurferSettings.ShowProtectedFiles,
                System.Threading.CancellationToken.None
            );
            return thisPc.IsOk ? thisPc.Value.Dirs.Select(d => (d.Name, d.PathToEntry)).ToList() : [];
        }

        ValueResult<DirectoryContents> result =
            await CurrentLocation.FileSystem.FileInfoProvider.GetPathEntriesAsync(
                path,
                FileSurferSettings.ShowHiddenFiles,
                FileSurferSettings.ShowProtectedFiles,
                System.Threading.CancellationToken.None
            );
        if (!result.IsOk)
            return [];

        return result
            .Value.Dirs.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => (d.Name, d.PathToEntry))
            .ToList();
    }

    private void LoadDrives()
    {
        if (_localFs.VolumeManager is { } volumes)
        {
            _ = LoadVolumesAsync(volumes);
            return;
        }
        LoadStaticDrives();
    }

    private void LoadStaticDrives()
    {
        Drives.Clear();
        foreach (DriveEntryInfo driveEntry in _localFs.LocalFileInfoProvider.GetDrives())
            Drives.Add(new SideBarEntryViewModel(_localFs, driveEntry));
        AddNetworkLocations();
    }

    // Network locations (SMB shares, SFTP mounts, phones...) follow the local drives.
    private void AddNetworkLocations()
    {
        foreach (DriveEntryInfo location in _localFs.LocalFileInfoProvider.GetNetworkLocations())
            if (!Drives.Any(d => d.PathToEntry == location.PathToEntry))
                Drives.Add(new SideBarEntryViewModel(_localFs, location));
    }

    private async Task LoadVolumesAsync(IVolumeManager volumes)
    {
        IReadOnlyList<VolumeInfo>? list = await volumes.GetVolumesAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (list is null) // backend unavailable (no system bus, sandbox): static list
            {
                LoadStaticDrives();
                return;
            }

            Drives.Clear();
            foreach (VolumeInfo volume in list)
                Drives.Add(new SideBarEntryViewModel(_localFs, new DriveEntryInfo(volume)));
            AddNetworkLocations();
        });
    }

    private void OnVolumesChanged() => Dispatcher.UIThread.Post(LoadDrives);

    private void SetInitialLocation(string localPath)
    {
        // "This PC" and "Recycle Bin" are virtual folders (Explorer's "Open File Explorer to:
        // This PC").
        if (
            ThisPcFileSystem.IsRootPath(localPath)
            || RecycleBinFileSystem.IsRootPath(localPath)
            || QuickAccessFileSystem.IsRootPath(localPath)
            || NetworkFileSystem.IsRootPath(localPath)
        )
        {
            // The root is only a starting point here: kept out of the history, so Back is off.
            Location root = new(_localFs, _localFs.LocalFileInfoProvider.GetRoot());
            SetLocationNoHistoryAsync(root).ContinueWith(
                _ => SetNewLocationAsync(localPath),
                TaskScheduler.FromCurrentSynchronizationContext()
            );
            return;
        }

        Location requestedLocation = new(_localFs, localPath);
        Task t = Task.CompletedTask;
        if (!requestedLocation.Exists())
        {
            Location root = new(_localFs, _localFs.LocalFileInfoProvider.GetRoot());
            t = SetLocationAsync(root);
        }
        t.ContinueWith(
            _ => SetLocationAsync(requestedLocation),
            TaskScheduler.FromCurrentSynchronizationContext()
        );
    }

    private void LoadSettings(bool reload)
    {
        if (!FileSurferSettings.ShowSpecialFolders)
            SpecialFolders.Clear();
        else if (SpecialFolders.Count == 0)
            foreach (SideBarEntryViewModel entry in GetSpecialFolders())
                SpecialFolders.Add(entry);

        if (!FileSurferSettings.AutomaticRefresh)
        {
            _refreshTimer?.Stop();
            _refreshTimer = null;
        }
        else if (_refreshTimer is null)
        {
            _refreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(FileSurferSettings.AutomaticRefreshInterval),
            };
            _lastRefreshedUtc = DateTime.UtcNow;
            _refreshTimer.Tick += (_, _) => _ = CheckForUpdatesAsync();
            _refreshTimer.Start();
        }

        UpdateDirWatcher();

        IsRibbonTabbed = FileSurferSettings.RibbonMode == RibbonMode.Tabbed;
        IsRibbonMinimized = FileSurferSettings.RibbonMinimized;
        ShowHiddenFiles = FileSurferSettings.ShowHiddenFiles;
        ShowExtensions = FileSurferSettings.ShowExtensions;
        ShowItemCheckboxes = FileSurferSettings.ShowItemCheckboxes;
        this.RaisePropertyChanged(nameof(ShowRecycleBinInTree));
        _setTheme(FileSurferSettings.Theme);
        if (reload)
            HardReload();
    }

    private IEnumerable<SideBarEntryViewModel> GetSpecialFolders() =>
        _localFs
            .LocalFileInfoProvider.GetSpecialFolders()
            .Where(dirPath => !string.IsNullOrEmpty(dirPath))
            .Select(path => new SideBarEntryViewModel(
                _localFs,
                new DirectoryEntry(path, LocalPathTools.Instance),
                expandable: true
            ));

    private void UpdateSelectionInfo(object? sender, NotifyCollectionChangedEventArgs? args)
    {
        string selectionInfo = FileEntries.Count == 1 ? "1 item" : $"{FileEntries.Count} items";

        if (SelectedFiles.Count == 1)
            selectionInfo += "  |  1 item selected";
        else if (SelectedFiles.Count > 1)
            selectionInfo += $"  |  {SelectedFiles.Count} items selected";

        bool displaySize = SelectedFiles.Count >= 1;
        long sizeSum = 0;
        foreach (FileSystemEntryViewModel entry in SelectedFiles)
        {
            if (entry.IsDirectory)
            {
                displaySize = false;
                break;
            }
            if (entry.SizeB is long sizeB)
                sizeSum += sizeB;
        }
        if (displaySize)
            selectionInfo += "  " + FileSystemEntryViewModel.GetSizeString(sizeSum);

        SelectionInfo = selectionInfo;
        this.RaisePropertyChanged(nameof(SelectionNotEmpty));
        RaiseContextualTabsChanged();
    }

    private void SetSearchWaterMark(Location location)
    {
        string dirName = location.PathTools().GetFileName(location.Path);
        if (string.IsNullOrEmpty(dirName))
            dirName = location.FileSystem.FileInfoProvider.GetRoot();

        SearchWaterMark = $"Search {dirName}";
    }

    private async Task CheckForUpdatesAsync()
    {
        Location current = CurrentLocation;
        if (!await current.ExistsAsync())
            return;

        if (current.FileSystem.IsLocal() && !IsCurrentDirWatched)
            UpdateDirWatcher(); // retry, e.g. after a watcher error

        if (IsCurrentDirWatched)
        {
            // The watcher reports file changes; only git status still needs polling.
            if (IsVersionControlled)
                SoftReload();
            return;
        }

        if (await CompareSetLastWriteTimeAsync(current))
        {
            _reuseUnchangedEntries = true;
            HardReload();
        }
        else if (IsVersionControlled)
            SoftReload();
    }

    private async Task<bool> CompareSetLastWriteTimeAsync(Location current)
    {
        DateTime lastWriteTimeUtc =
            await current.FileSystem.FileInfoProvider.GetDirLastWriteUtcAsync(current.Path)
            ?? DateTime.UtcNow;

        if (_lastRefreshedUtc >= lastWriteTimeUtc)
            return false;

        _lastRefreshedUtc = lastWriteTimeUtc;
        return true;
    }

    private void SaveSettings() => _session.StoreInSettings();

    /// <summary>
    /// Saves the settings and disposes all owned resources.
    /// </summary>
    public void Dispose()
    {
        SaveSettings();
        FileSurferSettings.SettingsChanged -= OnSettingsChanged;
        if (_localFs.VolumeManager is { } volumeManager)
            volumeManager.VolumesChanged -= OnVolumesChanged;
        _localFs.LocalFileInfoProvider.UnwatchNetworkLocations(OnVolumesChanged);
        _refreshTimer?.Stop();
        _dirWatcher.Dispose();

        _searchManager.Dispose();
        // Local file system services and SFTP connections belong to the AppSession, which is
        // disposed when the last window closes.
    }
}
