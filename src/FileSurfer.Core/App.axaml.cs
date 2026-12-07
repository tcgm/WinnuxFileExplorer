using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.Sftp;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.ViewModels;
using FileSurfer.Core.Views;

namespace FileSurfer.Core;

/// <summary>
/// Used to initialize the app with platform specific settings
/// </summary>
public interface IPlatformBootstrap
{
    /// <summary>
    /// Creates the platform's local file system services. Called once per process; every window
    /// shares the result.
    /// </summary>
    public LocalFileSystem CreateLocalFileSystem();

    /// <summary>
    /// Returns the platform-specific provider used to initialize default application settings.
    /// </summary>
    public IDefaultSettingsProvider GetDefaultSettingsProvider();

    /// <summary>
    /// Starts platform desktop integration (on Linux, the org.freedesktop.FileManager1 service
    /// behind browsers' "Show in folder"). Called once, after the first window is created.
    /// </summary>
    public void StartDesktopIntegration(IFileManagerHost host) { }

    /// <summary>
    /// Creates the platform's login-start entry handler, if it has one.
    /// </summary>
    public Services.Shell.IAutostart? CreateAutostart() => null;
}

/// <summary>
/// What desktop integration can ask the app to do. Calls may come from any thread.
/// </summary>
public interface IFileManagerHost
{
    /// <summary>
    /// Opens a window for each folder.
    /// </summary>
    public void ShowFolders(IReadOnlyList<string> folderPaths);

    /// <summary>
    /// Opens the folders containing the items, with the items selected; with
    /// <paramref name="showProperties"/>, also opens the first item's properties.
    /// </summary>
    public void ShowItems(IReadOnlyList<string> itemPaths, bool showProperties);
}

/// <summary>
/// The App class serves as the entry point for the FileSurfer application, handling application-wide initialization and setup.
/// <para>
/// It configures global resources, themes, and the windows, ensuring that the application's settings and appearance are properly applied.
/// </para>
/// </summary>
public class App : Application, IFileManagerHost
{
    public static IPlatformBootstrap? Bootstrap { get; set; }

    private static bool _settingsInitialized;

    private readonly List<MainWindow> _windows = [];
    private AppSession? _session;
    private SingleInstance? _singleInstance;
    private IClassicDesktopStyleApplicationLifetime? _desktop;

    /// <summary>
    /// Initializes the application by loading XAML resources.
    /// </summary>
    public override void Initialize()
    {
        StartupTrace.Mark("App.Initialize");
        AvaloniaXamlLoader.Load(this);
        StartupTrace.Mark("App XAML loaded");
    }

    /// <summary>
    /// Invokes <see cref="FileSurferSettings.Initialize"/>, creates the shared
    /// <see cref="AppSession"/> and opens the first window.
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (Bootstrap is null)
            throw new InvalidOperationException("Platform bootstrap is not initialized.");

        StartupTrace.Mark("framework initialized");
        InitializeSettings(Bootstrap);
        StartupTrace.Mark("settings loaded");
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Explorer-style single process: later launches are handed to this instance (see
            // HandOffToRunningInstance). With "separate process" on, every launch stands alone.
            if (!FileSurferSettings.LaunchWindowsInSeparateProcess)
            {
                _singleInstance = new SingleInstance(SingleInstance.DefaultPipeName);
                _singleInstance.StartServer(args =>
                    Dispatcher.UIThread.Post(() => OpenWindowFromArgs(args))
                );
            }

            _desktop = desktop;
            bool backgroundStart = BackgroundInstance.IsBackgroundStart(desktop.Args) && _singleInstance is not null;
            string? initialDir = StartupArgs.ResolveInitialDirectory(
                BackgroundInstance.WithoutFlags(desktop.Args),
                Directory.Exists,
                File.Exists
            );

            StartupTrace.Mark("single-instance server started");
            LocalFileSystem localFs = Bootstrap.CreateLocalFileSystem();
            StartupTrace.Mark("local file system created");
            _session = new AppSession(
                localFs,
                new ClipboardManager(new AvaloniaClipboardProxy(ActiveWindow), localFs)
            );
            StartupTrace.Mark("session created");

            UpdateShutdownMode(exitIfNoWindows: false); // the first window isn't open yet
            desktop.Exit += (_, _) => OnExit();
            // The login start (Explorer's always-running process) opens no window, so it has no
            // taskbar button; later launches open their windows in it.
            if (SheetArgs.Is(desktop.Args))
            {
                // Another program asked for a Properties sheet or the Open with dialog alone.
                string[] sheetArgs = desktop.Args!;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ShowSheet(sheetArgs) && !BackgroundInstance.KeepRunning)
                        desktop.Shutdown();
                });
            }
            else if (!backgroundStart)
            {
                desktop.MainWindow = OpenFirstWindow(initialDir);
                StartupTrace.Mark("main window and view model created");
            }
            else
                PrepareSpareWindow();
            Bootstrap.StartDesktopIntegration(this);
            StartupTrace.Mark("desktop integration started");

            IPlatformBootstrap bootstrap = Bootstrap;
            FileSurferSettings.SettingsChanged += () =>
            {
                UpdateShutdownMode(exitIfNoWindows: true);
                _ = System.Threading.Tasks.Task.Run(() => BackgroundInstance.SyncAutostart(bootstrap.CreateAutostart()));
            };
            // Off the startup path: the login entry only matters at the next sign-in.
            Dispatcher.UIThread.Post(
                () => _ = System.Threading.Tasks.Task.Run(() => BackgroundInstance.SyncAutostart(bootstrap.CreateAutostart())),
                DispatcherPriority.ApplicationIdle
            );
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static void InitializeSettings(IPlatformBootstrap bootstrap)
    {
        if (_settingsInitialized)
            return;

        FileSurferSettings.Initialize(bootstrap.GetDefaultSettingsProvider());
        _settingsInitialized = true;
    }

    /// <summary>
    /// Call from <c>Main</c> after <see cref="BackgroundInstance.HandOffIfRunning"/> found no
    /// running copy, before starting Avalonia: reads the settings and says whether this launch
    /// has nothing to do (<see langword="true"/>: exit), e.g. a <c>--background</c> start with
    /// the setting off.
    /// </summary>
    public static bool HandOffToRunningInstance(string[] args)
    {
        if (Bootstrap is null)
            throw new InvalidOperationException("Platform bootstrap is not initialized.");

        InitializeSettings(Bootstrap);
        StartupTrace.Mark("settings loaded");
        Environment.SetEnvironmentVariable(BackgroundInstance.FreshStartVariable, null);
        if (BackgroundInstance.IsQuit(args))
            return true; // nothing running to quit
        // The login start: nothing to do with the setting off (or separate processes).
        return BackgroundInstance.IsBackgroundStart(args) && !BackgroundInstance.KeepRunning;
    }

    private void OpenWindowFromArgs(string[] args)
    {
        if (_session is null)
            return;
        if (BackgroundInstance.IsQuit(args))
        {
            Quit();
            return;
        }
        if (BackgroundInstance.IsBackgroundStart(args))
            return;
        if (SheetArgs.Is(args))
        {
            ShowSheet(args);
            return;
        }
        // An update replaced the app's files while it waited in the background: the new
        // version opens the window, and this process goes.
        if (_windows.Count == 0 && BackgroundInstance.BinaryReplaced() && TryRestartFresh(args))
            return;

        string? initialDir = StartupArgs.ResolveInitialDirectory(
            BackgroundInstance.WithoutFlags(args),
            Directory.Exists,
            File.Exists
        );
        // With no window open, a launch is what a cold start was: it restores the last tabs.
        MainWindow window = _windows.Count == 0 ? OpenFirstWindow(initialDir) : OpenWindowInProcess(initialDir);
        window.Show();
        window.Activate();
    }

    // The first window of a "session": restores the previous tabs when no folder was asked for.
    private MainWindow OpenFirstWindow(string? initialDir)
    {
        List<string> restoredTabs = initialDir is null && FileSurferSettings.ShowTabs && FileSurferSettings.RestoreTabs
            ? FileSurferSettings.OpenTabs
            : [];
        int restoredActive = Math.Clamp(FileSurferSettings.ActiveTab, 0, Math.Max(0, restoredTabs.Count - 1));
        if (restoredTabs.Count > 0)
            initialDir = restoredTabs[restoredActive];
        MainWindow window = OpenWindowInProcess(initialDir);
        if (restoredTabs.Count > 1 && window.DataContext is MainWindowViewModel vm)
            vm.RestoreTabs(restoredTabs, restoredActive);
        return window;
    }

    // With "keep running in the background", closing the last window leaves the process (and no
    // taskbar button); otherwise the app exits with its last window, as before. Turning the
    // setting off while no window is open exits at once.
    private void UpdateShutdownMode(bool exitIfNoWindows)
    {
        if (_desktop is null)
            return;
        bool keep = BackgroundInstance.KeepRunning && _singleInstance is not null;
        _desktop.ShutdownMode = keep ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnLastWindowClose;
        if (!keep && exitIfNoWindows && _desktop.Windows.Count == 0)
            _desktop.Shutdown();
    }

    // While it runs in the background the app keeps one window built (not shown, so no taskbar
    // button): building a window's controls is the largest part of opening one.
    private MainWindow? _spareWindow;

    private void PrepareSpareWindow()
    {
        if (_spareWindow is not null || _desktop?.ShutdownMode != ShutdownMode.OnExplicitShutdown)
            return;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_spareWindow is null && !_quitting && _desktop?.ShutdownMode == ShutdownMode.OnExplicitShutdown)
                    _spareWindow = new MainWindow(deferPlacement: true);
            },
            DispatcherPriority.ApplicationIdle
        );
    }

    private MainWindow? TakeSpareWindow()
    {
        if (_spareWindow is not { } spare)
            return null;
        _spareWindow = null;
        spare.RestorePlacement();
        return spare;
    }

    private void OnLastWindowClosed()
    {
        if (_quitting || _desktop?.ShutdownMode != ShutdownMode.OnExplicitShutdown)
            return; // the app is exiting
        _session?.StoreInSettings();
        FileSurferSettings.SaveSettings();
        // Hand back what the windows used while the app waits.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        StartupTrace.Mark(
            $"last window closed: managed heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB, "
                + $"GC committed {GC.GetGCMemoryInfo().TotalCommittedBytes / (1024 * 1024)} MB, "
                + $"private {Process.GetCurrentProcess().PrivateMemorySize64 / (1024 * 1024)} MB"
        );
    }

    /// <summary>
    /// Closes every window and exits (<c>--quit</c>, so an update can replace the files).
    /// </summary>
    private bool _quitting;

    private void Quit()
    {
        _quitting = true;
        foreach (MainWindow window in _windows.ToList())
            window.Close();
        _desktop?.Shutdown();
    }

    private bool TryRestartFresh(string[] args)
    {
        if (Environment.ProcessPath is not { } exe || !File.Exists(exe))
            return false;
        try
        {
            // Stop serving first, so the new process doesn't hand the launch back to this one.
            _singleInstance?.Dispose();
            _singleInstance = null;
            ProcessStartInfo psi = new(exe) { UseShellExecute = false };
            psi.Environment[BackgroundInstance.FreshStartVariable] = "1";
            foreach (string arg in BackgroundInstance.WithoutFlags(args))
                psi.ArgumentList.Add(arg);
            using Process? process = Process.Start(psi);
            if (process is null)
                return false;
            _desktop?.Shutdown();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    public void ShowFolders(IReadOnlyList<string> folderPaths) =>
        Dispatcher.UIThread.Post(() =>
        {
            foreach (string folder in folderPaths.Where(Directory.Exists))
                OpenWindow(folder);
        });

    public void ShowItems(IReadOnlyList<string> itemPaths, bool showProperties) =>
        Dispatcher.UIThread.Post(async () =>
        {
            if (_session is null)
                return;
            // ShowItemProperties: the Properties sheet alone, as Dolphin's (and Windows').
            if (showProperties)
            {
                ShowSheet([SheetArgs.Properties, .. itemPaths]);
                return;
            }

            // One window per containing folder, with that folder's items selected.
            foreach (IGrouping<string, string> group in itemPaths
                .Where(p => File.Exists(p) || Directory.Exists(p))
                .GroupBy(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) ?? p))
            {
                MainWindow window = OpenWindowInProcess(group.Key);
                window.Show();
                window.Activate();
                if (window.DataContext is MainWindowViewModel vm)
                    await vm.SelectPathsAsync(group.ToList(), showProperties);
                showProperties = false;
            }
        });

    /// <summary>
    /// <c>--properties PATH...</c>: the Properties sheet alone (the Start menu's "Properties");
    /// <c>--open-with PATH</c>: the Open with dialog alone. False if nothing could be shown.
    /// </summary>
    private bool ShowSheet(IReadOnlyList<string> args)
    {
        if (_session is null)
            return false;
        LocalFileSystem fs = _session.LocalFs;
        List<FileSystemEntryViewModel> entries = [];
        foreach (string path in args.Skip(1))
        {
            try
            {
                if (Directory.Exists(path))
                    entries.Add(new FileSystemEntryViewModel(fs, new DirectoryEntryInfo(new DirectoryInfo(path))));
                else if (File.Exists(path))
                    entries.Add(new FileSystemEntryViewModel(fs, new FileEntryInfo(new FileInfo(path))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // left out
            }
        }
        if (entries.Count == 0)
        {
            Console.Error.WriteLine("winnuxexplorer: nothing to show: " + string.Join(" ", args.Skip(1)));
            return false;
        }
        IResult result = args[0] == SheetArgs.OpenWith
            ? entries[0].IsDirectory
                ? SimpleResult.Error("Open with is for files")
                : fs.FileProperties.ShowOpenAsDialog(entries[0].FileSystemEntry)
            : entries.Count == 1
                ? fs.FileProperties.ShowFileProperties(entries[0])
                : fs.FileProperties.ShowMultipleProperties(entries);
        if (!result.IsOk)
            Console.Error.WriteLine("winnuxexplorer: " + string.Join("; ", result.Errors));
        return result.IsOk;
    }

    private TopLevel? ActiveWindow() =>
        _windows.FirstOrDefault(w => w.IsActive) ?? _windows.FirstOrDefault();

    /// <summary>
    /// Opens a new window at <paramref name="initialDir"/> (or the configured start folder): in
    /// this process, or as a new process when "Launch folder windows in a separate process" is on.
    /// </summary>
    public void OpenWindow(string? initialDir)
    {
        if (FileSurferSettings.LaunchWindowsInSeparateProcess && TryLaunchProcess(initialDir))
            return;

        OpenWindowInProcess(initialDir).Show();
    }

    private MainWindow OpenWindowInProcess(string? initialDir)
    {
        AppSession session = _session ?? throw new InvalidOperationException("No session.");

        MainWindow window = TakeSpareWindow() ?? new MainWindow();
        StartupTrace.Mark("MainWindow constructed");
        AvaloniaDialogService dialogService = new(window) { IconProvider = session.LocalFs.IconProvider };
        window.DataContext = new MainWindowViewModel(
            initialDir ?? FileSurferSettings.OpenIn,
            session,
            dialogService,
            SetTheme
        )
        {
            SftpFsFactory = new SftpFileSystemFactory(dialogService),
            ClipboardManager = session.ClipboardManager,
            OpenNewWindow = OpenWindow,
        };

        _windows.Add(window);
        window.Opened += (_, _) => PrepareSpareWindow();
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            if (_windows.Count == 0)
                OnLastWindowClosed();
        };
        return window;
    }

    private bool TryLaunchProcess(string? initialDir)
    {
        if (Environment.ProcessPath is not { } exe)
            return false;

        try
        {
            // Settings changes made in this process (Quick Access, SFTP...) must be on disk before
            // the new process reads them.
            _session?.StoreInSettings();
            FileSurferSettings.SaveSettings();

            ProcessStartInfo psi = new(exe) { UseShellExecute = false };
            if (!string.IsNullOrEmpty(initialDir))
                psi.ArgumentList.Add(initialDir);
            using Process? process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void OnExit()
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        _session?.Dispose();
        _session = null;
        FileSurferSettings.SaveSettings();
    }

    // System maps to ThemeVariant.Default, which follows the platform's light/dark setting (the
    // freedesktop color-scheme portal on Linux, the app theme on Windows) and its changes.
    private void SetTheme(AppTheme theme) =>
        RequestedThemeVariant = theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
}
