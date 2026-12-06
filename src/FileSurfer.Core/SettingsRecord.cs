using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileSurfer.Core.Models;

namespace FileSurfer.Core;

/// <summary>
/// Manages platform dependent default settings for FileSurfer.
/// </summary>
public interface IDefaultSettingsProvider
{
    /// <summary>
    /// Populates a <see cref="SettingsRecord"/> instance with the default settings
    /// </summary>
    public void PopulateDefaults(SettingsRecord settingsRecord);
}

/// <summary>
/// Used to (de)serialize the settings.json file.
/// </summary>
[
    JsonObjectCreationHandling(JsonObjectCreationHandling.Populate),
    SuppressMessage("ReSharper", "InconsistentNaming", Justification = "Json naming convention"),
    SuppressMessage(
        "ReSharper",
        "PropertyCanBeMadeInitOnly.Global",
        Justification = $"Values are set in {nameof(IDefaultSettingsProvider)}."
    ),
]
public record SettingsRecord
{
    /// <summary>
    /// Provides JSON serialization settings used for reading and writing the settings file.
    /// </summary>
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        AllowTrailingCommas = true,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
    };
    private static readonly string RootDir;
    private static IDefaultSettingsProvider? DefaultSettingsProvider;

    public string newImageName { get; set; } = "New Image";
    public string newTextFileName { get; set; } = "New Text File";
    public string newFileName { get; set; } = "New File";
    public string newDirectoryName { get; set; } = "New Folder";
    public string notepadApp { get; set; } = string.Empty;
    public string notepadAppArgs { get; set; } = string.Empty;
    public string terminal { get; set; } = string.Empty;
    public string terminalArgs { get; set; } = string.Empty;
    public bool openInLastLocation { get; set; } = true;
    public string openIn { get; set; } = RootDir;
    public bool useDarkMode { get; set; } = true;
    public string theme { get; set; } = nameof(AppTheme.System);
    public string displayMode { get; set; } = nameof(DisplayMode.ListView);
    public string ribbonMode { get; set; } = nameof(RibbonMode.Tabbed);
    public string defaultSort { get; set; } = nameof(SortBy.Name);
    public int fileSizeUnitLimit { get; set; } = 4096;
    public bool sortReversed { get; set; } = false;
    public string groupBy { get; set; } = nameof(GroupBy.None);
    public bool showSpecialFolders { get; set; } = true;
    public bool showProtectedFiles { get; set; } = false;
    public bool showHiddenFiles { get; set; } = true;
    public bool treatDotFilesAsHidden { get; set; } = true;
    public bool gitIntegration { get; set; } = true;
    public bool showUndoRedoErrorDialogs { get; set; } = true;
    public bool automaticRefresh { get; set; } = true;
    public bool launchWindowsInSeparateProcess { get; set; } = false;
    public bool stayInBackground { get; set; } = true;
    public bool showFrequentFolders { get; set; } = true;
    public bool showRecentFiles { get; set; } = true;
    public bool expandToOpenFolder { get; set; } = false;
    public bool showAllFolders { get; set; } = false;
    public bool showRecycleConfirmation { get; set; } = false;
    public bool showTabs { get; set; } = false;
    public bool restoreTabs { get; set; } = false;
    public List<string> openTabs { get; set; } = [];
    public int activeTab { get; set; } = 0;
    public bool rememberFolderViews { get; set; } = true;
    public int automaticRefreshInterval { get; set; } = 3000;
    public int synchronizerPollingInterval { get; set; } = 3000;
    public List<string> quickAccess { get; set; } = new();
    public bool syncHiddenFiles { get; set; } = false;
    public bool showExtensions { get; set; } = true;
    public bool showItemCheckboxes { get; set; } = false;
    public string quickAccessToolbar { get; set; } = Models.QuickAccessToolbar.Default;
    public bool quickAccessToolbarBelowRibbon { get; set; } = false;
    public bool ribbonMinimized { get; set; } = false;
    public List<string> recentSearches { get; set; } = [];
    public WindowPlacement? windowPlacement { get; set; } = null;
    public DetailsColumns? detailsColumns { get; set; } = null;

    static SettingsRecord()
    {
        try
        {
            string? rootDir = Directory.GetDirectoryRoot(Directory.GetCurrentDirectory());
            RootDir = rootDir ?? string.Empty;
        }
        catch // Unauthorized access or unsupported platform.
        {
            RootDir = string.Empty;
        }
    }

    /// <summary>
    /// Creates a settings record and applies defaults from the initialized provider.
    /// </summary>
    public SettingsRecord()
    {
        if (DefaultSettingsProvider is null)
            throw new InvalidDataException("Settings need to be initialized during startup.");

        DefaultSettingsProvider.PopulateDefaults(this);
    }

    /// <summary>
    /// Sets the platform-specific provider used to populate default setting values.
    /// </summary>
    public static void Initialize(IDefaultSettingsProvider defaultSettingsProvider) =>
        DefaultSettingsProvider = defaultSettingsProvider;
}
