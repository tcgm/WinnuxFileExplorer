using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.Services.VersionControl;

namespace FileSurfer.Core.Models;

/// <summary>
/// Explorer's "This PC": a virtual folder listing the user folders (Desktop, Documents,
/// Downloads...) and the mounted drives.
/// </summary>
/// <remarks>
/// It wraps the <see cref="LocalFileSystem"/> and reuses its services; only the file info
/// provider differs, serving the single virtual directory <see cref="RootPath"/> and delegating
/// every real path to the local provider. <see cref="IsLocal"/> is <see langword="false"/> so
/// commands that write into the current folder (paste, new folder...) are disabled while it is
/// shown.
/// </remarks>
public sealed class ThisPcFileSystem : IFileSystem
{
    /// <summary>
    /// The virtual path (and address bar text) of This PC.
    /// </summary>
    public const string RootPath = "This PC";

    private readonly LocalFileSystem _local;

    /// <summary>
    /// Creates This PC over <paramref name="local"/>.
    /// </summary>
    public ThisPcFileSystem(LocalFileSystem local)
    {
        _local = local;
        FileInfoProvider = new ThisPcInfoProvider(local);
    }

    /// <summary>
    /// Gets whether <paramref name="path"/> names This PC (as typed in the address bar).
    /// </summary>
    public static bool IsRootPath(string? path) =>
        string.Equals(path?.Trim(), RootPath, StringComparison.OrdinalIgnoreCase);

    public IFileInfoProvider FileInfoProvider { get; }
    public IIconProvider IconProvider => _local.IconProvider;
    public IArchiveManager ArchiveManager => _local.ArchiveManager;
    public IFileIoHandler FileIoHandler => _local.FileIoHandler;
    public IBinInteraction BinInteraction => _local.BinInteraction;
    public IFileProperties FileProperties => _local.FileProperties;
    public IShellHandler ShellHandler => _local.LocalShellHandler;
    public IGitIntegration GitIntegration => _local.GitIntegration;

    public bool IsReady() => true;

    /// <summary>
    /// Gets the drives listed by the last This PC listing, by path.
    /// </summary>
    public DriveEntryInfo? DriveAt(string path) =>
        ((ThisPcInfoProvider)FileInfoProvider).Drives.TryGetValue(path, out DriveEntryInfo? drive) ? drive : null;

    public bool IsLocal() => false;

    public string GetLabel() => "computer";

    // The local file system's services are owned (and disposed) by the AppSession.
    public void Dispose() { }

    private sealed class ThisPcInfoProvider(LocalFileSystem local) : IFileInfoProvider
    {
        private readonly ILocalFileInfoProvider _inner = local.LocalFileInfoProvider;

        public IPathTools PathTools => _inner.PathTools;

        public bool IsLinkedToDirectory(string linkPath, [NotNullWhen(true)] out string? directory) =>
            _inner.IsLinkedToDirectory(linkPath, out directory);

        public ValueResult<DirectoryContents> GetPathEntries(string path, bool includeHidden, bool includeOs) =>
            IsRootPath(path)
                ? ValueResult<DirectoryContents>.Ok(BuildContents(_inner.GetDrives()))
                : _inner.GetPathEntries(path, includeHidden, includeOs);

        public async Task<ValueResult<DirectoryContents>> GetPathEntriesAsync(
            string path,
            bool includeHidden,
            bool includeOs,
            CancellationToken ct
        )
        {
            if (!IsRootPath(path))
                return await _inner.GetPathEntriesAsync(path, includeHidden, includeOs, ct);

            DriveEntryInfo[] drives = local.VolumeManager is { } volumes
                && await volumes.GetVolumesAsync() is { } list
                    ? list.Where(v => v.IsMounted).Select(v => new DriveEntryInfo(v)).ToArray()
                    : await Task.Run(_inner.GetDrives, ct);

            return ValueResult<DirectoryContents>.Ok(await Task.Run(() => BuildContents(drives), ct));
        }

        public System.Collections.Concurrent.ConcurrentDictionary<string, DriveEntryInfo> Drives { get; } = new(StringComparer.Ordinal);

        // Folders first (Explorer's "Folders" group), then "Devices and drives".
        private DirectoryContents BuildContents(IEnumerable<DriveEntryInfo> drives)
        {
            List<DirectoryEntryInfo> dirs = new();
            HashSet<string> seen = new(StringComparer.Ordinal);

            // Explorer lists the user folders here, not the home folder itself.
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (string folder in _inner.GetSpecialFolders())
                if (
                    !string.IsNullOrEmpty(folder)
                    && !LocalPathTools.PathsAreEqual(folder, home)
                    && Directory.Exists(folder)
                    && seen.Add(folder)
                )
                    dirs.Add(Entry(folder, LocalPathTools.GetFileName(folder)));

            Drives.Clear();
            foreach (DriveEntryInfo drive in drives.Concat(_inner.GetNetworkLocations()))
                if (!string.IsNullOrEmpty(drive.PathToEntry) && seen.Add(drive.PathToEntry))
                {
                    Drives[drive.PathToEntry] = drive;
                    dirs.Add(Entry(drive.PathToEntry, drive.Name));
                }

            return new DirectoryContents { Dirs = dirs, Files = [] };
        }

        private static DirectoryEntryInfo Entry(string path, string name)
        {
            DateTime utc;
            try
            {
                utc = Directory.GetLastWriteTimeUtc(path);
            }
            catch (Exception)
            {
                utc = DateTime.UnixEpoch;
            }
            return new DirectoryEntryInfo(path, name, utc.ToLocalTime(), utc);
        }

        public ValueResult<Stream> GetFileStream(string path) => _inner.GetFileStream(path);

        public DateTime? GetFileLastWriteUtc(string filePath) => _inner.GetFileLastWriteUtc(filePath);

        public Task<DateTime?> GetFileLastWriteUtcAsync(string filePath) =>
            _inner.GetFileLastWriteUtcAsync(filePath);

        // A fixed time for the virtual root keeps the refresh timer from reloading it every tick.
        public DateTime? GetDirLastWriteUtc(string dirPath) =>
            IsRootPath(dirPath) ? DateTime.MinValue : _inner.GetDirLastWriteUtc(dirPath);

        public Task<DateTime?> GetDirLastWriteUtcAsync(string dirPath) =>
            IsRootPath(dirPath)
                ? Task.FromResult<DateTime?>(DateTime.MinValue)
                : _inner.GetDirLastWriteUtcAsync(dirPath);

        public bool IsHidden(string path, bool isDirectory) =>
            !IsRootPath(path) && _inner.IsHidden(path, isDirectory);

        public string GetRoot() => RootPath;

        public ExistsInfo Exists(string path) =>
            IsRootPath(path) ? ExistsInfo.ExistsAsDirectory() : _inner.Exists(path);

        public Task<ExistsInfo> ExistsAsync(string path) =>
            IsRootPath(path)
                ? Task.FromResult(ExistsInfo.ExistsAsDirectory())
                : _inner.ExistsAsync(path);
    }
}
