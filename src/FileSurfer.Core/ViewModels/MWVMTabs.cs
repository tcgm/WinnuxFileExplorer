using System;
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
            RecycleBinFileSystem => "Recycle Bin",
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
