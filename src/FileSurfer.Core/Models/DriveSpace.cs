using System;
using System.Globalization;

namespace FileSurfer.Core.Models;

/// <summary>
/// What a drive's Properties page shows: Explorer's Type, File system, Used space, Free space
/// and Capacity, plus the pie.
/// </summary>
/// <param name="Type">"Local Disk", "Removable Disk", "Network location"...</param>
/// <param name="FileSystem">"ext4", "NTFS"...</param>
/// <param name="Capacity">Total size in bytes.</param>
/// <param name="Free">Free bytes.</param>
public sealed record DriveSpace(string Type, string FileSystem, long Capacity, long Free)
{
    public long Used => Math.Max(0, Capacity - Free);

    /// <summary>
    /// Gets the used share of the capacity, 0 to 1.
    /// </summary>
    public double UsedFraction => Capacity > 0 ? Math.Clamp((double)Used / Capacity, 0, 1) : 0;

    /// <summary>
    /// Path data of the pie's used slice in a <paramref name="size"/>-wide box, starting at
    /// 12 o'clock and going clockwise; empty when nothing (or everything) is used.
    /// </summary>
    public string UsedSlice(double size)
    {
        double f = UsedFraction;
        double r = size / 2;
        if (f <= 0)
            return string.Empty;
        if (f >= 0.9999)
            return Invariant($"M {r},0 A {r},{r} 0 1,1 {r},{size} A {r},{r} 0 1,1 {r},0 Z");

        double angle = f * 2 * Math.PI;
        double x = r + r * Math.Sin(angle);
        double y = r - r * Math.Cos(angle);
        int large = f > 0.5 ? 1 : 0;
        return Invariant($"M {r},{r} L {r},0 A {r},{r} 0 {large},1 {x:0.###},{y:0.###} Z");
    }

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
