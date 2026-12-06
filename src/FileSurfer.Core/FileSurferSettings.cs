using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FileSurfer.Core.Models.Sftp;
using FileSurfer.Core.ViewModels;
using FileSurfer.Core.Models;

namespace FileSurfer.Core;

/// <summary>
/// Defines the toolbar display style.
/// </summary>
public enum RibbonMode
{
    Tabbed,
    Grouped,
}

/// <summary>
/// The app's colour theme: follow the system's light/dark setting, or force one.
/// </summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Defines the display modes available in FileSurfer for viewing <see cref="FileSystemEntryViewModel"/>s.
/// </summary>
public enum DisplayMode
{
    /// <summary>
    /// Displays <see cref="FileSystemEntryViewModel"/>s in a table with Name, Modified, Type, and Size columns.
    /// </summary>
    ListView,

    /// <summary>
    /// Displays <see cref="FileSystemEntryViewModel"/>s in a grid with medium (60 px) icons.
    /// </summary>
    IconView,

    /// <summary>
    /// Displays <see cref="FileSystemEntryViewModel"/>s as a compact multi-column list with small icons.
    /// </summary>
    CompactListView,

    /// <summary>
    /// Displays <see cref="FileSystemEntryViewModel"/>s in a grid with large (90 px) icons.
    /// </summary>
    LargeIconView,

    /// <summary>
    /// Displays <see cref="FileSystemEntryViewModel"/>s in a grid with extra-large (128 px) icons.
    /// </summary>
    ExtraLargeIconView,

    /// <summary>
    /// Displays <see cref="FileSystemEntryViewModel"/>s in a grid with huge (200 px) icons.
    /// </summary>
    HugeIconView,

    /// <summary>
    /// Explorer's "Small icons": small icons with names, flowing left to right in rows.
    /// </summary>
    SmallIconView,

    /// <summary>
    /// Explorer's "Tiles": medium icons with name, type and size, flowing in rows.
    /// </summary>
    TilesView,

    /// <summary>
    /// Explorer's "Content": one row per item with icon, name, type, date and size.
    /// </summary>
    ContentView,
}

/// <summary>
/// Specifies the order by which <see cref="FileSystemEntryViewModel"/>s can be sorted in the FileSurfer application.
/// </summary>
public enum SortBy
{
    /// <summary>
    /// Sorts <see cref="MainWindowViewModel.FileEntries"/> by <see cref="FileSystemEntryViewModel.Name"/>.
    /// </summary>
    Name,

    /// <summary>
    /// Sorts <see cref="MainWindowViewModel.FileEntries"/> by <see cref="FileSystemEntryViewModel.LastModTime"/>.
    /// </summary>
    Date,

    /// <summary>
    /// Sorts <see cref="MainWindowViewModel.FileEntries"/> by <see cref="FileSystemEntryViewModel.Type"/>.
    /// </summary>
    Type,

    /// <summary>
    /// Sorts <see cref="MainWindowViewModel.FileEntries"/> by <see cref="FileSystemEntryViewModel.SizeB"/>.
    /// </summary>
    Size,

    /// <summary>
    /// Sorts Recycle Bin items by the folder they were deleted from
    /// (<see cref="FileSystemEntryViewModel.OriginalLocation"/>).
    /// </summary>
    OriginalLocation,

    /// <summary>
    /// Sorts by <see cref="FileSystemEntryViewModel.CreatedTime"/> (the Date created column).
    /// </summary>
    DateCreated,

    /// <summary>
    /// Sorts by picture or video size in pixels (the Dimensions column).
    /// </summary>
    Dimensions,

    /// <summary>
    /// Sorts by audio or video length (the Length column).
    /// </summary>
    Length,
}

/// <summary>
/// <para>
/// Provides application-wide settings management for the FileSurfer application.
/// </para>
/// Handles the loading, saving, and updating of user preferences and settings.
/// </summary>
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
[SuppressMessage(
    "ReSharper",
    "MemberCanBePrivate.Global",
    Justification = "Members represent app settings"
)]
public static class FileSurferSettings
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();
    private static readonly string ApplicationDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    // Pre-rename data directory ("FileSurfer", the upstream project this was forked from).
    // MigrateLegacyDataDir copies its contents over on first run under the new name so
    // existing users don't lose their settings.
    private static readonly string LegacyFileSurferDataDir = Path.Combine(
        ApplicationDataDir,
        "FileSurfer"
    );
    private static readonly string FileSurferDataDir = Path.Combine(
        ApplicationDataDir,
        "WinnuxExplorer"
    );

    /// <summary>
    /// The full path to settings.json.
    /// </summary>
    public static readonly string SettingsFilePath = Path.Combine(
        FileSurferDataDir,
        "settings.json"
    );

    /// <summary>
    /// The full path to the per-folder view settings.
    /// </summary>
    public static readonly string FolderViewsFilePath = Path.Combine(
        FileSurferDataDir,
        "folder-views.json"
    );

    /// <summary>
    /// The full path to the frequent-folders history used by Quick Access.
    /// </summary>
    public static readonly string FrequentFoldersFilePath = Path.Combine(
        FileSurferDataDir,
        "frequent-folders.json"
    );

    /// <summary>
    /// The full path to sftp.json.
    /// </summary>
    public static readonly string SftpConnectionsFilePath = Path.Combine(
        FileSurferDataDir,
        "sftp-connections.json"
    );

    /// <summary>
    /// Raised when settings are updated in <see cref="ImportSettings"/>. Every open window
    /// subscribes, so this is an event rather than a single callback.
    /// </summary>
    public static event Action? SettingsChanged;

    /// <summary>
    /// Returns the default set of settings for the <see cref="FileSurfer"/> app.
    /// </summary>
    public static SettingsRecord DefaultSettings => new();

    /// <summary>
    /// Returns the current settings in the form of <see cref="SettingsRecord"/>.
    /// </summary>
    public static SettingsRecord CurrentSettings =>
        new()
        {
            newImageName = NewImageName,
            newTextFileName = NewTextFileName,
            newFileName = NewFileName,
            newDirectoryName = NewDirectoryName,
            notepadApp = NotepadApp,
            notepadAppArgs = NotepadAppArgs,
            terminal = Terminal,
            terminalArgs = TerminalArgs,
            openInLastLocation = OpenInLastLocation,
            openIn = OpenIn,
            useDarkMode = UseDarkMode,
            theme = Theme.ToString(),
            displayMode = DisplayMode.ToString(),
            ribbonMode = RibbonMode.ToString(),
            defaultSort = SortingMode.ToString(),
            groupBy = GroupBy.ToString(),
            fileSizeUnitLimit = FileSizeUnitLimit,
            sortReversed = SortReversed,
            showSpecialFolders = ShowSpecialFolders,
            showProtectedFiles = ShowProtectedFiles,
            showHiddenFiles = ShowHiddenFiles,
            treatDotFilesAsHidden = TreatDotFilesAsHidden,
            gitIntegration = GitIntegration,
            showUndoRedoErrorDialogs = ShowUndoRedoErrorDialogs,
            automaticRefresh = AutomaticRefresh,
            launchWindowsInSeparateProcess = LaunchWindowsInSeparateProcess,
            stayInBackground = StayInBackground,
            showFrequentFolders = ShowFrequentFolders,
            showRecentFiles = ShowRecentFiles,
            expandToOpenFolder = ExpandToOpenFolder,
            showAllFolders = ShowAllFolders,
            showRecycleConfirmation = ShowRecycleConfirmation,
            rememberFolderViews = RememberFolderViews,
            showTabs = ShowTabs,
            restoreTabs = RestoreTabs,
            openTabs = OpenTabs,
            activeTab = ActiveTab,
            automaticRefreshInterval = AutomaticRefreshInterval,
            synchronizerPollingInterval = SynchronizerPollingInterval,
            quickAccess = QuickAccess,
            syncHiddenFiles = SyncHiddenFiles,
            showExtensions = ShowExtensions,
            showItemCheckboxes = ShowItemCheckboxes,
            quickAccessToolbar = QuickAccessToolbar,
            quickAccessToolbarBelowRibbon = QuickAccessToolbarBelowRibbon,
            ribbonMinimized = RibbonMinimized,
            recentSearches = RecentSearches,
            windowPlacement = WindowPlacement,
            detailsColumns = DetailsColumns,
        };

    private static string _previousSettingsJson = string.Empty;

    /// <summary>
    /// Default name for the pasted image files.
    /// </summary>
    public static string NewImageName { get; set; }

    /// <summary>
    /// Default name for the pasted text files.
    /// </summary>
    public static string NewTextFileName { get; set; }

    /// <summary>
    /// Default name for newly created files.
    /// </summary>
    public static string NewFileName { get; set; }

    /// <summary>
    /// Default name for newly created directories
    /// </summary>
    public static string NewDirectoryName { get; set; }

    /// <summary>
    /// The application, the 'Open in Notepad' context menu option will open.
    /// </summary>
    public static string NotepadApp { get; set; }

    /// <summary>
    /// The args for <see cref="NotepadApp"/>
    /// </summary>
    public static string NotepadAppArgs { get; set; }

    /// <summary>
    /// The preferred terminal app
    /// </summary>
    public static string Terminal { get; set; }

    /// <summary>
    /// The args for <see cref="Terminal"/>
    /// </summary>
    public static string TerminalArgs { get; set; }

    /// <summary>
    /// Specifies if the app should reopen files or folders in their last accessed location.
    /// </summary>
    public static bool OpenInLastLocation { get; set; }

    /// <summary>
    /// Specifies the default location where FileSurfer opens.
    /// </summary>
    public static string OpenIn { get; set; }

    /// <summary>
    /// Indicates whether the application uses a dark theme.
    /// </summary>
    public static bool UseDarkMode { get; set; }

    /// <summary>
    /// Gets or sets the colour theme (System follows the desktop's light/dark preference).
    /// </summary>
    public static AppTheme Theme { get; set; }

    /// <summary>
    /// Defines the view mode for displaying files and folders.
    /// </summary>
    public static DisplayMode DisplayMode { get; set; }

    /// <summary>
    /// The thumbnail fetch size in pixels for the active icon view.
    /// Updated automatically when switching icon-size view modes; not persisted.
    /// </summary>
    public static int ThumbnailSize { get; set; } = 96;

    public static RibbonMode RibbonMode { get; set; }

    /// <summary>
    /// Specifies the default sorting method for files and folders.
    /// </summary>
    public static SortBy SortingMode { get; set; }

    /// <summary>
    /// What the file list is grouped by (View > Group by).
    /// </summary>
    public static GroupBy GroupBy { get; set; }

    /// <summary>
    /// Numerical limit before FileSurfer uses the next byte unit.
    /// </summary>
    public static int FileSizeUnitLimit { get; set; }
    public const int FileSizeUnitLimitLowerBound = 512;
    public const int FileSizeUnitLimitUpperBound = 9999;

    /// <summary>
    /// Indicates whether file and folder sorting should be reversed.
    /// </summary>
    public static bool SortReversed { get; set; }

    /// <summary>
    /// Determines if special folders (like "Documents" or "Downloads") should be displayed in the sidebar.
    /// </summary>
    public static bool ShowSpecialFolders { get; set; }

    /// <summary>
    /// Controls whether files with protection settings are shown in directory contents and searching.
    /// </summary>
    public static bool ShowProtectedFiles { get; set; }

    /// <summary>
    /// Specifies if hidden files are shown in directory contents and searching.
    /// </summary>
    public static bool ShowHiddenFiles { get; set; }

    /// <summary>
    /// Decides if files starting with a dot '.' are considered hidden.
    /// </summary>
    public static bool TreatDotFilesAsHidden { get; set; }

    /// <summary>
    /// Enables or disables Git integration features within the application.
    /// </summary>
    public static bool GitIntegration { get; set; }

    /// <summary>
    /// Determines if error dialogs should be shown for undo/redo operations.
    /// </summary>
    public static bool ShowUndoRedoErrorDialogs { get; set; }

    /// <summary>
    /// Indicates whether the file explorer should automatically refresh at intervals.
    /// </summary>
    public static bool AutomaticRefresh { get; set; }

    /// <summary>
    /// Like Explorer's "Launch folder windows in a separate process": when set, new windows start
    /// a new app process instead of opening inside the running one.
    /// </summary>
    public static bool LaunchWindowsInSeparateProcess { get; set; }

    /// <summary>
    /// Keeps the app running in the background (started at login, still running after the last
    /// window closes) so that windows open instantly, as Explorer's do. See
    /// <see cref="BackgroundInstance"/>.
    /// </summary>
    public static bool StayInBackground { get; set; } = true;

    /// <summary>
    /// Like Explorer's "Show frequently used folders in Quick access".
    /// </summary>
    public static bool ShowFrequentFolders { get; set; }

    /// <summary>
    /// Gets or sets whether Quick access lists recently used files (Explorer's privacy option).
    /// </summary>
    public static bool ShowRecentFiles { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the navigation pane follows the open folder (Explorer's "Expand to
    /// open folder").
    /// </summary>
    public static bool ExpandToOpenFolder { get; set; }

    /// <summary>
    /// Gets or sets Explorer's "Show all folders": the navigation pane also shows the Recycle Bin
    /// (and other roots Explorer hides by default).
    /// </summary>
    public static bool ShowAllFolders { get; set; }

    /// <summary>
    /// Gets or sets whether moving to the Recycle Bin asks first (Explorer's "Show recycle
    /// confirmation", off by default).
    /// </summary>
    public static bool ShowRecycleConfirmation { get; set; }

    /// <summary>
    /// Raised by Options › "Clear File Explorer history".
    /// </summary>
    public static event Action? ClearHistoryRequested;

    /// <summary>
    /// Forgets the frequent-folder history (Explorer's "Clear File Explorer history"). The
    /// desktop's recent-files list belongs to every app and is left alone.
    /// </summary>
    public static void ClearHistory() => ClearHistoryRequested?.Invoke();

    /// <summary>
    /// Like Explorer's "Remember each folder's view settings".
    /// </summary>
    public static bool RememberFolderViews { get; set; }

    /// <summary>
    /// Sets the interval (in milliseconds) for automatic refreshing of the file explorer.
    /// </summary>
    public static int AutomaticRefreshInterval { get; set; }
    public const int AutomaticRefreshIntervalLowerBound = 100;
    public const int AutomaticRefreshIntervalUpperBound = 60 * 1000;

    /// <summary>
    /// Defines the polling refresh rate for directory synchronization
    /// </summary>
    public static int SynchronizerPollingInterval { get; set; }
    public const int SynchronizerPollingIntervalLowerBound = 250;
    public const int SynchronizerPollingIntervalUpperBound = 5 * 60 * 1000;

    /// <summary>
    /// List of directories and files added by the user for quick access.
    /// </summary>
    public static List<string> QuickAccess { get; set; }

    /// <summary>
    /// Specifies if hidden files should be synchronized in the process of directory synchronization
    /// </summary>
    public static bool SyncHiddenFiles { get; set; }

    /// <summary>
    /// Specifies whether file name extensions are shown in the file list.
    /// </summary>
    public static bool ShowExtensions { get; set; }

    /// <summary>
    /// Specifies whether item checkboxes are shown in the file list.
    /// </summary>
    public static bool ShowItemCheckboxes { get; set; }

    /// <summary>
    /// Gets or sets whether windows show folder tabs (a Windows 11 backport; off by default).
    /// </summary>
    public static bool ShowTabs { get; set; }

    /// <summary>
    /// Gets or sets whether the first window reopens the tabs open when the app last closed
    /// (like Windows 11's "Restore previous folder windows at logon"; off by default).
    /// </summary>
    public static bool RestoreTabs { get; set; }

    /// <summary>
    /// Gets or sets the folders of the tabs open when the last window closed.
    /// </summary>
    public static List<string> OpenTabs { get; set; } = [];

    /// <summary>
    /// Gets or sets which of <see cref="OpenTabs"/> was being shown.
    /// </summary>
    public static int ActiveTab { get; set; }

    /// <summary>
    /// Gets or sets the Quick Access Toolbar's commands (see <see cref="Models.QuickAccessToolbar"/>).
    /// </summary>
    public static string QuickAccessToolbar { get; set; } = Models.QuickAccessToolbar.Default;

    /// <summary>
    /// Gets or sets whether the Quick Access Toolbar is shown below the ribbon.
    /// </summary>
    public static bool QuickAccessToolbarBelowRibbon { get; set; }

    /// <summary>
    /// Gets or sets whether the ribbon is minimized to its tab names (Ctrl+F1), as in Explorer.
    /// </summary>
    public static bool RibbonMinimized { get; set; }

    /// <summary>
    /// Gets or sets the Search tab's Recent searches, newest first.
    /// </summary>
    public static List<string> RecentSearches { get; set; } = [];

    /// <summary>
    /// Gets or sets the last closed window's position, size and panes.
    /// </summary>
    public static Models.WindowPlacement? WindowPlacement { get; set; }

    /// <summary>
    /// Gets or sets the Details view's column widths and shown columns.
    /// </summary>
    public static Models.DetailsColumns? DetailsColumns { get; set; }

    /// <summary>
    /// List of SFTP connections defined by the user.
    /// </summary>
    public static List<SftpConnection> SftpConnections { get; set; }

    /// <summary>
    /// <para>
    /// Loads settings from the settings file and applies them to the current session.
    /// </para>
    /// If the settings file does not exist or is invalid, default settings are used and settings.json is rewritten.
    /// </summary>
    public static void Initialize(IDefaultSettingsProvider settingsProvider)
    {
        MigrateLegacyDataDir();
        StartupTrace.Mark("settings: data dir ready");

        try
        {
            string sftpConnections = File.ReadAllText(SftpConnectionsFilePath, Encoding.UTF8);
            SftpConnections =
                JsonSerializer.Deserialize<List<SftpConnection>>(
                    sftpConnections,
                    SftpConnection.SerializerOptions
                ) ?? throw new InvalidDataException();
        }
        catch
        {
            SftpConnections = new List<SftpConnection>();
        }

        StartupTrace.Mark("settings: SFTP connections read");
        SettingsRecord.Initialize(settingsProvider);
        StartupTrace.Mark("settings: defaults ready");
        try
        {
            _previousSettingsJson = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
            StartupTrace.Mark("settings: file read");
            SettingsRecord settings =
                JsonSerializer.Deserialize<SettingsRecord>(
                    _previousSettingsJson,
                    SettingsRecord.SerializerOptions
                ) ?? throw new InvalidDataException();
            StartupTrace.Mark("settings: deserialized");

            MigrateLegacySettings(_previousSettingsJson, settings);
            ImportSettings(settings);
        }
        catch
        {
            StartupTrace.Mark("settings: no usable file");
            ImportSettings(DefaultSettings);
        }
    }

    /// <summary>
    /// Adjusts settings read from <paramref name="json"/> written by older versions: a file
    /// without "theme" keeps the look chosen with "Use Dark Mode" instead of following the system.
    /// </summary>
    public static void MigrateLegacySettings(string json, SettingsRecord settings)
    {
        if (!json.Contains("\"theme\"", StringComparison.Ordinal))
            settings.theme = (settings.useDarkMode ? AppTheme.Dark : AppTheme.Light).ToString();
    }

    /// <summary>
    /// Loads and sanitizes settings from the <see cref="SettingsRecord"/> object and applies them to the current session.
    /// </summary>
    public static void ImportSettings(SettingsRecord settings)
    {
        SettingsRecord defaultSettings = DefaultSettings;

        NewImageName = SanitizeName(
            settings.newImageName,
            InvalidFileNameChars,
            defaultSettings.newImageName
        );
        NewTextFileName = SanitizeName(
            settings.newTextFileName,
            InvalidFileNameChars,
            defaultSettings.newTextFileName
        );
        NewFileName = SanitizeName(
            settings.newFileName,
            InvalidFileNameChars,
            defaultSettings.newFileName
        );
        NewDirectoryName = SanitizeName(
            settings.newDirectoryName,
            InvalidFileNameChars,
            defaultSettings.newDirectoryName
        );
        NotepadApp = SanitizeName(
            settings.notepadApp,
            InvalidPathChars,
            defaultSettings.notepadApp
        );
        NotepadAppArgs = settings.notepadAppArgs.Trim();
        Terminal = SanitizeName(settings.terminal, InvalidPathChars, defaultSettings.terminal);
        TerminalArgs = settings.terminalArgs.Trim();

        OpenInLastLocation = settings.openInLastLocation;
        OpenIn = SanitizeName(settings.openIn, InvalidPathChars, defaultSettings.openIn);
        UseDarkMode = settings.useDarkMode;
        Theme = SafeParseEnum<AppTheme>(settings.theme);
        DisplayMode = SafeParseEnum<DisplayMode>(settings.displayMode);
        RibbonMode = SafeParseEnum<RibbonMode>(settings.ribbonMode);
        SortingMode = SafeParseEnum<SortBy>(settings.defaultSort);
        GroupBy = SafeParseEnum<GroupBy>(settings.groupBy);

        FileSizeUnitLimit = ClampValue(
            settings.fileSizeUnitLimit,
            FileSizeUnitLimitLowerBound,
            FileSizeUnitLimitUpperBound
        );

        SortReversed = settings.sortReversed;
        ShowSpecialFolders = settings.showSpecialFolders;
        ShowProtectedFiles = settings.showProtectedFiles;
        ShowHiddenFiles = settings.showHiddenFiles;
        TreatDotFilesAsHidden = settings.treatDotFilesAsHidden;
        GitIntegration = settings.gitIntegration;
        ShowUndoRedoErrorDialogs = settings.showUndoRedoErrorDialogs;
        AutomaticRefresh = settings.automaticRefresh;
        LaunchWindowsInSeparateProcess = settings.launchWindowsInSeparateProcess;
        StayInBackground = settings.stayInBackground;
        ShowFrequentFolders = settings.showFrequentFolders;
        ShowRecentFiles = settings.showRecentFiles;
        ExpandToOpenFolder = settings.expandToOpenFolder;
        ShowAllFolders = settings.showAllFolders;
        ShowRecycleConfirmation = settings.showRecycleConfirmation;
        RememberFolderViews = settings.rememberFolderViews;

        AutomaticRefreshInterval = ClampValue(
            settings.automaticRefreshInterval,
            AutomaticRefreshIntervalLowerBound,
            AutomaticRefreshIntervalUpperBound
        );
        SynchronizerPollingInterval = ClampValue(
            settings.synchronizerPollingInterval,
            SynchronizerPollingIntervalLowerBound,
            SynchronizerPollingIntervalUpperBound
        );

        QuickAccess = settings.quickAccess ?? new List<string>();
        SyncHiddenFiles = settings.syncHiddenFiles;
        ShowExtensions = settings.showExtensions;
        ShowItemCheckboxes = settings.showItemCheckboxes;
        ShowTabs = settings.showTabs;
        RestoreTabs = settings.restoreTabs;
        OpenTabs = settings.openTabs ?? [];
        ActiveTab = settings.activeTab;
        QuickAccessToolbar = settings.quickAccessToolbar ?? Models.QuickAccessToolbar.Default;
        QuickAccessToolbarBelowRibbon = settings.quickAccessToolbarBelowRibbon;
        RibbonMinimized = settings.ribbonMinimized;
        RecentSearches = settings.recentSearches ?? [];
        WindowPlacement = settings.windowPlacement;
        DetailsColumns = settings.detailsColumns;

        SettingsChanged?.Invoke();
    }

    private static TEnum SafeParseEnum<TEnum>(string? enumValueName)
        where TEnum : struct, Enum =>
        enumValueName is not null && Enum.TryParse(enumValueName, true, out TEnum result)
            ? result
            : default;

    private static string SanitizeName(string? fileName, char[] invalidChars, string defaultName) =>
        !string.IsNullOrEmpty(fileName) && fileName.All(ch => !invalidChars.Contains(ch))
            ? fileName
            : defaultName;

    private static T ClampValue<T>(T value, T lowerBound, T upperBound)
        where T : IComparable<T>
    {
        if (value.CompareTo(lowerBound) < 0)
            return lowerBound;

        if (value.CompareTo(upperBound) > 0)
            return upperBound;

        return value;
    }

    /// <summary>
    /// One-time copy of settings from the pre-rename "FileSurfer" data directory into the
    /// current "WinnuxExplorer" one, so upgrading users don't lose their settings. No-ops
    /// once the new directory exists.
    /// </summary>
    private static void MigrateLegacyDataDir()
    {
        if (Directory.Exists(FileSurferDataDir) || !Directory.Exists(LegacyFileSurferDataDir))
            return;

        try
        {
            Directory.CreateDirectory(FileSurferDataDir);
            foreach (string filePath in Directory.EnumerateFiles(LegacyFileSurferDataDir))
                File.Copy(
                    filePath,
                    Path.Combine(FileSurferDataDir, Path.GetFileName(filePath)),
                    overwrite: false
                );
        }
        catch
        {
            // Non-fatal — worst case, settings fall back to defaults.
        }
    }

    /// <summary>
    /// Saves the current settings to the settings file if any changes have been made.
    /// </summary>
    public static void SaveSettings()
    {
        if (!Directory.Exists(FileSurferDataDir))
            Directory.CreateDirectory(FileSurferDataDir);

        SettingsRecord settings = CurrentSettings;
        string settingsJson = JsonSerializer.Serialize(settings, SettingsRecord.SerializerOptions);

        if (_previousSettingsJson != settingsJson)
            File.WriteAllText(SettingsFilePath, settingsJson, Encoding.UTF8);

        string sftpConnectionsJson = JsonSerializer.Serialize(
            SftpConnections,
            SftpConnection.SerializerOptions
        );
        File.WriteAllText(SftpConnectionsFilePath, sftpConnectionsJson, Encoding.UTF8);
    }
}
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
