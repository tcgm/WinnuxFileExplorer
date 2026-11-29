using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Turns the udisks2 object tree (from <c>ObjectManager.GetManagedObjects</c>) into the volumes
/// shown in the navigation pane.
/// </summary>
/// <remarks>
/// Works on plain values (string, bool, ulong, byte[], lists) so it can be tested without D-Bus.
/// The rules follow what GNOME Files shows: every mounted filesystem except OS plumbing
/// (<c>/boot</c>, <c>/efi</c>) and anything udisks marks to ignore, plus unmounted filesystems
/// that aren't system volumes (USB sticks, SD cards, discs), which mount when opened.
/// </remarks>
public static class UDisks2Volumes
{
    public const string BlockInterface = "org.freedesktop.UDisks2.Block";
    public const string FilesystemInterface = "org.freedesktop.UDisks2.Filesystem";
    public const string DriveInterface = "org.freedesktop.UDisks2.Drive";

    private static readonly string[] HiddenMountPrefixes = ["/boot", "/efi"];

    /// <summary>
    /// The properties of one interface on one object.
    /// </summary>
    public sealed class Properties(Dictionary<string, object?> values)
    {
        private readonly Dictionary<string, object?> _values = values;

        public string String(string name) => _values.GetValueOrDefault(name) as string ?? string.Empty;

        public bool Bool(string name) => _values.GetValueOrDefault(name) is true;

        public ulong UInt64(string name) => _values.GetValueOrDefault(name) is ulong v ? v : 0;

        /// <summary>
        /// Reads a D-Bus <c>ay</c> byte string (NUL-terminated), e.g. a device path.
        /// </summary>
        public string ByteString(string name) =>
            _values.GetValueOrDefault(name) is byte[] bytes ? DecodeByteString(bytes) : string.Empty;

        /// <summary>
        /// Reads a D-Bus <c>aay</c> list of byte strings, e.g. <c>MountPoints</c>.
        /// </summary>
        public IReadOnlyList<string> ByteStrings(string name) =>
            _values.GetValueOrDefault(name) is IEnumerable<byte[]> list
                ? list.Select(DecodeByteString).Where(s => s.Length > 0).ToList()
                : [];
    }

    /// <summary>
    /// Decodes a NUL-terminated UTF-8 byte string.
    /// </summary>
    public static string DecodeByteString(byte[] bytes)
    {
        int end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    /// <summary>
    /// Selects and describes the user-visible volumes.
    /// </summary>
    /// <param name="objects">object path → interface name → properties.</param>
    public static List<VolumeInfo> Select(
        IReadOnlyDictionary<string, Dictionary<string, Properties>> objects
    )
    {
        List<VolumeInfo> volumes = new();
        foreach ((string path, Dictionary<string, Properties> interfaces) in objects)
        {
            if (
                !interfaces.TryGetValue(BlockInterface, out Properties? block)
                || !interfaces.ContainsKey(FilesystemInterface)
                || block.Bool("HintIgnore")
            )
                continue;

            Properties filesystem = interfaces[FilesystemInterface];
            string? mountPoint = filesystem.ByteStrings("MountPoints").FirstOrDefault();
            bool system = block.Bool("HintSystem");

            if (mountPoint is not null && IsHiddenMount(mountPoint))
                continue;
            if (mountPoint is null && system)
                continue; // e.g. an internal partition of another OS: mounting needs admin rights

            Properties? drive =
                objects.TryGetValue(block.String("Drive"), out var driveObject)
                && driveObject.TryGetValue(DriveInterface, out Properties? d)
                    ? d
                    : null;

            bool removable = drive is not null && (drive.Bool("Removable") || drive.Bool("MediaRemovable"));
            bool optical = drive?.Bool("Optical") ?? false;
            bool canEject = drive is not null && (drive.Bool("Ejectable") || drive.Bool("CanPowerOff"));
            ulong size = block.UInt64("Size");

            volumes.Add(
                new VolumeInfo(
                    path,
                    VolumeName(block, mountPoint, size),
                    mountPoint,
                    size,
                    CanUnmount: mountPoint is not null && !system,
                    CanEject: canEject && !system,
                    IsRemovable: removable,
                    IsOptical: optical
                )
            );
        }

        volumes.Sort(
            (a, b) =>
                a.MountPoint == "/" ? -1
                : b.MountPoint == "/" ? 1
                : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)
        );
        return volumes;
    }

    private static bool IsHiddenMount(string mount) =>
        HiddenMountPrefixes.Any(prefix =>
            mount == prefix || mount.StartsWith(prefix + "/", StringComparison.Ordinal)
        );

    private static string VolumeName(Properties block, string? mountPoint, ulong size)
    {
        foreach (string candidate in new[] { block.String("IdLabel"), block.String("HintName") })
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate;

        if (mountPoint == "/")
            return "File System";
        if (mountPoint is not null)
            return Path.GetFileName(mountPoint.TrimEnd('/'));

        return $"{FormatSize(size)} Volume"; // like GNOME/Explorer for unlabeled media
    }

    private static string FormatSize(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return value.ToString(value < 10 && unit > 0 ? "0.#" : "0", CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
