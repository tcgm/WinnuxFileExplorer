using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.VersionControl;
using FileSurfer.Linux.Models.FileInformation;
using FileSurfer.Linux.Services.FileOperations;
using FileSurfer.Linux.Services.PackageInstaller;
using FileSurfer.Linux.Services.Shell;
using ReactiveUI.Avalonia;

namespace FileSurfer.Linux;

/// <summary>
/// Starts the Linux Avalonia application and configures the app builder.
/// </summary>
internal static class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        StartupTrace.Mark("Main");
        // Handing the launch to a running copy needs neither the settings nor Avalonia.
        if (BackgroundInstance.HandOffIfRunning(args))
            return;
        StartupTrace.Mark("no running instance");
        App.Bootstrap = new LinuxPlatformBootstrap();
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
/// Wires Linux-specific services and dependencies into the main application view model.
/// </summary>
public class LinuxPlatformBootstrap : IPlatformBootstrap
{
    private static FileManager1Service? _fileManager1;

    public void StartDesktopIntegration(IFileManagerHost host) =>
        _fileManager1 ??= FileManager1Service.StartIfDefault(
            host,
            () => DesktopAppDatabase.LoadFromSystem().DefaultFor("inode/directory")?.Id
        );

    private static readonly LinuxShellHandler LinuxShellHandler = new();

    private static LinuxIconProvider GetIconProvider()
    {
        Dictionary<string, string> extToMime;
        try
        {
            using StreamReader reader = File.OpenText(GlobsParser.GlobsPath);
            extToMime = GlobsParser.Parse(reader);
        }
        catch
        {
            // Parsing failed, continuing without _extToMime
            extToMime = new Dictionary<string, string>();
        }

        return new LinuxIconProvider(
            LinuxShellHandler,
            IconPathResolver.GetSearchPaths(LinuxShellHandler),
            extToMime
        );
    }

    public LocalFileSystem CreateLocalFileSystem()
    {
        LinuxFileInfoProvider fileInfoProvider = new(LinuxShellHandler);
        LinuxFileIoHandler fileIoHandler = new();
        LocalFileSystem localFileSystem = new()
        {
            LocalFileInfoProvider = fileInfoProvider,
            IconProvider = GetIconProvider(),
            ArchiveManager = new LocalArchiveManager(fileInfoProvider, fileIoHandler),
            FileIoHandler = fileIoHandler,
            BinInteraction = new LinuxBinInteraction(LinuxShellHandler),
            FileProperties = new LinuxFileProperties(new LinuxPropertiesVmFactory()),
            LocalShellHandler = LinuxShellHandler,
            GitIntegration = new LocalGitIntegration(LinuxShellHandler),
            PackageInstaller = new LinuxPackageInstaller(),
            VolumeManager = new UDisks2VolumeManager(),
            // .NET resolves XDG_TEMPLATES_DIR (user-dirs.dirs) for SpecialFolder.Templates.
            TemplateProvider = new FolderTemplateProvider(() =>
                Environment.GetFolderPath(Environment.SpecialFolder.Templates)
            ),
            Elevation = new PkexecElevation() is { IsAvailable: true } pkexec ? pkexec : null,
            NetworkMounter = new GioMounter(),
            NetworkBrowser = new GioNetworkBrowser(),
            SearchIndex = new LocateSearchIndex(),
            DriveTools = new LinuxDriveTools(),
            HiddenItems = new DotHiddenFile(),
        };
        return localFileSystem;
    }

    public IDefaultSettingsProvider GetDefaultSettingsProvider() =>
        new LinuxDefaultSettingsProvider();

    // Inside the Flatpak sandbox the host's autostart folder is written by the Background portal.
    public FileSurfer.Core.Services.Shell.IAutostart? CreateAutostart() =>
        Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 } appId
            ? new PortalAutostart(appId)
            : new XdgAutostart();
}
