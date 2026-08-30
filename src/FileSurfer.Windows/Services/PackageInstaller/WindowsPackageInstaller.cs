using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.PackageInstaller;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace FileSurfer.Windows.Services.PackageInstaller;

/// <summary>
/// Installs Linux archive packages (.tar, .tar.gz, .tar.bz2, .tar.xz, etc.) on Windows by
/// extracting contents to <c>%LOCALAPPDATA%\Programs\&lt;appname&gt;\</c> and creating
/// Start Menu and Desktop shortcuts.
/// </summary>
public class WindowsPackageInstaller : IPackageInstaller
{
    private static readonly IReadOnlyList<string> InstallableExtensions =
    [
        ".tar.gz",
        ".tar.bz2",
        ".tar.xz",
        ".tar.zst",
        ".tgz",
        ".tbz2",
        ".txz",
        ".tar",
    ];

    private static readonly ExtractionOptions ExtractionOptions = new()
    {
        ExtractFullPath = true,
        Overwrite = true,
    };

    public bool IsInstallable(string archivePath)
    {
        string lower = archivePath.ToLowerInvariant();
        return InstallableExtensions.Any(ext => lower.EndsWith(ext, StringComparison.Ordinal));
    }

    public async Task<IResult> InstallAsync(
        string archivePath,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        string appName = GetAppName(archivePath);
        string localAppData =
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string installDir = Path.Combine(localAppData, "Programs", appName);
        string tempDir = Path.Combine(Path.GetTempPath(), $"filesurfer-install-{Guid.NewGuid():N}");

        try
        {
            reporter.Report(0.0);
            reporter.ReportIndeterminate($"Extracting \"{Path.GetFileName(archivePath)}\"...");

            IResult extractResult = await ExtractToTempAsync(archivePath, tempDir, reporter, ct);
            if (!extractResult.IsOk)
                return extractResult;

            reporter.ReportIndeterminate($"Installing to {installDir}...");

            string sourceDir = FindSourceDir(tempDir);

            if (Directory.Exists(installDir))
                Directory.Delete(installDir, recursive: true);

            Directory.CreateDirectory(Path.GetDirectoryName(installDir)!);
            Directory.Move(sourceDir, installDir);

            reporter.ReportIndeterminate("Locating executable...");
            string? executablePath = FindExecutable(installDir, appName);
            if (executablePath is null)
                return SimpleResult.Error(
                    $"No executable found in \"{appName}\". Files were installed to {installDir}."
                );

            reporter.ReportIndeterminate("Creating Start Menu shortcut...");
            string startMenuPrograms = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                "Programs"
            );
            Directory.CreateDirectory(startMenuPrograms);
            CreateShortcut(
                Path.Combine(startMenuPrograms, $"{appName}.lnk"),
                executablePath,
                installDir
            );

            reporter.ReportIndeterminate("Creating Desktop shortcut...");
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (!string.IsNullOrEmpty(desktopDir) && Directory.Exists(desktopDir))
                CreateShortcut(
                    Path.Combine(desktopDir, $"{appName}.lnk"),
                    executablePath,
                    installDir
                );

            reporter.Report(1.0);
            return SimpleResult.Ok();
        }
        catch (OperationCanceledException)
        {
            return SimpleResult.Error("Installation was cancelled.");
        }
        catch (Exception ex)
        {
            return SimpleResult.Error($"Installation failed: {ex.Message}");
        }
        finally
        {
            TryCleanup(tempDir);
        }
    }

    private static async Task<IResult> ExtractToTempAsync(
        string archivePath,
        string tempDir,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        try
        {
            Directory.CreateDirectory(tempDir);
            await using Stream stream = File.OpenRead(archivePath);
            await using IAsyncReader reader = await ReaderFactory.OpenAsyncReader(
                stream,
                new ReaderOptions(),
                ct
            );

            while (await reader.MoveToNextEntryAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (reader.Entry.Key is string key)
                    reporter.ReportIndeterminate($"Extracting: {Path.GetFileName(key)}");

                await reader.WriteEntryToDirectoryAsync(tempDir, ExtractionOptions, ct);
            }
            return SimpleResult.Ok();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return SimpleResult.Error($"Extraction failed: {ex.Message}");
        }
    }

    private static string FindSourceDir(string tempDir)
    {
        string[] entries = Directory.GetFileSystemEntries(tempDir);
        if (entries.Length == 1 && Directory.Exists(entries[0]))
            return entries[0];

        return tempDir;
    }

    private static string GetAppName(string archivePath)
    {
        string name = Path.GetFileName(archivePath);
        foreach (string ext in InstallableExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^ext.Length];
                break;
            }
        }
        return name.Trim('-', '_', '.');
    }

    private static string? FindExecutable(string installDir, string appName)
    {
        // 1. .exe matching the app name (case-insensitive)
        string exactExe = Path.Combine(installDir, appName + ".exe");
        if (File.Exists(exactExe))
            return exactExe;

        // 2. Any .exe at the top level
        string? topLevelExe = Directory
            .EnumerateFiles(installDir, "*.exe")
            .FirstOrDefault();
        if (topLevelExe is not null)
            return topLevelExe;

        // 3. Largest .exe anywhere in the tree (heuristic for nested installer output)
        string? largestExe = Directory
            .EnumerateFiles(installDir, "*.exe", SearchOption.AllDirectories)
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();

        return largestExe;
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir)
    {
        try
        {
            dynamic wshShell = Activator.CreateInstance(
                Type.GetTypeFromProgID("WScript.Shell")!
            )!;
            dynamic shortcut = wshShell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDir;
            shortcut.Save();
        }
        catch
        {
            // Non-fatal — shortcut creation failure should not abort the install
        }
    }

    private static void TryCleanup(string tempDir)
    {
        try
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
        catch
        {
            // Non-fatal cleanup failure
        }
    }
}
