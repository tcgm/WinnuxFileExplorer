using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.Services.VersionControl;

namespace FileSurfer.Core.Models;

/// <summary>
/// Explorer's Recycle Bin: a virtual folder listing the entries in the system trash.
/// </summary>
/// <remarks>
/// Safe by construction: its <see cref="FileIoHandler"/> refuses every operation that would
/// rename, move, create or write inside the trash (which would corrupt the trash's own
/// bookkeeping), and its delete means "delete permanently" (entry and record). Restoring and
/// emptying go through <see cref="IBinInteraction"/>.
/// </remarks>
public sealed class RecycleBinFileSystem : IFileSystem
{
    /// <summary>
    /// The virtual path (and address bar text) of the Recycle Bin.
    /// </summary>
    public const string RootPath = "Recycle Bin";

    private const string NotAvailable = "This isn't available in the Recycle Bin.";

    private readonly LocalFileSystem _local;
    private readonly object _lock = new();
    private Dictionary<string, TrashedItem> _items = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the Recycle Bin over <paramref name="local"/>'s trash.
    /// </summary>
    public RecycleBinFileSystem(LocalFileSystem local)
    {
        _local = local;
        FileInfoProvider = new BinInfoProvider(this);
        FileIoHandler = new BinIoHandler(this);
    }

    /// <summary>
    /// Gets whether the platform can list and manage the trash.
    /// </summary>
    public bool IsSupported => _local.BinInteraction.SupportsTrashView;

    /// <summary>
    /// Gets whether <paramref name="path"/> names the Recycle Bin (as typed in the address bar).
    /// </summary>
    public static bool IsRootPath(string? path) =>
        string.Equals(path?.Trim(), RootPath, StringComparison.OrdinalIgnoreCase);

    public IFileInfoProvider FileInfoProvider { get; }
    public IIconProvider IconProvider => _local.IconProvider;
    public IArchiveManager ArchiveManager => _local.ArchiveManager;
    public IFileIoHandler FileIoHandler { get; }
    public IBinInteraction BinInteraction => _local.BinInteraction;
    public IFileProperties FileProperties => _local.FileProperties;
    public IShellHandler ShellHandler => _local.LocalShellHandler;
    public IGitIntegration GitIntegration => _local.GitIntegration;

    public bool IsReady() => true;

    public bool IsLocal() => false;

    public string GetLabel() => "bin";

    // The local file system's services are owned (and disposed) by the AppSession.
    public void Dispose() { }

    /// <summary>
    /// Re-reads the trash.
    /// </summary>
    public IReadOnlyList<TrashedItem> Refresh()
    {
        IReadOnlyList<TrashedItem> items = _local.BinInteraction.ListTrash();
        lock (_lock)
            _items = items
                .GroupBy(i => i.ItemPath, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return items;
    }

    /// <summary>
    /// Gets the trash entry shown at <paramref name="itemPath"/>, as of the last listing.
    /// </summary>
    public TrashedItem? Find(string itemPath)
    {
        lock (_lock)
            return _items.GetValueOrDefault(itemPath);
    }

    /// <summary>
    /// Gets every entry as of the last listing.
    /// </summary>
    public IReadOnlyList<TrashedItem> Items
    {
        get
        {
            lock (_lock)
                return _items.Values.ToList();
        }
    }

    private IResult Purge(string itemPath) =>
        Find(itemPath) is { } item
            ? _local.BinInteraction.PurgeItem(item)
            : SimpleResult.Error($"\"{Path.GetFileName(itemPath)}\" is no longer in the Recycle Bin.");

    private sealed class BinInfoProvider(RecycleBinFileSystem bin) : IFileInfoProvider
    {
        private ILocalFileInfoProvider Inner => bin._local.LocalFileInfoProvider;

        public IPathTools PathTools => Inner.PathTools;

        public bool IsLinkedToDirectory(string linkPath, [NotNullWhen(true)] out string? directory)
        {
            directory = null;
            return false; // never navigate into the trash's contents
        }

        public ValueResult<DirectoryContents> GetPathEntries(string path, bool includeHidden, bool includeOs) =>
            IsRootPath(path)
                ? ValueResult<DirectoryContents>.Ok(Contents(bin.Refresh()))
                : ValueResult<DirectoryContents>.Error(NotAvailable);

        public async Task<ValueResult<DirectoryContents>> GetPathEntriesAsync(
            string path,
            bool includeHidden,
            bool includeOs,
            CancellationToken ct
        ) => await Task.Run(() => GetPathEntries(path, includeHidden, includeOs), ct);

        // Deleted-on date is shown in the date column, as in Explorer's Recycle Bin.
        private static DirectoryContents Contents(IReadOnlyList<TrashedItem> items)
        {
            List<DirectoryEntryInfo> dirs = new();
            List<FileEntryInfo> files = new();
            foreach (TrashedItem item in items)
            {
                DateTime local = item.DeletedAt;
                DateTime utc = local.ToUniversalTime();
                if (item.IsDirectory)
                {
                    dirs.Add(new DirectoryEntryInfo(item.ItemPath, item.Name, local, utc));
                    continue;
                }

                long size;
                try
                {
                    size = new FileInfo(item.ItemPath).Length;
                }
                catch (Exception)
                {
                    size = 0;
                }
                files.Add(new FileEntryInfo(item.ItemPath, item.Name, Path.GetExtension(item.Name), size, local, utc));
            }
            return new DirectoryContents { Dirs = dirs, Files = files };
        }

        public ValueResult<Stream> GetFileStream(string path) => Inner.GetFileStream(path);

        public DateTime? GetFileLastWriteUtc(string filePath) => Inner.GetFileLastWriteUtc(filePath);

        public Task<DateTime?> GetFileLastWriteUtcAsync(string filePath) =>
            Inner.GetFileLastWriteUtcAsync(filePath);

        // The newest deletion, so the refresh timer picks up items deleted from other windows.
        public DateTime? GetDirLastWriteUtc(string dirPath)
        {
            if (!IsRootPath(dirPath))
                return Inner.GetDirLastWriteUtc(dirPath);

            IReadOnlyList<TrashedItem> items = bin._local.BinInteraction.ListTrash();
            return items.Count == 0 ? DateTime.MinValue : items.Max(i => i.DeletedAt).ToUniversalTime();
        }

        public Task<DateTime?> GetDirLastWriteUtcAsync(string dirPath) =>
            Task.Run(() => GetDirLastWriteUtc(dirPath));

        public bool IsHidden(string path, bool isDirectory) => false;

        public string GetRoot() => RootPath;

        public ExistsInfo Exists(string path) =>
            IsRootPath(path) ? ExistsInfo.ExistsAsDirectory() : Inner.Exists(path);

        public Task<ExistsInfo> ExistsAsync(string path) =>
            IsRootPath(path)
                ? Task.FromResult(ExistsInfo.ExistsAsDirectory())
                : Inner.ExistsAsync(path);
    }

    private sealed class BinIoHandler(RecycleBinFileSystem bin) : IFileIoHandler
    {
        private static IResult Refused() => SimpleResult.Error(NotAvailable);

        public IResult NewFileAt(string dirPath, string fileName) => Refused();

        public IResult NewDirAt(string dirPath, string dirName) => Refused();

        public IResult RenameFileAt(string filePath, string newName) => Refused();

        public IResult RenameDirAt(string dirPath, string newName) => Refused();

        public IResult MoveFileTo(string filePath, string destinationDir) => Refused();

        public IResult MoveDirTo(string dirPath, string destinationDir) => Refused();

        public IResult CopyFileTo(string filePath, string destinationDir) => Refused();

        public IResult CopyDirTo(string dirPath, string destinationDir) => Refused();

        public IResult DuplicateFile(string filePath, string copyName) => Refused();

        public IResult DuplicateDir(string dirPath, string copyName) => Refused();

        // Deleting in the Recycle Bin deletes permanently, together with the trash record.
        public IResult DeleteFile(string filePath) => bin.Purge(filePath);

        public IResult DeleteDir(string dirPath) => bin.Purge(dirPath);

        public Task<IResult> WriteFileStreamAsync(
            FileTransferStream fileStream,
            string dirPath,
            ProgressReporter reporter,
            CancellationToken ct,
            bool overwrite = false
        ) => Task.FromResult(Refused());

        public Task<IResult> WriteDirStreamAsync(
            DirTransferStream dirStream,
            string dirPath,
            ProgressReporter reporter,
            CancellationToken ct
        ) => Task.FromResult(Refused());
    }
}
