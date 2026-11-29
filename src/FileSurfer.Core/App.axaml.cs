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
}

/// <summary>
/// The App class serves as the entry point for the FileSurfer application, handling application-wide initialization and setup.
/// <para>
/// It configures global resources, themes, and the windows, ensuring that the application's settings and appearance are properly applied.
/// </para>
/// </summary>
public class App : Application
{
    public static IPlatformBootstrap? Bootstrap { get; set; }

    private readonly List<MainWindow> _windows = [];
    private AppSession? _session;

    /// <summary>
    /// Initializes the application by loading XAML resources.
    /// </summary>
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>
    /// Invokes <see cref="FileSurferSettings.Initialize"/>, creates the shared
    /// <see cref="AppSession"/> and opens the first window.
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (Bootstrap is null)
            throw new InvalidOperationException("Platform bootstrap is not initialized.");

        FileSurferSettings.Initialize(Bootstrap.GetDefaultSettingsProvider());
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? initialDir = StartupArgs.ResolveInitialDirectory(
                desktop.Args,
                Directory.Exists,
                File.Exists
            );

            LocalFileSystem localFs = Bootstrap.CreateLocalFileSystem();
            _session = new AppSession(
                localFs,
                new ClipboardManager(new AvaloniaClipboardProxy(ActiveWindow), localFs)
            );

            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            desktop.Exit += (_, _) => OnExit();
            desktop.MainWindow = OpenWindowInProcess(initialDir);
        }
        base.OnFrameworkInitializationCompleted();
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

        MainWindow window = new();
        AvaloniaDialogService dialogService = new(window);
        window.DataContext = new MainWindowViewModel(
            initialDir ?? FileSurferSettings.OpenIn,
            session,
            dialogService,
            SetDarkMode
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
        _session?.Dispose();
        _session = null;
        FileSurferSettings.SaveSettings();
    }

    private void SetDarkMode(bool darkMode) =>
        RequestedThemeVariant = darkMode ? ThemeVariant.Dark : ThemeVariant.Light;
}
