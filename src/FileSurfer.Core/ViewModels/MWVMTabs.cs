using System;
using System.Collections.Generic;
using System.IO;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// One folder tab: its title and its own back/forward history (whose current entry is the
/// folder the tab shows).
/// </summary>
public sealed class FolderTab : ReactiveObject
{
    internal UndoRedoHandler<Location> History { get; }

    internal FolderTab(UndoRedoHandler<Location> history) => History = history;

    public string Title
    {
        get => _title;
        set => this.RaiseAndSetIfChanged(ref _title, value);
    }
    private string _title = string.Empty;

    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }
    private bool _isActive;
}

// Folder tabs, backported from Windows 11 and off unless "Show folder tabs" is on. The window
// keeps one view model; each tab owns a navigation history, and switching tabs swaps the history
// in and shows that tab's folder.
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Gets the window's tabs (always at least one).
    /// </summary>
    public ObservableCollection<FolderTab> Tabs { get; } = new();

    /// <summary>
    /// Gets the tab being shown.
    /// </summary>
    public FolderTab ActiveTab { get; private set; } = null!;

    /// <summary>
    /// Gets whether the tab strip is shown (the "Show folder tabs" option).
    /// </summary>
    public bool ShowTabs => FileSurferSettings.ShowTabs;

    public ReactiveCommand<Unit, Unit> NewTabCommand { get; private set; } = null!;
    public ReactiveCommand<FolderTab?, Unit> CloseTabCommand { get; private set; } = null!;
    public ReactiveCommand<FolderTab, Unit> SwitchTabCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> DuplicateTabCommand { get; private set; } = null!;
    public ReactiveCommand<FileSystemEntryViewModel, Unit> OpenInNewTabCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> NextTabCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> PreviousTabCommand { get; private set; } = null!;

    /// <summary>
    /// Raised when the last tab is closed (Ctrl+W on the only tab closes the window).
    /// </summary>
    public event Action? LastTabClosed;

    /// <summary>
    /// Selects the entries at <paramref name="paths"/> once the folder has loaded (desktop "Show
    /// in folder"), optionally opening the first one's properties.
    /// </summary>
    public async Task SelectPathsAsync(IReadOnlyCollection<string> paths, bool showProperties)
    {
        HashSet<string> wanted = paths.Select(p => Path.TrimEndingDirectorySeparator(p)).ToHashSet(StringComparer.Ordinal);
        string? folder = wanted.Select(Path.GetDirectoryName).FirstOrDefault();

        // A new window is still navigating to its folder (which resets the list): wait until
        // it shows that folder and the entries are there, for up to five seconds.
        FileSystemEntryViewModel[] matches = [];
        for (int attempt = 0; attempt < 50 && matches.Length == 0; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(100);
            if (folder is not null && Path.TrimEndingDirectorySeparator(CurrentLocation.Path) != folder)
                continue;
            if (!_loadOp.IsCompleted)
                await _loadOp.LoadTask;
            matches = FileEntries.Where(e => wanted.Contains(e.PathToEntry)).ToArray();
        }
        if (matches.Length == 0)
            return;

        SelectedFiles.Clear();
        foreach (FileSystemEntryViewModel entry in matches)
            SelectedFiles.Add(entry);
        if (showProperties)
            ShowProperties(matches[0]);
    }

    private UndoRedoHandler<Location> NewHistory() =>
        new(() =>
        {
            this.RaisePropertyChanged(nameof(CanGoBack));
            this.RaisePropertyChanged(nameof(CanGoForward));
            this.RaisePropertyChanged(nameof(LocationsBack));
            this.RaisePropertyChanged(nameof(LocationsForward));
        });

    private void InitializeTabs()
    {
        FolderTab first = new(_locationHistory) { IsActive = true };
        Tabs.Add(first);
        ActiveTab = first;

        IObservable<bool> tabsOn = this.WhenAnyValue(x => x.ShowTabs);
        NewTabCommand = ReactiveCommand.CreateFromTask(() => OpenTabAsync(CurrentLocation), tabsOn);
        CloseTabCommand = ReactiveCommand.CreateFromTask<FolderTab?>(CloseTabAsync);
        SwitchTabCommand = ReactiveCommand.CreateFromTask<FolderTab>(SwitchToTabAsync);
        DuplicateTabCommand = ReactiveCommand.CreateFromTask(() => OpenTabAsync(CurrentLocation), tabsOn);
        OpenInNewTabCommand = ReactiveCommand.CreateFromTask<FileSystemEntryViewModel>(
            entry => OpenTabAsync(new Location(CurrentLocation.FileSystem, entry.PathToEntry)),
            tabsOn
        );
        NextTabCommand = ReactiveCommand.CreateFromTask(() => CycleTabAsync(1));
        PreviousTabCommand = ReactiveCommand.CreateFromTask(() => CycleTabAsync(-1));
    }

    // Keeps the active tab's title in step with the folder shown.
    private void UpdateActiveTabTitle(Location location)
    {
        if (ActiveTab is null)
            return;

        string name = location.PathTools().GetFileName(location.Path.TrimEnd('/', '\\'));
        ActiveTab.Title = location.FileSystem switch
        {
            ThisPcFileSystem => "This PC",
            QuickAccessFileSystem => "Quick access",
            RecycleBinFileSystem => "Recycle Bin",
            NetworkFileSystem when NetworkFileSystem.IsRootPath(location.Path) => "Network",
            _ => string.IsNullOrEmpty(name) ? location.Path : name,
        };
    }

    /// <summary>
    /// Opens <paramref name="location"/> in a new tab after the active one and shows it.
    /// </summary>
    private async Task OpenTabAsync(Location location)
    {
        if (!ShowTabs)
            return;

        UndoRedoHandler<Location> history = NewHistory();
        history.AddNewNode(location);
        FolderTab tab = new(history);
        Tabs.Insert(Tabs.IndexOf(ActiveTab) + 1, tab);
        await SwitchToTabAsync(tab);
    }

    private async Task SwitchToTabAsync(FolderTab tab)
    {
        if (ReferenceEquals(tab, ActiveTab) || !Tabs.Contains(tab) || tab.History.Current is not { } location)
            return;

        if (Searching)
            await CancelSearchAsync();

        ActiveTab.IsActive = false;
        ActiveTab = tab;
        tab.IsActive = true;
        _locationHistory = tab.History;
        this.RaisePropertyChanged(nameof(CanGoBack));
        this.RaisePropertyChanged(nameof(CanGoForward));
        this.RaisePropertyChanged(nameof(LocationsBack));
        this.RaisePropertyChanged(nameof(LocationsForward));

        IResult result = await SetLocationNoHistoryAsync(location);
        ShowIfError(result);
    }

    private async Task CloseTabAsync(FolderTab? tab)
    {
        tab ??= ActiveTab;
        if (Tabs.Count == 1)
        {
            LastTabClosed?.Invoke();
            return;
        }

        int index = Tabs.IndexOf(tab);
        if (index < 0)
            return;

        if (ReferenceEquals(tab, ActiveTab))
            await SwitchToTabAsync(Tabs[index == Tabs.Count - 1 ? index - 1 : index + 1]);
        Tabs.Remove(tab);
    }

    /// <summary>
    /// Moves <paramref name="tab"/> to <paramref name="index"/> in the strip (dragging a tab).
    /// </summary>
    public void MoveTab(FolderTab tab, int index)
    {
        int from = Tabs.IndexOf(tab);
        if (from < 0)
            return;
        int to = Math.Clamp(index, 0, Tabs.Count - 1);
        if (to != from)
            Tabs.Move(from, to);
    }

    /// <summary>
    /// Dragging a tab out of the strip: its folder opens in a new window and the tab closes.
    /// The last tab stays (the window itself is that folder already).
    /// </summary>
    public async Task TearOutTabAsync(FolderTab tab)
    {
        if (Tabs.Count < 2 || !Tabs.Contains(tab) || tab.History.Current is not { } location)
            return;
        bool openable = location.FileSystem.IsLocal()
            || location.FileSystem is ThisPcFileSystem or QuickAccessFileSystem or RecycleBinFileSystem;
        if (!openable)
            return; // a remote folder can't be handed to another window
        OpenNewWindow?.Invoke(location.Path);
        await CloseTabAsync(tab);
    }

    /// <summary>
    /// The tab menu's "Duplicate tab": a new tab on the folder <paramref name="tab"/> shows.
    /// </summary>
    public Task DuplicateTabAsync(FolderTab tab) =>
        tab.History.Current is { } location ? OpenTabAsync(location) : Task.CompletedTask;

    /// <summary>
    /// The tab menu's "Close other tabs" (<paramref name="rightOnly"/> false) and "Close tabs to
    /// the right" (true), as in Windows 11.
    /// </summary>
    public async Task CloseOtherTabsAsync(FolderTab keep, bool rightOnly)
    {
        int keepIndex = Tabs.IndexOf(keep);
        if (keepIndex < 0)
            return;
        // Closing the active tab switches to a neighbour first; show the kept one instead.
        if (!ReferenceEquals(ActiveTab, keep) && (!rightOnly || Tabs.IndexOf(ActiveTab) > keepIndex))
            await SwitchToTabAsync(keep);
        foreach (FolderTab tab in Tabs.Where((t, i) => !ReferenceEquals(t, keep) && (!rightOnly || i > keepIndex)).ToList())
            Tabs.Remove(tab);
    }

    private Task CycleTabAsync(int step)
    {
        if (Tabs.Count < 2)
            return Task.CompletedTask;

        int index = (Tabs.IndexOf(ActiveTab) + step + Tabs.Count) % Tabs.Count;
        return SwitchToTabAsync(Tabs[index]);
    }

    // Turning tabs off keeps only the tab being shown.
    private void ApplyShowTabs()
    {
        if (!ShowTabs)
            foreach (FolderTab tab in Tabs.Where(t => !ReferenceEquals(t, ActiveTab)).ToList())
                Tabs.Remove(tab);
        this.RaisePropertyChanged(nameof(ShowTabs));
    }
}
