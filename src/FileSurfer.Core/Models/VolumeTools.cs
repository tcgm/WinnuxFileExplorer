using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// Decides whether two local paths are on the same volume, which is what Explorer uses to choose
/// between moving (same volume) and copying (different volume) on drag and drop.
/// </summary>
public static class VolumeTools
{
    /// <summary>
    /// Gets whether <paramref name="a"/> and <paramref name="b"/> are on the same volume.
    /// </summary>
    public static bool SameVolume(string a, string b) =>
        OperatingSystem.IsWindows()
            ? string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase)
            : string.Equals(
                MountPointOf(a, LinuxMountPoints()),
                MountPointOf(b, LinuxMountPoints()),
                StringComparison.Ordinal
            );

    /// <summary>
    /// Returns the longest mount point containing <paramref name="path"/> ("/" if none).
    /// </summary>
    public static string MountPointOf(string path, IEnumerable<string> mountPoints)
    {
        string best = "/";
        foreach (string mount in mountPoints)
        {
            string prefix = mount.EndsWith('/') ? mount : mount + "/";
            if ((path == mount || path.StartsWith(prefix, StringComparison.Ordinal)) && mount.Length > best.Length)
                best = mount;
        }
        return best;
    }

    private static IReadOnlyList<string> LinuxMountPoints()
    {
        try
        {
            return File.ReadAllLines("/proc/self/mounts")
                .Select(line => line.Split(' '))
                .Where(fields => fields.Length > 1)
                .Select(fields => fields[1].Replace("\\040", " ", StringComparison.Ordinal))
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
