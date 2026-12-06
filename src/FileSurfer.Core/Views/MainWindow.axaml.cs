using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AnimatedImage.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileSurfer.Core.Models;
using FileSurfer.Core.ViewModels;
using FileSurfer.Core.Views.Helpers;
using LibVLCSharp.Shared;

namespace FileSurfer.Core.Views;

/// <summary>
/// Represents the main <see cref="FileSurfer"/> window.
/// <para/>
/// Handles various tasks such as resolving key presses and element focus withing the <see cref="FileSurfer"/> app.
/// </summary>
public partial class MainWindow : Window
{
    private MainWindowViewModel? _viewModel;

    private readonly Dictionary<Button, KeyGesture> _buttonHotKeys = new();
    private readonly List<KeyBinding> _keyBindings = new();
    private readonly KeyBinding? _backupDeleteKeyBinding;

    private readonly DataTemplate _iconViewTemplate;
    private readonly DataTemplate _largeIconViewTemplate;
    private readonly DataTemplate _extraLargeIconViewTemplate;
    private readonly DataTemplate _hugeIconViewTemplate;
    private readonly DataTemplate _tilesViewTemplate;
    private readonly DataTemplate _contentViewTemplate;
    private readonly DataTemplate _listViewTemplate;
    private readonly DataTemplate _compactListViewTemplate;
    private readonly DataTemplate _searchViewTemplate;
    private readonly ItemsPanelTemplate _listViewPanel;
    private readonly ItemsPanelTemplate _iconViewPanel;
    private readonly ItemsPanelTemplate _compactListViewPanel;

    private DataTemplate _previousTemplate;
    private ItemsPanelTemplate _previousPanel;

    /// <summary>
    /// Initializes the main window, resolves required templates, and wires global key handling.
    /// </summary>
    public MainWindow()
        : this(deferPlacement: false) { }

    /// <summary>
    /// With <paramref name="deferPlacement"/>, the window is built ahead of time (the background
    /// copy's spare window) and <see cref="RestorePlacement"/> runs when it is used, so it gets
    /// the placement current then.
    /// </summary>
    internal MainWindow(bool deferPlacement)
    {
        StartupTrace.Mark("MainWindow: InitializeComponent");
        InitializeComponent();
        StartupTrace.Mark("MainWindow: XAML loaded");
        SetupMarqueeSelection();
        SetupRibbonDropDown();
        SetupColumnHeaderDragging();
        SetupTabDragging();
        SetupSearchAsYouType();
        SetupGroupHeaders();
        SetupDragAndDrop();
        BuildQuickAccessToolbar();
        SetupRefineMenus();
        SetupAddressSuggestions();
        SetupDetailsHorizontalScroll();

        if (
            Resources["ListViewTemplate"] is not DataTemplate listViewTemplate
            || Resources["IconViewTemplate"] is not DataTemplate iconViewTemplate
            || Resources["LargeIconViewTemplate"] is not DataTemplate largeIconViewTemplate
            || Resources["ExtraLargeIconViewTemplate"] is not DataTemplate extraLargeIconViewTemplate
            || Resources["HugeIconViewTemplate"] is not DataTemplate hugeIconViewTemplate
            || Resources["CompactListViewTemplate"] is not DataTemplate compactListViewTemplate
            || Resources["TilesViewTemplate"] is not DataTemplate tilesViewTemplate
            || Resources["ContentViewTemplate"] is not DataTemplate contentViewTemplate
            || Resources["SearchViewTemplate"] is not DataTemplate searchViewTemplate
            || Resources["ListViewPanel"] is not ItemsPanelTemplate listViewPanel
            || Resources["IconViewPanel"] is not ItemsPanelTemplate iconViewPanel
            || Resources["CompactListViewPanel"] is not ItemsPanelTemplate compactListViewPanel
        )
            throw new UnreachableException();

        _listViewTemplate = listViewTemplate;
        _iconViewTemplate = iconViewTemplate;
        _largeIconViewTemplate = largeIconViewTemplate;
        _extraLargeIconViewTemplate = extraLargeIconViewTemplate;
        _hugeIconViewTemplate = hugeIconViewTemplate;
        _tilesViewTemplate = tilesViewTemplate;
        _contentViewTemplate = contentViewTemplate;
        _compactListViewTemplate = compactListViewTemplate;
        _searchViewTemplate = searchViewTemplate;
        _listViewPanel = listViewPanel;
        _iconViewPanel = iconViewPanel;
        _compactListViewPanel = compactListViewPanel;

        _previousPanel = listViewPanel;
        _previousTemplate = listViewTemplate;

        _backupDeleteKeyBinding = KeyBindings.FirstOrDefault(kb => kb.Gesture.Key is Key.None);

        AddHandler(KeyDownEvent, TunnelKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, TunnelPointerPressed, RoutingStrategies.Tunnel);
        if (!deferPlacement)
            RestorePlacement();
        Opened += (_, _) => StartupTrace.Mark("window opened");
    }

    // ---- Window placement: the last closed window's size, position and panes (Explorer
    // remembers them). Further windows open offset from an open one, as Explorer cascades.
    internal void RestorePlacement()
    {
        if (FileSurferSettings.WindowPlacement is not { } p)
            return;

        if (p.HasSize)
        {
            Width = p.Width;
            Height = p.Height;
        }
        Opened += (_, _) =>
        {
            var screens = Screens.All.Select(s => (s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height)).ToArray();
            bool otherWindowOpen =
                Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                && desktop.Windows.Any(w => w is MainWindow && !ReferenceEquals(w, this) && w.IsVisible);
            int offset = otherWindowOpen ? 30 : 0;
            WindowPlacement at = p with { X = p.X + offset, Y = p.Y + offset };
            if (p.HasSize && at.IsOnScreen(screens))
                Position = new PixelPoint(at.X, at.Y);
            if (p.Maximized && !otherWindowOpen)
                WindowState = WindowState.Maximized;
        };

        if (!p.NavigationPane)
            ToggleNavigationPane(this, new RoutedEventArgs());
        if (p.PreviewPane)
            TogglePreviewPane(this, new RoutedEventArgs());
        if (p.DetailsPane)
            ToggleDetailsPane(this, new RoutedEventArgs());
    }

    private void SavePlacement()
    {
        WindowPlacement? previous = FileSurferSettings.WindowPlacement;
        bool maximized = WindowState == WindowState.Maximized;
        bool normal = WindowState == WindowState.Normal;
        FileSurferSettings.WindowPlacement = new WindowPlacement
        {
            // A maximized or full-screen window keeps the normal size it had before.
            X = normal ? Position.X : previous?.X ?? Position.X,
            Y = normal ? Position.Y : previous?.Y ?? Position.Y,
            Width = normal ? Bounds.Width : previous?.Width ?? Bounds.Width,
            Height = normal ? Bounds.Height : previous?.Height ?? Bounds.Height,
            Maximized = maximized,
            NavigationPane = _navPaneVisible,
            PreviewPane = _previewPaneVisible,
            DetailsPane = _detailsPaneVisible,
        };
    }

    /// <summary>
    /// Caches the typed view model after the window data context is assigned.
    /// </summary>
    private void ViewModelLoaded(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && _viewModel is null)
        {
            _viewModel = viewModel;
            if (_viewModel.ShowItemCheckboxes)
                FileDisplay.SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
            _viewModel.SelectedFiles.CollectionChanged += OnSelectedFilesChanged;
            _viewModel.SelectedFiles.CollectionChanged += (_, _) => ScheduleSyncSelectionToListBox();
            _viewModel.ViewModeRequested += SetView;
            _viewModel.LastTabClosed += Close;
            // Background tabs keep their scroll position, as in Windows 11.
            _viewModel.TabLeaving += tab => tab.ScrollOffset = MarqueeScroller()?.Offset ?? default;
            _viewModel.TabShown += tab =>
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (MarqueeScroller() is { } scroller)
                            scroller.Offset = tab.ScrollOffset;
                    },
                    DispatcherPriority.Background
                );
            // New items start in rename mode, as in Explorer.
            _viewModel.RenameRequested += entry =>
                Dispatcher.UIThread.Post(() => StartInlineRename(entry), DispatcherPriority.Background);
        }

        ClearFocus();
    }

    private void OnSelectedFilesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdatePreviewContent();
        UpdateDetailsContent();
    }

    /// <summary>
    /// Subscribes to property-change notifications when a new data context is assigned.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is MainWindowViewModel vm)
            vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
            return;

        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.Searching) when _viewModel.Searching:
                FileDisplay.ItemTemplate = _searchViewTemplate;
                FileDisplay.ItemsPanel = _listViewPanel;
                SearchTabButton.IsChecked = true; // Search Tools opens with the search
                break;

            case nameof(MainWindowViewModel.Searching):
                FileDisplay.ItemTemplate = _previousTemplate;
                FileDisplay.ItemsPanel = _previousPanel;
                SearchBox.Text = string.Empty;
                Dispatcher.UIThread.Post(() => LeaveTabIfHidden(SearchTabButton));
                break;

            case nameof(MainWindowViewModel.IsLocal) when _backupDeleteKeyBinding is not null:
                _backupDeleteKeyBinding.Gesture = _viewModel.IsLocal
                    ? new KeyGesture(Key.None)
                    : new KeyGesture(Key.Delete);
                break;

            case nameof(MainWindowViewModel.ShowItemCheckboxes):
                FileDisplay.SelectionMode = _viewModel.ShowItemCheckboxes
                    ? SelectionMode.Multiple | SelectionMode.Toggle
                    : SelectionMode.Multiple;
                break;

            // Explorer opens the contextual Manage tab on entering the Recycle Bin and drops it
            // (back to Home) on leaving.
            // This PC swaps Home and Share for Computer.
            case nameof(MainWindowViewModel.IsThisPc):
                if (_viewModel.IsThisPc)
                {
                    if (HomeTabButton.IsChecked == true || ShareTabButton.IsChecked == true)
                        ComputerTabButton.IsChecked = true;
                }
                else if (ComputerTabButton.IsChecked == true)
                    HomeTabButton.IsChecked = true;
                break;

            case nameof(MainWindowViewModel.IsRecycleBin):
                if (_viewModel.IsRecycleBin)
                    BinTabButton.IsChecked = true;
                else if (BinTabButton.IsChecked == true)
                    HomeTabButton.IsChecked = true;
                break;

            // Selection-driven tabs only appear (Explorer doesn't switch to them).
            case nameof(MainWindowViewModel.SelectionIsArchive):
                Dispatcher.UIThread.Post(() => LeaveTabIfHidden(ArchiveTabButton));
                break;

            case nameof(MainWindowViewModel.SelectionIsPictures):
                Dispatcher.UIThread.Post(() => LeaveTabIfHidden(PictureTabButton));
                break;

            case nameof(MainWindowViewModel.HasContextDrive):
                Dispatcher.UIThread.Post(() => LeaveTabIfHidden(DriveTabButton));
                break;

            // "Expand to open folder": the navigation pane follows navigation.
            case nameof(MainWindowViewModel.PathBoxText) when FileSurferSettings.ExpandToOpenFolder:
                Dispatcher.UIThread.Post(() => _ = ExpandNavigationToOpenFolderAsync(), DispatcherPriority.Background);
                break;

            case nameof(MainWindowViewModel.BreadcrumbSegments):
                Dispatcher.UIThread.Post(
                    () => BreadcrumbScrollViewer.Offset = new Vector(double.MaxValue, 0),
                    DispatcherPriority.Render
                );
                break;
        }
    }

    /// <summary>
    /// Performs initial UI setup after the window is loaded.
    /// </summary>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        foreach (Button button in this.GetVisualDescendants().OfType<Button>())
        {
            ConstructToolTip(button);
            if (button.HotKey is not null)
                _buttonHotKeys[button] = button.HotKey;
        }

        _keyBindings.AddRange(KeyBindings);

        switch (FileSurferSettings.DisplayMode)
        {
            case DisplayMode.IconView: IconView(); break;
            case DisplayMode.CompactListView: CompactListView(); break;
            case DisplayMode.LargeIconView: LargeIconView(); break;
            case DisplayMode.ExtraLargeIconView: ExtraLargeIconView(); break;
            case DisplayMode.HugeIconView: HugeIconView(); break;
            case DisplayMode.SmallIconView: SmallIconView(); break;
            case DisplayMode.TilesView: TilesView(); break;
            case DisplayMode.ContentView: ContentView(); break;
        }
    }

    private static void ConstructToolTip(Button button)
    {
        KeyGesture? gesture = button.HotKey;
        if (gesture is null)
            return;

        object? tooltip = ToolTip.GetTip(button);
        object? content = button.Content;

        switch (tooltip)
        {
            case not null:
                ToolTip.SetTip(button, $"{tooltip} ({gesture})");
                break;
            case null when content is not null:
                ToolTip.SetTip(button, $"{content} ({gesture})");
                break;
            case null:
                ToolTip.SetTip(button, gesture.ToString());
                break;
        }
    }

    /// <summary>
    /// Navigates to the selected previous location from the back history flyout.
    /// </summary>
    private void GoBackTapped(object? sender, SelectionChangedEventArgs e)
    {
        GoBackButton.ContextFlyout?.Hide();
        GoForwardButton.ContextFlyout?.Hide();
        if (e.AddedItems is [LocationDisplay location])
            _viewModel?.GoBackCommand.Execute(location).Subscribe();
    }

    /// <summary>
    /// Navigates to the selected location from the forward history flyout.
    /// </summary>
    // Explorer shows up to nine places each way, newest forward place at the top.
    private const int RecentLocationsEachWay = 9;

    private void RecentLocationsClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm)
            return;

        MenuFlyout menu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (LocationDisplay place in vm.LocationsForward.Take(RecentLocationsEachWay).Reverse())
            menu.Items.Add(HistoryItem(place, () => vm.GoForwardCommand.Execute(place).Subscribe()));

        MenuItem current = HistoryItem(vm.CurrentLocationDisplay, () => { });
        current.ToggleType = MenuItemToggleType.Radio;
        current.IsChecked = true;
        menu.Items.Add(current);

        foreach (LocationDisplay place in vm.LocationsBack.Take(RecentLocationsEachWay))
            menu.Items.Add(HistoryItem(place, () => vm.GoBackCommand.Execute(place).Subscribe()));

        menu.ShowAt(RecentLocationsButton);
    }

    private static MenuItem HistoryItem(LocationDisplay place, Action go)
    {
        string name = System.IO.Path.GetFileName(place.Path.TrimEnd('/', '\\'));
        MenuItem item = new()
        {
            Header = string.IsNullOrEmpty(name) ? place.Path : name,
            Classes = { "ContextMenuItem" },
        };
        ToolTip.SetTip(item, place.Path);
        item.Click += (_, _) => go();
        return item;
    }

    private void GoForwardTapped(object? sender, SelectionChangedEventArgs e)
    {
        GoBackButton.ContextFlyout?.Hide();
        GoForwardButton.ContextFlyout?.Hide();
        if (e.AddedItems is [LocationDisplay location])
            _viewModel?.GoForwardCommand.Execute(location).Subscribe();
    }

    /// <summary>
    /// Opens the item that was double tapped. Double-tapping empty space does nothing.
    /// </summary>
    private void FilesDoubleTapped(object sender, TappedEventArgs e)
    {
        if (sender is not ListBox listBox)
            return;

        Visual? hit = (Visual?)listBox.InputHitTest(e.GetPosition(listBox));
        while (hit is not null)
        {
            if (hit is CheckBox)
                return;

            if (hit is ListBoxItem { DataContext: FileSystemEntryViewModel entry })
            {
                _viewModel?.OpenEntryCommand.Execute(entry).Subscribe();
                return;
            }

            hit = hit.GetVisualParent();
        }
    }

    /// <summary>
    /// Moves the selected quick-access entry one position up.
    /// </summary>
    private void MoveUpQuickAccess(object sender, RoutedEventArgs e) =>
        ListBoxHelper.MoveUp(QuickAccessListBox, _viewModel!.QuickAccess);

    /// <summary>
    /// Moves the selected quick-access entry one position down.
    /// </summary>
    private void MoveDownQuickAccess(object sender, RoutedEventArgs e) =>
        ListBoxHelper.MoveDown(QuickAccessListBox, _viewModel!.QuickAccess);

    /// <summary>
    /// Removes the selected item from quick access.
    /// </summary>
    private void RemoveFromQuickAccess(object sender, RoutedEventArgs e) =>
        ListBoxHelper.Remove(QuickAccessListBox, _viewModel!.QuickAccess);

    /// <summary>
    /// Moves the selected SFTP connection one position up.
    /// </summary>
    private void MoveUpSftp(object sender, RoutedEventArgs e) =>
        ListBoxHelper.MoveUp(SftpListBox, _viewModel!.SftpConnectionsVms);

    /// <summary>
    /// Moves the selected SFTP connection one position down.
    /// </summary>
    private void MoveDownSftp(object sender, RoutedEventArgs e) =>
        ListBoxHelper.MoveDown(SftpListBox, _viewModel!.SftpConnectionsVms);

    /// <summary>
    /// Removes the selected SFTP connection from the saved list.
    /// </summary>
    private void RemoveSftp(object sender, RoutedEventArgs e) =>
        ListBoxHelper.Remove(SftpListBox, _viewModel!.SftpConnectionsVms);

    /// <summary>
    /// Opens the edit dialog for the currently selected SFTP connection.
    /// </summary>
    private void EditSftpConnection(object sender, RoutedEventArgs e)
    {
        if (SftpListBox.SelectedItem is not SftpConnectionViewModel connectionVm)
            return;

        EditSftpWindow window = new() { ViewModel = connectionVm };
        window.ShowDialog(this);
    }

    /// <summary>
    /// Closes the selected active SFTP connection.
    /// </summary>
    private void CloseSftp(object sender, RoutedEventArgs e)
    {
        if (SftpListBox.SelectedItem is SftpConnectionViewModel connectionVm)
            _viewModel?.CloseSftpCommand.Execute(connectionVm).Subscribe();
    }

    /// <summary>
    /// Opens the dialog used to create and add a new SFTP connection.
    /// </summary>
    private void OnAddSftpButtonClicked(object sender, RoutedEventArgs e)
    {
        SftpConnectionViewModel viewModel = new(vm => _viewModel?.SftpConnectionsVms.Add(vm));
        EditSftpWindow window = new() { ViewModel = viewModel };
        window.ShowDialog(this);
    }

    /// <summary>
    /// Clears the selection if the user clicks on empty space.
    /// </summary>
    private void ColumnResizeDragDelta(object? sender, VectorEventArgs e)
    {
        if (sender is Thumb { Tag: string column } && _viewModel is not null)
            _viewModel.ColumnWidths.Resize(column, e.Vector.X);
    }

    // Double-clicking a header's divider fits that column to its widest text, as in Explorer.
    private void ColumnResizeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Thumb { Tag: string column } || _viewModel is not { } vm)
            return;
        (double name, double modified, double type, double size) = MeasureColumns();
        double width = column switch
        {
            "Name" => name,
            "Modified" => modified,
            "Type" => type,
            "Size" => size,
            _ => double.NaN,
        };
        if (!double.IsNaN(width))
            vm.ColumnWidths.Resize(column, width + 16 - column switch
            {
                "Name" => vm.ColumnWidths.Name,
                "Modified" => vm.ColumnWidths.Modified,
                "Type" => vm.ColumnWidths.Type,
                _ => vm.ColumnWidths.Size,
            });
        e.Handled = true;
    }

    // ---- Group header rows: never selectable or focusable.
    private void SetupGroupHeaders()
    {
        FileDisplay.ContainerPrepared += (_, e) =>
        {
            bool header = FileDisplay.ItemFromContainer(e.Container) is GroupHeaderViewModel;
            e.Container.Classes.Set("GroupHeader", header);
        };

        // The list box and the view model's SelectedFiles are kept in step here rather than by a
        // two-way SelectedItems binding: with group header rows in the list, that binding drifted
        // (the view model ended up with entries the list didn't show as selected), and commands
        // act on SelectedFiles.
        FileDisplay.SelectionChanged += (_, e) =>
        {
            // A Shift-click range or Ctrl+A can include header rows; drop them.
            foreach (GroupHeaderViewModel header in e.AddedItems.OfType<GroupHeaderViewModel>())
            {
                int index = FileDisplay.Items.IndexOf(header);
                if (index >= 0)
                    FileDisplay.Selection.Deselect(index);
            }

            if (!_syncingSelection)
                SyncSelectionToViewModel();
        };
    }

    private bool _syncingSelection;

    // List box -> view model: SelectedFiles becomes exactly the selected entries.
    private void SyncSelectionToViewModel()
    {
        if (_viewModel is null)
            return;

        HashSet<FileSystemEntryViewModel> selected = FileDisplay
            .Selection.SelectedItems.OfType<FileSystemEntryViewModel>()
            .ToHashSet();

        _syncingSelection = true;
        try
        {
            EntrySelection target = _viewModel.SelectedFiles;
            for (int i = target.Count - 1; i >= 0; i--)
                if (!selected.Contains(target[i]))
                    target.RemoveAt(i);

            HashSet<FileSystemEntryViewModel> present = target.ToHashSet();
            foreach (FileSystemEntryViewModel entry in FileDisplay.Selection.SelectedItems.OfType<FileSystemEntryViewModel>())
                if (present.Add(entry))
                    target.Add(entry);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private bool _selectionSyncPending;

    // SelectedFiles often changes inside a FileEntries change (a reload clears the list, which
    // clears the selection) before the list box itself has seen that change; touching its
    // selection then would index stale items and abort the reload. So sync once things settle.
    private void ScheduleSyncSelectionToListBox()
    {
        if (_selectionSyncPending || _syncingSelection)
            return;

        _selectionSyncPending = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _selectionSyncPending = false;
                SyncSelectionToListBox();
            },
            DispatcherPriority.Background
        );
    }

    // View model -> list box: re-apply SelectedFiles (select all/none, restore after reload...).
    private void SyncSelectionToListBox()
    {
        if (_viewModel is null || _syncingSelection)
            return;

        _syncingSelection = true;
        FileDisplay.Selection.BeginBatchUpdate();
        try
        {
            FileDisplay.Selection.Clear();
            foreach (FileSystemEntryViewModel entry in _viewModel.SelectedFiles)
            {
                int index = FileDisplay.Items.IndexOf(entry);
                if (index >= 0)
                    FileDisplay.Selection.Select(index);
            }
        }
        finally
        {
            FileDisplay.Selection.EndBatchUpdate();
            _syncingSelection = false;
        }
    }

    // The entries in display order (without group headers).
    private List<FileSystemEntryViewModel> DisplayedEntries() =>
        FileDisplay.Items.OfType<FileSystemEntryViewModel>().ToList();

    // ---- Drag and drop (Explorer rules: same volume moves, other volume copies; Ctrl copies,
    // Shift moves). Our own drags also carry the paths in an app-specific format.
    private static readonly DataFormat<string> InternalPathsFormat =
        DataFormat.CreateStringApplicationFormat("winnux-dragged-paths");
    private const double DragThreshold = 6;
    private Point? _dragStart;
    private FileSystemEntryViewModel? _deferredSelect;

    private void SetupDragAndDrop()
    {
        FileDisplay.AddHandler(PointerPressedEvent, DragSourcePressed, RoutingStrategies.Tunnel);
        FileDisplay.AddHandler(PointerMovedEvent, DragSourceMoved, RoutingStrategies.Tunnel);
        FileDisplay.AddHandler(PointerReleasedEvent, DragSourceReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);

        foreach (Control target in new Control[] { FileDisplay, QuickAccessListBox, FrequentListBox, SpecialsListBox, DrivesListBox })
        {
            DragDrop.SetAllowDrop(target, true);
            target.AddHandler(DragDrop.DragOverEvent, OnDragOver);
            target.AddHandler(DragDrop.DropEvent, OnDrop);
        }
    }

    private void DragSourcePressed(object? sender, PointerPressedEventArgs e)
    {
        _dragStart = null;
        _deferredSelect = null;
        PointerPointProperties props = e.GetCurrentPoint(FileDisplay).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed)
            return;
        if (e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } container)
            return;
        if (FileDisplay.ItemFromContainer(container) is not FileSystemEntryViewModel entry)
            return;

        _dragStart = e.GetPosition(FileDisplay);
        _dragWithRightButton = props.IsRightButtonPressed;
        if (_dragWithRightButton)
            return; // the list selects on right-click; the context menu opens on release

        // Pressing an already-selected item of a multi-selection keeps the selection until the
        // button is released, so the whole selection can be dragged (as in Explorer).
        if (
            e.KeyModifiers == KeyModifiers.None
            && _viewModel is { SelectedFiles.Count: > 1 }
            && _viewModel.SelectedFiles.Contains(entry)
        )
        {
            _deferredSelect = entry;
            e.Handled = true;
        }
    }

    private void DragSourceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_deferredSelect is { } entry && _dragStart is not null)
            FileDisplay.SelectedItem = entry; // it was a click after all
        _deferredSelect = null;
        _dragStart = null;
    }

    private async void DragSourceMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || _viewModel is null || MarqueeRect.IsVisible)
            return;
        PointerPointProperties props = e.GetCurrentPoint(FileDisplay).Properties;
        if (_dragWithRightButton ? !props.IsRightButtonPressed : !props.IsLeftButtonPressed)
        {
            _dragStart = null;
            return;
        }

        Point now = e.GetPosition(FileDisplay);
        if (Math.Abs(now.X - start.X) < DragThreshold && Math.Abs(now.Y - start.Y) < DragThreshold)
            return;

        _dragStart = null;
        _deferredSelect = null;
        if (_viewModel.CurrentDropFolder is null || _viewModel.SelectedFiles.Count == 0)
            return; // only local files can be dragged

        string[] paths = _viewModel.SelectedFiles.Select(f => f.PathToEntry).ToArray();
        DataTransfer data = new();
        data.Add(DataTransferItem.Create(InternalPathsFormat, string.Join('\n', paths)));
        foreach (FileSystemEntryViewModel item in _viewModel.SelectedFiles.ToArray())
        {
            IStorageItem? storage = item.IsDirectory
                ? await StorageProvider.TryGetFolderFromPathAsync(item.PathToEntry)
                : await StorageProvider.TryGetFileFromPathAsync(item.PathToEntry);
            if (storage is not null)
                data.Add(DataTransferItem.CreateFile(storage));
        }

        // A right-drag ends in Explorer's "Copy here / Move here / Create shortcuts here" menu.
        _rightDragInProgress = _dragWithRightButton;
        _suppressNextContextMenu = _dragWithRightButton;
        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        finally
        {
            _rightDragInProgress = false;
            // The release that ended a right-drag must not also open the item's context menu.
            DispatcherTimer.RunOnce(() => _suppressNextContextMenu = false, TimeSpan.FromMilliseconds(400));
        }
    }

    private static string[] DraggedPaths(DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(InternalPathsFormat) is { Length: > 0 } internalPaths)
            return internalPaths.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        return e.DataTransfer.TryGetFiles() is { } files
            ? files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray()
            : [];
    }

    // The folder a drop at this point would go into: a folder item under the pointer, a folder or
    // drive in the navigation pane, or the current folder (file list background).
    private string? DropTargetFolder(object? sender, DragEventArgs e)
    {
        if (e.Source is Visual source)
        {
            Control? container =
                (Control?)source.FindAncestorOfType<ListBoxItem>(includeSelf: true)
                ?? source.FindAncestorOfType<TreeViewItem>(includeSelf: true);
            switch (container?.DataContext)
            {
                case FileSystemEntryViewModel { IsDirectory: true } dir when _viewModel?.CurrentDropFolder is not null:
                    return dir.PathToEntry;
                case SideBarEntryViewModel { IsDirectory: true, IsPlaceholder: false } side when !string.IsNullOrEmpty(side.PathToEntry):
                    return side.PathToEntry;
            }
        }
        return ReferenceEquals(sender, FileDisplay) ? _viewModel?.CurrentDropFolder : null;
    }

    // Explorer's rules: Alt or Ctrl+Shift links, Ctrl copies, Shift moves; otherwise move within a
    // volume and copy across volumes.
    internal static DragDropEffects DropEffect(KeyModifiers modifiers, string[] paths, string target)
    {
        if (paths.Length == 0)
            return DragDropEffects.None;
        if (modifiers.HasFlag(KeyModifiers.Alt) || modifiers.HasFlag(KeyModifiers.Control | KeyModifiers.Shift))
            return DragDropEffects.Link;
        if (modifiers.HasFlag(KeyModifiers.Control))
            return DragDropEffects.Copy;
        if (modifiers.HasFlag(KeyModifiers.Shift))
            return DragDropEffects.Move;
        return VolumeTools.SameVolume(paths[0], target) ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    private static DragDropEffects DropEffect(DragEventArgs e, string[] paths, string target) =>
        DropEffect(e.KeyModifiers, paths, target);

    private bool _dragWithRightButton;
    private bool _rightDragInProgress;
    private bool _suppressNextContextMenu;

    // The menu Explorer shows at the end of a right-drag; the default action is in bold.
    private void ShowRightDropMenu(Control anchor, string[] paths, string target)
    {
        if (_viewModel is not { } vm)
            return;

        DragDropEffects preferred = DropEffect(KeyModifiers.None, paths, target);
        ContextMenu menu = new() { Placement = PlacementMode.Pointer, PlacementTarget = anchor };
        menu.Classes.Add("FileContextMenu");

        void Add(string header, DragDropEffects effect, Func<Task> action)
        {
            MenuItem item = new() { Header = header };
            item.Classes.Add("ContextMenuItem");
            if (effect == preferred)
                item.FontWeight = Avalonia.Media.FontWeight.Bold;
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }

        Add("Copy here", DragDropEffects.Copy, () => vm.DropPathsAsync(paths, target, move: false));
        Add("Move here", DragDropEffects.Move, () => vm.DropPathsAsync(paths, target, move: true));
        Add("Create shortcuts here", DragDropEffects.Link, () => vm.DropLinksAsync(paths, target));
        Separator separator = new();
        separator.Classes.Add("ContextMenuSeparator");
        menu.Items.Add(separator);
        Add("Cancel", DragDropEffects.None, () => Task.CompletedTask);

        menu.Open(anchor);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        string[] paths = DraggedPaths(e);
        e.DragEffects = DropTargetFolder(sender, e) is { } target
            ? DropEffect(e, paths, target) & e.DragEffects
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        string[] paths = DraggedPaths(e);
        if (_viewModel is null || DropTargetFolder(sender, e) is not { } target)
            return;

        if (_rightDragInProgress && paths.Length > 0 && sender is Control anchor)
        {
            // Let the drag finish first, then ask what to do.
            Dispatcher.UIThread.Post(() => ShowRightDropMenu(anchor, paths, target), DispatcherPriority.Background);
            return;
        }

        DragDropEffects effect = DropEffect(e, paths, target);
        if (effect == DragDropEffects.None)
            return;

        if (effect == DragDropEffects.Link)
            await _viewModel.DropLinksAsync(paths, target);
        else
            await _viewModel.DropPathsAsync(paths, target, move: effect == DragDropEffects.Move);
    }

    // ---- New menus (ribbon "New item" and the background context menu's "New ▸").
    private List<MenuItem> NewMenuItems(string itemClass)
    {
        List<MenuItem> items = new();
        if (_viewModel is null)
            return items;

        foreach (MainWindowViewModel.MenuAction entry in _viewModel.GetNewMenuEntries())
        {
            MenuItem item = new() { Header = entry.Header };
            item.Classes.Add(itemClass);
            item.Click += async (_, _) => await entry.Create();
            items.Add(item);
        }
        return items;
    }

    private void NewItemFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout)
            return;

        flyout.Items.Clear();
        foreach (MenuItem item in NewMenuItems("MenuOption"))
            flyout.Items.Add(item);
    }

    // Middle-click closes a tab, as in browsers and Windows 11.
    // The tab a tab-menu item was clicked for: the items inherit it as their DataContext; the
    // menu's placement target is the fallback.
    private static FolderTab? MenuTab(object? sender) =>
        (sender as Control)?.DataContext as FolderTab
        ?? (sender is Control c ? Avalonia.LogicalTree.LogicalExtensions.FindLogicalAncestorOfType<ContextMenu>(c) : null)?.PlacementTarget?.DataContext as FolderTab;

    private void DuplicateTabClicked(object? sender, RoutedEventArgs e)
    {
        if (MenuTab(sender) is { } tab && _viewModel is { } vm)
            _ = vm.DuplicateTabAsync(tab);
    }

    private void CloseOtherTabsClicked(object? sender, RoutedEventArgs e)
    {
        if (MenuTab(sender) is { } tab && _viewModel is { } vm)
            _ = vm.CloseOtherTabsAsync(tab, rightOnly: false);
    }

    private void CloseTabsToRightClicked(object? sender, RoutedEventArgs e)
    {
        if (MenuTab(sender) is { } tab && _viewModel is { } vm)
            _ = vm.CloseOtherTabsAsync(tab, rightOnly: true);
    }

    // ---- Dragging a tab sideways moves it, as in Windows 11; a plain click still switches to
    // it. Handled on the way down, before the tab's button sees the release.
    private Border? _draggedTab;
    private Point _tabPressPoint;
    private bool _tabDragging;

    private void SetupTabDragging()
    {
        FolderTabsBar.AddHandler(PointerPressedEvent, TabDragPressed, RoutingStrategies.Tunnel);
        FolderTabsBar.AddHandler(PointerMovedEvent, TabDragMoved, RoutingStrategies.Tunnel);
        FolderTabsBar.AddHandler(PointerReleasedEvent, TabDragReleased, RoutingStrategies.Tunnel);
    }

    private void TabDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(FolderTabsBar).Properties.IsLeftButtonPressed)
            return;
        _draggedTab = (e.Source as Visual)?.FindAncestorOfType<Border>(includeSelf: true) is { } b
            ? (b.Classes.Contains("FolderTab") ? b : b.FindAncestorOfType<Border>() is { } outer && outer.Classes.Contains("FolderTab") ? outer : null)
            : null;
        _tabPressPoint = e.GetPosition(FolderTabsBar);
        _tabDragging = false;
    }

    private void TabDragMoved(object? sender, PointerEventArgs e)
    {
        if (_draggedTab is null || _tabDragging)
            return;
        Point now = e.GetPosition(FolderTabsBar);
        if (Math.Abs(now.X - _tabPressPoint.X) > 8 || Math.Abs(now.Y - _tabPressPoint.Y) > 8)
        {
            _tabDragging = true;
            _draggedTab.Opacity = 0.6;
        }
    }

    private void TabDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        Border? dragged = _draggedTab;
        bool dragging = _tabDragging;
        _draggedTab = null;
        _tabDragging = false;
        if (dragged is null || !dragging)
            return;
        dragged.Opacity = 1;
        e.Handled = true; // a drag, not a click

        if (_viewModel is not { } vm || dragged.DataContext is not FolderTab tab)
            return;
        // Dropped well away from the strip: the tab becomes a window of its own, as in Windows 11.
        Point drop = e.GetPosition(FolderTabsBar);
        if (drop.Y > FolderTabsBar.Bounds.Height + 40 || drop.Y < -40)
        {
            _ = vm.TearOutTabAsync(tab);
            return;
        }
        double x = drop.X;
        // The drop slot: how many tabs (other than the dragged one) start left of the pointer.
        List<Border> tabs = FolderTabsBar.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("FolderTab") && b.DataContext is FolderTab)
            .ToList();
        int index = 0;
        foreach (Border b in tabs)
        {
            if (ReferenceEquals(b, dragged) || b.TranslatePoint(new Point(0, 0), FolderTabsBar) is not { } p)
                continue;
            if (x > p.X + b.Bounds.Width / 2)
                index++;
        }
        vm.MoveTab(tab, index);
    }

    private void FolderTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Middle && sender is Control { DataContext: FolderTab tab })
            _viewModel?.CloseTabCommand.Execute(tab).Subscribe();
    }

    // Whether Shift was held for the right-click that opens a context menu (Explorer's
    // extended menu items).
    private bool _shiftContextMenu;

    private void ShowShiftOnlyItems(ContextMenu menu, bool folder)
    {
        bool local = _viewModel?.IsLocal == true;
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
        {
            if ("ShiftOnly".Equals(item.Tag))
                item.IsVisible = _shiftContextMenu && local;
            else if ("ShiftOnlyFolder".Equals(item.Tag))
                item.IsVisible = _shiftContextMenu && local && folder;
        }
    }

    // Fills "Open with" with the apps for the file (icons load as they come), keeping its last
    // item, "Choose another app".
    private void FillOpenWithSubmenu(ContextMenu menu)
    {
        if (_viewModel is not { } vm
            || MenuEntry(menu) is not { IsDirectory: false } entry
            || menu.Items.OfType<MenuItem>().FirstOrDefault(i => "OpenWithSubmenu".Equals(i.Tag)) is not { } openWith)
            return;

        object? chooseOther = openWith.Items.OfType<MenuItem>().LastOrDefault();
        openWith.Items.Clear();
        foreach (Views.Dialogs.OpenWithChoice app in vm.GetOpenWithApps(entry))
        {
            MenuItem item = new() { Header = app.Name, Classes = { "ContextMenuItem" } };
            item.Click += (_, _) => vm.OpenWithApp(entry, app);
            if (app.Icon is { } iconName)
                _ = SetMenuIconAsync(item, vm, iconName);
            openWith.Items.Add(item);
        }
        if (openWith.Items.Count > 0)
            openWith.Items.Add(new Separator());
        if (chooseOther is not null)
            openWith.Items.Add(chooseOther);
    }

    // The item a context menu was opened on. Its DataContext isn't set yet while it opens, so
    // fall back to the item that was right-clicked, then the selection.
    private FileSystemEntryViewModel? MenuEntry(ContextMenu menu) =>
        // The row menu is shared between rows, so while it opens its DataContext (and placement
        // target) can still be the row it was last opened on: the row just right-clicked wins.
        (DateTime.UtcNow - _rightClickedAt < TimeSpan.FromSeconds(2) ? _rightClickedEntry : null)
        ?? menu.DataContext as FileSystemEntryViewModel
        ?? menu.PlacementTarget?.DataContext as FileSystemEntryViewModel
        ?? _rightClickedEntry
        ?? _viewModel?.SelectedFiles.FirstOrDefault();

    private DateTime _rightClickedAt;

    private FileSystemEntryViewModel? _rightClickedEntry;

    private static async Task SetMenuIconAsync(MenuItem item, MainWindowViewModel vm, string iconName)
    {
        if (await vm.GetAppIconAsync(iconName) is { } bitmap)
            item.Icon = new Image { Source = bitmap, Width = 16, Height = 16 };
    }

    private void ItemMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is ContextMenu openWithMenu)
            FillOpenWithSubmenu(openWithMenu);
        if (sender is ContextMenu shiftMenu)
            ShowShiftOnlyItems(shiftMenu, MenuEntry(shiftMenu) is { IsDirectory: true });
        // "Open in new tab" only while tabs are on.
        if (sender is ContextMenu itemMenu && itemMenu.Items.OfType<MenuItem>().FirstOrDefault(i => "OpenInNewTab".Equals(i.Tag)) is { } openInTab)
            openInTab.IsVisible = _viewModel?.ShowTabs == true && MenuEntry(itemMenu) is { IsDirectory: true };
        if (_suppressNextContextMenu)
        {
            _suppressNextContextMenu = false;
            e.Cancel = true;
            return;
        }
        if (sender is ContextMenu shellMenu && MenuEntry(shellMenu) is { } clicked && _viewModel is { } shellVm)
        {
            // The selection when the clicked item is part of it, else the clicked item alone.
            string[] paths = shellVm.SelectedFiles.Contains(clicked)
                ? shellVm.SelectedFiles.Select(f => f.PathToEntry).ToArray()
                : [clicked.PathToEntry];
            FillShellMenuItems(shellMenu, paths);
        }
        if (
            sender is not ContextMenu menu
            || _viewModel is null
            || menu.Items.OfType<MenuItem>().FirstOrDefault(i => "SendToSubmenu".Equals(i.Tag)) is not { } sendTo
        )
            return;

        sendTo.Items.Clear();
        foreach (MainWindowViewModel.MenuAction entry in _viewModel.GetSendToEntries())
        {
            MenuItem item = new() { Header = entry.Header };
            item.Classes.Add("ContextMenuItem");
            item.Click += async (_, _) => await entry.Create();
            sendTo.Items.Add(item);
        }
        if (sendTo.Items.Count > 0)
        {
            MenuItem mail = new() { Header = "Mail recipient" };
            mail.Classes.Add("ContextMenuItem");
            mail.Click += OnEmailClicked;
            sendTo.Items.Insert(Math.Min(2, sendTo.Items.Count), mail);
        }
        sendTo.IsVisible = sendTo.Items.Count > 0;

        if (menu.Items.OfType<MenuItem>().FirstOrDefault(i => "CompressToSubmenu".Equals(i.Tag)) is { } compressTo)
        {
            compressTo.Items.Clear();
            foreach (MainWindowViewModel.MenuAction entry in _viewModel.GetCompressToEntries())
            {
                MenuItem item = new() { Header = entry.Header };
                item.Classes.Add("ContextMenuItem");
                item.Click += async (_, _) => await entry.Create();
                compressTo.Items.Add(item);
            }
            compressTo.IsVisible = compressTo.Items.Count > 0;
        }
    }

    // ---- Entries other programs add (shell extensions, file manager actions, Wine programs):
    // inserted after the menu's "ShellMenuStart" separator once they're read, which may be just
    // after the menu opens. A menu reopened meanwhile drops the older answer.
    private int _shellMenuVersion;

    private async void FillShellMenuItems(ContextMenu menu, IReadOnlyList<string> paths)
    {
        if (_viewModel is not { } vm
            || menu.Items.OfType<Separator>().FirstOrDefault(s => "ShellMenuStart".Equals(s.Tag)) is not { } marker)
            return;
        int version = ++_shellMenuVersion;
        void Show(IReadOnlyList<Services.Shell.ShellMenuItem> items)
        {
            if (version != _shellMenuVersion)
                return;
            foreach (Control old in menu.Items.OfType<Control>().Where(c => "ShellMenuItem".Equals(c.Tag)).ToList())
                menu.Items.Remove(old);
            int index = menu.Items.IndexOf(marker) + 1;
            foreach (Services.Shell.ShellMenuItem item in items)
                menu.Items.Insert(index++, ShellMenuItemControl(item, vm, "ShellMenuItem"));
            marker.IsVisible = items.Count > 0;
        }
        Show([]);
        await vm.GetShellMenuItemsAsync(paths, _shiftContextMenu, Show);
    }

    private static Control ShellMenuItemControl(Services.Shell.ShellMenuItem item, MainWindowViewModel vm, string? tag)
    {
        if (item.IsSeparator)
        {
            Separator separator = new() { Tag = tag };
            separator.Classes.Add("ContextMenuSeparator");
            return separator;
        }
        // "_" would be taken as an access key marker.
        MenuItem control = new() { Header = item.Title.Replace("_", "__", StringComparison.Ordinal), Tag = tag };
        control.Classes.Add("ContextMenuItem");
        if (item.Icon is { } icon)
            _ = SetMenuIconAsync(control, vm, icon);
        if (item.Children is { } children)
            foreach (Services.Shell.ShellMenuItem child in children)
                control.Items.Add(ShellMenuItemControl(child, vm, null));
        else
            control.Click += (_, _) => vm.RunShellMenuItem(item);
        return control;
    }

    private void BackgroundMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_suppressNextContextMenu)
        {
            _suppressNextContextMenu = false;
            e.Cancel = true;
            return;
        }
        if (sender is not ContextMenu menu)
            return;

        ShowShiftOnlyItems(menu, folder: false);
        FillBackgroundSubmenus(menu);
        FillShellMenuItems(menu, []);

        if (menu.Items.OfType<MenuItem>().FirstOrDefault(i => "NewSubmenu".Equals(i.Tag)) is not { } newMenu)
            return;

        newMenu.Items.Clear();
        List<MenuItem> items = NewMenuItems("ContextMenuItem");
        foreach (MenuItem item in items)
            newMenu.Items.Add(item);
        newMenu.IsVisible = items.Count > 0;
    }

    // The background menu's View, Sort by and Group by, checked as they stand.
    private void FillBackgroundSubmenus(ContextMenu menu)
    {
        if (_viewModel is not { } vm)
            return;
        MenuItem? Sub(string tag) => menu.Items.OfType<MenuItem>().FirstOrDefault(i => tag.Equals(i.Tag));

        if (Sub("ViewSubmenu") is { } view)
        {
            view.Items.Clear();
            (string, DisplayMode)[] views =
            [
                ("Extra large icons", DisplayMode.ExtraLargeIconView),
                ("Large icons", DisplayMode.LargeIconView),
                ("Medium icons", DisplayMode.IconView),
                ("Small icons", DisplayMode.SmallIconView),
                ("List", DisplayMode.CompactListView),
                ("Details", DisplayMode.ListView),
                ("Tiles", DisplayMode.TilesView),
                ("Content", DisplayMode.ContentView),
            ];
            foreach ((string name, DisplayMode mode) in views)
                view.Items.Add(RadioItem(name, FileSurferSettings.DisplayMode == mode, () => SetView(mode)));
        }

        if (Sub("SortSubmenu") is { } sort)
        {
            sort.Items.Clear();
            (string, SortBy)[] sorts = vm.IsRecycleBin
                ? [("Name", SortBy.Name), ("Original Location", SortBy.OriginalLocation), ("Date deleted", SortBy.Date), ("Type", SortBy.Type), ("Size", SortBy.Size)]
                : [("Name", SortBy.Name), ("Date modified", SortBy.Date), ("Type", SortBy.Type), ("Size", SortBy.Size), ("Date created", SortBy.DateCreated), ("Dimensions", SortBy.Dimensions), ("Length", SortBy.Length)];
            foreach ((string name, SortBy by) in sorts)
                sort.Items.Add(RadioItem(name, FileSurferSettings.SortingMode == by, () => vm.SetSort(by, FileSurferSettings.SortReversed)));
            sort.Items.Add(new Separator { Classes = { "ContextMenuSeparator" } });
            sort.Items.Add(RadioItem("Ascending", !FileSurferSettings.SortReversed, () => vm.SetSort(FileSurferSettings.SortingMode, false)));
            sort.Items.Add(RadioItem("Descending", FileSurferSettings.SortReversed, () => vm.SetSort(FileSurferSettings.SortingMode, true)));
        }

        if (Sub("GroupSubmenu") is { } group)
        {
            group.Items.Clear();
            (string, GroupBy)[] groups =
                [("Name", GroupBy.Name), ("Date modified", GroupBy.Date), ("Type", GroupBy.Type), ("Size", GroupBy.Size)];
            foreach ((string name, GroupBy by) in groups)
                group.Items.Add(RadioItem(name, vm.CurrentGroupBy == by, () => vm.GroupByCommand.Execute(by).Subscribe()));
            group.Items.Add(new Separator { Classes = { "ContextMenuSeparator" } });
            group.Items.Add(RadioItem("(None)", vm.CurrentGroupBy == GroupBy.None, () => vm.GroupByCommand.Execute(GroupBy.None).Subscribe()));
        }
    }

    private static MenuItem RadioItem(string header, bool isChecked, Action action)
    {
        MenuItem item = new()
        {
            Header = header,
            Classes = { "ContextMenuItem" },
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = isChecked,
        };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnFolderPropertiesClicked(object? sender, RoutedEventArgs e) => _viewModel?.ShowCurrentFolderProperties();

    // ---- View shortcuts (Ctrl+Shift+1..8, Ctrl+mouse wheel), ordered smallest to largest for the
    // wheel: Content, Tiles, Details, List, Small, Medium, Large, Extra large, Huge.
    private static readonly DisplayMode[] WheelOrder =
    [
        DisplayMode.ContentView,
        DisplayMode.TilesView,
        DisplayMode.ListView,
        DisplayMode.CompactListView,
        DisplayMode.SmallIconView,
        DisplayMode.IconView,
        DisplayMode.LargeIconView,
        DisplayMode.ExtraLargeIconView,
        DisplayMode.HugeIconView,
    ];

    private static DisplayMode? ViewForShortcut(Key key) =>
        key switch
        {
            Key.D1 or Key.NumPad1 => DisplayMode.ExtraLargeIconView,
            Key.D2 or Key.NumPad2 => DisplayMode.LargeIconView,
            Key.D3 or Key.NumPad3 => DisplayMode.IconView,
            Key.D4 or Key.NumPad4 => DisplayMode.SmallIconView,
            Key.D5 or Key.NumPad5 => DisplayMode.CompactListView,
            Key.D6 or Key.NumPad6 => DisplayMode.ListView,
            Key.D7 or Key.NumPad7 => DisplayMode.TilesView,
            Key.D8 or Key.NumPad8 => DisplayMode.ContentView,
            _ => null,
        };

    private void SetView(DisplayMode mode)
    {
        switch (mode)
        {
            case DisplayMode.ListView: ListView(); break;
            case DisplayMode.IconView: IconView(); break;
            case DisplayMode.CompactListView: CompactListView(); break;
            case DisplayMode.LargeIconView: LargeIconView(); break;
            case DisplayMode.ExtraLargeIconView: ExtraLargeIconView(); break;
            case DisplayMode.HugeIconView: HugeIconView(); break;
            case DisplayMode.SmallIconView: SmallIconView(); break;
            case DisplayMode.TilesView: TilesView(); break;
            case DisplayMode.ContentView: ContentView(); break;
        }
    }

    private void FileDisplayWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0)
            return;

        e.Handled = true; // Ctrl+wheel changes the view instead of scrolling
        int current = Array.IndexOf(WheelOrder, FileSurferSettings.DisplayMode);
        int next = Math.Clamp((current < 0 ? 2 : current) + (e.Delta.Y > 0 ? 1 : -1), 0, WheelOrder.Length - 1);
        if (next != current)
            SetView(WheelOrder[next]);
    }

    // ---- Rubber-band (marquee) selection: drag from empty space to select the items it touches;
    // Ctrl adds to the existing selection.
    private Point? _marqueeStart;
    private bool _marqueeAdditive;
    private HashSet<int> _marqueeBaseSelection = [];

    private void SetupMarqueeSelection()
    {
        // Tunnel: see the press before the ListBox handles it (it still clears the selection).
        FileDisplay.AddHandler(PointerPressedEvent, MarqueePressed, RoutingStrategies.Tunnel);
        FileDisplay.AddHandler(PointerWheelChangedEvent, FileDisplayWheel, RoutingStrategies.Tunnel);
        FileDisplay.AddHandler(PointerMovedEvent, MarqueeMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        FileDisplay.AddHandler(PointerReleasedEvent, MarqueeReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void MarqueePressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(FileDisplay);
        if (!point.Properties.IsLeftButtonPressed)
            return;

        // Only from empty space: pressing on an item keeps its normal behaviour.
        if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            return;
        if (e.Source is Visual sb && sb.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) is not null)
            return;

        // Kept in content coordinates (plus the scroll offset), so the rectangle stays anchored
        // where the drag began while the list auto-scrolls.
        _marqueeStart = point.Position + MarqueeScrollOffset();
        _marqueeAdditive = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        _marqueeBaseSelection = _marqueeAdditive
            ? FileDisplay.Selection.SelectedIndexes.ToHashSet()
            : [];
    }

    private ScrollViewer? MarqueeScroller() => FileDisplay.FindDescendantOfType<ScrollViewer>();

    private Vector MarqueeScrollOffset() => MarqueeScroller()?.Offset ?? default;

    private void MarqueeMoved(object? sender, PointerEventArgs e)
    {
        if (_marqueeStart is null)
            return;

        Point now = e.GetPosition(FileDisplay);
        if (UpdateMarquee(now))
        {
            e.Pointer.Capture(FileDisplay);
            _marqueePointer = now;
            _marqueeAutoScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, MarqueeAutoScrollTick);
            _marqueeAutoScroll.Start();
            e.Handled = true;
        }
    }

    private Point _marqueePointer;
    private DispatcherTimer? _marqueeAutoScroll;

    // Explorer scrolls the list while a marquee drag is held near or past an edge, faster the
    // further out the pointer is.
    private void MarqueeAutoScrollTick(object? sender, EventArgs e)
    {
        if (_marqueeStart is null || MarqueeScroller() is not { } scroller)
        {
            _marqueeAutoScroll?.Stop();
            return;
        }
        const double edge = 24;
        static double Speed(double pos, double length) =>
            pos < edge ? -Math.Min(60, (edge - pos) / 2 + 4)
            : pos > length - edge ? Math.Min(60, (pos - (length - edge)) / 2 + 4)
            : 0;

        Size view = scroller.Viewport;
        Vector delta = new(Speed(_marqueePointer.X, view.Width), Speed(_marqueePointer.Y, view.Height));
        if (delta == default)
            return;
        Vector max = new(Math.Max(0, scroller.Extent.Width - view.Width), Math.Max(0, scroller.Extent.Height - view.Height));
        Vector before = scroller.Offset;
        Vector after = new(Math.Clamp(before.X + delta.X, 0, max.X), Math.Clamp(before.Y + delta.Y, 0, max.Y));
        if (after == before)
            return;
        scroller.Offset = after;
        // Containers for the newly shown rows are made on the next layout pass.
        Dispatcher.UIThread.Post(() => UpdateMarquee(_marqueePointer), DispatcherPriority.Background);
    }

    /// <summary>
    /// Redraws the marquee from where the drag began to <paramref name="now"/> (list
    /// coordinates) and selects what it touches; false while it is still just a click.
    /// </summary>
    private bool UpdateMarquee(Point now)
    {
        if (_marqueeStart is not { } startInContent)
            return false;
        Point start = startInContent - MarqueeScrollOffset();
        Rect rect = new(
            Math.Min(start.X, now.X),
            Math.Min(start.Y, now.Y),
            Math.Abs(now.X - start.X),
            Math.Abs(now.Y - start.Y)
        );
        if (!MarqueeRect.IsVisible && rect.Width < 4 && rect.Height < 4)
            return false; // a click, not a drag

        Canvas.SetLeft(MarqueeRect, rect.X);
        Canvas.SetTop(MarqueeRect, rect.Y);
        MarqueeRect.Width = rect.Width;
        MarqueeRect.Height = rect.Height;
        MarqueeRect.IsVisible = true;

        // Only rows on screen have containers to measure; rows scrolled out of view (the list
        // virtualizes) keep the state the marquee last gave them.
        HashSet<int> realized = [];
        HashSet<int> wanted = new(_marqueeBaseSelection);
        foreach (Control container in FileDisplay.GetRealizedContainers())
        {
            int index = FileDisplay.IndexFromContainer(container);
            if (index < 0 || container.TranslatePoint(new Point(0, 0), FileDisplay) is not { } origin)
                continue;
            realized.Add(index);
            if (
                FileDisplay.ItemFromContainer(container) is FileSystemEntryViewModel
                && new Rect(origin, container.Bounds.Size).Intersects(rect)
            )
                wanted.Add(index);
        }
        foreach (int index in FileDisplay.Selection.SelectedIndexes)
            if (!realized.Contains(index))
                wanted.Add(index);

        FileDisplay.Selection.BeginBatchUpdate();
        try
        {
            foreach (int index in FileDisplay.Selection.SelectedIndexes.ToArray())
                if (!wanted.Contains(index))
                    FileDisplay.Selection.Deselect(index);
            foreach (int index in wanted)
                FileDisplay.Selection.Select(index);
        }
        finally
        {
            FileDisplay.Selection.EndBatchUpdate();
        }
        return true;
    }

    private void MarqueeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_marqueeStart is null)
            return;

        _marqueeStart = null;
        _marqueeAutoScroll?.Stop();
        if (MarqueeRect.IsVisible)
        {
            MarqueeRect.IsVisible = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    // Explorer-style type-ahead: typing selects the first item whose name starts with what was
    // typed in the last second; pressing the same letter repeatedly cycles through its matches.
    private const int TypeAheadResetMs = 1000;
    private string _typeAhead = string.Empty;
    private DateTime _typeAheadLastUtc;

    private void FileDisplayTextInput(object? sender, TextInputEventArgs e)
    {
        if (_viewModel is null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
            return;

        DateTime now = DateTime.UtcNow;
        if ((now - _typeAheadLastUtc).TotalMilliseconds > TypeAheadResetMs)
            _typeAhead = string.Empty;
        _typeAheadLastUtc = now;
        _typeAhead += e.Text;

        List<FileSystemEntryViewModel> items = DisplayedEntries();
        if (items.Count == 0)
            return;

        bool sameLetter = _typeAhead.All(c =>
            char.ToUpperInvariant(c) == char.ToUpperInvariant(_typeAhead[0])
        );
        string prefix = sameLetter ? _typeAhead[..1] : _typeAhead;

        // A single letter moves to the next match after the current item; a longer prefix
        // re-matches from the current item itself.
        int selectedIndex = FileDisplay.SelectedItem is FileSystemEntryViewModel selected
            ? items.IndexOf(selected)
            : -1;
        int current = Math.Max(selectedIndex, 0);
        int offset = prefix.Length == 1 && selectedIndex >= 0 ? 1 : 0;
        for (int i = 0; i < items.Count; i++)
        {
            FileSystemEntryViewModel item = items[(current + offset + i) % items.Count];
            if (!item.DisplayName.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
                continue;

            FileDisplay.SelectedItem = item;
            FileDisplay.ScrollIntoView(item);
            FileDisplay.ContainerFromItem(item)?.Focus();
            e.Handled = true;
            return;
        }
    }

    private void FilesTapped(object sender, TappedEventArgs e)
    {
        if (sender is not ListBox listBox)
            return;

        Visual? hitElement = (Visual?)listBox.InputHitTest(e.GetPosition(listBox));
        while (hitElement is not null)
        {
            if (hitElement is ListBoxItem)
                return;

            hitElement = hitElement.GetVisualParent();
        }
        _viewModel?.SelectedFiles.Clear();
        NewNameBar.IsVisible = false;
        CommitMessageBar.IsVisible = false;
    }

    /// <summary>
    /// Opens the selected sidebar location and clears transient selection focus.
    /// </summary>
    private void SideBarEntryClicked(object sender, TappedEventArgs e)
    {
        // Clicking a tree node's expander only expands it; it must not navigate.
        if (e.Source is Visual source && source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null)
            return;

        object? selected = sender switch
        {
            ListBox listBox => listBox.SelectedItem,
            TreeView treeView => treeView.SelectedItem,
            _ => null,
        };
        if (selected is SideBarEntryViewModel { IsPlaceholder: false } entry)
            _viewModel?.OpenSideBarEntryCommand.Execute(entry).Subscribe();

        ClearFocus();
    }

    /// <summary>
    /// Opens the selected SFTP connection and clears transient selection focus.
    /// </summary>
    private void SftpEntryClicked(object sender, TappedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: SftpConnectionViewModel connectionVm })
            _viewModel?.OpenSftpCommand.Execute(connectionVm).Subscribe();

        ClearFocus();
    }

    /// <summary>
    /// Handles Middle and Side button interactions with <see cref="FileSurfer"/>.
    /// </summary>
    private void MouseButtonPressed(object sender, PointerPressedEventArgs e)
    {
        PointerPointProperties properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsXButton1Pressed)
            _viewModel?.GoBackCommand.Execute(null).Subscribe();

        if (properties.IsXButton2Pressed)
            _viewModel?.GoForwardCommand.Execute(null).Subscribe();
    }

    /// <summary>
    /// Shows <see cref="NewNameBar"/> and sets <see cref="NameInputBox"/> properties.
    /// </summary>
    private void OnRenameClicked(object sender, RoutedEventArgs e)
    {
        if (
            _viewModel is null
            || _viewModel.SelectedFiles.Count == 0
            || FileDisplay.SelectedItems is not IList list
            || list.Count == 0
            || list[^1] is not FileSystemEntryViewModel entry
        )
            return;

        if (StartInlineRename(entry))
            return;

        // Fallback when the item can't be located on screen: the rename bar.
        NewNameBar.IsVisible = true;
        NameInputBox.Focus();
        NameInputBox.Text = entry.Name;

        NameInputBox.SelectionStart = 0;
        NameInputBox.SelectionEnd = entry.FileSystemEntry.NameWoExtension.Length;
    }

    // ---- In-place rename (Explorer's F2): edit the name where it is shown.
    private FileSystemEntryViewModel? _inlineEntry;
    private string _inlineHiddenExtension = string.Empty;

    private bool StartInlineRename(FileSystemEntryViewModel entry)
    {
        FileDisplay.ScrollIntoView(entry);
        FileDisplay.UpdateLayout();
        if (FileDisplay.ContainerFromItem(entry) is not Control container)
            return false;

        // The name's TextBlock in the item template (shows DisplayName).
        Control target =
            container
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(t => t.Text == entry.DisplayName && t.IsVisible)
            ?? container;
        if (target.TranslatePoint(new Point(0, 0), InlineRenameCanvas) is not { } origin)
            return false;

        // With extensions hidden, Explorer edits only the base name and keeps the extension.
        bool extensionHidden = !entry.IsDirectory && entry.DisplayName != entry.Name;
        _inlineHiddenExtension = extensionHidden ? entry.Name[entry.DisplayName.Length..] : string.Empty;
        string text = extensionHidden ? entry.DisplayName : entry.Name;

        double width = Math.Max(target.Bounds.Width + 40, 180);
        width = Math.Min(width, Math.Max(80, InlineRenameCanvas.Bounds.Width - origin.X - 8));
        Canvas.SetLeft(InlineRenameBox, Math.Max(0, origin.X - 5));
        Canvas.SetTop(InlineRenameBox, Math.Max(0, origin.Y + (target.Bounds.Height - 28) / 2));
        InlineRenameBox.Width = width;
        InlineRenameBox.Text = text;

        _inlineEntry = entry;
        InlineRenameBox.IsVisible = true;
        InlineRenameBox.Focus();
        InlineRenameBox.SelectionStart = 0;
        InlineRenameBox.SelectionEnd =
            entry.IsDirectory || extensionHidden
                ? text.Length
                : entry.FileSystemEntry.NameWoExtension.Length;
        return true;
    }

    private void CancelInlineRename()
    {
        _inlineEntry = null;
        InlineRenameBox.IsVisible = false;
        FileDisplay.Focus();
    }

    // Commits the edit; returns the renamed entry's name in the list (for Tab), if renamed.
    private async Task CommitInlineRenameAsync()
    {
        if (_inlineEntry is not { } entry || _viewModel is null)
            return;

        _inlineEntry = null;
        InlineRenameBox.IsVisible = false;
        string newName = (InlineRenameBox.Text ?? string.Empty).Trim() + _inlineHiddenExtension;

        if (newName.Length > 0 && newName != entry.Name)
        {
            // RenameCommand renames the selection (a multi-selection becomes "name (1)", ...).
            if (!_viewModel.SelectedFiles.Contains(entry))
            {
                _viewModel.SelectedFiles.Clear();
                _viewModel.SelectedFiles.Add(entry);
            }
            await _viewModel.RenameCommand.Execute(newName);
        }
        FileDisplay.Focus();
    }

    private void InlineRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_inlineEntry is not null)
            _ = CommitInlineRenameAsync();
    }

    // Tab commits and continues with the next item, like Explorer.
    private async Task CommitInlineRenameAndMoveNextAsync(bool backwards)
    {
        if (_inlineEntry is not { } entry || _viewModel is null)
            return;

        int index = _viewModel.FileEntries.IndexOf(entry);
        int nextIndex = index + (backwards ? -1 : 1);
        string? nextPath =
            nextIndex >= 0 && nextIndex < _viewModel.FileEntries.Count
                ? _viewModel.FileEntries[nextIndex].PathToEntry
                : null;

        await CommitInlineRenameAsync();
        if (nextPath is null)
            return;

        await Task.Delay(300); // let the post-rename reload finish
        if (_viewModel.FileEntries.FirstOrDefault(e => e.PathToEntry == nextPath) is { } next)
        {
            FileDisplay.SelectedItem = next;
            StartInlineRename(next);
        }
    }

    /// <summary>
    /// Shows <see cref="CommitMessageBar"/> and focuses <see cref="CommitInputBox"/>.
    /// </summary>
    private void OnCommitClicked(object sender, RoutedEventArgs e)
    {
        CommitMessageBar.IsVisible = true;
        CommitInputBox.Focus();
    }

    /// <summary>
    /// Hides <see cref="NewNameBar"/> and <see cref="CommitMessageBar"/> when either loose focus.
    /// </summary>
    private void InputBarLostFocus(object sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            for (
                Visual? current = FocusManager?.GetFocusedElement() as Visual;
                current is not null;
                current = current.GetVisualParent()
            )
                if (ReferenceEquals(current, sender))
                    return;

            NewNameBar.IsVisible = false;
            CommitMessageBar.IsVisible = false;
        });

    private void BreadcrumbAreaPressed(object sender, PointerPressedEventArgs e)
    {
        // Walk up from the hit element — if a Button is found first, let it handle its own click
        Visual? hit = e.Source as Visual;
        while (hit != null && !ReferenceEquals(hit, sender))
        {
            if (hit is Button)
                return;
            hit = hit.GetVisualParent();
        }
        EnterPathEditMode();
    }

    private void BreadcrumbSegmentClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            _viewModel?.SetNewLocationCommand.Execute(path).Subscribe();
    }

    private const int MaxChevronItems = 500;

    private async void BreadcrumbChevronClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } chevron || _viewModel is not { } viewModel)
            return;

        IReadOnlyList<(string Name, string Path)> subdirs =
            await viewModel.GetSubdirectoriesAsync(path);

        MenuFlyout flyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
        if (subdirs.Count == 0)
            flyout.Items.Add(new MenuItem { Header = "(no subfolders)", IsEnabled = false });

        foreach ((string name, string target) in subdirs.Take(MaxChevronItems))
        {
            MenuItem item = new() { Header = name };
            item.Click += (_, _) => viewModel.SetNewLocationCommand.Execute(target).Subscribe();
            flyout.Items.Add(item);
        }
        flyout.ShowAt(chevron);
    }

    private void EnterPathEditMode()
    {
        BreadcrumbBorder.IsVisible = false;
        PathBox.IsVisible = true;
        PathBox.Text = _viewModel?.PathBoxText ?? string.Empty;
        PathBox.Focus();
        PathBox.SelectAll();
    }

    // ---- Address bar suggestions.
    private CancellationTokenSource? _suggestCts;
    private bool _settingSuggestionText;

    private void SetupAddressSuggestions() =>
        PathBox.GetObservable(TextBox.TextProperty).Subscribe(text =>
        {
            if (!_settingSuggestionText && PathBox.IsVisible && PathBox.IsKeyboardFocusWithin)
                _ = UpdateSuggestionsAsync(text ?? string.Empty);
        });

    private async Task UpdateSuggestionsAsync(string typed, bool history = false)
    {
        _suggestCts?.Cancel();
        CancellationTokenSource cts = _suggestCts = new CancellationTokenSource();
        IReadOnlyList<string> recent = _viewModel?.RecentLocalPaths ?? [];
        char[] separators = OperatingSystem.IsWindows() ? ['\\', '/'] : ['/'];
        IReadOnlyList<string> items = await Task.Run(
            () => AddressCompletion.Suggest(history ? string.Empty : typed, recent, ListSubfolders, separators),
            cts.Token
        );
        if (cts.IsCancellationRequested || !PathBox.IsVisible)
            return;
        AddressSuggestions.ItemsSource = items;
        AddressSuggestions.SelectedIndex = -1;
        AddressPopup.IsOpen = items.Count > 0;
    }

    private static IEnumerable<string> ListSubfolders(string parent)
    {
        try
        {
            return System.IO.Directory.EnumerateDirectories(parent).Take(2000).Select(System.IO.Path.GetFileName).OfType<string>().ToList();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private void CloseSuggestions()
    {
        _suggestCts?.Cancel();
        AddressPopup.IsOpen = false;
    }

    // Up / Down walk the suggestions (showing each in the box), Tab completes, Escape closes them.
    private bool AddressSuggestionKey(KeyEventArgs e)
    {
        if (!PathBox.IsKeyboardFocusWithin)
            return false;
        if (e.Key == Key.Down && !AddressPopup.IsOpen)
        {
            _ = UpdateSuggestionsAsync(PathBox.Text ?? string.Empty);
            return true;
        }
        if (!AddressPopup.IsOpen || AddressSuggestions.ItemCount == 0)
            return false;

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                int count = AddressSuggestions.ItemCount;
                int index = AddressSuggestions.SelectedIndex;
                index = e.Key == Key.Down ? (index + 1) % count : (index <= 0 ? count - 1 : index - 1);
                AddressSuggestions.SelectedIndex = index;
                AddressSuggestions.ScrollIntoView(index);
                ShowInPathBox(AddressSuggestions.SelectedItem as string);
                return true;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                string? pick = AddressSuggestions.SelectedItem as string ?? AddressSuggestions.Items.OfType<string>().FirstOrDefault();
                if (pick is not null)
                {
                    string sep = OperatingSystem.IsWindows() ? "\\" : "/";
                    ShowInPathBox(pick.EndsWith(sep, StringComparison.Ordinal) ? pick : pick + sep);
                    _ = UpdateSuggestionsAsync(PathBox.Text ?? string.Empty);
                }
                return true;
            case Key.Escape:
                CloseSuggestions();
                return true;
            default:
                return false;
        }
    }

    private void ShowInPathBox(string? text)
    {
        if (text is null)
            return;
        _settingSuggestionText = true;
        PathBox.Text = text;
        PathBox.CaretIndex = text.Length;
        _settingSuggestionText = false;
    }

    private void AddressSuggestionClicked(object? sender, PointerReleasedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not string path)
            return;
        CloseSuggestions();
        _viewModel?.SetNewLocationCommand.Execute(path).Subscribe();
        ClearFocus();
    }

    private void ExitPathEditMode()
    {
        CloseSuggestions();
        PathBox.IsVisible = false;
        BreadcrumbBorder.IsVisible = true;
    }

    /// <summary>
    /// Resets text in <see cref="PathBox"/> and returns to breadcrumb display.
    /// </summary>
    private void PathBoxLostFocus(object sender, RoutedEventArgs e)
    {
        PathBox.Text = _viewModel?.PathBoxText ?? string.Empty;
        ExitPathEditMode();
    }

    /// <summary>
    /// Executes <see cref="MainWindowViewModel.RenameCommand"/> and hides the new name bar.
    /// </summary>
    private void NameEntered(object? sender = null, RoutedEventArgs? e = null)
    {
        if (NameInputBox.Text is string newName)
        {
            _viewModel?.RenameCommand.Execute(newName).Subscribe();
            NewNameBar.IsVisible = false;
            NameInputBox.Text = string.Empty;
        }
    }

    /// <summary>
    /// Executes <see cref="MainWindowViewModel.GitCommitCommand"/> and hides the commit message bar.
    /// </summary>
    private void CommitMessageEntered(object? sender = null, RoutedEventArgs? e = null)
    {
        if (CommitInputBox.Text is string commitMessage)
        {
            _viewModel?.GitCommitCommand.Execute(commitMessage).Subscribe();
            CommitMessageBar.IsVisible = false;
            CommitInputBox.Text = string.Empty;
        }
    }

    /// <summary>
    /// Invoked after the checkbox is toggled. Relays the action to <see cref="_viewModel"/>.
    /// </summary>
    private void StagedToggle(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: FileSystemEntryViewModel entry } checkBox)
        {
            if (checkBox.IsChecked is true)
                _viewModel?.GitStageCommand.Execute(entry).Subscribe();
            else
                _viewModel?.GitUnstageCommand.Execute(entry).Subscribe();
        }
    }

    /// <summary>
    /// Switches file display to list mode and persists the selected mode.
    /// </summary>
    private void ListView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileDisplay.ItemsPanel = _previousPanel = _listViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _listViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.ListView;
        _viewModel?.NotifyViewModeChanged();
    }

    /// <summary>
    /// Switches file display to icon mode and persists the selected mode.
    /// </summary>
    private void IconView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileSurferSettings.ThumbnailSize = 96;
        FileDisplay.ItemsPanel = _previousPanel = _iconViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _iconViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.IconView;
        _viewModel?.NotifyViewModeChanged();
    }

    /// <summary>
    /// Switches file display to compact multi-column list mode and persists the selected mode.
    /// </summary>
    private void CompactListView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileDisplay.ItemsPanel = _previousPanel = _compactListViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _compactListViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.CompactListView;
        _viewModel?.NotifyViewModeChanged();
    }

    /// <summary>
    /// Opens the application settings window.
    /// </summary>
    // ---- Quick Access Toolbar: Explorer's customizable row of small buttons (Undo, Redo,
    // Delete, Properties, New folder, Rename) with a ▾ menu to choose them, move the toolbar
    // below the ribbon and minimize the ribbon.
    private void BuildQuickAccessToolbar()
    {
        bool below = FileSurferSettings.QuickAccessToolbarBelowRibbon;
        QatAbovePanel.Children.Clear();
        QatBelowPanel.Children.Clear();
        QatBelowBar.IsVisible = below;
        StackPanel target = below ? QatBelowPanel : QatAbovePanel;

        foreach (QuickAccessCommand command in QuickAccessToolbar.Parse(FileSurferSettings.QuickAccessToolbar))
        {
            Button button = new()
            {
                Content = new TextBlock { Text = QatGlyph(command), Classes = { "RibbonSmallButtonIcon" } },
                Padding = new Thickness(4, 0),
                Height = 22,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            ToolTip.SetTip(button, QuickAccessToolbar.Label(command));
            button.Click += (_, e) => RunQatCommand(command, e);
            target.Children.Add(button);
        }

        Button customize = new()
        {
            Content = new TextBlock { Text = "\uF0D7", Classes = { "RibbonSmallButtonIcon" } },
            Padding = new Thickness(3, 0),
            Height = 22,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        ToolTip.SetTip(customize, "Customize Quick Access Toolbar");
        customize.Click += (_, _) => QatMenu().ShowAt(customize);
        target.Children.Add(customize);
    }

    private static string QatGlyph(QuickAccessCommand command) =>
        command switch
        {
            QuickAccessCommand.Undo => "\uF0E2",
            QuickAccessCommand.Redo => "\uF01E",
            QuickAccessCommand.Delete => "\uF00D",
            QuickAccessCommand.Properties => "\uF05A",
            QuickAccessCommand.NewFolder => "\uF07B",
            _ => "\uF044", // Rename
        };

    private void RunQatCommand(QuickAccessCommand command, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;

        switch (command)
        {
            case QuickAccessCommand.Undo:
                _viewModel.UndoCommand.Execute().Subscribe();
                break;
            case QuickAccessCommand.Redo:
                _viewModel.RedoCommand.Execute().Subscribe();
                break;
            case QuickAccessCommand.Delete:
                _viewModel.MoveToTrashCommand.Execute().Subscribe();
                break;
            case QuickAccessCommand.Properties:
                OnPropertiesClicked(this, e);
                break;
            case QuickAccessCommand.NewFolder:
                _viewModel.NewDirCommand.Execute().Subscribe();
                break;
            case QuickAccessCommand.Rename:
                OnRenameClicked(this, e);
                break;
        }
    }

    private MenuFlyout QatMenu()
    {
        MenuFlyout menu = new();
        menu.Items.Add(new MenuItem { Header = "Customize Quick Access Toolbar", IsEnabled = false });
        HashSet<QuickAccessCommand> shown = QuickAccessToolbar.Parse(FileSurferSettings.QuickAccessToolbar).ToHashSet();
        foreach (QuickAccessCommand command in Enum.GetValues<QuickAccessCommand>())
        {
            MenuItem item = new()
            {
                Header = QuickAccessToolbar.Label(command),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = shown.Contains(command),
            };
            item.Click += (_, _) =>
            {
                FileSurferSettings.QuickAccessToolbar = QuickAccessToolbar.Toggle(
                    FileSurferSettings.QuickAccessToolbar,
                    command,
                    !shown.Contains(command)
                );
                BuildQuickAccessToolbar();
            };
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        MenuItem position = new()
        {
            Header = FileSurferSettings.QuickAccessToolbarBelowRibbon ? "Show above the Ribbon" : "Show below the Ribbon",
        };
        position.Click += (_, _) =>
        {
            FileSurferSettings.QuickAccessToolbarBelowRibbon = !FileSurferSettings.QuickAccessToolbarBelowRibbon;
            BuildQuickAccessToolbar();
        };
        menu.Items.Add(position);

        MenuItem minimize = new()
        {
            Header = "Minimize the Ribbon",
            InputGesture = new KeyGesture(Key.F1, KeyModifiers.Control),
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = FileSurferSettings.RibbonMinimized,
        };
        minimize.Click += (_, _) => _viewModel?.ToggleRibbonMinimizedCommand.Execute().Subscribe();
        menu.Items.Add(minimize);

        // FileSurfer's compact toolbar, kept as an alternative to the ribbon.
        MenuItem compact = new() { Header = "Use the compact toolbar" };
        compact.Click += (_, _) => _viewModel?.ToggleRibbonModeCommand.Execute().Subscribe();
        menu.Items.Add(compact);
        return menu;
    }

    // ---- Ribbon tabs. Each tab button shows its panel and hides the others.
    private (RadioButton Button, Control Panel)[] RibbonTabs =>
    [
        (HomeTabButton, RibbonHomeTab),
        (ShareTabButton, RibbonShareTab),
        (ViewTabButton, RibbonViewTab),
        (BinTabButton, RibbonBinTab),
        (SearchTabButton, RibbonSearchTab),
        (ArchiveTabButton, RibbonArchiveTab),
        (DriveTabButton, RibbonDriveTab),
        (PictureTabButton, RibbonPictureTab),
        (ComputerTabButton, RibbonComputerTab),
    ];

    // ---- Minimized ribbon (Explorer's Ctrl+F1): only the tab names show. Clicking a tab drops
    // its content over the file list until a command is used or the user clicks elsewhere;
    // double-clicking a tab minimizes or expands the ribbon.
    private long _ribbonTabDoubleTapped;

    private void SetupRibbonDropDown()
    {
        foreach ((RadioButton button, _) in RibbonTabs)
        {
            button.Click += (_, _) =>
            {
                // The click that ends a double-click mustn't drop the ribbon it just minimized.
                if (_viewModel?.IsRibbonMinimized == true && Environment.TickCount64 - _ribbonTabDoubleTapped > 500)
                    OpenRibbonDropDown();
            };
            // The tab button handles the press itself, so the double-click is caught on the way
            // down rather than as a DoubleTapped gesture.
            button.AddHandler(
                PointerPressedEvent,
                (_, e) =>
                {
                    if (e.ClickCount != 2 || !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
                        return;
                    _ribbonTabDoubleTapped = Environment.TickCount64;
                    RibbonDropDown.IsOpen = false;
                    _viewModel?.ToggleRibbonMinimizedCommand.Execute().Subscribe();
                },
                RoutingStrategies.Tunnel
            );
        }
        RibbonDropDown.Closed += (_, _) => ReturnRibbonContent();
        // A command used from the dropped ribbon closes it, as in Explorer; buttons that open a
        // menu, and check boxes, leave it open.
        RibbonDropDownHost.AddHandler(
            Button.ClickEvent,
            (_, e) =>
            {
                if (e.Source is Button { Flyout: null } and not ToggleButton)
                    Dispatcher.UIThread.Post(() => RibbonDropDown.IsOpen = false);
            },
            RoutingStrategies.Bubble,
            handledEventsToo: true
        );
    }

    private void OpenRibbonDropDown()
    {
        if (RibbonDropDown.IsOpen)
            return;
        RibbonContentHost.Child = null;
        RibbonDropDownHost.Child = RibbonContent;
        RibbonDropDownHost.Width = RibbonTabStrip.Bounds.Width;
        RibbonDropDown.IsOpen = true;
    }

    private void ReturnRibbonContent()
    {
        if (!ReferenceEquals(RibbonDropDownHost.Child, RibbonContent))
            return;
        RibbonDropDownHost.Child = null;
        RibbonContentHost.Child = RibbonContent;
    }

    private void ShowRibbonTab(Control panel)
    {
        foreach ((_, Control tabPanel) in RibbonTabs)
            tabPanel.IsVisible = ReferenceEquals(tabPanel, panel);
    }

    private void RibbonBinTabSelected(object? sender, RoutedEventArgs e) => ShowRibbonTab(RibbonBinTab);

    private void RibbonHomeTabSelected(object? sender, RoutedEventArgs e) => ShowRibbonTab(RibbonHomeTab);

    private void RibbonShareTabSelected(object? sender, RoutedEventArgs e)
    {
        ShowRibbonTab(RibbonShareTab);
        UpdateShareTab();
    }

    private void RibbonViewTabSelected(object? sender, RoutedEventArgs e) => ShowRibbonTab(RibbonViewTab);

    private void RibbonContextualTabSelected(object? sender, RoutedEventArgs e)
    {
        foreach ((RadioButton button, Control panel) in RibbonTabs)
            if (ReferenceEquals(button, sender))
                ShowRibbonTab(panel);
        if (ReferenceEquals(sender, ArchiveTabButton))
            FillExtractToPanel();
    }

    // A contextual tab that stops applying (search closed, archive deselected...) falls back to
    // Home if it was the open tab, as in Explorer.
    private void LeaveTabIfHidden(RadioButton button)
    {
        if (button.IsChecked == true && !button.IsVisible)
            (_viewModel?.IsThisPc == true ? ComputerTabButton : HomeTabButton).IsChecked = true;
    }

    private void FillExtractToPanel()
    {
        ExtractToPanel.Children.Clear();
        if (_viewModel is null)
            return;

        foreach (MainWindowViewModel.ExtractDestination destination in _viewModel.ExtractDestinations)
        {
            Button button = new()
            {
                Content = new TextBlock { Text = destination.Name, Classes = { "RibbonSmallButtonLabel" } },
                Height = 20,
                MinWidth = 90,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            };
            button.Classes.Add("RibbonSmallButton");
            button.Classes.Add("StateButton");
            ToolTip.SetTip(button, $"Extract to {destination.Path}");
            string path = destination.Path;
            button.Click += async (_, _) => await _viewModel.ExtractSelectionToAsync(path);
            ExtractToPanel.Children.Add(button);
        }
    }

    // ---- Search Tools > Refine: each choice puts its token in the search box and searches again.
    private void SetupRefineMenus()
    {
        AttachRefineMenu(RefineDateButton, "datemodified", SearchQuery.DateChoices);
        AttachRefineMenu(RefineKindButton, "kind", SearchQuery.KindChoices);
        AttachRefineMenu(RefineSizeButton, "size", SearchQuery.SizeChoices);
    }

    // Refine › Type: one entry per extension among the results (".pdf  PDF document"), as Explorer
    // lists the types it found; picking one adds type:.ext to the query.
    private void RefineTypeOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout || _viewModel is not { } vm)
            return;
        var types = vm.FileEntries
            .Where(entry => !entry.IsDirectory)
            .Select(entry => (Ext: System.IO.Path.GetExtension(entry.Name).ToLowerInvariant(), entry.Type))
            .Where(t => t.Ext.Length > 1)
            .GroupBy(t => t.Ext)
            .Select(g => (g.Key, g.First().Type, Count: g.Count()))
            .OrderBy(t => t.Type, StringComparer.CurrentCultureIgnoreCase)
            .Take(25)
            .ToList();

        flyout.Items.Clear();
        foreach ((string ext, string typeName, int count) in types)
        {
            MenuItem item = new() { Header = $"{typeName} ({ext}) · {count}", Classes = { "MenuOption" } };
            item.Click += (_, _) => RefineSearch("type", ext);
            flyout.Items.Add(item);
        }
        if (flyout.Items.Count == 0)
            flyout.Items.Add(new MenuItem { Header = "(No files to refine)", IsEnabled = false, Classes = { "MenuOption" } });
    }

    private void AttachRefineMenu(Button button, string key, IReadOnlyList<string> choices)
    {
        MenuFlyout flyout = new();
        foreach (string choice in choices)
        {
            MenuItem item = new() { Header = char.ToUpperInvariant(choice[0]) + choice[1..] };
            item.Classes.Add("MenuOption");
            item.Click += (_, _) => RefineSearch(key, choice);
            flyout.Items.Add(item);
        }
        button.Flyout = flyout;
    }

    // ---- Search as you type, as in Explorer: a pause in typing starts the search (local
    // folders only; a remote search walks the server, so Enter starts it there).
    private DispatcherTimer? _searchAsYouType;
    private string? _lastTypedSearch;

    private void SetupSearchAsYouType()
    {
        _searchAsYouType = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _searchAsYouType.Tick += (_, _) =>
        {
            _searchAsYouType.Stop();
            if (_viewModel is not { } vm || !SearchBox.IsFocused)
                return;
            string text = SearchBox.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                // Clearing the box goes back to the folder.
                if (vm.Searching)
                    vm.CancelSearchCommand.Execute().Subscribe();
                _lastTypedSearch = null;
                return;
            }
            if (text == _lastTypedSearch || !(vm.IsLocal || vm.SearchThisPc))
                return;
            _lastTypedSearch = text;
            vm.SearchCommand.Execute(text).Subscribe();
        };
        SearchBox.TextChanged += (_, _) =>
        {
            if (!SearchBox.IsFocused)
                return; // set by code (navigation, Refine)
            _searchAsYouType.Stop();
            _searchAsYouType.Start();
        };
    }

    private void RefineSearch(string key, string value)
    {
        if (_viewModel is null)
            return;
        string query = SearchQuery.WithFilter(SearchBox.Text ?? string.Empty, key, value);
        SearchBox.Text = query;
        _lastTypedSearch = query;
        _viewModel.SearchCommand.Execute(query).Subscribe();
    }

    private async void OnOpenFileLocationClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            await _viewModel.OpenFileLocationAsync();
    }

    private void OnEjectContextDriveClicked(object? sender, RoutedEventArgs e) => _viewModel?.EjectContextDrive();

    private void OnFormatSideBarDriveClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SideBarEntryViewModel drive })
            _viewModel?.FormatDrive(drive, OwnerHandle);
    }

    private void OnSideBarDrivePropertiesClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SideBarEntryViewModel drive })
            _viewModel?.ShowDriveProperties(drive);
    }

    private void OnDriveToolClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string tool })
            _viewModel?.RunDriveTool(tool, OwnerHandle);
    }

    private nint OwnerHandle => TryGetPlatformHandle()?.Handle ?? 0;

    private void OnMapNetworkDriveClicked(object? sender, RoutedEventArgs e) => _viewModel?.MapNetworkDrive(OwnerHandle);

    private void OnDisconnectNetworkDriveClicked(object? sender, RoutedEventArgs e) =>
        _viewModel?.DisconnectNetworkDrive(OwnerHandle);

    private void OnConnectToServerClicked(object? sender, RoutedEventArgs e) => _viewModel?.ConnectToServerAsync();

    private async void OnRotateLeftClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            await _viewModel.RotateSelectionAsync(clockwise: false);
    }

    private async void OnRotateRightClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            await _viewModel.RotateSelectionAsync(clockwise: true);
    }

    private void OnSetBackgroundClicked(object? sender, RoutedEventArgs e) => _viewModel?.SetSelectionAsBackground();

    private void OnSlideShowClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.CreateSlideShow() is { } show)
            new SlideShowWindow(show).Show(this);
    }

    private void OnPasteShortcutClicked(object sender, RoutedEventArgs e) =>
        _viewModel?.PasteShortcutCommand.Execute().Subscribe();

    private void OnPropertiesClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedFiles.FirstOrDefault() is FileSystemEntryViewModel entry)
            _viewModel.ShowPropertiesCommand.Execute(entry).Subscribe();
    }

    private void OnEmailClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || _viewModel.SelectedFiles.Count == 0)
            return;

        string[] paths = _viewModel.SelectedFiles.Select(f => f.PathToEntry).ToArray();
        if (OperatingSystem.IsLinux() && TryXdgEmail(paths))
            return;

        // Fallback: mailto: can't carry attachments, so list the paths in the body. The body is
        // escaped once, as a whole (it used to embed pre-escaped "%0D%0A" and escape it again).
        string body = string.Join("\r\n", paths);
        StartOrReport(
            $"mailto:?subject={Uri.EscapeDataString("Shared files")}&body={Uri.EscapeDataString(body)}",
            null,
            "No email app could be opened"
        );
    }

    // xdg-email (xdg-utils) opens the user's mail client with the files attached, like Explorer's
    // Send to > Mail recipient.
    private static bool TryXdgEmail(string[] paths)
    {
        try
        {
            System.Diagnostics.ProcessStartInfo psi = new("xdg-email") { UseShellExecute = false };
            psi.ArgumentList.Add("--subject");
            psi.ArgumentList.Add("Shared files");
            foreach (string path in paths.Where(System.IO.File.Exists))
            {
                psi.ArgumentList.Add("--attach");
                psi.ArgumentList.Add(path);
            }
            using System.Diagnostics.Process? process = System.Diagnostics.Process.Start(psi);
            return process is not null;
        }
        catch
        {
            return false;
        }
    }

    // ---- Share tab. Each platform gets what it really has: Windows' print verb, burn staging
    // area, Windows Fax and Scan and the Sharing/Security pages; Linux prints through CUPS and
    // maps Advanced security to the Permissions tab. Everything else is hidden there.
    private void UpdateShareTab()
    {
        BurnButton.IsVisible = OperatingSystem.IsWindows();
        FaxButton.IsVisible = OperatingSystem.IsWindows();
        ShareWithGroup.IsVisible = _viewModel?.HasPropertiesPage("Sharing") == true;
        AdvancedSecurityGroup.IsVisible = _viewModel?.HasPropertiesPage("Security") == true;
    }

    private async void OnPrintClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            await _viewModel.PrintSelectionAsync();
    }

    private void OnBurnToDiscClicked(object? sender, RoutedEventArgs e) =>
        StartOrReport("explorer.exe", "shell:PublicBurning", "The disc burning folder couldn't be opened");

    private void OnFaxClicked(object? sender, RoutedEventArgs e) =>
        StartOrReport("wfs.exe", null, "Windows Fax and Scan couldn't be started");

    private void StartOrReport(string program, string? arguments, string failure)
    {
        try
        {
            System.Diagnostics.ProcessStartInfo psi = new(program) { UseShellExecute = true };
            if (arguments is not null)
                psi.Arguments = arguments;
            using System.Diagnostics.Process? _ = System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            _viewModel?.ReportError($"{failure}: {ex.Message}");
        }
    }

    private void OnShareWithClicked(object? sender, RoutedEventArgs e) =>
        _viewModel?.ShowSelectionPropertiesPage("Sharing");

    private void OnRemoveAccessClicked(object? sender, RoutedEventArgs e) =>
        _viewModel?.ShowSelectionPropertiesPage("Sharing");

    private void OnAdvancedSecurityClicked(object? sender, RoutedEventArgs e) =>
        _viewModel?.ShowSelectionPropertiesPage("Security");

    private void SelectAllCheckboxClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { IsChecked: true })
            FileDisplay.SelectAll();
        else
            FileDisplay.SelectedItems?.Clear();
    }

    private bool _navPaneVisible = true;
    private bool _previewPaneVisible;
    private bool _detailsPaneVisible;

    private void ToggleNavigationPane(object? sender, RoutedEventArgs e)
    {
        _navPaneVisible = !_navPaneVisible;
        MainContentGrid.ColumnDefinitions[0].Width = _navPaneVisible ? new GridLength(200) : new GridLength(0);
        MainContentGrid.ColumnDefinitions[1].Width = _navPaneVisible ? new GridLength(9) : new GridLength(0);
    }

    // The preview and details panes share the right-hand column, as in Explorer: showing one
    // hides the other, and the column closes when neither is shown.
    private void TogglePreviewPane(object? sender, RoutedEventArgs e)
    {
        _previewPaneVisible = !_previewPaneVisible;
        if (_previewPaneVisible)
            _detailsPaneVisible = false;
        ApplyRightPane();
    }

    private void ToggleDetailsPane(object? sender, RoutedEventArgs e)
    {
        _detailsPaneVisible = !_detailsPaneVisible;
        if (_detailsPaneVisible)
            _previewPaneVisible = false;
        ApplyRightPane();
    }

    private void ApplyRightPane()
    {
        bool open = _previewPaneVisible || _detailsPaneVisible;
        MainContentGrid.ColumnDefinitions[3].Width = open ? new GridLength(9) : new GridLength(0);
        MainContentGrid.ColumnDefinitions[4].Width = open ? new GridLength(250) : new GridLength(0);
        PreviewPane.IsVisible = _previewPaneVisible;
        DetailsPane.IsVisible = _detailsPaneVisible;
        if (_previewPaneVisible)
            UpdatePreviewContent();
        else
            StopVideo();
        if (_detailsPaneVisible)
            UpdateDetailsContent();
    }

    private static readonly HashSet<string> GifExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".gif" };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff", ".tif", ".ico",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".avi", ".mkv", ".wmv", ".webm",
        ".flv", ".m4v", ".ts", ".3gp", ".mpg", ".mpeg",
    };

    private LibVLC? _libVlc;
    private MediaPlayer? _mediaPlayer;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".cs", ".py", ".js", ".ts", ".json", ".xml", ".html",
        ".css", ".yaml", ".yml", ".ini", ".toml", ".csv", ".bat", ".sh", ".ps1",
        ".cfg", ".config", ".gitignore", ".env", ".tsx", ".jsx", ".rs", ".go",
        ".java", ".cpp", ".c", ".h", ".hpp", ".sql", ".rb", ".php", ".swift",
    };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static bool IsSafeLocalFile(string path, long maxBytes)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (!System.IO.Path.IsPathRooted(path)) return false;
        // Reject alternate data stream notation (colon after drive-letter colon at index 1)
        if (path.IndexOf(':', 2) >= 0) return false;
        try
        {
            string full = System.IO.Path.GetFullPath(path);
            if (ReservedNames.Contains(System.IO.Path.GetFileNameWithoutExtension(full)))
                return false;
            var info = new System.IO.FileInfo(full);
            if (!info.Exists) return false;
            // Reject symlinks/junctions: the resolved target could be a network path
            if ((info.Attributes & System.IO.FileAttributes.ReparsePoint) != 0) return false;
            return info.Length <= maxBytes;
        }
        catch { return false; }
    }

    // Verifies file bytes match the declared image format before passing to the decoder
    private static bool HasExpectedImageHeader(string path, string ext)
    {
        try
        {
            Span<byte> buf = stackalloc byte[12];
            using var fs = new System.IO.FileStream(
                path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                System.IO.FileShare.Read, 12, System.IO.FileOptions.SequentialScan);
            int n = fs.Read(buf);
            return ext switch
            {
                ".jpg" or ".jpeg" => n >= 2 && buf[0] == 0xFF && buf[1] == 0xD8,
                ".png"  => n >= 4 && buf[0] == 0x89 && buf[1] == 0x50 && buf[2] == 0x4E && buf[3] == 0x47,
                ".gif"  => n >= 3 && buf[0] == 0x47 && buf[1] == 0x49 && buf[2] == 0x46,
                ".bmp"  => n >= 2 && buf[0] == 0x42 && buf[1] == 0x4D,
                ".webp" => n >= 12 && buf[8] == 0x57 && buf[9] == 0x45 && buf[10] == 0x42 && buf[11] == 0x50,
                ".tiff" or ".tif" => n >= 4
                    && ((buf[0] == 0x49 && buf[1] == 0x49 && buf[2] == 0x2A && buf[3] == 0x00)
                     || (buf[0] == 0x4D && buf[1] == 0x4D && buf[2] == 0x00 && buf[3] == 0x2A)),
                ".ico"  => n >= 4 && buf[0] == 0x00 && buf[1] == 0x00 && buf[2] == 0x01 && buf[3] == 0x00,
                _ => true,
            };
        }
        catch { return false; }
    }

    private async Task EnsureMediaPlayerAsync()
    {
        if (_libVlc != null) return;
        // LibVLC init is heavy — keep it off the UI thread to avoid freezing
        (LibVLC libVlc, MediaPlayer player) = await Task.Run(() =>
        {
            var lv = new LibVLC();
            return (lv, new MediaPlayer(lv));
        });
        _libVlc = libVlc;
        _mediaPlayer = player;
        _mediaPlayer.PositionChanged += OnVideoPositionChanged;
        _mediaPlayer.EndReached += OnVideoEndReached;
        VideoPreview.MediaPlayer = _mediaPlayer;
    }

    private void StopVideo()
    {
        _mediaPlayer?.Stop();
        VideoPreview.IsVisible = false;
        VideoControls.IsVisible = false;
        VideoSeekBar.Value = 0;
        VideoTimeDisplay.Text = "0:00 / 0:00";
        VideoPlayPauseButton.Content = "▶";
    }

    private void OnVideoPositionChanged(object? sender, MediaPlayerPositionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isSeeking) return;
            VideoSeekBar.Value = e.Position;
            long ms = _mediaPlayer?.Time ?? 0;
            long total = _mediaPlayer?.Length ?? 0;
            VideoTimeDisplay.Text = $"{FormatTime(ms)} / {FormatTime(total)}";
        });
    }

    private void OnVideoEndReached(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => VideoPlayPauseButton.Content = "▶");
    }

    private static string FormatTime(long ms)
    {
        if (ms <= 0) return "0:00";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.Hours > 0 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    private bool _isSeeking;

    private void VideoSeekBarPressed(object? sender, PointerPressedEventArgs e) => _isSeeking = true;

    private void VideoSeekBarReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_mediaPlayer != null)
            _mediaPlayer.Position = (float)VideoSeekBar.Value;
        _isSeeking = false;
    }

    private void VideoPlayPauseClicked(object? sender, RoutedEventArgs e)
    {
        if (_mediaPlayer is null) return;
        if (_mediaPlayer.IsPlaying)
        {
            _mediaPlayer.Pause();
            VideoPlayPauseButton.Content = "▶";
        }
        else
        {
            _mediaPlayer.Play();
            VideoPlayPauseButton.Content = "⏸";
        }
    }

    private string _previewingPath = string.Empty;

    // The system's previewer for the file (Windows preview handlers, out of process); if it
    // can't start, the pane falls back to the large rendering or the icon.
    private void ShowShellPreview(Services.Shell.IShellPreviews previews, string path)
    {
        Services.Shell.IShellPreviewView view = previews.CreateView(path);
        view.Failed += async () =>
        {
            if (_previewingPath != path || !ReferenceEquals(PreviewShellHost.Content, view.Control))
                return;
            PreviewShellHost.Content = null;
            PreviewShellHost.IsVisible = false;
            PreviewPaneIcon.IsVisible = true;
            if (_viewModel is null)
                return;
            Avalonia.Media.Imaging.Bitmap? rendered = await _viewModel.RenderPreviewAsync(path, 512);
            if (_previewingPath != path || rendered is null)
                return;
            PreviewImage.Source = rendered;
            PreviewImage.IsVisible = true;
            PreviewPaneIcon.IsVisible = false;
        };
        PreviewShellHost.Content = view.Control;
        PreviewShellHost.IsVisible = true;
        PreviewPaneIcon.IsVisible = false;
    }

    // The most pages a preview renders; longer documents end with a note.
    private const int MaxPreviewPages = 50;

    /// <summary>
    /// Shows a PDF's pages one under another in the preview pane, rendered one at a time so the
    /// first appears quickly. Stops when the selection moves on.
    /// </summary>
    private async Task ShowPdfPagesAsync(string path)
    {
        int pages = await Services.FileInformation.PdfPageRenderer.PageCountAsync(path, CancellationToken.None);
        if (_previewingPath != path || pages == 0)
            return;

        double scaling = RenderScaling;
        int width = (int)(Math.Max(200, PreviewPane.Bounds.Width - 40) * scaling);
        for (int page = 1; page <= Math.Min(pages, MaxPreviewPages); page++)
        {
            byte[]? png = await Services.FileInformation.PdfPageRenderer.RenderPageAsync(path, page, width, CancellationToken.None);
            if (_previewingPath != path)
                return;
            if (png is null)
                break;
            using System.IO.MemoryStream stream = new(png);
            Avalonia.Media.Imaging.Bitmap bitmap = new(stream);
            PreviewPages.Children.Add(
                new Border
                {
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    Child = new Image { Source = bitmap, Stretch = Stretch.Uniform },
                }
            );
            if (page == 1)
            {
                PreviewPagesScroll.IsVisible = true;
                PreviewPaneIcon.IsVisible = false;
            }
        }
        if (pages > MaxPreviewPages && _previewingPath == path)
            PreviewPages.Children.Add(
                new TextBlock
                {
                    Classes = { "FileInfo" },
                    Opacity = 0.6,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    Text = $"Open the file to see all {pages} pages.",
                }
            );
    }

    private async void UpdatePreviewContent()
    {
        // Always stop first — covers deselect, folder navigation, pane clear
        StopVideo();
        ImageBehavior.SetAnimatedSource(PreviewImage, null!);

        if (!_previewPaneVisible || _viewModel is null || _viewModel.SelectedFiles.Count == 0)
        {
            PreviewPanePlaceholder.IsVisible = true;
            PreviewPaneContent.IsVisible = false;
            return;
        }

        FileSystemEntryViewModel entry = _viewModel.SelectedFiles[0];
        string path = entry.PathToEntry;
        _previewingPath = path;

        PreviewPanePlaceholder.IsVisible = false;
        PreviewPaneContent.IsVisible = true;

        PreviewPaneIcon.Source = entry.Icon;
        PreviewPaneIcon.IsVisible = true;
        PreviewImage.Source = null;
        PreviewImage.IsVisible = false;
        PreviewText.Text = null;
        PreviewText.IsVisible = false;
        PreviewPages.Children.Clear();
        PreviewPagesScroll.IsVisible = false;
        PreviewShellHost.Content = null; // releases the previous previewer
        PreviewShellHost.IsVisible = false;
        PreviewPagesScroll.Offset = default;

        PreviewFileName.Text = entry.DisplayName;
        PreviewFileType.Text = entry.Type;
        PreviewFileSize.Text = entry.IsDirectory ? string.Empty : entry.Size;
        PreviewFileDate.Text = entry.LastModTime.ToString("g");

        if (entry.IsDirectory)
            return;

        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();

        if (GifExtensions.Contains(ext))
        {
            const long MaxGifBytes = 50 * 1024 * 1024; // 50 MB
            if (!IsSafeLocalFile(path, MaxGifBytes))
                return;
            ImageBehavior.SetAnimatedSource(PreviewImage, new Uri(path));
            PreviewImage.IsVisible = true;
            PreviewPaneIcon.IsVisible = false;
        }
        else if (VideoExtensions.Contains(ext))
        {
            if (!IsSafeLocalFile(path, long.MaxValue))
                return;
            await EnsureMediaPlayerAsync();
            if (_previewingPath != path) return; // selection changed during init
            using var media = new Media(_libVlc!, new Uri(path));
            _mediaPlayer!.Play(media);
            VideoPreview.IsVisible = true;
            VideoControls.IsVisible = true;
            VideoPlayPauseButton.Content = "⏸";
            PreviewPaneIcon.IsVisible = false;
        }
        else if (ImageExtensions.Contains(ext))
        {
            const long MaxImageBytes = 100 * 1024 * 1024; // 100 MB
            if (!IsSafeLocalFile(path, MaxImageBytes))
                return;

            Avalonia.Media.Imaging.Bitmap? bmp = await Task.Run(() =>
            {
                try
                {
                    if (!HasExpectedImageHeader(path, ext))
                        return null;
                    return new Avalonia.Media.Imaging.Bitmap(path);
                }
                catch { return null; }
            });

            if (_previewingPath != path || bmp is null)
                return;

            PreviewImage.Source = bmp;
            PreviewImage.IsVisible = true;
            PreviewPaneIcon.IsVisible = false;
        }
        else if (TextExtensions.Contains(ext))
        {
            const long MaxTextBytes = 5 * 1024 * 1024; // 5 MB — guards ReadAllText memory use
            if (!IsSafeLocalFile(path, MaxTextBytes))
                return;

            string? text = await Task.Run(() =>
            {
                try
                {
                    const int MaxChars = 4000;
                    string t = System.IO.File.ReadAllText(path);
                    return t.Length > MaxChars ? t[..MaxChars] + "…" : t;
                }
                catch { return null; }
            });

            if (_previewingPath != path || text is null)
                return;

            PreviewText.Text = text;
            PreviewText.IsVisible = true;
        }
        else
        {
            // PDFs, office documents, SVGs...: a large rendering when the platform can make one.
            if (!IsSafeLocalFile(path, long.MaxValue))
                return;
            if (_viewModel.ShellPreviews is { } previews && previews.CanPreview(path))
            {
                ShowShellPreview(previews, path);
                return;
            }
            if (Services.FileInformation.PdfPageRenderer.IsPdf(path) && Services.FileInformation.PdfPageRenderer.IsAvailable)
            {
                await ShowPdfPagesAsync(path);
                return;
            }
            Avalonia.Media.Imaging.Bitmap? preview = await _viewModel.RenderPreviewAsync(path, 512);
            if (_previewingPath != path || preview is null)
                return;
            PreviewImage.Source = preview;
            PreviewImage.IsVisible = true;
            PreviewPaneIcon.IsVisible = false;
        }
    }

    private void UpdateDetailsContent()
    {
        if (!_detailsPaneVisible || _viewModel is null)
            return;

        int selected = _viewModel.SelectedFiles.Count;
        DetailsPaneProps.Children.Clear();
        DetailsPaneSaveBar.IsVisible = false;
        _detailsPaneEdits.Clear();
        _detailsPanePath = null;
        if (selected != 1)
        {
            // As in Explorer: a summary instead of the last item that happened to be selected.
            DetailsPaneIcon.Source = null;
            DetailsPaneName.Text =
                selected == 0
                    ? ItemCountText(_viewModel.FileEntries.Count)
                    : $"{selected} items selected";
            DetailsPaneType.Text = string.Empty;
            DetailsPaneSize.Text = string.Empty;
            DetailsPaneDate.Text = string.Empty;
            if (selected > 1)
            {
                // Explorer's summary: the files' total size and the range of modification dates.
                FileSystemEntryViewModel[] items = _viewModel.SelectedFiles.ToArray();
                long total = items.Where(i => !i.IsDirectory).Sum(i => i.SizeB ?? 0);
                if (items.Any(i => !i.IsDirectory))
                    DetailsPaneSize.Text = "Total size: " + FileSystemEntryViewModel.GetSizeString(total);
                DateTime first = items.Min(i => i.LastModTime);
                DateTime last = items.Max(i => i.LastModTime);
                DetailsPaneDate.Text = first == last
                    ? $"Date modified: {first:g}"
                    : $"Date modified: {first:g} - {last:g}";
            }
            return;
        }

        FileSystemEntryViewModel entry = _viewModel.SelectedFiles[0];
        DetailsPaneIcon.Source = entry.Icon;
        DetailsPaneName.Text = entry.DisplayName;
        DetailsPaneType.Text = entry.Type;
        DetailsPaneSize.Text = entry.IsDirectory ? string.Empty : "Size: " + entry.Size;
        DetailsPaneDate.Text = "Date modified: " + entry.LastModTime.ToString("g");
        if (!entry.IsDirectory && Services.FileInformation.MediaColumnReader.MayHaveDetails(entry.PathToEntry) && IsSafeLocalFile(entry.PathToEntry, long.MaxValue))
            _ = ShowMediaPropertiesAsync(entry.PathToEntry);
    }

    private string? _detailsPanePath;

    // The Details pane's editable properties: key, original value and its text box.
    private readonly List<(string Key, string Original, TextBox Box)> _detailsPaneEdits = [];

    // Reads the selected picture's, song's or video's properties off the UI thread.
    private async Task ShowMediaPropertiesAsync(string path)
    {
        _detailsPanePath = path;
        (IReadOnlyList<KeyValuePair<string, string>> props, IReadOnlyList<Services.FileInformation.EditableTag> editable) =
            await Task.Run(() =>
                (
                    Services.FileInformation.MediaColumnReader.ReadProperties(path),
                    Services.FileInformation.MediaTagEditor.Read(path)
                )
            );
        if (_detailsPanePath != path)
            return; // the selection moved on

        // Editable properties first, as text boxes (as in Explorer); then the read-only ones.
        HashSet<string> editableLabels = editable.Select(t => t.Label).ToHashSet();
        Grid fields = new() { ColumnDefinitions = new ColumnDefinitions("Auto *"), RowSpacing = 4 };
        foreach (Services.FileInformation.EditableTag tag in editable)
        {
            int rowIndex = fields.RowDefinitions.Count;
            fields.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            TextBox box = new()
            {
                Text = tag.Value,
                Watermark = tag.Label == "#" ? "Add a number" : "Add " + tag.Label.ToLowerInvariant(),
                MinHeight = 26,
                Padding = new Thickness(4, 2),
                FontSize = 13,
            };
            box.TextChanged += (_, _) =>
                DetailsPaneSaveBar.IsVisible = _detailsPaneEdits.Any(e => (e.Box.Text ?? string.Empty) != e.Original);
            _detailsPaneEdits.Add((tag.Key, tag.Value, box));
            TextBlock label = new()
            {
                Classes = { "FileInfo" },
                Opacity = 0.85,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Text = tag.Label + ":",
            };
            Grid.SetRow(label, rowIndex);
            Grid.SetRow(box, rowIndex);
            Grid.SetColumn(box, 1);
            fields.Children.Add(label);
            fields.Children.Add(box);
        }
        if (editable.Count > 0)
            DetailsPaneProps.Children.Add(fields);

        foreach ((string name, string value) in props.Where(p => !editableLabels.Contains(p.Key)))
            DetailsPaneProps.Children.Add(
                new TextBlock
                {
                    Classes = { "FileInfo" },
                    Opacity = 0.85,
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"{name}: {value}",
                }
            );
    }

    private async void DetailsPaneSaveClicked(object? sender, RoutedEventArgs e) => await SaveDetailsPaneAsync();

    private void DetailsPaneCancelClicked(object? sender, RoutedEventArgs e) => UpdateDetailsContent();

    // Whether the keyboard focus is in one of the Details pane's property boxes.
    private bool EditingDetailsPane() =>
        FocusManager?.GetFocusedElement() is TextBox box && _detailsPaneEdits.Any(edit => edit.Box == box);

    private async Task SaveDetailsPaneAsync()
    {
        if (_viewModel is null || _detailsPanePath is not { } path)
            return;
        Dictionary<string, string> changes = _detailsPaneEdits
            .Where(edit => (edit.Box.Text ?? string.Empty) != edit.Original)
            .ToDictionary(edit => edit.Key, edit => edit.Box.Text ?? string.Empty);
        if (changes.Count == 0)
            return;
        // The boxes are rebuilt after saving; keep keyboard focus in the window (for Ctrl+Z).
        FocusSink.Focus();
        if (await _viewModel.SaveMediaTagsAsync(path, changes))
            UpdateDetailsContent();
    }

    private static string ItemCountText(int count) => count == 1 ? "1 item" : $"{count} items";

    private void SortAscending(object? sender, RoutedEventArgs e)
    {
        FileSurferSettings.SortReversed = false;
        _viewModel?.ReloadCommand.Execute().Subscribe();
    }

    private void SortDescending(object? sender, RoutedEventArgs e)
    {
        FileSurferSettings.SortReversed = true;
        _viewModel?.ReloadCommand.Execute().Subscribe();
    }

    private void LargeIconView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileSurferSettings.ThumbnailSize = 128;
        FileDisplay.ItemsPanel = _previousPanel = _iconViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _largeIconViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.LargeIconView;
        _viewModel?.NotifyViewModeChanged();
    }

    private void ExtraLargeIconView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileSurferSettings.ThumbnailSize = 196;
        FileDisplay.ItemsPanel = _previousPanel = _iconViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _extraLargeIconViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.ExtraLargeIconView;
        _viewModel?.NotifyViewModeChanged();
    }

    private void HugeIconView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileSurferSettings.ThumbnailSize = 256;
        FileDisplay.ItemsPanel = _previousPanel = _iconViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _hugeIconViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.HugeIconView;
        _viewModel?.NotifyViewModeChanged();
    }

    // Small icons: the compact 16px item, flowing left to right (List flows top to bottom).
    private void SmallIconView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileDisplay.ItemsPanel = _previousPanel = _iconViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _compactListViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.SmallIconView;
        _viewModel?.NotifyViewModeChanged();
    }

    private void TilesView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileSurferSettings.ThumbnailSize = 64;
        FileDisplay.ItemsPanel = _previousPanel = _iconViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _tilesViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.TilesView;
        _viewModel?.NotifyViewModeChanged();
    }

    private void ContentView(object? sender = null, RoutedEventArgs? e = null)
    {
        FileSurferSettings.ThumbnailSize = 64;
        FileDisplay.ItemsPanel = _previousPanel = _listViewPanel;
        FileDisplay.ItemTemplate = _previousTemplate = _contentViewTemplate;
        FileSurferSettings.DisplayMode = DisplayMode.ContentView;
        _viewModel?.NotifyViewModeChanged();
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void TerminalButtonPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            _viewModel?.OpenElevatedTerminalCommand.Execute().Subscribe();
            e.Handled = true;
        }
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = new();
        settingsWindow.ShowDialog(this);
    }

    private void SuppressHotKeys()
    {
        KeyBindings.Clear();
        foreach (Button button in _buttonHotKeys.Keys)
            button.HotKey = null;
    }

    /// <summary>
    /// Temporarily suppresses hotkeys when focus enters a text input.
    /// </summary>
    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source is TextBox)
            SuppressHotKeys();
    }

    private void RestoreHotKeys()
    {
        KeyBindings.AddRange(_keyBindings);
        foreach ((Button button, KeyGesture gesture) in _buttonHotKeys)
            button.HotKey = gesture;
    }

    /// <summary>
    /// Restores hotkeys when focus leaves a text input.
    /// </summary>
    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        if (e.Source is TextBox)
            RestoreHotKeys();
    }

    private void TunnelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            _shiftContextMenu = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            _rightClickedEntry = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FileSystemEntryViewModel;
            _rightClickedAt = DateTime.UtcNow;
        }

        if (!PathBox.IsVisible)
            return;

        // Walk up from the click source — if we pass through the path area, stay in edit mode
        Visual? hit = e.Source as Visual;
        while (hit != null)
        {
            if (ReferenceEquals(hit, PathBox) || ReferenceEquals(hit, BreadcrumbBorder))
                return;
            hit = hit.GetVisualParent();
        }

        // Click was outside the path area — FocusSink.Focus() triggers PathBox.LostFocus
        // which resets the text and calls ExitPathEditMode()
        FocusSink.Focus();
    }

    private void TunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (AddressSuggestionKey(e))
        {
            e.Handled = true;
            return;
        }
        if (ExplorerShortcut(e))
        {
            e.Handled = true;
            return;
        }

        switch (e)
        {
            case { Key: Key.Enter }:
                OnEnterPressed(e);
                return;
            case { Key: Key.Escape }:
                OnEscapePressed(e);
                return;
            case { KeyModifiers: KeyModifiers.Control, Key: Key.F }:
                OnCtrlFPressed(e);
                return;
            // Explorer: Ctrl+Shift+1..8 pick the view.
            case { KeyModifiers: KeyModifiers.Control | KeyModifiers.Shift } when ViewForShortcut(e.Key) is { } view:
                e.Handled = true;
                SetView(view);
                return;
            case { Key: Key.Tab } when InlineRenameBox.IsVisible:
                e.Handled = true;
                _ = CommitInlineRenameAndMoveNextAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                return;
        }

        if (
            e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)
            || FileDisplay.IsKeyboardFocusWithin
            || FocusManager?.GetFocusedElement() is TextBox
        )
            return;

        if (DisplayedEntries().FirstOrDefault() is { } first)
        {
            FileDisplay.SelectedItem = first;
            FileDisplay.ContainerFromItem(first)?.Focus();
        }
        e.Handled = true;
    }

    // Explorer's keyboard shortcuts. Returns whether the key was one of them.
    private bool ExplorerShortcut(KeyEventArgs e)
    {
        bool typing = FocusManager?.GetFocusedElement() is TextBox;
        switch (e.KeyModifiers, e.Key)
        {
            // Address bar: Alt+D, Ctrl+L, F4.
            case (KeyModifiers.Alt, Key.D) or (KeyModifiers.Control, Key.L):
                EnterPathEditMode();
                return true;

            // F4 drops down the address history.
            case (KeyModifiers.None, Key.F4):
                if (!PathBox.IsVisible)
                    EnterPathEditMode();
                if (AddressPopup.IsOpen)
                    CloseSuggestions();
                else
                    _ = UpdateSuggestionsAsync(string.Empty, history: true);
                return true;

            // Search box: F3, Ctrl+E.
            case (KeyModifiers.None, Key.F3) or (KeyModifiers.Control, Key.E):
                SearchBox.Focus();
                SearchBox.SelectAll();
                return true;

            case (KeyModifiers.None, Key.F5):
                _viewModel?.ReloadCommand.Execute().Subscribe();
                return true;

            case (KeyModifiers.None, Key.F6):
                CycleFocus(backwards: false);
                return true;

            case (KeyModifiers.Shift, Key.F6):
                CycleFocus(backwards: true);
                return true;

            case (KeyModifiers.None, Key.F11):
                WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
                return true;

            // Back, unless a text box is being typed in.
            case (KeyModifiers.None, Key.Back) when !typing:
                _viewModel?.GoBackCommand.Execute(null).Subscribe();
                return true;

            case (KeyModifiers.Alt, Key.Enter) when !typing:
                OnPropertiesClicked(this, new RoutedEventArgs());
                return true;

            // Explorer: Ctrl+Shift+E expands the navigation pane to the open folder.
            case (KeyModifiers.Control | KeyModifiers.Shift, Key.E):
                _ = ExpandNavigationToOpenFolderAsync();
                return true;

            // Explorer: Ctrl+Numpad + sizes all Details columns to fit.
            case (KeyModifiers.Control, Key.Add):
                SizeAllColumnsToFit();
                return true;

            case (KeyModifiers.Alt, Key.P):
                TogglePreviewPane(this, new RoutedEventArgs());
                return true;

            case (KeyModifiers.Alt | KeyModifiers.Shift, Key.P):
                ToggleDetailsPane(this, new RoutedEventArgs());
                return true;

            default:
                return false;
        }
    }

    private void SizeAllColumnsToFitClicked(object? sender, RoutedEventArgs e) => SizeAllColumnsToFit();

    // Column header menu › More...: Explorer's "Choose Details".
    private void ChooseDetailsClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } vm)
            _ = new Dialogs.ChooseDetailsWindow(vm.ColumnWidths).ShowDialog(this);
    }

    // The navigation tree's roots fold their children away, as in Explorer.
    private void QuickAccessChevronClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } vm)
            vm.QuickAccessExpanded = !vm.QuickAccessExpanded;
    }

    private void ThisPcChevronClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } vm)
            vm.ThisPcExpanded = !vm.ThisPcExpanded;
    }

    // Search tab › Location.
    private void SearchThisPcClicked(object? sender, RoutedEventArgs e) => _ = _viewModel?.SearchThisPcAsync();

    private void SearchCurrentFolderClicked(object? sender, RoutedEventArgs e) => _ = _viewModel?.SearchCurrentFolderAsync();

    private void SearchSubfoldersClicked(object? sender, RoutedEventArgs e) => _ = _viewModel?.ToggleSearchSubfoldersAsync();

    private void SearchFileContentsClicked(object? sender, RoutedEventArgs e) => _ = _viewModel?.ToggleSearchFileContentsAsync();

    // Recent searches: the saved queries above the menu's last item, "Clear search history".
    private void RecentSearchesOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout || flyout.Items.LastOrDefault() is not MenuItem clear)
            return;
        flyout.Items.Clear();
        foreach (string query in FileSurferSettings.RecentSearches)
        {
            MenuItem item = new() { Header = query, Classes = { "MenuOption" } };
            item.Click += (_, _) =>
            {
                SearchBox.Text = query;
                _lastTypedSearch = query;
                _viewModel?.SearchCommand.Execute(query).Subscribe();
            };
            flyout.Items.Add(item);
        }
        if (flyout.Items.Count > 0)
            flyout.Items.Add(new Separator());
        clear.IsEnabled = FileSurferSettings.RecentSearches.Count > 0;
        flyout.Items.Add(clear);
    }

    private void ClearSearchHistoryClicked(object? sender, RoutedEventArgs e) => _viewModel?.ClearSearchHistory();

    // ---- Dragging a column header sideways moves the column, as in Explorer; a plain click
    // still sorts. Handled on the way down, before the header button sees the release.
    private Border? _draggedHeader;
    private Point _headerPressPoint;
    private bool _headerDragging;

    private void SetupColumnHeaderDragging()
    {
        foreach (Border header in ListViewLabelsPanel.Children.OfType<Border>())
            if (header.Tag is string tag && DetailsColumnWidths.Movable.Contains(tag))
            {
                header.AddHandler(PointerPressedEvent, ColumnHeaderPointerPressed, RoutingStrategies.Tunnel);
                header.AddHandler(PointerMovedEvent, ColumnHeaderPointerMoved, RoutingStrategies.Tunnel);
                header.AddHandler(PointerReleasedEvent, ColumnHeaderPointerReleased, RoutingStrategies.Tunnel);
            }
    }

    private void ColumnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border header
            || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<Thumb>(includeSelf: true) is not null)
            return;
        _draggedHeader = header;
        _headerPressPoint = e.GetPosition(ListViewLabelsPanel);
        _headerDragging = false;
    }

    private void ColumnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_draggedHeader is null || _headerDragging)
            return;
        if (Math.Abs(e.GetPosition(ListViewLabelsPanel).X - _headerPressPoint.X) > 8)
        {
            _headerDragging = true;
            _draggedHeader.Opacity = 0.5;
        }
    }

    private void ColumnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        Border? header = _draggedHeader;
        bool dragging = _headerDragging;
        _draggedHeader = null;
        _headerDragging = false;
        if (header is null || !dragging)
            return;
        header.Opacity = 1;
        e.Handled = true; // not a click: don't sort

        if (_viewModel is not { } vm || header.Tag is not string column)
            return;
        double x = e.GetPosition(ListViewLabelsPanel).X;
        // The visible movable headers left to right; the drop lands on the one under the pointer
        // (or the first / last when past either end).
        List<(string Column, double Left, double Right)> headers = ListViewLabelsPanel.Children
            .OfType<Border>()
            .Where(b => b.IsVisible && b.Tag is string tag && DetailsColumnWidths.Movable.Contains(tag))
            .Select(b => b.TranslatePoint(new Point(0, 0), ListViewLabelsPanel) is { } p ? ((string)b.Tag!, p.X, p.X + b.Bounds.Width) : default)
            .Where(h => h.Item1 is not null)
            .OrderBy(h => h.Item2)
            .ToList();
        if (headers.Count == 0)
            return;
        string target = headers.FirstOrDefault(h => x >= h.Left && x < h.Right).Column
            ?? (x < headers[0].Left ? headers[0].Column : headers[^1].Column);
        vm.ColumnWidths.MoveColumn(column, vm.ColumnWidths.Order.ToList().IndexOf(target));
    }

    // Home › Move to / Copy to dropdowns.
    private void MoveToMenuOpening(object? sender, EventArgs e) => FillOrganizeMenu(sender as MenuFlyout, move: true);

    private void CopyToMenuOpening(object? sender, EventArgs e) => FillOrganizeMenu(sender as MenuFlyout, move: false);

    // The places go above the fixed "Choose location..." item (an empty flyout wouldn't open).
    private void FillOrganizeMenu(MenuFlyout? flyout, bool move)
    {
        if (flyout is null || _viewModel is not { } vm)
            return;
        System.Windows.Input.ICommand command = move ? vm.MoveToCommand : vm.CopyToCommand;

        while (flyout.Items.Count > 1)
            flyout.Items.RemoveAt(0);
        int at = 0;
        foreach ((string name, string path) in vm.OrganizeDestinations())
        {
            MenuItem item = new() { Header = name, Classes = { "MenuOption" } };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => command.Execute(path);
            flyout.Items.Insert(at++, item);
        }
        if (at > 0)
            flyout.Items.Insert(at, new Separator());
    }

    private void MoveToChooseLocation(object? sender, RoutedEventArgs e) => _ = ChooseOrganizeLocationAsync(move: true);

    private void CopyToChooseLocation(object? sender, RoutedEventArgs e) => _ = ChooseOrganizeLocationAsync(move: false);

    private async Task ChooseOrganizeLocationAsync(bool move)
    {
        if (_viewModel is not { } vm)
            return;
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = move ? "Move Items" : "Copy Items", AllowMultiple = false }
        );
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } dest)
            (move ? vm.MoveToCommand : vm.CopyToCommand).Execute(dest).Subscribe();
    }

    // ---- File menu: Frequent places, Delete history, Help.
    private void FileMenuOpening(object? sender, EventArgs e)
    {
        FrequentPlacesMenu.Items.Clear();
        if (_viewModel is not { } vm)
            return;
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (SideBarEntryViewModel place in vm.QuickAccess.Concat(vm.FrequentFolders))
        {
            if (!seen.Add(place.PathToEntry))
                continue;
            string path = place.PathToEntry;
            MenuItem item = new() { Header = place.Name, Classes = { "MenuOption" } };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => vm.SetNewLocationCommand.Execute(path).Subscribe();
            FrequentPlacesMenu.Items.Add(item);
        }
        FrequentPlacesMenu.IsEnabled = FrequentPlacesMenu.Items.Count > 0;
    }

    private void DeleteRecentLocations(object? sender, RoutedEventArgs e) => FileSurferSettings.ClearHistory();

    private void DeleteAddressBarHistory(object? sender, RoutedEventArgs e) => _viewModel?.ClearAddressHistory();

    private void ShowAbout(object? sender, RoutedEventArgs e) => _viewModel?.ShowAbout();

    // Details view scrolls sideways when its columns are wider than the list, as in Explorer;
    // the header row follows. Other views wrap, so they never scroll sideways.
    private void SetupDetailsHorizontalScroll()
    {
        TranslateTransform headerShift = new();
        ListViewLabelsPanel.RenderTransform = headerShift;

        void Apply()
        {
            bool details = ReferenceEquals(FileDisplay.ItemTemplate, _listViewTemplate);
            ScrollViewer.SetHorizontalScrollBarVisibility(
                FileDisplay,
                details ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
            );
            if (!details)
                headerShift.X = 0;
        }

        FileDisplay.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemTemplateProperty)
                Apply();
        };
        FileDisplay.TemplateApplied += (_, _) =>
        {
            if (FileDisplay.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroller)
                scroller.ScrollChanged += (_, _) => headerShift.X = -scroller.Offset.X;
            Apply();
        };
    }

    // Expands the special-folder or drive tree to the open folder and highlights it.
    private async Task ExpandNavigationToOpenFolderAsync()
    {
        if (_viewModel is not { } vm || !vm.IsLocal)
            return;
        if (await vm.ExpandNavigationToAsync(vm.PathBoxText) is not { } node)
            return;

        TreeView tree = vm.SpecialFolders.Contains(node) || !vm.Drives.Contains(node) && IsUnder(vm.SpecialFolders, node)
            ? SpecialsListBox
            : DrivesListBox;
        (tree == SpecialsListBox ? DrivesListBox : SpecialsListBox).SelectedItems?.Clear();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        tree.SelectedItem = node;
        tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => i.DataContext == node)?.BringIntoView();
    }

    private static bool IsUnder(IEnumerable<SideBarEntryViewModel> roots, SideBarEntryViewModel node)
    {
        foreach (SideBarEntryViewModel root in roots)
            if (root == node || IsUnder(root.Children, node))
                return true;
        return false;
    }

    // Measures every row's texts in the Details fonts (and the headers) and fits the columns.
    private void SizeAllColumnsToFit()
    {
        if (_viewModel is null)
            return;
        (double name, double modified, double type, double size) = MeasureColumns();
        _viewModel.ColumnWidths.SizeToFit(name, modified, type, size);
    }

    // The widest text of each Details column (headers included), in the rows' fonts.
    private (double Name, double Modified, double Type, double Size) MeasureColumns()
    {
        if (_viewModel is not { } vm)
            return (0, 0, 0, 0);
        FontFamily family = new("Arial, Segoe UI, sans-serif");
        Typeface regular = new(family, FontStyle.Normal, FontWeight.Regular);
        Typeface light = new(family, FontStyle.Normal, FontWeight.Light);
        double Measure(string? text, Typeface face, double size) =>
            string.IsNullOrEmpty(text)
                ? 0
                : new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, null).WidthIncludingTrailingWhitespace;

        // Headers carry the sort arrow; leave room for it.
        const double arrow = 24;
        double name = Measure("Name", regular, 15) + arrow;
        double modified = Measure("Modified", regular, 15) + arrow;
        double type = Measure("Type", regular, 15) + arrow;
        double size = Measure("Size", regular, 15) + arrow;
        foreach (FileSystemEntryViewModel entry in vm.FileEntries)
        {
            name = Math.Max(name, Measure(entry.DisplayName, regular, 15));
            modified = Math.Max(modified, Measure(entry.LastModified, light, 13));
            type = Math.Max(type, Measure(entry.Type, light, 13));
            size = Math.Max(size, Measure(entry.Size, light, 13));
        }
        return (name, modified, type, size);
    }

    // F6 moves between the address bar, the navigation pane and the file list, as in Explorer.
    private void CycleFocus(bool backwards)
    {
        int current = PathBox.IsKeyboardFocusWithin ? 0
            : NavigationPane.IsKeyboardFocusWithin ? 1
            : FileDisplay.IsKeyboardFocusWithin ? 2
            : -1;
        int next = current < 0 ? 0 : (current + (backwards ? 2 : 1)) % 3;
        if (current == 0)
            ExitPathEditMode();
        switch (next)
        {
            case 0:
                EnterPathEditMode();
                break;
            case 1:
                if (!FocusFirstIn(NavigationPane))
                    FocusFileList();
                break;
            default:
                FocusFileList();
                break;
        }
    }

    private static bool FocusFirstIn(Control container) =>
        container.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(i => i.IsVisible)?.Focus() == true
        || container.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => i.IsVisible)?.Focus() == true;

    private void FocusFileList()
    {
        object? item = FileDisplay.SelectedItem ?? DisplayedEntries().FirstOrDefault();
        if (item is not null && FileDisplay.ContainerFromItem(item) is { } container)
            container.Focus();
        else
            FileDisplay.Focus();
    }

    private void OnCtrlFPressed(KeyEventArgs e)
    {
        e.Handled = true;
        if (SearchBox.IsFocused)
            ClearFocus();
        else
            SearchBox.Focus();
    }

    private void ClearFocus()
    {
        FocusSink.Focus();
        SpecialsListBox.SelectedItems?.Clear();
        QuickAccessListBox.SelectedItems?.Clear();
        FrequentListBox.SelectedItems?.Clear();
        DrivesListBox.SelectedItems?.Clear();
        SftpListBox.SelectedItems?.Clear();
    }

    /// <summary>
    /// Processes currently focused elements and invokes their respective actions.
    /// </summary>
    private void OnEnterPressed(KeyEventArgs e)
    {
        e.Handled = true;
        // Enter in the Details pane saves the edited properties, as in Explorer.
        if (EditingDetailsPane())
        {
            _ = SaveDetailsPaneAsync();
            return;
        }
        if (InlineRenameBox.IsVisible)
        {
            _ = CommitInlineRenameAsync();
            return;
        }
        if (NewNameBar.IsVisible || CommitMessageBar.IsVisible)
        {
            if (NewNameBar.IsVisible)
                NameEntered();
            if (CommitMessageBar.IsVisible)
                CommitMessageEntered();

            return;
        }

        if (PathBox.IsFocused)
        {
            if (PathBox.Text is string path)
                _viewModel?.SetNewLocationCommand.Execute(path).Subscribe();
            ClearFocus();
            return;
        }

        if (_viewModel is not null)
        {
            if (SearchBox.IsFocused && !string.IsNullOrWhiteSpace(SearchBox.Text))
            {
                _searchAsYouType?.Stop();
                _lastTypedSearch = SearchBox.Text;
                _viewModel?.SearchCommand.Execute(SearchBox.Text).Subscribe();
                ClearFocus();
            }
            else if (_viewModel.SelectedFiles.Count == 1)
                _viewModel.OpenEntryCommand.Execute(_viewModel.SelectedFiles[0]).Subscribe();
            else if (_viewModel.SelectedFiles.Count > 1)
                _viewModel.OpenEntriesCommand.Execute().Subscribe();
        }
    }

    private void OnEscapePressed(KeyEventArgs e)
    {
        e.Handled = true;
        if (EditingDetailsPane())
        {
            UpdateDetailsContent(); // discards the edits
            ClearFocus();
            return;
        }
        if (InlineRenameBox.IsVisible)
        {
            CancelInlineRename();
            return;
        }
        _viewModel?.SelectedFiles.Clear();
        ClearFocus();
    }

    /// <summary>
    /// Disposes the view model and saves settings when the window is closing.
    /// </summary>
    private void OnClosing(object? sender, WindowClosingEventArgs? e)
    {
        _mediaPlayer?.Stop();
        _mediaPlayer?.Dispose();
        _libVlc?.Dispose();
        // The last window to close leaves its tabs for "Restore previous tabs at startup".
        if (_viewModel is { ShowTabs: true } vm)
            (FileSurferSettings.OpenTabs, FileSurferSettings.ActiveTab) = vm.RestorableTabs();
        _viewModel?.Dispose();
        SavePlacement();
        FileSurferSettings.SaveSettings();
    }
}
