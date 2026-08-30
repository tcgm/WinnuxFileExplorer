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

namespace FileSurfer.Linux.Services.PackageInstaller;

/// <summary>
/// Installs Linux archive packages (.tar, .tar.gz, .tar.bz2, .tar.xz, etc.) into
/// <c>~/.local/share/&lt;appname&gt;/</c> and registers a .desktop entry for Start Menu
/// and Desktop shortcut integration.
/// </summary>
public class LinuxPackageInstaller : IPackageInstaller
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
        string installDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            appName
        );
        string tempDir = Path.Combine(Path.GetTempPath(), $"filesurfer-install-{Guid.NewGuid():N}");

        try
        {
            reporter.Report(0.0);
            reporter.ReportIndeterminate($"Extracting \"{Path.GetFileName(archivePath)}\"...");

            IResult extractResult = await ExtractToTempAsync(archivePath, tempDir, reporter, ct);
            if (!extractResult.IsOk)
                return extractResult;

            reporter.ReportIndeterminate($"Installing to {installDir}...");

            // Find the root of the extracted content (may be inside a subdirectory)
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

            // Ensure the executable bit is set
            SetExecutable(executablePath);

            reporter.ReportIndeterminate("Creating desktop entry...");
            string desktopEntry = FindOrCreateDesktopEntry(
                installDir,
                appName,
                executablePath
            );

            string applicationsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "applications"
            );
            Directory.CreateDirectory(applicationsDir);

            string menuEntryPath = Path.Combine(applicationsDir, $"{appName}.desktop");
            await File.WriteAllTextAsync(menuEntryPath, desktopEntry, ct);

            reporter.ReportIndeterminate("Creating desktop shortcut...");
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (!string.IsNullOrEmpty(desktopDir) && Directory.Exists(desktopDir))
            {
                string shortcutPath = Path.Combine(desktopDir, $"{appName}.desktop");
                await File.WriteAllTextAsync(shortcutPath, desktopEntry, ct);
                SetExecutable(shortcutPath);
            }

            // Notify the desktop environment
            TryUpdateDesktopDatabase(applicationsDir);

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

    // If the archive unpacks to a single top-level folder, use that as the source.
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
        // Strip version suffixes like -1.2.3 or _1.2.3 if present
        return name.Trim('-', '_', '.');
    }

    private static string? FindExecutable(string installDir, string appName)
    {
        // 1. File named exactly like the app with no extension
        string exactMatch = Path.Combine(installDir, appName);
        if (File.Exists(exactMatch) && IsExecutable(exactMatch))
            return exactMatch;

        // 2. Any file with no extension that is executable, preferring shallow paths
        IEnumerable<string> allFiles = Directory.EnumerateFiles(
            installDir,
            "*",
            SearchOption.AllDirectories
        );
        List<string> candidates = allFiles
            .Where(f => string.IsNullOrEmpty(Path.GetExtension(f)) && IsExecutable(f))
            .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar))
            .ToList();

        if (candidates.Count > 0)
            return candidates[0];

        // 3. .sh files in the root
        string? shScript = Directory
            .EnumerateFiles(installDir, "*.sh")
            .FirstOrDefault();
        if (shScript is not null)
            return shScript;

        return null;
    }

    private static bool IsExecutable(string filePath)
    {
        try
        {
            // On Linux, check if any execute bit is set via UnixFileMode
            UnixFileMode mode = File.GetUnixFileMode(filePath);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static void SetExecutable(string filePath)
    {
        try
        {
            UnixFileMode current = File.GetUnixFileMode(filePath);
            File.SetUnixFileMode(
                filePath,
                current | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute
            );
        }
        catch
        {
            // Non-fatal — best-effort
        }
    }

    private static string FindOrCreateDesktopEntry(
        string installDir,
        string appName,
        string executablePath
    )
    {
        // Look for an existing .desktop file bundled inside the archive
        string? existing = Directory
            .EnumerateFiles(installDir, "*.desktop", SearchOption.AllDirectories)
            .FirstOrDefault();

        if (existing is not null)
        {
            string content = File.ReadAllText(existing);
            // Patch the Exec= line to point to the actual installed path
            content = PatchDesktopExecLine(content, executablePath);
            return content;
        }

        // Generate a minimal .desktop file
        string displayName = ToDisplayName(appName);
        return $"""
            [Desktop Entry]
            Version=1.0
            Type=Application
            Name={displayName}
            Exec={executablePath}
            Path={installDir}
            Terminal=false
            Categories=Application;
            """;
    }

    private static string PatchDesktopExecLine(string content, string executablePath)
    {
        System.Text.StringBuilder sb = new();
        foreach (string line in content.Split('\n'))
        {
            if (line.TrimStart().StartsWith("Exec=", StringComparison.Ordinal))
                sb.AppendLine($"Exec={executablePath}");
            else
                sb.AppendLine(line);
        }
        return sb.ToString();
    }

    private static string ToDisplayName(string appName)
    {
        if (string.IsNullOrEmpty(appName))
            return appName;

        // Convert kebab-case / snake_case to Title Case
        return string.Join(
            " ",
            appName.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
                   .Select(part => char.ToUpperInvariant(part[0]) + part[1..])
        );
    }

    private static void TryUpdateDesktopDatabase(string applicationsDir)
    {
        try
        {
            using System.Diagnostics.Process process = new();
            process.StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "update-desktop-database",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            process.StartInfo.ArgumentList.Add(applicationsDir);
            process.Start();
            process.WaitForExit();
        }
        catch
        {
            // update-desktop-database may not be installed — non-fatal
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
