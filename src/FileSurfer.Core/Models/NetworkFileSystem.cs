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
/// Explorer's Network folder: the computers on the network, and under each its shared folders.
/// Opening a share leaves this view for the share itself (mounted on Linux, a UNC path on
/// Windows). Read-only.
/// </summary>
public sealed class NetworkFileSystem : IFileSystem
{
    /// <summary>
    /// The virtual path (and address bar text) of the Network folder.
    /// </summary>
    public const string RootPath = "Network";

    private readonly LocalFileSystem _local;

    public NetworkFileSystem(LocalFileSystem local, INetworkBrowser browser)
    {
        _local = local;
        Browser = browser;
        FileInfoProvider = new Provider(this);
    }

    public INetworkBrowser Browser { get; }

    public static bool IsRootPath(string? path) => string.Equals(path?.Trim(), RootPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets whether <paramref name="path"/> is shown by this view (the Network folder or a computer).
    /// </summary>
    public bool Shows(string path) => IsRootPath(path) || Browser.IsComputerPath(path);

    public IFileInfoProvider FileInfoProvider { get; }
    public IIconProvider IconProvider => _local.IconProvider;
    public IArchiveManager ArchiveManager => _local.ArchiveManager;
    public IFileIoHandler FileIoHandler { get; } =
        new ReadOnlyFileIo("Files can't be created or changed in the Network folder; open a shared folder first.");
    public IBinInteraction BinInteraction => _local.BinInteraction;
    public IFileProperties FileProperties => _local.FileProperties;
    public IShellHandler ShellHandler => _local.LocalShellHandler;
    public IGitIntegration GitIntegration => _local.GitIntegration;

    public bool IsReady() => true;

    public bool IsLocal() => false;

    public string GetLabel() => "network";

    public void Dispose() { }

    private sealed class Provider(NetworkFileSystem network) : IFileInfoProvider
    {
        private static readonly DateTime NoDate = DateTime.MinValue;

        public IPathTools PathTools => LocalPathTools.Instance;

        public bool IsLinkedToDirectory(string linkPath, [NotNullWhen(true)] out string? directory)
        {
            directory = null;
            return false;
        }

        public ValueResult<DirectoryContents> GetPathEntries(string path, bool includeHidden, bool includeOs) =>
            GetPathEntriesAsync(path, includeHidden, includeOs, CancellationToken.None).GetAwaiter().GetResult();

        public async Task<ValueResult<DirectoryContents>> GetPathEntriesAsync(string path, bool includeHidden, bool includeOs, CancellationToken ct)
        {
            IReadOnlyList<NetworkPlace> places;
            if (IsRootPath(path))
                places = await network.Browser.GetComputersAsync(ct);
            else if (network.Browser.IsComputerPath(path))
            {
                ValueResult<IReadOnlyList<NetworkPlace>> shares = await network.Browser.GetSharesAsync(path, ct);
                if (!shares.IsOk)
                    return ValueResult<DirectoryContents>.Error(shares);
                places = shares.Value;
            }
            else
                return ValueResult<DirectoryContents>.Error($"\"{path}\" isn't in the Network folder.");

            return ValueResult<DirectoryContents>.Ok(new DirectoryContents
            {
                Dirs = places
                    .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => new DirectoryEntryInfo(p.Path, p.Name, NoDate, NoDate))
                    .ToList(),
                Files = [],
            });
        }

        public ValueResult<Stream> GetFileStream(string path) => ValueResult<Stream>.Error("The Network folder has no files.");
        public DateTime? GetFileLastWriteUtc(string filePath) => null;
        public Task<DateTime?> GetFileLastWriteUtcAsync(string filePath) => Task.FromResult<DateTime?>(null);
        public DateTime? GetDirLastWriteUtc(string dirPath) => null;
        public Task<DateTime?> GetDirLastWriteUtcAsync(string dirPath) => Task.FromResult<DateTime?>(null);
        public bool IsHidden(string path, bool isDirectory) => false;
        public string GetRoot() => RootPath;

        public ExistsInfo Exists(string path) =>
            network.Shows(path) ? ExistsInfo.ExistsAsDirectory() : ExistsInfo.DoesNotExist();

        public Task<ExistsInfo> ExistsAsync(string path) => Task.FromResult(Exists(path));
        public DriveEntryInfo[] GetDrives() => [];
        public IEnumerable<string> GetSpecialFolders() => [];
        public IEnumerable<string> GetRecentFiles() => [];
    }
}
