using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Models.Sftp;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.ViewModels;

namespace FileSurfer.Core;

/// <summary>
/// State shared by every window of one app process: local file system services, the clipboard,
/// Quick Access and SFTP connections.
/// </summary>
/// <remarks>
/// Each window used to own its own copies, so with several windows a pin made in one window was
/// lost when another window, closed later, saved its own list.
/// </remarks>
public sealed class AppSession : IDisposable
{
    /// <summary>
    /// Gets the local file system services.
    /// </summary>
    public LocalFileSystem LocalFs { get; }

    /// <summary>
    /// Gets the virtual "This PC" folder (user folders and drives).
    /// </summary>
    public ThisPcFileSystem ThisPc { get; }

    /// <summary>
    /// Gets Explorer's Quick access page (pinned and frequent folders, recent files).
    /// </summary>
    public QuickAccessFileSystem QuickAccessPage { get; }

    /// <summary>
    /// Gets the virtual Recycle Bin folder (the system trash).
    /// </summary>
    public RecycleBinFileSystem RecycleBin { get; }

    /// <summary>
    /// Gets the compressed folders (.zip files opened like folders, read-only).
    /// </summary>
    public ZipFileSystem Zips { get; }

    /// <summary>
    /// Gets the Network folder (computers and their shares), or null where the platform can't
    /// browse the network.
    /// </summary>
    public NetworkFileSystem? Network { get; }

    /// <summary>
    /// Gets the clipboard manager, shared so that cut in one window and paste in another works.
    /// </summary>
    public IClipboardManager ClipboardManager { get; }

    /// <summary>
    /// Gets the Quick Access entries shown in every window's navigation pane.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> QuickAccess { get; } = new();

    /// <summary>
    /// Gets the SFTP connections; an open connection is usable from every window.
    /// </summary>
    public ObservableCollection<SftpConnectionViewModel> SftpConnections { get; } = [];

    /// <summary>
    /// Gets the frequently used folders shown under the pinned Quick Access entries.
    /// </summary>
    public ObservableCollection<SideBarEntryViewModel> FrequentFolders { get; } = [];

    /// <summary>
    /// Gets each folder's remembered view (Explorer's "Remember each folder's view settings").
    /// </summary>
    public FolderViewStore FolderViews { get; } = LoadFolderViews();

    private static FolderViewStore LoadFolderViews()
    {
        try
        {
            return File.Exists(FileSurferSettings.FolderViewsFilePath)
                ? FolderViewStore.FromJson(File.ReadAllText(FileSurferSettings.FolderViewsFilePath))
                : new FolderViewStore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FolderViewStore();
        }
    }

    private const int FrequentFolderCount = 8;
    private readonly FrequentFolderHistory _history = LoadHistory();

    /// <summary>
    /// Creates the session and loads Quick Access and SFTP connections from settings.
    /// </summary>
    public AppSession(LocalFileSystem localFs, IClipboardManager clipboardManager)
    {
        LocalFs = localFs;
        ThisPc = new ThisPcFileSystem(localFs);
        QuickAccessPage = new QuickAccessFileSystem(
            localFs,
            () => QuickAccess.Select(q => q.PathToEntry).Concat(FrequentFolders.Select(f => f.PathToEntry)).ToArray()
        );
        RecycleBin = new RecycleBinFileSystem(localFs);
        Zips = new ZipFileSystem(localFs);
        Network = localFs.NetworkBrowser is { } browser ? new NetworkFileSystem(localFs, browser) : null;
        ClipboardManager = clipboardManager;
        LoadQuickAccess();
        foreach (SftpConnection connection in FileSurferSettings.SftpConnections)
            SftpConnections.Add(new SftpConnectionViewModel(connection));

        // Folders without a remembered view use the defaults; until "Apply to Folders" sets them,
        // they are the view the user already had.
        FolderViews.Defaults ??= new FolderView(
            FileSurferSettings.DisplayMode,
            FileSurferSettings.SortingMode,
            FileSurferSettings.SortReversed,
            FileSurferSettings.GroupBy
        );
        // Defaults saved before columns were kept per folder take the columns the user had.
        if (FolderViews.Defaults.Columns is null)
            FolderViews.Defaults = FolderViews.Defaults with
            {
                Columns = FileSurferSettings.DetailsColumns ?? new DetailsColumns(),
            };

        // Pinning or unpinning changes which frequent folders are shown.
        QuickAccess.CollectionChanged += (_, _) => RefreshFrequentFolders();
        FileSurferSettings.SettingsChanged += RefreshFrequentFolders;
        FileSurferSettings.ClearHistoryRequested += () =>
        {
            _history.Clear();
            SaveHistory();
            RefreshFrequentFolders();
        };
        RefreshFrequentFolders();
    }

    private static FrequentFolderHistory LoadHistory()
    {
        try
        {
            return File.Exists(FileSurferSettings.FrequentFoldersFilePath)
                ? FrequentFolderHistory.FromJson(
                    File.ReadAllText(FileSurferSettings.FrequentFoldersFilePath)
                )
                : new FrequentFolderHistory();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FrequentFolderHistory();
        }
    }

    private void SaveHistory()
    {
        try
        {
            File.WriteAllText(FileSurferSettings.FrequentFoldersFilePath, _history.ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing the frequent-folders history isn't worth an error dialog.
        }
    }

    /// <summary>
    /// Records a visit to a local folder for Quick Access's frequent folders.
    /// </summary>
    public void RecordVisit(string path)
    {
        if (!FileSurferSettings.ShowFrequentFolders)
            return;

        _history.Record(path, DateTime.UtcNow);
        RefreshFrequentFolders();
    }

    /// <summary>
    /// Forgets a folder ("Remove from Quick access" on a frequent folder).
    /// </summary>
    public void ForgetFrequentFolder(string path)
    {
        _history.Remove(path);
        RefreshFrequentFolders();
    }

    private void RefreshFrequentFolders()
    {
        if (!FileSurferSettings.ShowFrequentFolders)
        {
            FrequentFolders.Clear();
            return;
        }

        IReadOnlyList<string> top = _history.Top(
            FrequentFolderCount,
            DateTime.UtcNow,
            path => QuickAccess.Any(q => LocalPathTools.PathsAreEqual(q.PathToEntry, path)),
            Directory.Exists
        );

        // Rebuild only when the list changed, so the sidebar doesn't flicker on every navigation.
        if (top.SequenceEqual(FrequentFolders.Select(f => f.PathToEntry)))
            return;

        FrequentFolders.Clear();
        foreach (string path in top)
            FrequentFolders.Add(
                new SideBarEntryViewModel(LocalFs, new DirectoryEntry(path, LocalPathTools.Instance))
            );
    }

    private void LoadQuickAccess()
    {
        foreach (string path in FileSurferSettings.QuickAccess)
        {
            ExistsInfo exists = LocalFs.LocalFileInfoProvider.Exists(path);
            IFileSystemEntry? entry =
                exists.AsDir ? new DirectoryEntry(path, LocalPathTools.Instance)
                : exists.AsFile ? new FileEntry(path, LocalPathTools.Instance)
                : null;

            if (entry is not null)
                QuickAccess.Add(new SideBarEntryViewModel(LocalFs, entry));
        }
    }

    /// <summary>
    /// Copies the shared lists into <see cref="FileSurferSettings"/> (not yet written to disk).
    /// </summary>
    public void StoreInSettings()
    {
        SaveHistory();
        try
        {
            File.WriteAllText(FileSurferSettings.FolderViewsFilePath, FolderViews.ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing remembered folder views isn't worth an error dialog.
        }
        FileSurferSettings.QuickAccess = QuickAccess.Select(entry => entry.PathToEntry).ToList();
        FileSurferSettings.SftpConnections = SftpConnections
            .Select(vm => vm.SftpConnection)
            .ToList();
    }

    /// <summary>
    /// Stores the shared lists in settings and releases connections and services. Called once,
    /// when the last window closes.
    /// </summary>
    public void Dispose()
    {
        FileSurferSettings.SettingsChanged -= RefreshFrequentFolders;
        StoreInSettings();
        foreach (SftpConnectionViewModel connection in SftpConnections)
            connection.FileSystem?.Dispose();

        LocalFs.Dispose();
    }
}
