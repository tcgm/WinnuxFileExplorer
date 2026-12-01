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

            string? initialDir = StartupArgs.ResolveInitialDirectory(
                desktop.Args,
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

            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            desktop.Exit += (_, _) => OnExit();
            // Restore previous tabs at startup (only when no folder was asked for).
            List<string> restoredTabs = initialDir is null && FileSurferSettings.ShowTabs && FileSurferSettings.RestoreTabs
                ? FileSurferSettings.OpenTabs
                : [];
            int restoredActive = Math.Clamp(FileSurferSettings.ActiveTab, 0, Math.Max(0, restoredTabs.Count - 1));
            if (restoredTabs.Count > 0)
                initialDir = restoredTabs[restoredActive];
            desktop.MainWindow = OpenWindowInProcess(initialDir);
            if (restoredTabs.Count > 1 && desktop.MainWindow.DataContext is MainWindowViewModel startVm)
                startVm.RestoreTabs(restoredTabs, restoredActive);
            StartupTrace.Mark("main window and view model created");
            Bootstrap.StartDesktopIntegration(this);
            StartupTrace.Mark("desktop integration started");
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
    /// Call from <c>Main</c> before starting Avalonia. If an instance is already running (and
    /// windows don't use separate processes), passes <paramref name="args"/> to it, which opens a
    /// window, and returns <see langword="true"/>: this process should then exit.
    /// </summary>
    public static bool HandOffToRunningInstance(string[] args)
    {
        if (Bootstrap is null)
            throw new InvalidOperationException("Platform bootstrap is not initialized.");

        InitializeSettings(Bootstrap);
        StartupTrace.Mark("settings loaded");
        if (FileSurferSettings.LaunchWindowsInSeparateProcess)
            return false;

        using SingleInstance instance = new(SingleInstance.DefaultPipeName);
        bool handedOff = instance.TrySendToRunning(args);
        StartupTrace.Mark("checked for a running instance");
        return handedOff;
    }

    private void OpenWindowFromArgs(string[] args)
    {
        if (_session is null)
            return;

        MainWindow window = OpenWindowInProcess(
            StartupArgs.ResolveInitialDirectory(args, Directory.Exists, File.Exists)
        );
        window.Show();
        window.Activate();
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

        MainWindow window = new();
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
        window.Closed += (_, _) => _windows.Remove(window);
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
