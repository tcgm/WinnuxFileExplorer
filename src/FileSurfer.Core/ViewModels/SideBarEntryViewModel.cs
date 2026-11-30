using System;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// Represents a local, displayable sidebar entry (file, directory, or drive) in the FileSurfer application.
/// </summary>
[SuppressMessage(
    "ReSharper",
    "UnusedAutoPropertyAccessor.Global",
    Justification = "Properties are used by the window"
)]
public class SideBarEntryViewModel : ReactiveObject
{
    private const double HiddenOpacity = 0.5;

    /// <summary>
    /// Path to the file, directory, or drive represented by this <see cref="SideBarEntryViewModel"/>.
    /// </summary>
    public string PathToEntry { get; }

    /// <summary>
    /// Holds a <see cref="Bitmap"/> representing the file.
    /// </summary>
    public Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }
    private Bitmap? _icon = null;

    /// <summary>=
    /// Holds the name of file, directory, or drive represented by this <see cref="SideBarEntryViewModel"/>.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Holds this <see cref="SideBarEntryViewModel"/>'s displayed opacity
    /// </summary>
    public double Opacity { get; } = 1;

    /// <summary>
    /// Specifies if this <see cref="SideBarEntryViewModel"/> should be treated as a directory.
    /// </summary>
    public bool IsDirectory { get; }

    private readonly IFileSystem? _fileSystem;
    private bool _childrenLoaded;

    /// <summary>
    /// Gets the subfolders shown when this entry is expanded in the navigation pane tree. Until the
    /// first expansion it holds a single placeholder, so the tree shows an expander.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> Children { get; } = new();

    /// <summary>
    /// Gets whether this is the "Loading..." placeholder child of an unexpanded node.
    /// </summary>
    public bool IsPlaceholder { get; }

    /// <summary>
    /// Gets or sets whether the node is expanded; expanding loads the subfolders.
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            if (value && !_childrenLoaded)
                _loading = LoadChildrenAsync();
        }
    }
    private bool _isExpanded;
    private Task? _loading;

    /// <summary>
    /// Expands the node and waits until its subfolders are listed.
    /// </summary>
    public async Task ExpandAndLoadAsync()
    {
        IsExpanded = true;
        if (_loading is { } loading)
            await loading;
    }

    private SideBarEntryViewModel()
    {
        Name = "Loading...";
        PathToEntry = string.Empty;
        IsPlaceholder = true;
        Opacity = HiddenOpacity;
    }

    private void MakeExpandable()
    {
        if (IsDirectory && !string.IsNullOrEmpty(PathToEntry))
            Children.Add(new SideBarEntryViewModel());
    }

    private async Task LoadChildrenAsync()
    {
        _childrenLoaded = true;
        if (_fileSystem is not { } fs)
            return;

        var result = await fs.FileInfoProvider.GetPathEntriesAsync(
            PathToEntry,
            FileSurferSettings.ShowHiddenFiles,
            FileSurferSettings.ShowProtectedFiles,
            CancellationToken.None
        );

        // Whether each subfolder has subfolders of its own decides if it gets an expander; checked
        // off the UI thread.
        (DirectoryEntry Entry, bool Expandable)[] children = result.IsOk
            ? await Task.Run(() =>
                result
                    .Value.Dirs.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(d => ((DirectoryEntry)d, HasSubdirectories(d.PathToEntry)))
                    .ToArray()
            )
            : [];

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Children.Clear();
            foreach ((DirectoryEntry entry, bool expandable) in children)
                Children.Add(new SideBarEntryViewModel(fs, entry, expandable));
        });
    }

    private static bool HasSubdirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).Any();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Gets the volume behind a drive entry, when it comes from a volume manager.
    /// </summary>
    public Services.Shell.VolumeInfo? Volume { get; }

    /// <summary>
    /// Gets whether this is a drive (or network location) itself, not a folder under one.
    /// </summary>
    public bool IsDrive { get; }

    /// <summary>
    /// Gets whether the drive menu offers Format... (not for network locations).
    /// </summary>
    public bool CanFormat { get; }

    /// <summary>
    /// Gets whether the context menu offers "Eject".
    /// </summary>
    public bool CanEject => Volume?.CanEject ?? false;

    /// <summary>
    /// Gets whether the context menu offers "Unmount" (mounted, not ejectable, not a system volume).
    /// </summary>
    public bool CanUnmount => Volume is { CanUnmount: true, CanEject: false };

    /// <summary>
    /// Creates a sidebar entry from a file system entry and resolves its icon asynchronously.
    /// </summary>
    public SideBarEntryViewModel(
        IFileSystem fileSystem,
        IFileSystemEntry fileSystemEntry,
        bool expandable = false
    )
    {
        _fileSystem = fileSystem;
        Name = fileSystemEntry.Name;
        PathToEntry = fileSystemEntry.PathToEntry;
        IsDirectory = fileSystemEntry is DirectoryEntry;

        if (fileSystem.FileInfoProvider.IsHidden(fileSystemEntry.PathToEntry, IsDirectory))
            Opacity = HiddenOpacity;

        if (expandable)
            MakeExpandable();

        _ = Task.Run(async () =>
            Icon = await LoadIconAsync(fileSystemEntry, fileSystem.IconProvider)
        );
    }

    private static Task<Bitmap> LoadIconAsync(IFileSystemEntry entry, IIconProvider iconProvider) =>
        entry switch
        {
            FileEntry => iconProvider.GetFileIconAsync(entry.PathToEntry),
            DirectoryEntry => iconProvider.GetDirectoryIconAsync(entry.PathToEntry),
            _ => throw new NotSupportedException(),
        };

    /// <summary>
    /// Creates a sidebar entry from drive metadata and resolves its icon asynchronously.
    /// </summary>
    public SideBarEntryViewModel(IFileSystem fileSystem, DriveEntryInfo driveEntryInfo)
    {
        Name = driveEntryInfo.Name;
        PathToEntry = driveEntryInfo.PathToEntry;
        IsDirectory = true;
        Volume = driveEntryInfo.Volume;
        IsDrive = true;
        CanFormat = !driveEntryInfo.IsNetwork;
        _fileSystem = fileSystem;
        if (Volume is { IsMounted: false })
            Opacity = HiddenOpacity; // not mounted yet, like Explorer's dimmed empty drives
        else
            MakeExpandable();

        _ = Task.Run(async () =>
            Icon = await fileSystem.IconProvider.GetDriveIconAsync(driveEntryInfo)
        );
    }
}
