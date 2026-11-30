using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Drive Tools › Manage on Linux: opens the installed disk utilities on the drive. Optimize and
/// Format go to GNOME Disks (on the drive's block device; Format opens its Format Volume
/// dialog) or KDE Partition Manager; Cleanup goes to a disk usage analyzer (Disk Usage
/// Analyzer, Filelight, QDirStat) on the drive's folder.
/// </summary>
public sealed class LinuxDriveTools(Func<string, string?>? findProgram = null, Func<string, string?>? deviceOf = null)
    : IDriveTools
{
    private readonly Func<string, string?> _find = findProgram ?? FindInPath;
    private readonly Func<string, string?> _deviceOf = deviceOf ?? DeviceOfMountPoint;

    private static readonly string[] DiskUtilities = ["gnome-disks", "partitionmanager"];
    private static readonly string[] UsageAnalyzers = ["baobab", "filelight", "qdirstat"];

    public bool CanOptimize => FirstInstalled(DiskUtilities) is not null;

    public bool CanCleanup => FirstInstalled(UsageAnalyzers) is not null;

    public bool CanFormat => FirstInstalled(DiskUtilities) is not null;

    public IResult Optimize(string drive, nint owner) => Run(DiskCommand(drive, format: false));

    public IResult Cleanup(string drive, nint owner) => Run(CleanupCommand(drive));

    public IResult Format(string drive, nint owner) => Run(DiskCommand(drive, format: true));

    /// <summary>
    /// The disk utility command for a drive; null when none is installed.
    /// </summary>
    public (string Program, List<string> Args)? DiskCommand(string drive, bool format)
    {
        if (FirstInstalled(DiskUtilities) is not { } tool)
            return null;
        List<string> args = [];
        if (Path.GetFileName(tool) == "gnome-disks" && _deviceOf(drive) is { } device)
        {
            args.Add("--block-device");
            args.Add(device);
            if (format)
                args.Add("--format-device");
        }
        return (tool, args);
    }

    /// <summary>
    /// The usage analyzer command for a drive; null when none is installed.
    /// </summary>
    public (string Program, List<string> Args)? CleanupCommand(string drive) =>
        FirstInstalled(UsageAnalyzers) is { } tool ? (tool, [drive]) : null;

    private string? FirstInstalled(IEnumerable<string> programs) =>
        programs.Select(_find).FirstOrDefault(p => p is not null);

    private static IResult Run((string Program, List<string> Args)? command)
    {
        if (command is not { } c)
            return SimpleResult.Error("No disk utility is installed (for example GNOME Disks or Disk Usage Analyzer).");
        try
        {
            ProcessStartInfo psi = new(c.Program) { UseShellExecute = false };
            foreach (string arg in c.Args)
                psi.ArgumentList.Add(arg);
            Process.Start(psi)?.Dispose();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private static string? FindInPath(string program)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':'))
        {
            if (dir.Length == 0)
                continue;
            string path = Path.Combine(dir, program);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static string? DeviceOfMountPoint(string mountPoint)
    {
        try
        {
            return DeviceFromMountInfo(File.ReadAllText("/proc/self/mountinfo"), mountPoint);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finds the /dev block device mounted at <paramref name="mountPoint"/> in /proc/self/mountinfo.
    /// </summary>
    public static string? DeviceFromMountInfo(string mountInfo, string mountPoint)
    {
        string target = mountPoint.Length > 1 ? mountPoint.TrimEnd('/') : mountPoint;
        string? found = null;
        foreach (string line in mountInfo.Split('\n'))
        {
            // id parent major:minor root mountpoint options [optional...] - fstype source superoptions
            string[] fields = line.Split(' ');
            int dash = Array.IndexOf(fields, "-");
            if (fields.Length < 5 || dash < 0 || dash + 2 >= fields.Length)
                continue;
            if (Unescape(fields[4]) != target)
                continue;
            string source = Unescape(fields[dash + 2]);
            if (source.StartsWith("/dev/", StringComparison.Ordinal))
                found = source; // the last mount at a point is the visible one
        }
        return found;
    }

    // mountinfo escapes space, tab, newline and backslash as octal (\040...).
    private static string Unescape(string field) =>
        System.Text.RegularExpressions.Regex.Replace(field, @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
}
