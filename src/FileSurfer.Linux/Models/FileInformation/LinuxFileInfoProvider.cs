using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// Provides Linux-specific file system metadata such as drives, folders, and hidden-state checks.
/// </summary>
public class LinuxFileInfoProvider : LocalFileInfoProvider
{
    // Extension -> MIME type (globs) and MIME type -> description (shared-mime-info), loaded
    // on first use.
    private static readonly Lazy<Dictionary<string, string>> ExtensionToMime = new(() =>
    {
        try
        {
            using StreamReader reader = File.OpenText(GlobsParser.GlobsPath);
            return GlobsParser.Parse(reader);
        }
        catch (Exception)
        {
            return new Dictionary<string, string>();
        }
    });

    private static readonly Lazy<MimeDescriptions> Descriptions = new(MimeDescriptions.ForSystem);

    /// <summary>
    /// "PNG image", "PDF document"... from shared-mime-info, in the user's language.
    /// </summary>
    public override string? GetTypeName(string extension)
    {
        string ext = extension.TrimStart('.');
        if (ext.Length == 0)
            return null;

        Dictionary<string, string> map = ExtensionToMime.Value;
        if (!map.TryGetValue(ext, out string? mimeIcon) && !map.TryGetValue(ext.ToLowerInvariant(), out mimeIcon))
            return null;

        // GlobsParser stores icon-style names ("image-png"); the media type never contains '-'.
        int dash = mimeIcon.IndexOf('-');
        return dash > 0 ? Descriptions.Value.Describe($"{mimeIcon[..dash]}/{mimeIcon[(dash + 1)..]}") : null;
    }

    private const string RootDir = "/";
    private readonly IShellHandler _shellHandler;

    /// <summary>
    /// Creates a Linux file info provider that queries shell tools for platform data.
    /// </summary>
    public LinuxFileInfoProvider(IShellHandler shellHandler) => _shellHandler = shellHandler;

    [SuppressMessage("ReSharper", "ClassNeverInstantiated.Local")]
    private sealed record LsblkEntry(
        string? Label,
        string? MountPoint,
        long Size,
        string? Type,
        List<LsblkEntry>? Children
    );

    private sealed record LsblkOutput(List<LsblkEntry> BlockDevices);

    // Block device types that can carry a user-visible filesystem. Excludes "loop" (snap and
    // squashfs images) and anything else lsblk may report.
    private static readonly HashSet<string> VolumeTypes =
    [
        "part",
        "disk",
        "crypt",
        "lvm",
        "rom",
        "md",
        "raid0",
        "raid1",
        "raid5",
        "raid6",
        "raid10",
    ];

    // Mounts that are part of the OS plumbing rather than places users browse.
    private static readonly string[] HiddenMountPrefixes = ["/boot", "/efi"];

    public override IEnumerable<DriveEntryInfo> GetNetworkLocations() => GvfsMounts.List(GvfsMounts.Directory());

    private FileSystemWatcher? _gvfsWatcher;
    private event Action? NetworkLocationsChanged;

    // GVfs adds and removes a directory per mount. The provider is shared by every window, so
    // each window's callback is kept.
    public override void WatchNetworkLocations(Action onChange)
    {
        NetworkLocationsChanged += onChange;
        if (_gvfsWatcher is not null || GvfsMounts.Directory() is not { } dir)
            return;
        try
        {
            _gvfsWatcher = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.DirectoryName };
            _gvfsWatcher.Created += (_, _) => NetworkLocationsChanged?.Invoke();
            _gvfsWatcher.Deleted += (_, _) => NetworkLocationsChanged?.Invoke();
            _gvfsWatcher.EnableRaisingEvents = true;
        }
        catch (Exception)
        {
            _gvfsWatcher = null; // no live updates; the list still refreshes with the drives
        }
    }

    public override void UnwatchNetworkLocations(Action onChange) => NetworkLocationsChanged -= onChange;

    public override DriveEntryInfo[] GetDrives()
    {
        DriveEntryInfo[] defaultList = [new(RootDir, "File System")];
        ValueResult<string> result = _shellHandler.ExecuteCommand(
            "lsblk",
            "-Jnbpo",
            "LABEL,MOUNTPOINT,SIZE,TYPE"
        );
        if (!result.IsOk || string.IsNullOrEmpty(result.Value))
            return defaultList;

        // A mount point can be a single file (e.g. a container's bind-mounted /etc/hosts); only
        // directories are browsable drives.
        DriveEntryInfo[] drives = ParseLsblkDrives(result.Value)
            .Where(d => Directory.Exists(d.PathToEntry))
            .ToArray();
        return drives.Length > 0 ? drives : defaultList;
    }

    /// <summary>
    /// Extracts the mounted, user-visible volumes from <c>lsblk -J</c> output.
    /// </summary>
    /// <param name="lsblkJson">
    /// JSON from <c>lsblk -Jnbpo LABEL,MOUNTPOINT,SIZE,TYPE</c>. Partitions are nested in each
    /// disk's <c>children</c> array, and LUKS or LVM volumes nest one level deeper.
    /// </param>
    /// <returns>
    /// One entry per mounted filesystem, root first; empty when the JSON can't be parsed.
    /// </returns>
    public static DriveEntryInfo[] ParseLsblkDrives(string lsblkJson)
    {
        LsblkOutput? output;
        try
        {
            output = JsonSerializer.Deserialize<LsblkOutput>(lsblkJson, LsblkJsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return [];
        }
        if (output?.BlockDevices is null)
            return [];

        List<DriveEntryInfo> drives = new();
        HashSet<string> seenMounts = new(StringComparer.Ordinal);
        Stack<LsblkEntry> pending = new(output.BlockDevices);
        while (pending.Count > 0)
        {
            LsblkEntry entry = pending.Pop();
            if (entry.Children is not null)
                foreach (LsblkEntry child in entry.Children)
                    pending.Push(child);

            if (
                entry is not { MountPoint: { } mount, Size: > 0, Type: { } type }
                || !VolumeTypes.Contains(type)
                || !mount.StartsWith('/') // "[SWAP]" and other pseudo mount points
                || IsHiddenMount(mount)
                || !seenMounts.Add(mount)
            )
                continue;

            drives.Add(new DriveEntryInfo(mount, VolumeName(entry.Label, mount)));
        }

        drives.Sort(
            (a, b) =>
                a.PathToEntry == RootDir ? -1
                : b.PathToEntry == RootDir ? 1
                : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)
        );
        return drives.ToArray();
    }

    private static readonly JsonSerializerOptions LsblkJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static bool IsHiddenMount(string mount)
    {
        foreach (string prefix in HiddenMountPrefixes)
            if (mount == prefix || mount.StartsWith(prefix + "/", StringComparison.Ordinal))
                return true;

        return false;
    }

    private static string VolumeName(string? label, string mount)
    {
        if (!string.IsNullOrWhiteSpace(label))
            return label;

        return mount == RootDir ? "File System" : Path.GetFileName(mount.TrimEnd('/'));
    }

    public override IEnumerable<string> GetRecentFiles() => RecentlyUsed.Read();

    public override IEnumerable<string> GetSpecialFolders()
    {
        (Environment.SpecialFolder, string)[] folders =
        [
            (Environment.SpecialFolder.UserProfile, string.Empty),
            (Environment.SpecialFolder.UserProfile, "Downloads"),
            (Environment.SpecialFolder.MyDocuments, string.Empty),
            (Environment.SpecialFolder.MyPictures, string.Empty),
            (Environment.SpecialFolder.Desktop, string.Empty),
            (Environment.SpecialFolder.MyMusic, string.Empty),
            (Environment.SpecialFolder.MyVideos, string.Empty),
            (Environment.SpecialFolder.Templates, string.Empty),
        ];
        foreach ((Environment.SpecialFolder folder, string suffix) in folders)
        {
            string folderPath;
            try
            {
                // Downloads has no SpecialFolder; it may also have been moved or renamed.
                folderPath = suffix == "Downloads"
                    ? KnownFolders.Downloads
                    : Path.Combine(Environment.GetFolderPath(folder), suffix);
            }
            catch
            {
                continue;
            }
            if (Directory.Exists(folderPath))
                yield return folderPath;
        }
    }

    public override bool IsHidden(string path, bool isDirectory)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        int i = path.Length - 1;
        while (i >= 0 && path[i] == LocalPathTools.DirSeparator)
            i--;

        for (; i >= 0; i--)
            if (path[i] == LocalPathTools.DirSeparator)
                break;

        if (path[i + 1] == '.')
            return true;

        // Listed in the folder's .hidden file (Hide selected items, GNOME, KDE...).
        string name = path[(i + 1)..].TrimEnd(LocalPathTools.DirSeparator);
        string dir = i <= 0 ? "/" : path[..i];
        return Services.Shell.DotHiddenFile.IsListed(dir, name);
    }

    public override string GetRoot() => RootDir;

    public override bool IsLinkedToDirectory(string linkPath, out string directory)
    {
        directory = null!;
        FileInfo fileInfo = new(linkPath);
        if (
            fileInfo.LinkTarget is null
            || fileInfo.ResolveLinkTarget(true) is not { } linkTarget
            || !linkTarget.Attributes.HasFlag(FileAttributes.Directory)
        )
            return false;

        directory = linkTarget.FullName;
        return true;
    }
}
