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
/// Explorer's Quick access page: "Frequent folders" (pinned folders, then the frequently used
/// ones) and "Recent files" (the system's recently used files). A virtual folder over the local
/// file system, like This PC.
/// </summary>
public sealed class QuickAccessFileSystem : IFileSystem
{
    /// <summary>
    /// The virtual path (and address bar text) of Quick access.
    /// </summary>
    public const string RootPath = "Quick access";

    /// <summary>
    /// How many recent files the page lists, as in Explorer.
    /// </summary>
    public const int RecentFileCount = 20;

    private readonly LocalFileSystem _local;

    /// <param name="folders">Pinned, then frequent folders, in order.</param>
    public QuickAccessFileSystem(LocalFileSystem local, Func<IEnumerable<string>> folders)
    {
        _local = local;
        FileInfoProvider = new Provider(local, folders);
    }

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

    public bool IsLocal() => false;

    public string GetLabel() => "quick access";

    public void Dispose() { }

    private sealed class Provider(LocalFileSystem local, Func<IEnumerable<string>> folders) : IFileInfoProvider
    {
        private readonly ILocalFileInfoProvider _inner = local.LocalFileInfoProvider;

        public IPathTools PathTools => _inner.PathTools;

        public bool IsLinkedToDirectory(string linkPath, [NotNullWhen(true)] out string? directory) =>
            _inner.IsLinkedToDirectory(linkPath, out directory);

        public ValueResult<DirectoryContents> GetPathEntries(string path, bool includeHidden, bool includeOs) =>
            IsRootPath(path) ? ValueResult<DirectoryContents>.Ok(Build()) : _inner.GetPathEntries(path, includeHidden, includeOs);

        public async Task<ValueResult<DirectoryContents>> GetPathEntriesAsync(
            string path,
            bool includeHidden,
            bool includeOs,
            CancellationToken ct
        ) =>
            IsRootPath(path)
                ? ValueResult<DirectoryContents>.Ok(await Task.Run(Build, ct))
                : await _inner.GetPathEntriesAsync(path, includeHidden, includeOs, ct);

        private DirectoryContents Build()
        {
            List<DirectoryEntryInfo> dirs = [];
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (string folder in folders())
                if (Directory.Exists(folder) && seen.Add(folder))
                    dirs.Add(new DirectoryEntryInfo(new DirectoryInfo(folder)));

            List<FileEntryInfo> files = [];
            if (FileSurferSettings.ShowRecentFiles)
                foreach (string file in _inner.GetRecentFiles().Take(RecentFileCount))
                    try
                    {
                        files.Add(new FileEntryInfo(new FileInfo(file)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }

            return new DirectoryContents { Dirs = dirs, Files = files };
        }

        public ValueResult<Stream> GetFileStream(string path) => _inner.GetFileStream(path);

        public DateTime? GetFileLastWriteUtc(string filePath) => _inner.GetFileLastWriteUtc(filePath);

        public Task<DateTime?> GetFileLastWriteUtcAsync(string filePath) => _inner.GetFileLastWriteUtcAsync(filePath);

        public DateTime? GetDirLastWriteUtc(string dirPath) =>
            IsRootPath(dirPath) ? DateTime.MinValue : _inner.GetDirLastWriteUtc(dirPath);

        public Task<DateTime?> GetDirLastWriteUtcAsync(string dirPath) =>
            IsRootPath(dirPath) ? Task.FromResult<DateTime?>(DateTime.MinValue) : _inner.GetDirLastWriteUtcAsync(dirPath);

        public bool IsHidden(string path, bool isDirectory) => !IsRootPath(path) && _inner.IsHidden(path, isDirectory);

        public string GetRoot() => RootPath;

        public ExistsInfo Exists(string path) => IsRootPath(path) ? ExistsInfo.ExistsAsDirectory() : _inner.Exists(path);

        public Task<ExistsInfo> ExistsAsync(string path) =>
            IsRootPath(path) ? Task.FromResult(ExistsInfo.ExistsAsDirectory()) : _inner.ExistsAsync(path);
    }
}
