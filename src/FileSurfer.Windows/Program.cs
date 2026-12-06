using System;
using System.IO;
using Avalonia;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.VersionControl;
using FileSurfer.Windows.Models.FileInformation;
using FileSurfer.Windows.Services.FileOperations;
using FileSurfer.Windows.Services.PackageInstaller;
using FileSurfer.Windows.Services.Shell;
using ReactiveUI.Avalonia;

namespace FileSurfer.Windows;

/// <summary>
/// Application entry point for the Windows platform.
/// </summary>
internal static class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // The elevated helper (UAC "administrator permission" retry): one operation, then exit,
        // before anything else starts.
        if (args is [UacElevation.HelperFlag, var file, var hash])
        {
            Environment.Exit(UacElevation.RunHelper(file, hash));
            return;
        }

        StartupTrace.Mark("Main");
        // Handing the launch to a running copy needs neither the settings nor Avalonia.
        if (BackgroundInstance.HandOffIfRunning(args))
            return;
        StartupTrace.Mark("no running instance");
        App.Bootstrap = new WindowsPlatformBootstrap();
        if (App.HandOffToRunningInstance(args))
            return; // nothing to do (e.g. a login start with the setting off)

        StartupTrace.Mark("starting Avalonia");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    private static AppBuilder BuildAvaloniaApp() =>
        AppBuilder
            .Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .UseReactiveUI();
}

/// <summary>
/// Provides Windows-specific platform wiring for the application.
/// </summary>
public class WindowsPlatformBootstrap : IPlatformBootstrap
{
    public LocalFileSystem CreateLocalFileSystem()
    {
        WindowsFileInfoProvider fileInfoProvider = new();
        WindowsFileIoHandler fileIoHandler = new(fileInfoProvider);
        WindowsShellHandler shellHandler = new();

        LocalFileSystem localFileSystem = new()
        {
            LocalFileInfoProvider = fileInfoProvider,
            IconProvider = new WindowsIconProvider(),
            ArchiveManager = new LocalArchiveManager(fileInfoProvider, fileIoHandler),
            FileIoHandler = fileIoHandler,
            BinInteraction = new WindowsBinInteraction(),
            FileProperties = new WindowsFileProperties(),
            LocalShellHandler = shellHandler,
            GitIntegration = new LocalGitIntegration(shellHandler),
            PackageInstaller = new WindowsPackageInstaller(),
            TemplateProvider = new ShellNewTemplates(),
            Elevation = new UacElevation(),
            NetworkMounter = new WNetMounter(),
            NetworkBrowser = new WNetNetworkBrowser(),
            SearchIndex = new WindowsSearchIndex(),
            ShellPreviews = new ShellPreviews(),
            DriveTools = new WindowsDriveTools(),
            HiddenItems = new HiddenAttribute(),
            ShellMenuProvider = WindowsShellVerbs.ForThisPc(),
        };
        return localFileSystem;
    }

    public IDefaultSettingsProvider GetDefaultSettingsProvider() =>
        new WindowsDefaultSettingsProvider();

    public FileSurfer.Core.Services.Shell.IAutostart? CreateAutostart() => new RunKeyAutostart();
}
